using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using SDL;
using static SDL.SDL3;

namespace FastUi;

/// <summary>
/// Sound output to the default device, which it follows when the user picks another. Samples queue up in order, and
/// <see cref="Pulled"/> is signalled each time the device takes some. It opens paused.
/// </summary>
internal sealed unsafe class AudioOutput : IDisposable
{
    private static readonly Lock InitializeLock = new();
    private static bool Initialized;

    private readonly SDL_AudioStream* Stream;
    private readonly GCHandle Self;
    private readonly int SampleRate;
    private readonly int FrameSize;

    /// <summary>When the device last took samples, as a <see cref="Stopwatch"/> timestamp.</summary>
    private long PulledAt;

    /// <summary>Signalled each time the device takes samples.</summary>
    public AutoResetEvent Pulled { get; } = new(false);

    /// <summary>Frames the device takes at once.</summary>
    public int ChunkFrames { get; }

    /// <summary>Opens the default output device for 16-bit or float samples, throwing <see cref="IOException"/> when it cannot.</summary>
    public AudioOutput(int sampleRate, int channels, bool isFloat)
    {
        Initialize();

        SampleRate = sampleRate;
        FrameSize = channels * (isFloat ? sizeof(float) : sizeof(short));
        Self = GCHandle.Alloc(this);

        var spec = new SDL_AudioSpec
        {
            format = isFloat ? SDL_AUDIO_F32 : SDL_AUDIO_S16,
            channels = channels,
            freq = sampleRate,
        };
        Stream = SDL_OpenAudioDeviceStream(SDL_AUDIO_DEVICE_DEFAULT_PLAYBACK, &spec, &SamplesNeeded, GCHandle.ToIntPtr(Self));

        if (Stream == null)
        {
            Self.Free();
            Pulled.Dispose();
            throw new IOException($"Failed to open the audio device: {SDL_GetError()}");
        }

        SDL_AudioSpec deviceSpec;
        int deviceFrames;

        if (SDL_GetAudioDeviceFormat(SDL_GetAudioStreamDevice(Stream), &deviceSpec, &deviceFrames) && deviceSpec.freq > 0)
        {
            ChunkFrames = (int)((long)deviceFrames * sampleRate / deviceSpec.freq);
        }
    }

    /// <summary>Starts SDL audio with the first output, which takes too long for app startup.</summary>
    private static void Initialize()
    {
        lock (InitializeLock)
        {
            // SDL wants subsystems started one at a time, and nothing else starts one this late
            if (!Initialized && !SDL_InitSubSystem(SDL_InitFlags.SDL_INIT_AUDIO))
            {
                var hint = OperatingSystem.IsLinux() ? " (it needs PipeWire, PulseAudio or ALSA)" : string.Empty;
                throw new IOException($"Failed to start audio{hint}: {SDL_GetError()}");
            }

            Initialized = true;
        }
    }

    /// <summary>Frames written that the device has not taken yet.</summary>
    public int QueuedFrames => SDL_GetAudioStreamQueued(Stream) / FrameSize;

    /// <summary>Frames written that have not been heard yet, counting down smoothly while the device plays the chunk it took.</summary>
    public int UnplayedFrames
    {
        get
        {
            var elapsed = Stopwatch.GetElapsedTime(Volatile.Read(ref PulledAt)).TotalSeconds * SampleRate;
            return QueuedFrames + (int)Math.Max(0, ChunkFrames - elapsed);
        }
    }

    /// <summary>Queues interleaved samples of the type the output was opened with.</summary>
    public void Write<T>(ReadOnlySpan<T> samples) where T : unmanaged
    {
        fixed (T* pointer = samples)
        {
            SDL_PutAudioStreamData(Stream, (nint)pointer, samples.Length * sizeof(T));
        }
    }

    /// <summary>Plays the samples held back for resampling with ones to follow. Call after the last write.</summary>
    public void Flush() => SDL_FlushAudioStream(Stream);

    /// <summary>Drops every queued sample.</summary>
    public void Clear() => SDL_ClearAudioStream(Stream);

    public void Pause() => SDL_PauseAudioStreamDevice(Stream);

    public void Resume() => SDL_ResumeAudioStreamDevice(Stream);

    public void Dispose()
    {
        // Closes the device too, after which the callback no longer runs
        SDL_DestroyAudioStream(Stream);
        Self.Free();
        Pulled.Dispose();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void SamplesNeeded(nint userdata, SDL_AudioStream* stream, int additionalBytes, int totalBytes)
    {
        var output = (AudioOutput)GCHandle.FromIntPtr(userdata).Target!;

        // Silence taken from an empty queue is not a chunk being heard
        if (SDL_GetAudioStreamQueued(stream) > 0)
        {
            Volatile.Write(ref output.PulledAt, Stopwatch.GetTimestamp());
        }

        output.Pulled.Set();
    }
}
