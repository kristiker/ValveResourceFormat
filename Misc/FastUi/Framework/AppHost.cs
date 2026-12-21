using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using OpenTK.Windowing.GraphicsLibraryFramework;

namespace FastUi;

/// <summary>
/// Owns the window, GL context, font and frame loop for one <see cref="UiApp"/>. Also handles the
/// --screenshot, --bench-allocs and --cold-shaders flags and prints the startup timeline.
/// </summary>
internal static unsafe partial class AppHost
{
    // Segoe UI 10 pt at 96 DPI, as Source 2 Viewer's forms
    private const float BaseFontSize = 40f / 3;

    private static readonly long StartTimestamp = Stopwatch.GetTimestamp();
    private static readonly List<(string Stage, double Milliseconds)> Timeline = [];

    private static Window* MainWindow;
    private static Ui Ui = null!;
    private static UiApp App = null!;
    private static QuadRenderer Renderer = null!;
    private static DrawList CurrentList = null!;
    private static DrawList PreviousList = null!;
    private static GlyphAtlas Atlas = null!;
    private static Cursor* HandCursor;
    private static Cursor* ResizeEWCursor;
    private static Cursor* ResizeNSCursor;
    private static Cursor* TextCursor;
    private static Cursor* ResizeNWSECursor;
    private static Cursor* ResizeNESWCursor;
    private static Cursor* ShownCursor;
    private static bool CursorCaptured;

    /// <summary>Distance from a borderless window's edge that resizes it, in logical pixels.</summary>
    private const float ResizeBorder = 6;

    [Flags]
    private enum Edges
    {
        None = 0,
        Left = 1,
        Right = 2,
        Top = 4,
        Bottom = 8,
    }

    private static Edges HoveredEdges;
    private static Edges ResizingEdges;
    private static bool Moving;
    private static double CursorX;
    private static double CursorY;
    private static (double X, double Y) DragStartCursor;
    private static (int X, int Y, int Width, int Height) DragStartRect;
    private static double LastFrameTime;
    private static double LastPressTime;
    private static Vector2 LastPressPosition;

    /// <summary>Logical pixels the second press of a double-click may land from the first, and a press may move.</summary>
    private const float DoubleClickSlop = 8;
    private static int PresentedWidth;
    private static int PresentedHeight;
    private static double LastFrameMicroseconds;
    private static int PresentCount;
    private static int FrameCount;
    private static string? ScreenshotPath;

    // A capture asked for while the app runs, saved with the next presented frame
    private static string? CapturePath;
    private static TaskCompletionSource? CaptureDone;

    /// <summary>Whether input reached any window since the last build.</summary>
    private static bool InputArrived;

    /// <summary>Set from any thread by <see cref="RequestBuild"/>, taken by the main loop.</summary>
    private static int BuildRequested;

    /// <summary>When the main window asked to be built again, in GLFW time, or infinity.</summary>
    private static double TimedFrameAt = double.PositiveInfinity;

    /// <summary>Refresh rate in hertz of the monitor under the middle of the main window.</summary>
    private static volatile int RefreshRate = 60;

    /// <summary>Main window position <see cref="RefreshRate"/> was found for.</summary>
    private static (int X, int Y) RefreshRatePosition = (int.MinValue, int.MinValue);

    /// <summary>Seconds between refreshes of the monitor showing the main window, readable from any thread.</summary>
    public static double RefreshInterval => 1.0 / RefreshRate;

    // GLFW keeps raw pointers to these, so they must stay rooted
    private static GLFWCallbacks.CursorPosCallback? CursorPosCallback;
    private static GLFWCallbacks.MouseButtonCallback? MouseButtonCallback;
    private static GLFWCallbacks.ScrollCallback? ScrollCallback;
    private static GLFWCallbacks.KeyCallback? KeyCallback;
    private static GLFWCallbacks.WindowRefreshCallback? RefreshCallback;
    private static GLFWCallbacks.CharCallback? CharCallback;
    private static GLFWCallbacks.WindowFocusCallback? FocusCallback;
    private static GLFWCallbacks.WindowIconifyCallback? IconifyCallback;
    private static GLFWCallbacks.DropCallback? DropCallback;

    public static int Run(UiApp app, string[] args)
    {
        Mark("main entered");
        App = app;

        if (!GLFW.Init())
        {
            Console.Error.WriteLine("GLFW init failed");
            return 1;
        }

        GLFW.GetMonitorContentScale(GLFW.GetPrimaryMonitor(), out var scale, out _);
        Mark("glfw init");

        var appArgs = new List<string>();
        string? screenshotPath = null;
        var benchAllocations = false;
        var coldShaders = false;

        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--screenshot" && i + 1 < args.Length)
            {
                screenshotPath = Path.GetFullPath(args[++i]);
            }
            else if (args[i] == "--bench-allocs")
            {
                benchAllocations = true;
            }
            else if (args[i] == "--cold-shaders")
            {
                coldShaders = true;
            }
            else
            {
                appArgs.Add(args[i]);
            }
        }

