using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SDL;
using static SDL.SDL3;

namespace FastUi;

/// <summary>Native windows besides the main one, such as dialogs, each with its own UI built on the UI thread.</summary>
internal static unsafe partial class AppHost
{
    private static readonly List<ChildWindow> Children = [];

    /// <summary>The newest open modal window, which alone takes input, or null.</summary>
    private static ChildWindow? ModalChild => Children.FindLast(static child => child.IsOpen && child.Modal);

    /// <summary>
    /// Opens a native window of <paramref name="width"/> by <paramref name="height"/> logical pixels over the main
    /// one or the open modal one, built by <paramref name="build"/> each frame. A modal window keeps
    /// input from the others until it closes, when <paramref name="closed"/> runs. A <paramref name="borderless"/>
    /// window builds its own title bar, and moves by the part it sets <see cref="IHostWindow.CanDrag"/> over.
    /// </summary>
    public static ChildWindow OpenWindow(string title, float width, float height, Action<Ui> build, Action? closed = null, bool modal = true, bool borderless = false)
    {
        var child = new ChildWindow(title, width, height, build, closed, modal, borderless);
        Children.Add(child);

        // Layout that settles over a second frame needs one more build than the first frame gives
        RequestBuild();
        return child;
    }

    /// <summary>Removes closed child windows and builds the rest when <paramref name="build"/> is set. Returns true when one wants another frame.</summary>
    private static bool RunChildFrames(bool build)
    {
        if (Children.Count == 0)
        {
            return false;
        }

        var wantsFrame = false;
        var ran = false;

        for (var i = Children.Count - 1; i >= 0; i--)
        {
            var child = Children[i];

            if (!child.IsOpen)
            {
                child.Destroy();
                Children.RemoveAt(i);
                continue;
            }

            if (build)
            {
                wantsFrame |= child.RunFrame(force: false);
                ran = true;
            }
        }

        if (ran)
        {
            SDL_GL_MakeCurrent(MainWindow, MainContext);
        }

        return wantsFrame;
    }

    /// <summary>The earliest timed frame any child window asked for, in <see cref="Now"/> time.</summary>
    private static double NextChildTimedFrame()
    {
        var next = double.PositiveInfinity;

        foreach (var child in Children)
        {
            next = Math.Min(next, child.TimedFrameAt);
        }

        return next;
    }

    /// <summary>Tells the system which part of a borderless child window moves it.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static SDL_HitTestResult HitTestChild(SDL_Window* window, SDL_Point* point, nint data)
    {
        foreach (var child in Children)
        {
            if (child.Window == window && child.CanDrag)
            {
                return SDL_HitTestResult.SDL_HITTEST_DRAGGABLE;
            }
        }

        return SDL_HitTestResult.SDL_HITTEST_NORMAL;
    }

    /// <summary>A native window with its own GL context in the main window's share group, UI and renderer.</summary>
    internal sealed class ChildWindow : IHostWindow
    {
        private readonly Action<Ui> Build;
        private readonly Action? Closed;
        private readonly GlWindow GlWindow;
        private readonly QuadRenderer Renderer;
        private readonly Ui Ui;
        private readonly WindowInput Input;
        private DrawList CurrentList;
        private DrawList PreviousList;
        private int PresentedWidth;
        private int PresentedHeight;
        private double LastFrameTime;

        /// <summary>Child window this one is over, or null for the main window.</summary>
        private ChildWindow? Owner;

        public SDL_Window* Window => GlWindow.Window;

        public bool Modal { get; }

        public bool IsOpen { get; private set; } = true;

        /// <summary>When the window asked to be built again, in <see cref="Now"/> time, or infinity.</summary>
        public double TimedFrameAt { get; private set; } = double.PositiveInfinity;

