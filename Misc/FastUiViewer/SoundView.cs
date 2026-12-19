using System.Diagnostics;
using System.Globalization;
using System.Numerics.Tensors;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using ValveResourceFormat;
using ValveResourceFormat.CompiledShader;
using ValveResourceFormat.IO;
using ValveResourceFormat.Renderer.Audio;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.Utils;

namespace FastUi;

/// <summary>
/// Sound player like Source 2 Viewer's audio panel: the sound's info, a waveform and seek bar to scrub, play, loop and
/// rewind buttons, the time and a volume slider. Decodes with the renderer's <see cref="SoundCache"/> and plays
/// through <see cref="WaveOut"/> on a thread of its own.
/// </summary>
internal sealed class SoundView : IResourceViewer
{
    private const int SampleRate = 48000;
    private const int Channels = 2;
    private const int BufferFrames = 1024;
    private const int BufferCount = 6;
    private const double SeekStepSeconds = 5;
    private const float VolumeStep = 0.05f;
    private const float SliderInset = 7;

    // Min and max pairs over the whole sound, which the waveform is resampled from at any width
    private const int PeakBuckets = 8192;

    // Logical pixels per waveform column
    private const float PixelsPerPeak = 4;

    // Shared by every sound view, as the GUI keeps one volume setting

    private static readonly uint PlayedPeak = Theme.Accent;
    private static readonly uint PlayedMid = Darken(Theme.Accent, 0.65f);
    private static readonly uint UnplayedPeak = Darken(Theme.Accent, 0.65f);
    private static readonly uint UnplayedMid = Darken(Theme.Accent, 0.4f);

    private readonly Action Wake;
    private readonly string FileName;
    private readonly byte[] FileBytes;
    private readonly string InfoText;

    // Set for a loose .wav or .mp3 file, decoded directly rather than as a vsnd resource
    private readonly bool IsLooseFile;
    private readonly bool IsMp3;
    private readonly long CreatedAt = Stopwatch.GetTimestamp();
    private readonly Lock Sync = new();
    private readonly Thread? PlaybackThread;
    private readonly Action<RectI, DrawList> DrawWaveformAction;
    private readonly Action<RectI, DrawList> DrawSeekAction;
    private readonly Action<RectI, DrawList> DrawVolumeAction;

    // Written by the playback thread before Decoded is set, or with Error on failure
    private volatile bool Decoded;
    private volatile string? Error;
    private volatile string? OutputError;
    private short[] Samples = [];
    private int SampleOffset;
    private int TotalFrames;
    private int LoopStart;
    private int LoopEnd;
    private float[] BucketMin = [];
    private float[] BucketMax = [];
    private float MaxAmplitude = 1;
    private string DurationText = string.Empty;

    // Shared with the playback thread under Sync; frames are positions in the decoded sound
    private volatile bool Disposed;
    private WaveOut? Output;
    private bool Playing;
    private bool Looping;
    private int Position;
    private int PlayedFrame;
    private long PlayedTimestamp;
    private int OldestBuffer;
    private int BuffersInFlight;
    private readonly int[] BufferEnds = new int[BufferCount];

    // UI thread only
    private float Progress;
    private float PixelScale = 1;
    private float[] PeakMin = [];
    private float[] PeakMax = [];
    private string TimeText = string.Empty;
    private int TimeTenths = -1;

    public SoundView(Resource resource, Action wake)
    {
        Wake = wake;
        FileName = resource.FileName ?? "sound.vsnd_c";

        var sound = (Sound)resource.DataBlock!;
        var info = new StringBuilder();

        foreach (var (label, value) in sound.GetInfoRows())
        {
            if (info.Length > 0)
            {
                info.Append("    ");
            }

            info.Append(label).Append(": ").Append(value);
        }

        InfoText = info.ToString();

        // SoundCache loads the file by name and disposes what it loads, so it gets a copy of its own
        var stream = resource.Reader!.BaseStream;
        FileBytes = new byte[stream.Length];
        stream.Position = 0;
        stream.ReadExactly(FileBytes);

        DrawWaveformAction = DrawWaveform;
        DrawSeekAction = (rect, list) => DrawSlider(rect, list, Progress);
        DrawVolumeAction = (rect, list) => DrawSlider(rect, list, AppSettings.Volume);

        if (sound.SoundType is not (Sound.AudioFileType.WAV or Sound.AudioFileType.MP3))
        {
            Error = $"Playing {sound.SoundType} sounds is not supported.";
            return;
        }

        PlaybackThread = StartPlayback();
    }

