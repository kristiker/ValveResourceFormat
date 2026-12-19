using System.Runtime.InteropServices;
using OpenTK.Windowing.GraphicsLibraryFramework;

namespace FastUi;

/// <summary>Native windows besides the main one, such as dialogs, each with its own UI built on the UI thread.</summary>
internal static unsafe partial class AppHost
{
    private static readonly List<ChildWindow> Children = [];
    private const uint MinimizeBoxStyle = 0x00020000;
    private const uint FrameChangedNoSizeMove = 0x0020 | 0x0001 | 0x0002 | 0x0004 | 0x0010;

    /// <summary>
    /// Opens a native window of <paramref name="width"/> by <paramref name="height"/> logical pixels over the main one,
    /// built by <paramref name="build"/> each frame. A modal window disables the main window until it closes.
    /// </summary>
    public static ChildWindow OpenWindow(string title, float width, float height, Action<Ui> build, bool modal = true)
    {
        var child = new ChildWindow(title, width, height, build, modal);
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

            if (child.IsOpen && GLFW.WindowShouldClose(child.Handle))
            {
                child.Close();
            }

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
            GLFW.MakeContextCurrent(MainWindow);
        }

        return wantsFrame;
    }

    /// <summary>The earliest timed frame any child window asked for, in GLFW time.</summary>
    private static double NextChildTimedFrame()
    {
        var next = double.PositiveInfinity;

        foreach (var child in Children)
        {
            next = Math.Min(next, child.TimedFrameAt);
        }

        return next;
    }

    /// <summary>A native window with its own GL context in the main window's share group, UI and renderer.</summary>
    internal sealed class ChildWindow : IHostWindow
    {
        private readonly Action<Ui> Build;
        private readonly bool Modal;
        private readonly QuadRenderer Renderer;
        private DrawList CurrentList;
        private DrawList PreviousList;
        private int PresentedWidth;
        private int PresentedHeight;
        private double LastFrameTime;
        private double LastPressTime;
        private Vector2 LastPressPosition;
        private Cursor* ShownCursor;

        // GLFW keeps raw pointers to these, so they must stay rooted
        private readonly GLFWCallbacks.CursorPosCallback CursorPosCallback;
        private readonly GLFWCallbacks.MouseButtonCallback MouseButtonCallback;
        private readonly GLFWCallbacks.ScrollCallback ScrollCallback;
        private readonly GLFWCallbacks.KeyCallback KeyCallback;
        private readonly GLFWCallbacks.CharCallback CharCallback;
        private readonly GLFWCallbacks.WindowFocusCallback FocusCallback;
        private readonly GLFWCallbacks.WindowRefreshCallback RefreshCallback;

        public Window* Handle { get; }

        public Ui Ui { get; }

        public bool IsOpen { get; private set; } = true;

        /// <summary>When the window asked to be built again, in GLFW time, or infinity.</summary>
        public double TimedFrameAt { get; private set; } = double.PositiveInfinity;

        public ChildWindow(string title, float width, float height, Action<Ui> build, bool modal)
        {
            Build = build;
            Modal = modal;

            GLFW.WindowHint(WindowHintBool.Visible, false);
            GLFW.WindowHint(WindowHintBool.Decorated, true);
            GLFW.WindowHint(WindowHintBool.Resizable, false);
            GLFW.WindowHint(WindowHintBool.ScaleToMonitor, true);

            Handle = GLFW.CreateWindow((int)width, (int)height, title, null, MainWindow);

            // The main window's hints stay in effect for windows GLFW creates later
            GLFW.DefaultWindowHints();

            if (Handle == null)
            {
                throw new InvalidOperationException("Failed to create a child window");
            }

            GLFW.MakeContextCurrent(Handle);

            // The main window waits for the display refresh, so a child presenting too would halve the frame rate
            GLFW.SwapInterval(0);
            Renderer = new QuadRenderer(coldShaders: false);
            CurrentList = new DrawList(Atlas);
            PreviousList = new DrawList(Atlas);
            GLFW.MakeContextCurrent(MainWindow);

            GLFW.GetWindowContentScale(Handle, out var scale, out _);
            Ui = new Ui { Scale = scale, Window = this, FocusRingColor = AppHost.Ui.FocusRingColor };

            CursorPosCallback = (_, x, y) =>
            {
                InputArrived = true;
                var (scaleX, scaleY) = FramebufferScale(Handle);
                Ui.Input.MouseX = (float)x * scaleX;
                Ui.Input.MouseY = (float)y * scaleY;
            };
            MouseButtonCallback = (_, button, action, _) => OnMouseButton(button, action);
            ScrollCallback = (_, _, y) =>
            {
                InputArrived = true;
                Ui.Input.WheelY += (float)y;
            };
            KeyCallback = (_, key, _, action, mods) => ApplyKey(Ui.Input, key, action, mods);
            CharCallback = (_, codepoint) =>
            {
                InputArrived = true;

                if (codepoint is >= 32 and < 0xFFFF)
                {
                    Ui.Input.Typed.Add((char)codepoint);
                }
            };
            FocusCallback = (_, focused) =>
            {
                InputArrived = true;
                Ui.WindowFocused = focused;

                if (!focused)
                {
                    Ui.Input.ReleaseAll();
                }
            };
            RefreshCallback = _ =>
            {
                RunFrame(force: true);
                GLFW.MakeContextCurrent(MainWindow);
            };

            GLFW.SetCursorPosCallback(Handle, CursorPosCallback);
            GLFW.SetMouseButtonCallback(Handle, MouseButtonCallback);
            GLFW.SetScrollCallback(Handle, ScrollCallback);
            GLFW.SetKeyCallback(Handle, KeyCallback);
            GLFW.SetCharCallback(Handle, CharCallback);
            GLFW.SetWindowFocusCallback(Handle, FocusCallback);
            GLFW.SetWindowRefreshCallback(Handle, RefreshCallback);

            CenterOnMainWindow();
            AdoptOwner(this, modal);

            // A present made while the window is hidden is discarded, so show first and then draw
            GLFW.ShowWindow(Handle);
            RunFrame(force: true);
            GLFW.MakeContextCurrent(MainWindow);
        }

        private void OnMouseButton(MouseButton button, InputAction action)
        {
            InputArrived = true;
            var input = Ui.Input;

            switch (button)
            {
                case MouseButton.Left when action == InputAction.Press:
                    var now = GLFW.GetTime();
                    var position = new Vector2(input.MouseX, input.MouseY);
                    input.MouseDown = true;
                    input.MousePressed = true;
                    input.DoubleClick = now - LastPressTime < 0.4 && Vector2.Distance(position, LastPressPosition) < Ui.Px(DoubleClickSlop);
                    LastPressTime = input.DoubleClick ? 0 : now;
                    LastPressPosition = position;
                    break;
                case MouseButton.Left when action == InputAction.Release:
                    input.MouseDown = false;
                    input.MouseReleased = true;
                    break;
                case MouseButton.Right:
                    input.RightDown = action == InputAction.Press;
                    input.RightPressed |= action == InputAction.Press;
                    input.RightReleased |= action == InputAction.Release;
                    break;
                case MouseButton.Middle:
                    input.MiddleDown = action == InputAction.Press;
                    input.MiddlePressed |= action == InputAction.Press;
                    break;
            }
        }

        private void CenterOnMainWindow()
        {
            GLFW.GetWindowPos(MainWindow, out var mainX, out var mainY);
            GLFW.GetWindowSize(MainWindow, out var mainWidth, out var mainHeight);
            GLFW.GetWindowSize(Handle, out var width, out var height);
            GLFW.GetWindowFrameSize(Handle, out var left, out var top, out var right, out var bottom);
            var outerWidth = width + left + right;
            var outerHeight = height + top + bottom;
            GLFW.SetWindowPos(Handle, mainX + ((mainWidth - outerWidth) / 2) + left, mainY + ((mainHeight - outerHeight) / 2) + top);
        }

        /// <summary>Builds the window, presenting only when the draw data changed. Leaves its context current.</summary>
        public bool RunFrame(bool force)
        {
            GLFW.MakeContextCurrent(Handle);
            GLFW.GetFramebufferSize(Handle, out var width, out var height);

            if (width == 0 || height == 0)
            {
                TimedFrameAt = double.PositiveInfinity;
                return false;
            }

            var now = GLFW.GetTime();
            var deltaTime = LastFrameTime == 0 ? 0 : (float)(now - LastFrameTime);
            LastFrameTime = now;

            GLFW.GetWindowContentScale(Handle, out var scale, out _);
            Ui.Scale = scale;

            Ui.BeginFrame(width, height, deltaTime);
            Build(Ui);
            CurrentList.Begin(width, height);
            Ui.EndFrame(CurrentList);
            CurrentList.End();
            Atlas.Flush();

            var sizeChanged = width != PresentedWidth || height != PresentedHeight;

            if (force || sizeChanged || Ui.ForcePresent || !CurrentList.ContentEquals(PreviousList))
            {
                Ui.ForcePresent = false;
                Renderer.Render(CurrentList, width, height, App.ClearColor);
                GLFW.SwapBuffers(Handle);
                PresentedWidth = width;
                PresentedHeight = height;
                (CurrentList, PreviousList) = (PreviousList, CurrentList);
            }

            TimedFrameAt = GLFW.GetTime() + Ui.NextTimedFrame;
            UpdateChildCursor();
            return Ui.WantsAnotherFrame;
        }

        private void UpdateChildCursor()
        {
            var cursor = Ui.WantedCursor switch
            {
                UiCursor.Hand => HandCursor,
                UiCursor.ResizeHorizontal => ResizeEWCursor,
                UiCursor.ResizeVertical => ResizeNSCursor,
                UiCursor.Text => TextCursor,
                _ => null,
            };

            if (cursor != ShownCursor)
            {
                ShownCursor = cursor;
                GLFW.SetCursor(Handle, cursor);
            }
        }

        /// <summary>Closes the window at the end of the frame.</summary>
        public void Close()
        {
            if (!IsOpen)
            {
                return;
            }

            IsOpen = false;
            ReleaseOwner(Modal);
            RequestBuild();
        }

        /// <summary>Deletes the GL objects and the window. Called by the main loop once the window is closed.</summary>
        public void Destroy()
        {
            GLFW.MakeContextCurrent(Handle);
            Renderer.Delete();
            GLFW.MakeContextCurrent(MainWindow);
            GLFW.DestroyWindow(Handle);
        }

        public bool IsMaximized => false;

        public bool IsFullscreen => false;

        public nint NativeHandle => OperatingSystem.IsWindows() ? GLFW.GetWin32Window(Handle) : 0;

        public void Minimize() => GLFW.IconifyWindow(Handle);

        public void ToggleMaximize()
        {
        }

        public void SetFullscreen(bool fullscreen)
        {
        }

        public void Activate() => GLFW.FocusWindow(Handle);

        public void BeginMove()
        {
        }

        public SharedGlContext CreateSharedContext() => AppHost.Ui.Window.CreateSharedContext();

        public void SetVerticalSync(bool enabled)
        {
        }

        public string? GetClipboard() => GLFW.GetClipboardString(Handle);

        public void SetClipboard(string text) => GLFW.SetClipboardString(Handle, text);
    }

    private static (float X, float Y) FramebufferScale(Window* window)
    {
        GLFW.GetWindowSize(window, out var windowWidth, out var windowHeight);
        GLFW.GetFramebufferSize(window, out var width, out var height);
        return windowWidth == 0 || windowHeight == 0 ? (1, 1) : ((float)width / windowWidth, (float)height / windowHeight);
    }

    /// <summary>
    /// Makes the main window own a child, so it stays above it and out of the taskbar, gives it a dark caption on a
    /// dark theme, and disables the main window while a modal child is open.
    /// </summary>
    private static void AdoptOwner(ChildWindow child, bool modal)
    {
        const int OwnerIndex = -8;
        const int ImmersiveDarkModeAttribute = 20;
        const int CaptionColorAttribute = 35;

        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var window = child.NativeHandle;
        var main = GLFW.GetWin32Window(MainWindow);
        _ = SetWindowLongPtr(window, OwnerIndex, main);

        // A fixed dialog frame: no minimize or maximize box
        var style = (uint)GetWindowLongPtr(window, StyleIndex);
        _ = SetWindowLongPtr(window, StyleIndex, (nint)(style & ~(MinimizeBoxStyle | MaximizeBoxStyle)));
        _ = SetWindowPos(window, 0, 0, 0, 0, 0, FrameChangedNoSizeMove);
        UseExeIcon(child.Handle);

        // RGBA8 keeps red in the low byte like a COLORREF
        var color = App.ClearColor & 0x00FFFFFF;
        var luminance = ((color & 0xFF) * 299) + (((color >> 8) & 0xFF) * 587) + (((color >> 16) & 0xFF) * 114);
        var dark = luminance < 128_000 ? 1 : 0;
        _ = DwmSetWindowAttribute(window, ImmersiveDarkModeAttribute, &dark, sizeof(int));
        _ = DwmSetWindowAttribute(window, CaptionColorAttribute, &color, sizeof(uint));

        if (modal)
        {
            _ = EnableWindow(main, false);
            Ui.Input.ReleaseAll();
        }
    }

    private static void ReleaseOwner(bool modal)
    {
        if (!OperatingSystem.IsWindows() || !modal)
        {
            return;
        }

        // Enable the owner before the child goes, or Windows activates another app's window
        var main = GLFW.GetWin32Window(MainWindow);
        _ = EnableWindow(main, true);
        GLFW.FocusWindow(MainWindow);
    }

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnableWindow(nint window, [MarshalAs(UnmanagedType.Bool)] bool enable);
}