        App.Prepare(appArgs, RequestBuild);

        Font? font = null;
        Exception? fontError = null;
        Atlas = new GlyphAtlas();

        var fontThread = new Thread(() =>
        {
            try
            {
                font = new Font(Font.FindSystemFont(), (int)MathF.Round(BaseFontSize * scale), Atlas);
                font.Prewarm();
                Mark("font ready (worker)");
            }
            catch (Exception e)
            {
                fontError = e;
            }
        })
        {
            Name = "FontLoad",
        };
        fontThread.Start();

        CreateWindow();
        Mark("window + context");

        Gl.Load();
        Renderer = new QuadRenderer(coldShaders);
        Mark("gl loaded + shader");

        fontThread.Join();
        if (fontError != null)
        {
            Console.Error.WriteLine(fontError);
            return 1;
        }

        Ui = new Ui { Scale = scale };
        CurrentList = new DrawList(Atlas);
        PreviousList = new DrawList(Atlas);
        App.Initialize(Ui, font!);
        HandCursor = GLFW.CreateStandardCursor(CursorShape.PointingHand);
        ResizeEWCursor = GLFW.CreateStandardCursor(CursorShape.ResizeEW);
        ResizeNSCursor = GLFW.CreateStandardCursor(CursorShape.ResizeNS);
        TextCursor = GLFW.CreateStandardCursor(CursorShape.IBeam);
        ResizeNWSECursor = GLFW.CreateStandardCursor(CursorShape.ResizeNWSE);
        ResizeNESWCursor = GLFW.CreateStandardCursor(CursorShape.ResizeNESW);
        Ui.Window = new GlfwHostWindow();
        InstallCallbacks();

        UseExeIcon(MainWindow);
        AdoptSystemFrame();
        UpdateWindowFrame();

        // A present made while the window is hidden is discarded, so show first and then draw
        GLFW.ShowWindow(MainWindow);
        Mark("window shown");
        RunFrame(force: true);
        Mark("first frame presented");

        // A borderless window can drop the present made right after showing it, so present once more
        RunFrame(force: true);

        var sinceProcessStart = (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds;
        PrintTimeline(sinceProcessStart);
        App.HostStatus = string.Create(CultureInfo.InvariantCulture, $"startup {sinceProcessStart:0} ms");

        if (screenshotPath != null)
        {
            WaitUntilReady();

            // Let animations and layouts that depend on the previous frame settle before capturing
            for (var i = 0; i < 60 && RunFrame(force: false); i++)
            {
            }

            ScreenshotPath = screenshotPath;
            RunFrame(force: true);
            GLFW.Terminate();
            return 0;
        }

        if (benchAllocations)
        {
            WaitUntilReady();
            BenchAllocations();
            GLFW.Terminate();
            return 0;
        }

        while (true)
        {
            if (GLFW.WindowShouldClose(MainWindow))
            {
                if (App.CanClose())
                {
                    break;
                }

                GLFW.SetWindowShouldClose(MainWindow, false);
            }

            var timedFrameAt = Math.Min(TimedFrameAt, NextChildTimedFrame());

            if (WantsFrame)
            {
                GLFW.PollEvents();
            }
            else if (double.IsFinite(timedFrameAt))
            {
                GLFW.WaitEventsTimeout(Math.Max(timedFrameAt - GLFW.GetTime(), 0));
            }
            else
            {
                GLFW.WaitEvents();
            }

            RunWindowFrames();
            UpdateRefreshRate();
            TrackRestoredBounds();
            UpdateWindowFrame();
            RunSystemMove();
        }

        TrackRestoredBounds();
        App.SaveWindowPlacement(RestoredBounds, GLFW.GetWindowAttrib(MainWindow, WindowAttributeGetBool.Maximized));

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{FrameCount} frames built, {PresentCount} presented, last present {LastFrameMicroseconds:0} us CPU"));
        GLFW.Terminate();
        return 0;
    }

