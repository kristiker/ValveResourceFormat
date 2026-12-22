using SDL;
using static SDL.SDL3;

namespace FastUi;

/// <summary>Window actions for apps that draw their own title bar.</summary>
internal interface IHostWindow
{
    bool IsMaximized { get; }

    void Minimize();

    void ToggleMaximize();

    bool IsFullscreen { get; }

    /// <summary>Covers its monitor with the window, or puts it back where it was.</summary>
    void SetFullscreen(bool fullscreen);

    void Close();

    /// <summary>Restores the window if minimized and brings it to the front.</summary>
    void Activate();

    /// <summary>
    /// Whether the cursor is over a part of the title bar that moves the window, set every build. Systems other than
    /// Windows start the move themselves, and those presses never reach the UI.
    /// </summary>
    bool CanDrag { get; set; }

    /// <summary>Moves the window with the cursor until the mouse button is released, on Windows. Call from a press handler.</summary>
    void BeginMove();

    /// <summary>
    /// Creates a GL context that shares textures, buffers and sync objects with the window's, for rendering on another thread.
    /// Call from the main thread.
    /// </summary>
    GlWindow CreateSharedContext();

    /// <summary>Sets the icon from square premultiplied RGBA pixels, where the desktop shows one.</summary>
    void SetIcon(byte[] pixels, int size);

    /// <summary>Shows progress from 0 to 1 on the taskbar button, or none for null.</summary>
    void SetProgress(float? progress);

    /// <summary>The SDL_Window, as the owner of file dialogs.</summary>
    nint Handle { get; }

    /// <summary>The window's HWND on Windows, zero elsewhere.</summary>
    nint NativeHandle { get; }

    /// <summary>Waits for the display refresh before presenting a frame when set. Call from the main thread.</summary>
    void SetVerticalSync(bool enabled);
}

/// <summary>A window with a GL context of its own; make it current on the thread that renders with it.</summary>
internal sealed unsafe class GlWindow(SDL_Window* window, SDL_GLContextState* context) : IDisposable
{
    public SDL_Window* Window { get; } = window;
    public SDL_GLContextState* Context { get; } = context;

    public void MakeCurrent()
    {
        if (!SDL_GL_MakeCurrent(Window, Context))
        {
            throw new InvalidOperationException($"Failed to use a GL context: {SDL_GetError()}");
        }
    }

    /// <summary>Leaves the calling thread without a context, as <see cref="Dispose"/> needs.</summary>
    public static void Release() => SDL_GL_MakeCurrent(null, null);

    /// <summary>Destroys the context and window. Call from the main thread after the rendering thread released it.</summary>
    public void Dispose()
    {
        SDL_GL_DestroyContext(Context);
        SDL_DestroyWindow(Window);
    }
}