        public ChildWindow(string title, float width, float height, Action<Ui> build, Action? closed, bool modal, bool borderless)
        {
            Build = build;
            Closed = closed;
            Modal = modal;
            Owner = ModalChild;
            GlWindow = CreateGlWindow(title, width, height, WindowUnits(MainWindow), borderless ? SDL_WindowFlags.SDL_WINDOW_BORDERLESS : 0);

            // The main window waits for the display refresh, so a child presenting too would halve the frame rate
            SDL_GL_SetSwapInterval(0);
            Renderer = new QuadRenderer(coldShaders: false);
            CurrentList = new DrawList(Atlas);
            PreviousList = new DrawList(Atlas);

            Ui = new Ui
            {
                Scale = SDL_GetWindowDisplayScale(Window),
                Window = this,
                FocusRingColor = AppHost.Ui.FocusRingColor,
            };
            Input = new WindowInput(Ui);

            if (borderless)
            {
                SDL_SetWindowHitTest(Window, &HitTestChild, 0);
            }

            SetOwner(Owner);
            CenterOnOwner();
            StyleDialogFrame(Window);
            AdoptSizeMoveFrames(Window);

            if (modal)
            {
                AppHost.Ui.Input.ReleaseAll();
                Owner?.Ui.Input.ReleaseAll();
            }

            // A present made while the window is hidden is discarded, so show first and then draw
            SDL_ShowWindow(Window);
            RunFrame(force: true);
            SDL_GL_MakeCurrent(MainWindow, MainContext);
        }

        public void ApplyEvent(SDL_Event* e)
        {
            switch ((SDL_EventType)e->type)
            {
                case SDL_EventType.SDL_EVENT_WINDOW_CLOSE_REQUESTED:
                    InputArrived = true;
                    Close();
                    return;
                case SDL_EventType.SDL_EVENT_WINDOW_EXPOSED:
                    InputArrived = true;
                    Ui.ForcePresent = true;
                    return;
            }

            if (ModalChild is { } modal && modal != this && IsPointerOrKey((SDL_EventType)e->type))
            {
                return;
            }

            InputArrived |= Input.Apply(Window, e);
        }

        /// <summary>Keeps the window above another child, or the main window for null, and modal to it.</summary>
        private void SetOwner(ChildWindow? owner)
        {
            // SDL keeps the parent of a modal window fixed
            SDL_SetWindowModal(Window, false);
            Owner = owner;
            SDL_SetWindowParent(Window, OwnerWindow);
            SDL_SetWindowModal(Window, Modal);
        }

        private SDL_Window* OwnerWindow => Owner != null ? Owner.Window : MainWindow;

        private void CenterOnOwner()
        {
            int ownerX;
            int ownerY;
            int ownerWidth;
            int ownerHeight;
            int width;
            int height;
            int top;
            int left;
            int bottom;
            int right;
            SDL_GetWindowPosition(OwnerWindow, &ownerX, &ownerY);
            SDL_GetWindowSize(OwnerWindow, &ownerWidth, &ownerHeight);
            SDL_GetWindowSize(Window, &width, &height);
            SDL_GetWindowBordersSize(Window, &top, &left, &bottom, &right);

            var outerWidth = width + left + right;
            var outerHeight = height + top + bottom;
            SDL_SetWindowPosition(Window, ownerX + ((ownerWidth - outerWidth) / 2) + left, ownerY + ((ownerHeight - outerHeight) / 2) + top);
        }

        /// <summary>Builds the window, presenting only when the draw data changed. Leaves its context current.</summary>
        public bool RunFrame(bool force)
        {
            GlWindow.MakeCurrent();
            var (width, height) = PixelSize(Window);

            if (width == 0 || height == 0)
            {
                TimedFrameAt = double.PositiveInfinity;
                return false;
            }

            var now = Now;
            var deltaTime = LastFrameTime == 0 ? 0 : (float)(now - LastFrameTime);
            LastFrameTime = now;
            Ui.Scale = SDL_GetWindowDisplayScale(Window);

            Ui.BeginFrame(width, height, deltaTime);
            Build(Ui);
            CurrentList.Begin(width, height);
            Ui.EndFrame(CurrentList);
            OutlineWindow(Window, Ui, CurrentList, width, height);
            CurrentList.End();
            Atlas.Flush();

            var sizeChanged = width != PresentedWidth || height != PresentedHeight;

            if (force || sizeChanged || Ui.ForcePresent || !CurrentList.ContentEquals(PreviousList))
            {
                Ui.ForcePresent = false;
                Renderer.Render(CurrentList, width, height, App.ClearColor);
                SDL_GL_SwapWindow(Window);
                PresentedWidth = width;
                PresentedHeight = height;
                (CurrentList, PreviousList) = (PreviousList, CurrentList);
            }

            TimedFrameAt = Now + Ui.NextTimedFrame;
            UpdateCursor(Window, Ui);
            UpdateTextInput(Window, Ui);
            return Ui.WantsAnotherFrame;
        }

