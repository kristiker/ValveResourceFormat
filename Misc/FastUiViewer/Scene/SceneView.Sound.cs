using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Threading;
using ValveResourceFormat.Renderer;
using ValveResourceFormat.Renderer.Audio;

namespace FastUi;

/// <summary>Scene audio: sound events of entities, animations and particles, played as Source 2 Viewer plays them.</summary>
internal abstract partial class SceneView
{
    // Scene views playing sound, suspended while they are not built
    private static readonly List<SceneView> SoundViews = [];
    private static readonly Lock SoundViewsLock = new();

    private SoundEventPlayer? SoundPlayer;
    private volatile bool SoundShown;
    private volatile bool MutedFlag;
    private uint LastBuiltFrame;

    /// <summary>Whether the view plays sound, known once the scene has loaded.</summary>
    public bool HasSound { get; private set; }

    /// <summary>Silences the view's sound without changing the volume setting.</summary>
    public bool Muted
    {
        get => MutedFlag;
        set
        {
            MutedFlag = value;
            SoundPlayer?.Mute = value;
        }
    }

    /// <summary>Opens the default audio device and loads the game's sound events. Call from <see cref="LoadScene"/>.</summary>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The sound player owns the device and disposes it")]
    protected void InitializeSoundPlayer()
    {
        WaveOutAudioDevice device;

        try
        {
            device = new WaveOutAudioDevice();
        }
        catch (Exception e) when (e is IOException or PlatformNotSupportedException)
        {
            Console.WriteLine("SceneView [Warning]: No audio device available, sound playback disabled: " + e.Message);
            return;
        }

        // The player owns the device and disposes it
        SoundPlayer = new SoundEventPlayer(FileLoader!, device, Context!.Logger);
        SoundPlayer.LoadAsync(Context.CancellationToken);
        SoundPlayer.Suspended = true;
        SoundPlayer.Mute = MutedFlag;
        SoundPlayer.Volume = AppSettings.Volume;
        SoundPlayer.MixGroupVolume["Weapons"] = 0.7f;
        SoundPlayer.MixGroupVolume["Foley"] = 0.5f;
        SoundPlayer.MixGroupVolume["Footsteps"] = 0.4f;
        SoundPlayer.MixGroupVolume["PlayerDamage"] = 0.4f;
        SoundPlayer.DefaultMixGroupVolume = 0.1f;
        HasSound = true;

        lock (SoundViewsLock)
        {
            SoundViews.Add(this);
        }
    }

    /// <summary>Places the listener at the camera, on the render thread after the scene update.</summary>
    private void UpdateSound(Camera camera)
    {
        if (SoundPlayer == null)
        {
            return;
        }

        SoundPlayer.Volume = AppSettings.Volume;
        SoundPlayer.Suspended = !SoundShown || RenderPaused;
        SoundPlayer.Update(camera);
    }

    /// <summary>Marks the view as shown this frame, from its build on the UI thread.</summary>
    private void MarkSoundShown(Ui ui)
    {
        LastBuiltFrame = ui.FrameNumber;
        SoundShown = true;
    }

    /// <summary>Fades out the sound of scene views that were not built this frame, such as those of hidden tabs.</summary>
    public static void SuspendHiddenSound(Ui ui)
    {
        lock (SoundViewsLock)
        {
            foreach (var view in SoundViews)
            {
                if (view.LastBuiltFrame != ui.FrameNumber && view.SoundShown)
                {
                    view.SoundShown = false;
                    view.SoundPlayer?.Suspended = true;
                }
            }
        }
    }

    protected override void OnHidden(RendererContext context)
    {
        SoundShown = false;
        SoundPlayer?.Suspended = true;
        base.OnHidden(Context ?? context);
    }

    private void DisposeSound()
    {
        lock (SoundViewsLock)
        {
            SoundViews.Remove(this);
        }

        SoundPlayer?.Dispose();
        SoundPlayer = null;
    }
}