    /// <summary>Whether the title bar area of a saved window position is on a connected monitor, so it can be dragged.</summary>
    private static bool IsOnAMonitor((int X, int Y, int Width, int Height) bounds)
    {
        foreach (var monitor in GLFW.GetMonitors())
        {
            GLFW.GetMonitorWorkarea(monitor, out var x, out var y, out var width, out var height);

            if (bounds.X + 64 > x && bounds.X + 64 < x + width && bounds.Y + 8 > y && bounds.Y + 8 < y + height)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Finds the refresh rate of the monitor under the middle of the main window once it moved.</summary>
    private static void UpdateRefreshRate()
    {
        GLFW.GetWindowPos(MainWindow, out var x, out var y);

        if ((x, y) == RefreshRatePosition)
        {
            return;
        }

        RefreshRatePosition = (x, y);
        GLFW.GetWindowSize(MainWindow, out var width, out var height);
        var centerX = x + (width / 2);
        var centerY = y + (height / 2);

        foreach (var monitor in GLFW.GetMonitors())
        {
            GLFW.GetMonitorPos(monitor, out var monitorX, out var monitorY);
            var mode = GLFW.GetVideoMode(monitor);

            if (centerX >= monitorX && centerX < monitorX + mode->Width && centerY >= monitorY && centerY < monitorY + mode->Height)
            {
                RefreshRate = Math.Max(mode->RefreshRate, 1);
                return;
            }
        }
    }

    /// <summary>Remembers the restored position of the window, which GLFW cannot read while it is maximized.</summary>
    private static (int X, int Y, int Width, int Height) RestoredBounds;

    private static void TrackRestoredBounds()
    {
        if (GLFW.GetWindowAttrib(MainWindow, WindowAttributeGetBool.Maximized) || GLFW.GetWindowAttrib(MainWindow, WindowAttributeGetBool.Iconified) || Ui.Window.IsFullscreen)
        {
            return;
        }

        GLFW.GetWindowPos(MainWindow, out var x, out var y);
        GLFW.GetWindowSize(MainWindow, out var width, out var height);
        RestoredBounds = (x, y, width, height);
    }

    private static void WaitUntilReady()
    {
        // Maps take tens of seconds to load in Debug builds
        var deadline = GLFW.GetTime() + 60;
        while (!App.IsReady && GLFW.GetTime() < deadline)
        {
            GLFW.WaitEventsTimeout(0.05);

            // Views may only start loading once built, such as file tabs whose viewer is made on first build
            RunFrame(force: false);
        }
    }

    /// <summary>Drives frames with synthetic hover, scroll and key input and reports managed allocations on this thread.</summary>
    private static void BenchAllocations()
    {
        const int WarmupFrames = 2000;
        const int MeasuredFrames = 1000;

        GLFW.GetFramebufferSize(MainWindow, out var width, out var height);
        var collectionsBefore = 0;
        var processBefore = 0L;
        var keyFrames = 0;
        var keyBytes = 0L;
        var plainBytes = 0L;

        for (var frame = 0; frame < WarmupFrames + MeasuredFrames; frame++)
        {
            if (frame == WarmupFrames)
            {
                collectionsBefore = GC.CollectionCount(0);
                processBefore = GC.GetTotalAllocatedBytes(precise: true);
            }

            // Sweep the cursor over the window, scroll both ways and press arrow keys
            var input = Ui.Input;
            input.MouseX = (frame * 37) % width;
            input.MouseY = (frame * 23) % height;
            input.WheelY = (frame / 40 % 2 == 0) ? -1 : 1;

            var hasKey = frame % 5 == 0;
            if (hasKey)
            {
                input.Keys.Add(frame / 100 % 2 == 0 ? UiKey.Down : UiKey.Up);
            }

            var before = GC.GetAllocatedBytesForCurrentThread();
            RunFrame(force: true);
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            if (frame < WarmupFrames)
            {
                continue;
            }

            if (hasKey)
            {
                keyFrames++;
                keyBytes += allocated;
            }
            else
            {
                plainBytes += allocated;
            }
        }

        var collections = GC.CollectionCount(0) - collectionsBefore;

        // Every thread, so render threads of the open views count too
        var processBytes = GC.GetTotalAllocatedBytes(precise: true) - processBefore;
        var plainFrames = MeasuredFrames - keyFrames;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{plainFrames} hover/scroll frames: {plainBytes} bytes ({(double)plainBytes / plainFrames:0.0} per frame)"));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{keyFrames} selection-change frames: {keyBytes} bytes ({(double)keyBytes / keyFrames:0.0} per frame)"));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"all threads: {processBytes} bytes ({(double)processBytes / MeasuredFrames:0.0} per UI frame)"));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{collections} gen0 collections, last frame {PreviousList.Count} quads in {PreviousList.Batches.Count} draws"));
    }

    /// <summary>Resets the GLFW window hints to a hidden window with the OpenGL 4.6 core context every window and shared context uses.</summary>
    private static void SetContextHints()
    {
        GLFW.DefaultWindowHints();
        GLFW.WindowHint(WindowHintClientApi.ClientApi, ClientApi.OpenGlApi);
        GLFW.WindowHint(WindowHintInt.ContextVersionMajor, 4);
        GLFW.WindowHint(WindowHintInt.ContextVersionMinor, 6);
        GLFW.WindowHint(WindowHintOpenGlProfile.OpenGlProfile, OpenGlProfile.Core);
        GLFW.WindowHint(WindowHintBool.OpenGLForwardCompat, true);
        GLFW.WindowHint(WindowHintInt.DepthBits, 0);
        GLFW.WindowHint(WindowHintInt.StencilBits, 0);
        GLFW.WindowHint(WindowHintBool.Visible, false);
    }

    private static void CreateWindow()
    {
        SetContextHints();
        GLFW.WindowHint(WindowHintBool.ScaleToMonitor, true);
        GLFW.WindowHint(WindowHintBool.Decorated, !App.CustomTitleBar);

        MainWindow = GLFW.CreateWindow(1100, 700, App.Title, null, null);
        if (MainWindow == null)
        {
            throw new InvalidOperationException("Failed to create an OpenGL 4.6 core window");
        }

        if (App.WindowBounds is { } bounds && IsOnAMonitor(bounds))
        {
            GLFW.SetWindowPos(MainWindow, bounds.X, bounds.Y);
            GLFW.SetWindowSize(MainWindow, bounds.Width, bounds.Height);
        }
        else
        {
            // A borderless window opens at the work area origin, so center it like a decorated one
            GLFW.GetMonitorWorkarea(GLFW.GetPrimaryMonitor(), out var areaX, out var areaY, out var areaWidth, out var areaHeight);
            GLFW.GetWindowSize(MainWindow, out var width, out var height);
            GLFW.SetWindowPos(MainWindow, areaX + ((areaWidth - width) / 2), areaY + ((areaHeight - height) / 2));
        }

        if (App.WindowMaximized)
        {
            GLFW.MaximizeWindow(MainWindow);
        }

        // Applies only while the cursor is disabled, so captured motion skips pointer acceleration
        if (GLFW.RawMouseMotionSupported())
        {
            GLFW.SetInputMode(MainWindow, RawMouseMotionAttribute.RawMouseMotion, true);
        }

        GLFW.MakeContextCurrent(MainWindow);
        GLFW.SwapInterval(1);
    }

    private static void InstallCallbacks()
    {
        CursorPosCallback = (_, x, y) =>
        {
            InputArrived = true;
            var (scaleX, scaleY) = FramebufferScale(MainWindow);

            // Hold the captured cursor where it was taken, so it cannot hover the sidebar or the resize border
            if (CursorCaptured)
            {
                Ui.Input.CapturedDelta += new Vector2((float)(x - CursorX) * scaleX, (float)(y - CursorY) * scaleY);
                CursorX = x;
                CursorY = y;
                return;
            }

            CursorX = x;
            CursorY = y;

            if (Moving || ResizingEdges != Edges.None)
            {
                DragWindow();
                return;
            }

            HoveredEdges = HitEdges(x, y);
            UpdateCursor();

            Ui.Input.MouseX = (float)x * scaleX;
            Ui.Input.MouseY = (float)y * scaleY;
        };

        MouseButtonCallback = (_, button, action, _) =>
        {
            InputArrived = true;

            switch (button)
            {
                case MouseButton.Left when action == InputAction.Press && HoveredEdges != Edges.None:
                    ResizingEdges = HoveredEdges;
                    StartDrag();
                    break;
                case MouseButton.Left when action == InputAction.Press:
                    var now = GLFW.GetTime();
                    Ui.Input.MouseDown = true;
                    Ui.Input.MousePressed = true;
                    Ui.Input.Touch = IsTouchMessage();
                    var position = new Vector2(Ui.Input.MouseX, Ui.Input.MouseY);
                    Ui.Input.DoubleClick = now - LastPressTime < 0.4 && Vector2.Distance(position, LastPressPosition) < Ui.Px(DoubleClickSlop);
                    LastPressTime = Ui.Input.DoubleClick ? 0 : now;
                    LastPressPosition = position;
                    break;
                case MouseButton.Left when action == InputAction.Release:
                    // A press that moved, such as a swipe, starts no double-click
                    if (Vector2.Distance(new Vector2(Ui.Input.MouseX, Ui.Input.MouseY), LastPressPosition) >= Ui.Px(DoubleClickSlop))
                    {
                        LastPressTime = 0;
                    }

                    Moving = false;
                    ResizingEdges = Edges.None;
                    Ui.Input.MouseDown = false;
                    Ui.Input.MouseReleased = true;
                    break;
                case MouseButton.Right:
                    Ui.Input.RightDown = action == InputAction.Press;
                    Ui.Input.RightPressed |= action == InputAction.Press;
                    Ui.Input.RightReleased |= action == InputAction.Release;
                    break;
                case MouseButton.Middle:
                    Ui.Input.MiddleDown = action == InputAction.Press;
                    Ui.Input.MiddlePressed |= action == InputAction.Press;
                    break;
                case MouseButton.Button4 when action == InputAction.Press:
                    Ui.Input.Keys.Add(UiKey.Back);
                    break;
                case MouseButton.Button5 when action == InputAction.Press:
                    Ui.Input.Keys.Add(UiKey.Forward);
                    break;
            }
        };

        ScrollCallback = (_, _, y) =>
        {
            InputArrived = true;
            Ui.Input.WheelY += (float)y;
        };

        KeyCallback = (_, key, _, action, mods) => ApplyKey(Ui.Input, key, action, mods);

        CharCallback = (_, codepoint) => ApplyChar(Ui.Input, codepoint);
        FocusCallback = (_, focused) => ApplyFocus(Ui, focused);

        IconifyCallback = (_, iconified) =>
        {
            InputArrived = true;

            if (iconified)
            {
                Ui.RaiseWindowMinimized();
            }
        };

        DropCallback = (_, count, paths) =>
        {
            InputArrived = true;

            for (var i = 0; i < count; i++)
            {
                Ui.Input.Dropped.Add(Marshal.PtrToStringUTF8((nint)paths[i])!);
            }
        };

        // Windows blocks the event loop while resizing, so draw from the refresh callback
        RefreshCallback = _ => RunFrame(force: true);

        GLFW.SetCursorPosCallback(MainWindow, CursorPosCallback);
        GLFW.SetMouseButtonCallback(MainWindow, MouseButtonCallback);
        GLFW.SetScrollCallback(MainWindow, ScrollCallback);
        GLFW.SetKeyCallback(MainWindow, KeyCallback);
        GLFW.SetCharCallback(MainWindow, CharCallback);
        GLFW.SetWindowFocusCallback(MainWindow, FocusCallback);
        GLFW.SetWindowIconifyCallback(MainWindow, IconifyCallback);
        GLFW.SetDropCallback(MainWindow, DropCallback);
        GLFW.SetWindowRefreshCallback(MainWindow, RefreshCallback);
    }

    /// <summary>Applies a GLFW key event to the input of a window: modifiers, held keys and pressed keys.</summary>
    private static void ApplyChar(InputState input, uint codepoint)
    {
        InputArrived = true;

        // Characters outside the BMP are rare in paths and searches, so they are dropped
        if (codepoint is >= 32 and < 0xFFFF)
        {
            input.Typed.Add((char)codepoint);
        }
    }

    private static void ApplyFocus(Ui ui, bool focused)
    {
        InputArrived = true;
        ui.WindowFocused = focused;

        if (!focused)
        {
            ui.Input.ReleaseAll();
        }
    }

    private static Cursor* StandardCursor(UiCursor cursor) => cursor switch
    {
        UiCursor.Hand => HandCursor,
        UiCursor.ResizeHorizontal => ResizeEWCursor,
        UiCursor.ResizeVertical => ResizeNSCursor,
        UiCursor.Text => TextCursor,
        _ => null,
    };

    private static void ApplyKey(InputState input, Keys key, InputAction action, KeyModifiers mods)
    {
        InputArrived = true;
        var alt = (mods & KeyModifiers.Alt) != 0;
        input.Ctrl = (mods & KeyModifiers.Control) != 0;
        input.Shift = (mods & KeyModifiers.Shift) != 0;
        input.Alt = alt;

        UiKey? held = key switch
        {
            Keys.W => UiKey.W,
            Keys.A => UiKey.A,
            Keys.S => UiKey.S,
            Keys.D => UiKey.D,
            Keys.Q => UiKey.Q,
            Keys.E => UiKey.E,
            Keys.C => UiKey.C,
            Keys.F => UiKey.F,
            Keys.O => UiKey.O,
            Keys.V => UiKey.V,
            Keys.X => UiKey.X,
            Keys.Y => UiKey.Y,
            Keys.Z => UiKey.Z,
            Keys.Escape => UiKey.Escape,
            Keys.Space => UiKey.Space,
            Keys.Up => UiKey.Up,
            Keys.Down => UiKey.Down,
            Keys.Left => UiKey.Left,
            Keys.Right => UiKey.Right,
            Keys.D1 => UiKey.One,
            Keys.D2 => UiKey.Two,
            Keys.D3 => UiKey.Three,
            Keys.D4 => UiKey.Four,
            Keys.LeftShift or Keys.RightShift => UiKey.Shift,
            Keys.LeftControl or Keys.RightControl => UiKey.Ctrl,
            Keys.LeftAlt or Keys.RightAlt => UiKey.Alt,
            _ => null,
        };

        if (held is { } heldKey)
        {
            input.SetHeld(heldKey, action != InputAction.Release);
        }

        if (action == InputAction.Release)
        {
            return;
        }

        UiKey? mapped = key switch
        {
            Keys.Up => UiKey.Up,
            Keys.Down => UiKey.Down,
            Keys.PageUp => UiKey.PageUp,
            Keys.PageDown => UiKey.PageDown,
            Keys.Home => UiKey.Home,
            Keys.End => UiKey.End,
            Keys.Enter or Keys.KeyPadEnter => UiKey.Enter,
            Keys.Backspace => UiKey.Backspace,
            Keys.Left when alt => UiKey.Back,
            Keys.Right when alt => UiKey.Forward,
            Keys.Left => UiKey.Left,
            Keys.Right => UiKey.Right,
            Keys.Escape => UiKey.Escape,
            Keys.Tab => UiKey.Tab,
            Keys.Delete => UiKey.Delete,
            Keys.F5 => UiKey.F5,
            Keys.F3 => UiKey.F3,
            Keys.F4 => UiKey.F4,
            Keys.F10 => UiKey.F10,
            Keys.Menu => UiKey.ContextMenu,
            Keys.F11 => UiKey.F11,
            Keys.H => UiKey.H,
            Keys.L => UiKey.L,
            Keys.R => UiKey.R,
            Keys.U => UiKey.U,
            Keys.D0 or Keys.KeyPad0 => UiKey.Zero,
            Keys.Equal or Keys.KeyPadAdd => UiKey.Plus,
            Keys.Minus or Keys.KeyPadSubtract => UiKey.Minus,
            _ => held,
        };

        if (mapped is { } uiKey)
        {
            input.Keys.Add(uiKey);
        }
    }

    /// <summary>Saves the next frame of the window as an image; call on the UI thread.</summary>
    public static Task CaptureWindow(string path)
    {
        CapturePath = path;
        CaptureDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        RequestBuild();
        return CaptureDone.Task;
    }

    /// <summary>Builds every window on the next turn of the main loop, from any thread.</summary>
    public static void RequestBuild()
    {
        Interlocked.Exchange(ref BuildRequested, 1);
        WakeMainLoop();
    }

    /// <summary>Wakes the main loop to present the new images of <see cref="LiveTexture"/>s, from any thread.</summary>
    public static void WakeToPresent() => WakeMainLoop();

    private static void WakeMainLoop()
    {
        GLFW.PostEmptyEvent();

        // The move and size loop never returns to the main loop, so it runs the frame instead
        if (SizeMoveDepth > 0)
        {
            PostSizeMoveFrame(SizeMoveWindow);
        }
    }

    /// <summary>Whether the last frame asked for another without waiting for input.</summary>
    private static bool WantsFrame = true;

    /// <summary>Work handed to the UI thread by <see cref="Post"/>.</summary>
    private static readonly ConcurrentQueue<Action> Posted = new();

    /// <summary>Runs <paramref name="action"/> on the UI thread before the next frame builds, from any thread.</summary>
    public static void Post(Action action)
    {
        Posted.Enqueue(action);
        RequestBuild();
    }

    /// <summary>Builds and presents every window that has input, a request or a due timed frame.</summary>
    private static void RunWindowFrames()
    {
        while (Posted.TryDequeue(out var action))
        {
            action();
        }

        var timedFrameAt = Math.Min(TimedFrameAt, NextChildTimedFrame());

        // Every window builds on input to any, as a dialog's controls can change the main window and the reverse
        var build = WantsFrame || InputArrived || Interlocked.Exchange(ref BuildRequested, 0) != 0 || GLFW.GetTime() >= timedFrameAt;
        InputArrived = false;

        // Children first, so what their controls change shows in the main window this frame
        WantsFrame = RunChildFrames(build);
        WantsFrame |= RunMainFrame(build);
    }

    /// <summary>
    /// Takes the new images of the live textures on screen, then builds the main window when <paramref name="build"/>
    /// is set or its size changed, else presents the last built UI over the new images. Returns true when another
    /// frame is wanted.
    /// </summary>
    private static bool RunMainFrame(bool build)
    {
        var newImages = false;

        foreach (var texture in PreviousList.LiveTextures)
        {
            newImages |= texture.TakeImage();
        }

        GLFW.GetFramebufferSize(MainWindow, out var width, out var height);

        if (build || width != PresentedWidth || height != PresentedHeight)
        {
            return RunFrame(force: newImages);
        }

        if (newImages)
        {
            Renderer.Render(PreviousList, width, height, App.ClearColor);
            GLFW.SwapBuffers(MainWindow);
            PresentCount++;
        }

        return false;
    }

    /// <summary>Builds the UI and presents only when the draw data changed. Returns true when another frame is wanted.</summary>
    private static bool RunFrame(bool force)
    {
        force |= CapturePath != null;

        GLFW.GetFramebufferSize(MainWindow, out var width, out var height);
        if (width == 0 || height == 0)
        {
            // Restoring a minimized window builds it, so wait for nothing until then
            TimedFrameAt = double.PositiveInfinity;
            return false;
        }

        var start = Stopwatch.GetTimestamp();
        FrameCount++;
        var now = GLFW.GetTime();
        var deltaTime = (float)(now - LastFrameTime);
        LastFrameTime = now;

        GLFW.GetWindowContentScale(MainWindow, out var scale, out _);
        Ui.Scale = scale;

        Ui.BeginFrame(width, height, deltaTime);
        App.Build(Ui);
        CurrentList.Begin(width, height);
        Ui.EndFrame(CurrentList);
        CurrentList.End();
        Atlas.Flush();

        var sizeChanged = width != PresentedWidth || height != PresentedHeight;
        var present = force || sizeChanged || Ui.ForcePresent || !CurrentList.ContentEquals(PreviousList);
        Ui.ForcePresent = false;

        if (present)
        {
            Renderer.Render(CurrentList, width, height, App.ClearColor);
            LastFrameMicroseconds = Stopwatch.GetElapsedTime(start).TotalMicroseconds;

            if (ScreenshotPath != null)
            {
                Screenshot.Save(ScreenshotPath, width, height);
                Console.WriteLine($"Saved {ScreenshotPath}");
            }

            if (CapturePath != null)
            {
                Screenshot.Save(CapturePath, width, height);
                CapturePath = null;
                CaptureDone!.SetResult();
            }

            GLFW.SwapBuffers(MainWindow);
            PresentCount++;
            PresentedWidth = width;
            PresentedHeight = height;
            (CurrentList, PreviousList) = (PreviousList, CurrentList);
        }

        TimedFrameAt = GLFW.GetTime() + Ui.NextTimedFrame;
        UpdateCursor();
        UpdateCursorCapture();
        return Ui.WantsAnotherFrame;
    }

    private static void UpdateCursorCapture()
    {
        if (Ui.WantsCursorCaptured == CursorCaptured)
        {
            return;
        }

        CursorCaptured = Ui.WantsCursorCaptured;
        HoveredEdges = Edges.None;
        var mode = CursorCaptured ? CursorModeValue.CursorDisabled : CursorModeValue.CursorNormal;
        GLFW.SetInputMode(MainWindow, CursorStateAttribute.Cursor, mode);
    }

    private static void UpdateCursor()
    {
        var cursor = (HoveredEdges | ResizingEdges) switch
        {
            Edges.Left or Edges.Right => ResizeEWCursor,
            Edges.Top or Edges.Bottom => ResizeNSCursor,
            Edges.Left | Edges.Top or Edges.Right | Edges.Bottom => ResizeNWSECursor,
            Edges.Right | Edges.Top or Edges.Left | Edges.Bottom => ResizeNESWCursor,
            _ => null,
        };

        if (cursor == null)
        {
            cursor = StandardCursor(Ui.WantedCursor);
        }

        if (cursor != ShownCursor)
        {
            ShownCursor = cursor;
            GLFW.SetCursor(MainWindow, cursor);
        }
    }

    /// <summary>Edges of a borderless, restored window under the cursor, in window coordinates.</summary>
    private static Edges HitEdges(double x, double y)
    {
        if (!App.CustomTitleBar || GLFW.GetWindowAttrib(MainWindow, WindowAttributeGetBool.Maximized))
        {
            return Edges.None;
        }

        GLFW.GetWindowSize(MainWindow, out var width, out var height);
        var border = ResizeBorder * Ui.Scale;
        var edges = Edges.None;

        if (x < border)
        {
            edges |= Edges.Left;
        }
        else if (x >= width - border)
        {
            edges |= Edges.Right;
        }

        if (y < border)
        {
            edges |= Edges.Top;
        }
        else if (y >= height - border)
        {
            edges |= Edges.Bottom;
        }

        return edges;
    }

    private static void StartDrag()
    {
        GLFW.GetWindowPos(MainWindow, out var x, out var y);
        GLFW.GetWindowSize(MainWindow, out var width, out var height);
        DragStartRect = (x, y, width, height);
        DragStartCursor = (x + CursorX, y + CursorY);
    }

    /// <summary>Moves or resizes the window by the cursor travel in screen coordinates since the drag started.</summary>
    private static void DragWindow()
    {
        const int MinimumSize = 320;

        GLFW.GetWindowPos(MainWindow, out var windowX, out var windowY);
        var deltaX = (int)(windowX + CursorX - DragStartCursor.X);
        var deltaY = (int)(windowY + CursorY - DragStartCursor.Y);
        var (x, y, width, height) = DragStartRect;

        if (Moving)
        {
            GLFW.SetWindowPos(MainWindow, x + deltaX, y + deltaY);
            return;
        }

        if ((ResizingEdges & Edges.Left) != 0)
        {
            deltaX = Math.Min(deltaX, width - MinimumSize);
            x += deltaX;
            width -= deltaX;
        }
        else if ((ResizingEdges & Edges.Right) != 0)
        {
            width = Math.Max(MinimumSize, width + deltaX);
        }

        if ((ResizingEdges & Edges.Top) != 0)
        {
            deltaY = Math.Min(deltaY, height - MinimumSize);
            y += deltaY;
            height -= deltaY;
        }
        else if ((ResizingEdges & Edges.Bottom) != 0)
        {
            height = Math.Max(MinimumSize, height + deltaY);
        }

        GLFW.SetWindowPos(MainWindow, x, y);
        GLFW.SetWindowSize(MainWindow, width, height);
    }

    private sealed class GlfwHostWindow : IHostWindow
    {
        public bool IsMaximized => GLFW.GetWindowAttrib(MainWindow, WindowAttributeGetBool.Maximized);

        private (int X, int Y, int Width, int Height)? Windowed;

        public bool IsFullscreen => Windowed != null;

        public void Activate()
        {
            if (GLFW.GetWindowAttrib(MainWindow, WindowAttributeGetBool.Iconified))
            {
                GLFW.RestoreWindow(MainWindow);
            }

            GLFW.FocusWindow(MainWindow);
        }

        public void SetFullscreen(bool fullscreen)
        {
            if (fullscreen == IsFullscreen)
            {
                return;
            }

            if (Windowed is { } windowed)
            {
                Windowed = null;
                GLFW.SetWindowMonitor(MainWindow, null, windowed.X, windowed.Y, windowed.Width, windowed.Height, 0);
                return;
            }

            GLFW.GetWindowPos(MainWindow, out var x, out var y);
            GLFW.GetWindowSize(MainWindow, out var width, out var height);
            Windowed = (x, y, width, height);

            var monitor = GLFW.GetPrimaryMonitor();
            var mode = GLFW.GetVideoMode(monitor);
            GLFW.SetWindowMonitor(MainWindow, monitor, 0, 0, mode->Width, mode->Height, mode->RefreshRate);
        }

        public void Minimize() => GLFW.IconifyWindow(MainWindow);

        public void Close() => GLFW.SetWindowShouldClose(MainWindow, true);

        public void ToggleMaximize()
        {
            if (IsMaximized)
            {
                GLFW.RestoreWindow(MainWindow);
            }
            else
            {
                GLFW.MaximizeWindow(MainWindow);
            }
        }

        public void BeginMove()
        {
            if (HasSystemMove)
            {
                SystemMovePending = true;
                return;
            }

            if (IsMaximized)
            {
                // Restore under the cursor, keeping its relative position along the title bar
                GLFW.GetWindowSize(MainWindow, out var maximizedWidth, out _);
                GLFW.GetWindowPos(MainWindow, out var maximizedX, out var maximizedY);
                var fraction = CursorX / maximizedWidth;
                GLFW.RestoreWindow(MainWindow);
                GLFW.GetWindowSize(MainWindow, out var width, out _);
                var restoredX = (int)(maximizedX + CursorX - (fraction * width));
                GLFW.SetWindowPos(MainWindow, restoredX, maximizedY);
                CursorX = fraction * width;
            }

            Moving = true;
            StartDrag();
        }

        public SharedGlContext CreateSharedContext()
        {
            SetContextHints();
            var window = GLFW.CreateWindow(1, 1, string.Empty, null, MainWindow);

            if (window == null)
            {
                throw new InvalidOperationException("Failed to create a shared GL context.");
            }

            var handle = (nint)window;
            return new SharedGlContext(() => GLFW.MakeContextCurrent((Window*)handle), () => GLFW.DestroyWindow((Window*)handle));
        }

        public nint NativeHandle => OperatingSystem.IsWindows() ? GLFW.GetWin32Window(MainWindow) : 0;

        public void SetVerticalSync(bool enabled)
        {
            GLFW.MakeContextCurrent(MainWindow);
            GLFW.SwapInterval(enabled ? 1 : 0);
        }

        public string? GetClipboard() => GLFW.GetClipboardString(MainWindow);

        public void SetClipboard(string text) => GLFW.SetClipboardString(MainWindow, text);
    }

    private static void Mark(string stage)
    {
        lock (Timeline)
        {
            Timeline.Add((stage, Stopwatch.GetElapsedTime(StartTimestamp).TotalMilliseconds));
        }
    }

    /// <summary>Writes the startup stages as one message, so a console that logs it keeps them together.</summary>
    private static void PrintTimeline(double sinceProcessStart)
    {
        var text = new StringBuilder("Startup timeline:");

        lock (Timeline)
        {
            foreach (var (stage, milliseconds) in Timeline.OrderBy(entry => entry.Milliseconds))
            {
                text.Append(CultureInfo.InvariantCulture, $"\n{milliseconds,8:0.0} ms  {stage}");
            }
        }

        text.Append(CultureInfo.InvariantCulture, $"\n{sinceProcessStart,8:0.0} ms  since process start");
        Console.WriteLine(text.ToString());
    }
}