        /// <summary>Closes the window at the end of the frame.</summary>
        public void Close()
        {
            if (!IsOpen)
            {
                return;
            }

            IsOpen = false;

            // SDL destroys a window's children with it
            foreach (var child in Children)
            {
                if (child.IsOpen && child.Owner == this)
                {
                    child.SetOwner(Owner);
                }
            }

            // Enable the owner before this window goes, or Windows activates another app's window
            SDL_SetWindowModal(Window, false);

            if (ModalChild is { } modal)
            {
                modal.Activate();
            }
            else
            {
                SDL_RaiseWindow(MainWindow);
            }

            RequestBuild();
            Closed?.Invoke();
        }

        /// <summary>Deletes the GL objects and the window. Called by the main loop once the window is closed.</summary>
        public void Destroy()
        {
            GlWindow.MakeCurrent();
            Renderer.Delete();
            SDL_GL_MakeCurrent(MainWindow, MainContext);
            GlWindow.Dispose();
        }

        public nint Handle => (nint)Window;

        public nint NativeHandle => Win32Handle(Window);

        public bool CanDrag { get; set; }

        public bool IsMaximized => false;

        public bool IsFullscreen => false;

        public void Minimize() => SDL_MinimizeWindow(Window);

        public void ToggleMaximize()
        {
        }

        public void SetFullscreen(bool fullscreen)
        {
        }

        public void Activate() => SDL_RaiseWindow(Window);

        public void SetIcon(byte[] pixels, int size)
        {
        }

        public void SetProgress(float? progress)
        {
        }

        public void BeginMove()
        {
        }

        public GlWindow CreateSharedContext() => AppHost.Ui.Window.CreateSharedContext();

        public void SetVerticalSync(bool enabled)
        {
        }
    }

    /// <summary>Gives a dialog on Windows a frame without minimize and maximize boxes, colored like the app.</summary>
    private static void StyleDialogFrame(SDL_Window* dialog)
    {
        const int StyleIndex = -16;
        const nint MinimizeAndMaximizeBoxStyles = 0x00030000;
        const uint FrameChangedNoSizeMove = 0x0020 | 0x0001 | 0x0002 | 0x0004 | 0x0010;
        const int ImmersiveDarkModeAttribute = 20;
        const int CaptionColorAttribute = 35;

        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var window = Win32Handle(dialog);
        _ = SetWindowLongPtr(window, StyleIndex, GetWindowLongPtr(window, StyleIndex) & ~MinimizeAndMaximizeBoxStyles);
        _ = SetWindowPos(window, 0, 0, 0, 0, 0, FrameChangedNoSizeMove);

        // RGBA8 keeps red in the low byte like a COLORREF
        var color = App.ClearColor & 0x00FFFFFF;
        var luminance = ((color & 0xFF) * 299) + (((color >> 8) & 0xFF) * 587) + (((color >> 16) & 0xFF) * 114);
        var dark = luminance < 128_000 ? 1 : 0;
        _ = DwmSetWindowAttribute(window, ImmersiveDarkModeAttribute, &dark, sizeof(int));
        _ = DwmSetWindowAttribute(window, CaptionColorAttribute, &color, sizeof(uint));
    }

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GetWindowLongPtr(nint window, int index);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
}