    /// <summary>Plays a loose .wav or .mp3 file, as Source 2 Viewer's audio viewer does.</summary>
    public SoundView(string fileName, byte[] fileBytes, Action wake)
    {
        Wake = wake;
        FileName = fileName;
        FileBytes = fileBytes;
        IsLooseFile = true;
        IsMp3 = fileName.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase);
        InfoText = IsMp3 ? "Type: MP3" : "Type: WAV";
        DrawWaveformAction = DrawWaveform;
        DrawSeekAction = (rect, list) => DrawSlider(rect, list, Progress);
        DrawVolumeAction = (rect, list) => DrawSlider(rect, list, AppSettings.Volume);
        PlaybackThread = StartPlayback();
    }

    /// <summary>Whether a loose file is a sound this viewer plays: a RIFF .wav or an .mp3.</summary>
    public static bool IsAudioFile(string fileName, ReadOnlySpan<byte> start)
    {
        if (fileName.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return fileName.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) && start.StartsWith("RIFF"u8);
    }

    private Thread StartPlayback()
    {
        var thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "SoundPlayback",
        };
        thread.Start();
        return thread;
    }

    public string TabName => "SOUND";

    public bool IsReady => Decoded || Error != null;

    private bool Decode()
    {
        if (IsLooseFile)
        {
            if (AudioFileDecoder.Decode(FileBytes, IsMp3, SampleRate, Channels) is not { } loose)
            {
                Error = "Could not decode this sound.";
                return false;
            }

            return UseSamples(loose);
        }

        var cache = new SoundCache(new SingleFileLoader(FileName, FileBytes), SampleRate, Channels, NullLogger.Instance);
        var sound = cache.GetSound(FileName);

        while (!sound.Ready && !Disposed)
        {
            Thread.Sleep(5);
        }

        cache.Dispose();

        if (sound.SampleLength == 0)
        {
            Error ??= "Could not decode this sound.";
            return false;
        }

        return UseSamples(sound);
    }

    private bool UseSamples(CachedSound sound)
    {
        Samples = sound.Samples;
        SampleOffset = sound.SampleOffset;
        TotalFrames = sound.SampleLength / Channels;
        Looping = sound.LoopStart >= 0 && sound.LoopEnd > sound.LoopStart;

        // A sound without loop points loops whole when looping is turned on
        LoopStart = Looping ? sound.LoopStart / Channels : 0;
        LoopEnd = Looping ? sound.LoopEnd / Channels : TotalFrames;

        var duration = TimeSpan.FromSeconds((double)TotalFrames / SampleRate);
        DurationText = duration.ToString(@"mm\:ss\.f", CultureInfo.InvariantCulture);

        ComputeBuckets();
        return true;
    }

    private void ComputeBuckets()
    {
        var count = Math.Min(PeakBuckets, TotalFrames);
        BucketMin = new float[count];
        BucketMax = new float[count];
        var samples = Samples.AsSpan(SampleOffset, TotalFrames * Channels);
        var amplitude = 0f;

        for (var i = 0; i < count; i++)
        {
            var start = (int)((long)i * TotalFrames / count) * Channels;
            var end = (int)((long)(i + 1) * TotalFrames / count) * Channels;
            var bucket = samples[start..end];
            BucketMin[i] = TensorPrimitives.Min<short>(bucket) / 32768f;
            BucketMax[i] = TensorPrimitives.Max<short>(bucket) / 32768f;
            amplitude = MathF.Max(amplitude, MathF.Max(-BucketMin[i], BucketMax[i]));
        }

        MaxAmplitude = amplitude < 0.0001f ? 1 : amplitude;
    }

    private void Run()
    {
        if (!Decode())
        {
            Wake();
            return;
        }

        WaveOut? output;

        lock (Sync)
        {
            if (Disposed)
            {
                return;
            }

            try
            {
                Output = new WaveOut(SampleRate, Channels, BufferFrames, BufferCount);
            }
            catch (Exception e) when (e is IOException or PlatformNotSupportedException)
            {
                OutputError = e.Message;
            }

            output = Output;
        }

        Decoded = true;
        Wake();

        if (output == null)
        {
            return;
        }

        while (true)
        {
            lock (Sync)
            {
                if (Disposed)
                {
                    return;
                }

                Step(output);
            }

            output.Completed.WaitOne();
        }
    }

    /// <summary>Takes back the buffers the device finished and queues new ones while playing. Caller holds Sync.</summary>
    private void Step(WaveOut output)
    {
        while (BuffersInFlight > 0 && output.IsDone(OldestBuffer))
        {
            PlayedFrame = BufferEnds[OldestBuffer];
            PlayedTimestamp = Stopwatch.GetTimestamp();
            OldestBuffer = (OldestBuffer + 1) % BufferCount;
            BuffersInFlight--;
        }

        if (!Playing)
        {
            return;
        }

        while (BuffersInFlight < BufferCount)
        {
            var index = (OldestBuffer + BuffersInFlight) % BufferCount;
            var frames = Fill(output.GetBuffer(index));

            if (frames == 0)
            {
                break;
            }

            output.Write(index, frames);
            BufferEnds[index] = Position;
            BuffersInFlight++;
        }

        if (BuffersInFlight == 0)
        {
            Playing = false;
            PlayedFrame = TotalFrames;
            Wake();
        }
    }

    /// <summary>Copies samples from <see cref="Position"/> at the current volume, wrapping at the loop end; returns the frames written.</summary>
    private int Fill(Span<short> buffer)
    {
        var frames = buffer.Length / Channels;
        var written = 0;
        var volume = AppSettings.Volume;

        while (written < frames)
        {
            var end = Looping ? LoopEnd : TotalFrames;

            if (Position >= end)
            {
                if (!Looping)
                {
                    break;
                }

                Position = LoopStart;
            }

            var count = Math.Min(frames - written, end - Position);
            var source = Samples.AsSpan(SampleOffset + (Position * Channels), count * Channels);
            var target = buffer.Slice(written * Channels, count * Channels);

            for (var i = 0; i < source.Length; i++)
            {
                target[i] = (short)(source[i] * volume);
            }

            written += count;
            Position += count;
        }

        return written;
    }

    /// <summary>The frame being heard, advanced by the time since the last finished buffer. Caller holds Sync.</summary>
    private int CurrentFrame()
    {
        if (!Playing || BuffersInFlight == 0)
        {
            return PlayedFrame;
        }

        var elapsed = Math.Min(Stopwatch.GetElapsedTime(PlayedTimestamp).TotalSeconds * SampleRate, BufferFrames);
        var frame = PlayedFrame + (int)elapsed;

        if (Looping && PlayedFrame < LoopEnd && frame >= LoopEnd)
        {
            frame -= LoopEnd - LoopStart;
        }

        return Math.Min(frame, TotalFrames);
    }

    /// <summary>Moves playback to a frame, dropping the audio already queued. Caller holds Sync.</summary>
    private void SeekLocked(int frame)
    {
        if (BuffersInFlight > 0)
        {
            Output!.Reset();
            BuffersInFlight = 0;
        }

        Position = Math.Clamp(frame, 0, TotalFrames);
        PlayedFrame = Position;
        PlayedTimestamp = Stopwatch.GetTimestamp();
        Output?.Completed.Set();
    }

    private void Seek(float progress)
    {
        lock (Sync)
        {
            SeekLocked((int)(MathUtils.Saturate(progress) * TotalFrames));
        }
    }

    private void SeekRelative(double seconds)
    {
        lock (Sync)
        {
            SeekLocked(CurrentFrame() + (int)(seconds * SampleRate));
        }
    }

    private void Play()
    {
        lock (Sync)
        {
            if (Output == null || Playing)
            {
                return;
            }

            if (PlayedFrame >= TotalFrames)
            {
                SeekLocked(0);
            }

            Playing = true;
            PlayedTimestamp = Stopwatch.GetTimestamp();
            Output.Completed.Set();
        }
    }

    private void TogglePlay()
    {
        lock (Sync)
        {
            if (!Playing)
            {
                Play();
                return;
            }

            // Resume from what was heard rather than from what was queued
            var frame = CurrentFrame();
            Playing = false;
            SeekLocked(frame);
        }
    }

    private void ToggleLooping()
    {
        lock (Sync)
        {
            Looping = !Looping;
        }
    }

    private void Rewind()
    {
        Seek(0);
        Play();
    }

    public void Build(Ui ui)
    {
        var error = Error;

        if (error != null)
        {
            using var errorColumn = ui.Node().Expand().FlowDir(Axis.Y).Padding(8).Gap(8).Enter();
            ui.Text(InfoText).TextColor(Theme.ContrastSoft);
            ui.Text(error).TextColor(Theme.Contrast);
            return;
        }

        if (!Decoded)
        {
            LoadingText.Build(ui, CreatedAt, "Decoding\u2026");
            return;
        }

        HandleKeys(ui);

        bool playing;
        bool looping;
        int frame;

        lock (Sync)
        {
            playing = Playing;
            looping = Looping;
            frame = CurrentFrame();
        }

        if (playing)
        {
            ui.RequestFrame();
        }

        Progress = (float)frame / TotalFrames;
        PixelScale = ui.Scale;

        var tenths = (int)((long)frame * 10 / SampleRate);

        if (tenths != TimeTenths)
        {
            TimeTenths = tenths;
            var current = TimeSpan.FromSeconds(tenths / 10.0).ToString(@"mm\:ss\.f", CultureInfo.InvariantCulture);
            TimeText = string.Concat(current, " / ", DurationText);
        }

        using var column = ui.Node().Expand().FlowDir(Axis.Y).Padding(8).Gap(6).Enter();
        ui.SetFont(Sidebar.BodyFont);
        ui.Text(InfoText).TextColor(Theme.ContrastSoft);

        var waveform = ui.Node().Expand().Cursor(UiCursor.Hand).OnDraw(DrawWaveformAction);
        SeekWhileDragged(ui, waveform, 0);

        var seekBar = ui.Node().ExpandWidth().Height(24).OnDraw(DrawSeekAction);
        SeekWhileDragged(ui, seekBar, ui.Px(SliderInset));

        using var controls = ui.Node().ExpandWidth().Height(34).Gap(4).AlignContentY(0.5f).Enter();
        var hasOutput = OutputError == null;

        if (IconButton(ui, playing ? "AudioPause" : "AudioPlay", pressed: false, hasOutput))
        {
            TogglePlay();
        }

        if (IconButton(ui, looping ? "AudioRepeatPressed" : "AudioRepeat", looping, enabled: true))
        {
            ToggleLooping();
        }

        if (IconButton(ui, "AudioRewindLeft", pressed: false, hasOutput))
        {
            Rewind();
        }

        ui.Text(OutputError ?? TimeText).ExpandWidth().MarginLeft(8).TextColor(Theme.Contrast);
        ui.Node(20, 20).Image(Sidebar.Icons.Get("AudioVolume", (int)ui.Px(20)));

        var volume = ui.Node().Width(158).Height(24).OnDraw(DrawVolumeAction);

        if (volume.OnDrag(out _) && volume.Rect.Width > 0)
        {
            AppSettings.Volume = SliderValue(ui, volume.Rect, ui.Px(SliderInset));
        }
    }

    private void SeekWhileDragged(Ui ui, Node node, float inset)
    {
        if (!node.OnDrag(out _) || node.Rect.Width == 0)
        {
            return;
        }

        var progress = SliderValue(ui, node.Rect, inset);

        if (progress != Progress)
        {
            Seek(progress);
            Progress = progress;
        }
    }

    private static float SliderValue(Ui ui, RectI rect, float inset)
        => MathUtils.Saturate((ui.Input.MouseX - rect.X - inset) / (rect.Width - (2 * inset)));

    private void HandleKeys(Ui ui)
    {
        if (ui.TextFocused)
        {
            return;
        }

        foreach (var key in ui.Input.Keys)
        {
            switch (key)
            {
                case UiKey.Space:
                case UiKey.Enter:
                    if (OutputError == null)
                    {
                        TogglePlay();
                    }

                    break;
                case UiKey.Left:
                    SeekRelative(-SeekStepSeconds);
                    break;
                case UiKey.Right:
                    SeekRelative(SeekStepSeconds);
                    break;
                case UiKey.Up:
                    AppSettings.Volume = MathUtils.Saturate(AppSettings.Volume + VolumeStep);
                    break;
                case UiKey.Down:
                    AppSettings.Volume = MathUtils.Saturate(AppSettings.Volume - VolumeStep);
                    break;
                case UiKey.Home:
                    Seek(0);
                    break;
                case UiKey.End:
                    Seek(1);
                    break;
            }
        }

        foreach (var character in ui.Input.Typed)
        {
            if (character is 'l' or 'L')
            {
                ToggleLooping();
            }
        }
    }

    private static bool IconButton(Ui ui, string icon, bool pressed, bool enabled)
    {
        const float IconSize = 18;

        var button = ui.Node(44, 30).AlignContent(0.5f);
        var hovered = enabled && button.OnHover();
        var background = pressed ? Theme.HoverAccent : Theme.AppSoft;
        button.Background(hovered ? Theme.Border : background, 4);
        var clicked = enabled && button.OnClick();

        var size = (int)ui.Px(IconSize);
        var image = enabled ? Sidebar.Icons.Get(icon, size) : Sidebar.Icons.GetGrayscale(icon, size);

        using var scope = button.Enter();
        ui.Node(IconSize, IconSize).Image(image);
        return clicked;
    }

    private void DrawWaveform(RectI rect, DrawList list)
    {
        var peakWidth = MathF.Max(1, MathF.Round(PixelsPerPeak * PixelScale));
        var count = (int)(rect.Width / peakWidth);

        if (count != PeakMin.Length)
        {
            ResamplePeaks(count);
        }

        var half = rect.Height / 2f;
        var mid = rect.Y + half;
        var progressX = rect.X + (Progress * rect.Width);

        for (var i = 0; i < count; i++)
        {
            var x = rect.X + (i * peakWidth);
            var up = MathF.Max(0, PeakMax[i]) * half;
            var down = MathF.Max(0, -PeakMin[i]) * half;

            if (x + peakWidth <= progressX)
            {
                DrawPeak(list, x, peakWidth, mid, up, down, played: true);
            }
            else if (x >= progressX)
            {
                DrawPeak(list, x, peakWidth, mid, up, down, played: false);
            }
            else
            {
                DrawPeak(list, x, progressX - x, mid, up, down, played: true);
                DrawPeak(list, progressX, x + peakWidth - progressX, mid, up, down, played: false);
            }
        }
    }

    private static void DrawPeak(DrawList list, float x, float width, float mid, float up, float down, bool played)
    {
        var peak = played ? PlayedPeak : UnplayedPeak;
        var center = played ? PlayedMid : UnplayedMid;

        if (up > 0)
        {
            list.Gradient(x, mid - up, width, up, peak, center);
        }

        if (down > 0)
        {
            list.Gradient(x, mid, width, down, center, peak);
        }
    }

    /// <summary>Folds the buckets into one normalized min and max per waveform column.</summary>
    private void ResamplePeaks(int count)
    {
        PeakMin = new float[count];
        PeakMax = new float[count];
        var buckets = BucketMin.Length;

        for (var i = 0; i < count; i++)
        {
            var start = (int)((long)i * buckets / count);
            var end = Math.Max(start + 1, (int)((long)(i + 1) * buckets / count));
            var min = TensorPrimitives.Min(BucketMin.AsSpan(start..end));
            var max = TensorPrimitives.Max(BucketMax.AsSpan(start..end));
            PeakMin[i] = min / MaxAmplitude;
            PeakMax[i] = max / MaxAmplitude;
        }
    }

    private void DrawSlider(RectI rect, DrawList list, float value)
    {
        var inset = SliderInset * PixelScale;
        var track = rect.Width - (2 * inset);
        var thickness = MathF.Round(4 * PixelScale);
        var y = rect.Y + ((rect.Height - thickness) / 2);
        var knob = MathF.Round(14 * PixelScale);
        var knobX = rect.X + inset + (track * value);

        list.Rect(rect.X + inset, y, track, thickness, Theme.Border, thickness / 2);
        list.Rect(rect.X + inset, y, track * value, thickness, Theme.HoverAccent, thickness / 2);
        list.Rect(knobX - (knob / 2), rect.Y + ((rect.Height - knob) / 2), knob, knob, Theme.Accent, knob / 2);
    }

    private static uint Darken(uint color, float factor)
    {
        var r = (uint)((color & 0xFF) * factor);
        var g = (uint)(((color >> 8) & 0xFF) * factor);
        var b = (uint)(((color >> 16) & 0xFF) * factor);
        return (color & 0xFF000000) | (b << 16) | (g << 8) | r;
    }

    public void Dispose()
    {
        lock (Sync)
        {
            Disposed = true;
            Output?.Completed.Set();
        }

        // Output is opened after decoding, so the thread is in its wait loop and stops at the signal
        if (Output != null)
        {
            PlaybackThread!.Join();
            Output.Dispose();
        }
    }

    /// <summary>Serves the one sound file to <see cref="SoundCache"/>.</summary>
    private sealed class SingleFileLoader(string fileName, byte[] bytes) : IFileLoader
    {
        public Resource? LoadFile(string file) => LoadFileCompiled(file);

        public Resource? LoadFileCompiled(string file)
        {
            if (file != fileName)
            {
                return null;
            }

            var resource = new Resource { FileName = fileName };
            resource.Read(new MemoryStream(bytes));
            return resource;
        }

        public ShaderCollection? LoadShader(string shaderName) => null;

        public Stream? GetFileStream(string file) => null;
    }
}
