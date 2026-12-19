using System.Globalization;
using System.Runtime.InteropServices;

namespace FastUi;

/// <summary>
/// 16-bit PCM output through the Windows waveOut API: a ring of buffers that are filled in order, queued, and
/// signal <see cref="Completed"/> as the device finishes each one.
/// </summary>
internal sealed unsafe partial class WaveOut : IDisposable
{
    private const uint WaveMapper = uint.MaxValue;
    private const uint CallbackEvent = 0x50000;
    private const ushort WaveFormatPcm = 1;
    private const uint DoneFlag = 1;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WaveFormatEx
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSec;
        public uint AvgBytesPerSec;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader
    {
        public nint Data;
        public uint BufferLength;
        public uint BytesRecorded;
        public nint User;
        public uint Flags;
        public uint Loops;
        public nint Next;
        public nint Reserved;
    }

    private readonly nint Device;
    private readonly WaveHeader* Headers;
    private readonly short* Samples;
    private readonly int Channels;

    /// <summary>Signalled by the device each time a buffer finishes playing.</summary>
    public AutoResetEvent Completed { get; } = new(false);

    public int BufferCount { get; }

    /// <summary>Frames per buffer.</summary>
    public int BufferFrames { get; }

    /// <summary>Opens the default output device, throwing <see cref="IOException"/> when it cannot.</summary>
    public WaveOut(int sampleRate, int channels, int bufferFrames, int bufferCount)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Sound output is only implemented on Windows.");
        }

        Channels = channels;
        BufferFrames = bufferFrames;
        BufferCount = bufferCount;

        var blockAlign = (ushort)(channels * sizeof(short));
        var format = new WaveFormatEx
        {
            FormatTag = WaveFormatPcm,
            Channels = (ushort)channels,
            SamplesPerSec = (uint)sampleRate,
            AvgBytesPerSec = (uint)(sampleRate * blockAlign),
            BlockAlign = blockAlign,
            BitsPerSample = 16,
        };

        nint device;
        Check(waveOutOpen(&device, WaveMapper, &format, Completed.SafeWaitHandle.DangerousGetHandle(), 0, CallbackEvent), "waveOutOpen");
        Device = device;

        var bufferSamples = bufferFrames * channels;
        Headers = (WaveHeader*)NativeMemory.AllocZeroed((nuint)(bufferCount * sizeof(WaveHeader)));
        Samples = (short*)NativeMemory.AllocZeroed((nuint)(bufferCount * bufferSamples * sizeof(short)));

        for (var i = 0; i < bufferCount; i++)
        {
            var header = &Headers[i];
            header->Data = (nint)(Samples + (i * bufferSamples));
            header->BufferLength = (uint)(bufferSamples * sizeof(short));
            Check(waveOutPrepareHeader(Device, header, (uint)sizeof(WaveHeader)), "waveOutPrepareHeader");
        }
    }

    /// <summary>Interleaved samples of a buffer, to fill before <see cref="Write"/>.</summary>
    public Span<short> GetBuffer(int index) => new(Samples + (index * BufferFrames * Channels), BufferFrames * Channels);

    /// <summary>Queues the first <paramref name="frames"/> frames of a buffer.</summary>
    public void Write(int index, int frames)
    {
        var header = &Headers[index];
        header->BufferLength = (uint)(frames * Channels * sizeof(short));
        header->Flags &= ~DoneFlag;
        Check(waveOutWrite(Device, header, (uint)sizeof(WaveHeader)), "waveOutWrite");
    }

    /// <summary>Whether the device finished a queued buffer.</summary>
    public bool IsDone(int index) => (Volatile.Read(ref Headers[index].Flags) & DoneFlag) != 0;

    /// <summary>Stops playback and drops every queued buffer.</summary>
    public void Reset() => _ = waveOutReset(Device);

    public void Dispose()
    {
        _ = waveOutReset(Device);

        for (var i = 0; i < BufferCount; i++)
        {
            _ = waveOutUnprepareHeader(Device, &Headers[i], (uint)sizeof(WaveHeader));
        }

        _ = waveOutClose(Device);
        NativeMemory.Free(Headers);
        NativeMemory.Free(Samples);
        Completed.Dispose();
    }

    private static void Check(uint result, string function)
    {
        if (result != 0)
        {
            throw new IOException(string.Create(CultureInfo.InvariantCulture, $"{function} failed with MMRESULT {result}"));
        }
    }

    [LibraryImport("winmm.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint waveOutOpen(nint* device, uint deviceId, WaveFormatEx* format, nint callback, nint instance, uint flags);

    [LibraryImport("winmm.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint waveOutPrepareHeader(nint device, WaveHeader* header, uint size);

    [LibraryImport("winmm.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint waveOutUnprepareHeader(nint device, WaveHeader* header, uint size);

    [LibraryImport("winmm.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint waveOutWrite(nint device, WaveHeader* header, uint size);

    [LibraryImport("winmm.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint waveOutReset(nint device);

    [LibraryImport("winmm.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint waveOutClose(nint device);
}
