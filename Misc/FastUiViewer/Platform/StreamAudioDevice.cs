using System.Threading;
using ValveResourceFormat.Renderer.Audio;

namespace FastUi;

/// <summary>
/// Scene audio output on <see cref="AudioOutput"/>: stereo at 48 kHz, blocking the mixing thread so the mix stays only
/// a little ahead of the device.
/// </summary>
internal sealed class StreamAudioDevice : IAudioDevice
{
    /// <summary>Fewest frames to keep queued, 20 ms.</summary>
    private const int MinQueuedFrames = 960;

    private readonly AudioOutput Output;
    private readonly int MaxQueuedFrames;

    // Held while samples are written, so disposing never frees a stream in use
    private readonly Lock Sync = new();
    private volatile bool Disposed;

    public int SampleRate => 48000;
    public int Channels => 2;

    /// <summary>Opens the default output device, throwing <see cref="IOException"/> when it cannot.</summary>
    public StreamAudioDevice()
    {
        Output = new AudioOutput(SampleRate, Channels, isFloat: true);

        // A device that takes large chunks runs dry with less than two of them queued
        MaxQueuedFrames = Math.Max(MinQueuedFrames, Output.ChunkFrames * 2);
        Output.Resume();
    }

    public void SubmitSamples(ReadOnlySpan<float> samples)
    {
        while (true)
        {
            lock (Sync)
            {
                if (Disposed)
                {
                    return;
                }

                if (Output.QueuedFrames <= MaxQueuedFrames)
                {
                    Output.Write(samples);
                    return;
                }
            }

            try
            {
                Output.Pulled.WaitOne(50);
            }
            catch (ObjectDisposedException)
            {
                return;
            }
        }
    }

    public void Dispose()
    {
        Disposed = true;

        lock (Sync)
        {
            Output.Dispose();
        }
    }
}
