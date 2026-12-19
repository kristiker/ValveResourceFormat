using System.Threading;
using ValveResourceFormat.Renderer.Audio;

namespace FastUi;

/// <summary>
/// Scene audio output on <see cref="WaveOut"/>: 16-bit stereo at 48 kHz in short buffers, blocking the mixing thread
/// until one is free so the mix stays a few buffers ahead of the device.
/// </summary>
internal sealed class WaveOutAudioDevice : IAudioDevice
{
    // 10 ms per buffer, about 40 ms of latency
    private const int BufferFrames = 480;
    private const int BufferCount = 4;

    private readonly WaveOut Output;
    private readonly bool[] Queued = new bool[BufferCount];

    // Held while samples are written, so disposing never frees buffers in use
    private readonly Lock Sync = new();
    private volatile bool Disposed;

    // Buffer being filled, or -1, and how many samples it holds
    private int Current = -1;
    private int Filled;

    public int SampleRate => 48000;
    public int Channels => 2;

    /// <summary>Opens the default output device, throwing <see cref="IOException"/> when it cannot.</summary>
    public WaveOutAudioDevice()
    {
        Output = new WaveOut(SampleRate, Channels, BufferFrames, BufferCount);
    }

    public void SubmitSamples(ReadOnlySpan<float> samples)
    {
        while (samples.Length > 0)
        {
            lock (Sync)
            {
                if (Disposed)
                {
                    return;
                }

                if (Current < 0)
                {
                    Current = FindFreeBuffer();
                }

                if (Current >= 0)
                {
                    samples = Fill(samples);
                    continue;
                }
            }

            // Every buffer is playing, so wait for the device to finish one
            try
            {
                Output.Completed.WaitOne(50);
            }
            catch (ObjectDisposedException)
            {
                return;
            }
        }
    }

    private int FindFreeBuffer()
    {
        for (var i = 0; i < BufferCount; i++)
        {
            if (!Queued[i] || Output.IsDone(i))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Copies samples into the current buffer, queuing it once full; returns the samples left over.</summary>
    private ReadOnlySpan<float> Fill(ReadOnlySpan<float> samples)
    {
        var buffer = Output.GetBuffer(Current);
        var count = Math.Min(samples.Length, buffer.Length - Filled);

        for (var i = 0; i < count; i++)
        {
            buffer[Filled + i] = (short)Math.Clamp(samples[i] * short.MaxValue, short.MinValue, short.MaxValue);
        }

        Filled += count;

        if (Filled == buffer.Length)
        {
            Output.Write(Current, BufferFrames);
            Queued[Current] = true;
            Current = -1;
            Filled = 0;
        }

        return samples[count..];
    }

    public void Dispose()
    {
        Disposed = true;
        Output.Completed.Set();

        lock (Sync)
        {
            Output.Dispose();
        }
    }
}
