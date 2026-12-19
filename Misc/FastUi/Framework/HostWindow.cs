namespace FastUi;

/// <summary>Window actions for apps that draw their own title bar.</summary>
internal interface IHostWindow
{
    bool IsMaximized { get; }

    void Minimize();

    void ToggleMaximize();

    bool IsFullscreen { get; }

    /// <summary>Covers the primary monitor with the window, or puts it back where it was.</summary>
    void SetFullscreen(bool fullscreen);

    void Close();

    /// <summary>Restores the window if minimized and brings it to the front.</summary>
    void Activate();

    /// <summary>Moves the window with the cursor until the mouse button is released. Call from a press handler.</summary>
    void BeginMove();

    /// <summary>
    /// Creates a GL context that shares textures, buffers and sync objects with the window's, for rendering on another thread.
    /// Call from the main thread.
    /// </summary>
    SharedGlContext CreateSharedContext();

    /// <summary>The window's HWND on Windows, zero elsewhere, as the owner of native dialogs.</summary>
    nint NativeHandle { get; }

    /// <summary>Waits for the display refresh before presenting a frame when set. Call from the main thread.</summary>
    void SetVerticalSync(bool enabled);

    string? GetClipboard();

    void SetClipboard(string text);
}

/// <summary>A hidden GL context in the window's share group; make it current on the thread that renders with it.</summary>
internal sealed class SharedGlContext(Action makeCurrent, Action destroy) : IDisposable
{
    public void MakeCurrent() => makeCurrent();

    /// <summary>Destroys the context. Call from the main thread after the rendering thread released it.</summary>
    public void Dispose() => destroy();
}
