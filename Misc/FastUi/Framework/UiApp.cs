namespace FastUi;

/// <summary>
/// An application hosted by <see cref="AppHost"/>: started before the GL context exists, then built every frame.
/// </summary>
internal abstract class UiApp
{
    /// <summary>Window title.</summary>
    public abstract string Title { get; }

    /// <summary>Name the system knows the app by, which on Linux is that of its .desktop file.</summary>
    public abstract string AppId { get; }

    /// <summary>Background behind everything the UI draws, RGBA8.</summary>
    public virtual uint ClearColor => Rgba.Hex(0x000000);

    /// <summary>True to create the window without a system title bar and border; the app draws its own.</summary>
    public virtual bool CustomTitleBar => false;

    /// <summary>Outline of a <see cref="CustomTitleBar"/> window that the system rounds, RGBA8 with alpha ignored.</summary>
    public virtual uint WindowBorderColor => Rgba.Hex(0x808080);

    /// <summary>False while startup work that screenshots and benchmarks should wait for is still running.</summary>
    public virtual bool IsReady => true;

    /// <summary>Startup timing text, set by the host after the first frame.</summary>
    public string HostStatus { get; set; } = string.Empty;

    /// <summary>
    /// Runs on the main thread while the GL context is created on the same thread right after, so only start
    /// background work here. <paramref name="wake"/> may be called from any thread to request a frame.
    /// </summary>
    public virtual void Prepare(IReadOnlyList<string> args, Action wake)
    {
    }

    /// <summary>Runs once the GL context and font exist, before the first frame.</summary>
    public abstract void Initialize(Ui ui, Font font);

    /// <summary>Builds the whole UI for one frame.</summary>
    public abstract void Build(Ui ui);

    /// <summary>Called when the user switched the system between its light and dark theme.</summary>
    public virtual void SystemThemeChanged()
    {
    }

    /// <summary>Called when the window is asked to close; returning false keeps it open.</summary>
    public virtual bool CanClose() => true;

    /// <summary>Screen position and size to open the window at, or null to centre it at its default size.</summary>
    public virtual (int X, int Y, int Width, int Height)? WindowBounds => null;

    /// <summary>Whether the window opens maximized.</summary>
    public virtual bool WindowMaximized => false;

    /// <summary>Called on exit with where the restored window was and whether it was maximized, to remember them.</summary>
    public virtual void SaveWindowPlacement((int X, int Y, int Width, int Height) bounds, bool maximized)
    {
    }
}
