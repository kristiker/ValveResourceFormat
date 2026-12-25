using System.Buffers.Binary;
using ValveResourceFormat.Renderer.Audio.Decoders;

namespace ValveResourceFormat.Renderer.Audio;

/// <summary>
/// Decodes loose .wav and .mp3 files, outside of a compiled sound resource, to the mixer's output format.
/// </summary>
public static class AudioFileDecoder
{
    private const ushort WaveFormatPcm = 1;
    private const ushort WaveFormatAdpcm = 2;
    private const ushort WaveFormatExtensible = 0xFFFE;

    /// <summary>Decodes a whole file, or returns null when its format is not supported.</summary>
    /// <param name="file">The file contents.</param>
    /// <param name="isMp3">Whether the file is MP3 rather than a RIFF wave.</param>
    /// <param name="sampleRate">Mixer sample rate.</param>
    /// <param name="channels">Mixer channel count.</param>
    public static CachedSound? Decode(byte[] file, bool isMp3, int sampleRate, int channels)
    {
        var sink = new Pcm16ArenaSink(new SampleArena(), channels, sampleRate, 0);
        var decoded = isMp3 ? Mp3Decoder.Decode(file, file.Length, sink, out _) : DecodeWave(file, sink);

        if (!decoded || sink.WrittenSamples == 0)
        {
            return null;
        }

        var region = sink.Finish();

        return new CachedSound
        {
            Samples = region.Slab,
            SampleOffset = region.Offset,
            SampleLength = region.Length,
            LoopEnd = region.Length,
            Ready = true,
        };
    }

    private static bool DecodeWave(ReadOnlySpan<byte> file, IPcm16Sink sink)
    {
        if (file.Length < 12 || !file[..4].SequenceEqual("RIFF"u8) || !file[8..12].SequenceEqual("WAVE"u8))
        {
            return false;
        }

        ReadOnlySpan<byte> format = [];
        var offset = 12;

        while (offset + 8 <= file.Length)
        {
            var id = file.Slice(offset, 4);
            var size = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(file[(offset + 4)..]), (uint)(file.Length - offset - 8));
            var body = file.Slice(offset + 8, size);

            if (id.SequenceEqual("fmt "u8))
            {
                format = body;
            }
            else if (id.SequenceEqual("data"u8))
            {
                return format.Length >= 16 && DecodeWaveData(format, body, sink);
            }

            // Chunks are padded to an even size
            offset += 8 + size + (size & 1);
        }

        return false;
    }

    private static bool DecodeWaveData(ReadOnlySpan<byte> format, ReadOnlySpan<byte> data, IPcm16Sink sink)
    {
        var tag = BinaryPrimitives.ReadUInt16LittleEndian(format);
        var channels = BinaryPrimitives.ReadUInt16LittleEndian(format[2..]);
        var sampleRate = (int)BinaryPrimitives.ReadUInt32LittleEndian(format[4..]);
        var bits = BinaryPrimitives.ReadUInt16LittleEndian(format[14..]);

        return tag switch
        {
            WaveFormatPcm or WaveFormatExtensible => PcmDecoder.DecodePcm(data, bits, channels, sampleRate, sink),
            WaveFormatAdpcm => PcmDecoder.DecodeAdpcm(data, channels, PcmDecoder.GetAdpcmBlockAlign(format), sampleRate, sink),
            _ => false,
        };
    }
}
