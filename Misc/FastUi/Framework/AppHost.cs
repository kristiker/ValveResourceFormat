using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using SDL;
using static SDL.SDL3;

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

    private static SDL_Window* MainWindow;
    private static SDL_GLContextState* MainContext;
    private static WindowInput Input = null!;
    private static Ui Ui = null!;
    private static UiApp App = null!;
    private static QuadRenderer Renderer = null!;
    private static DrawList CurrentList = null!;
    private static DrawList PreviousList = null!;
    private static GlyphAtlas Atlas = null!;
    /// <summary>System cursors by <see cref="UiCursor"/>.</summary>
    private static readonly SDL_Cursor*[] Cursors = new SDL_Cursor*[Enum.GetValues<UiCursor>().Length];
    private static UiCursor ShownCursor;

    /// <summary>Distance from a borderless window's edge that resizes it, in logical pixels.</summary>
    private const float ResizeBorder = 6;

    /// <summary>Smallest width and height the window resizes to, in logical pixels.</summary>
    private const float MinimumWindowSize = 320;

    /// <summary>Whether the window was asked to close, taken by the main loop.</summary>
    private static bool CloseRequested;

    private static double LastFrameTime;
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

    /// <summary>Whether the system dropped what the main window shows, so it must be presented again.</summary>
    private static bool ForcePresent;

    /// <summary>Set from any thread by <see cref="RequestBuild"/>, taken by the main loop.</summary>
    private static int BuildRequested;

    /// <summary>When the main window asked to be built again, in <see cref="Now"/> time, or infinity.</summary>
    private static double TimedFrameAt = double.PositiveInfinity;

    /// <summary>Refresh rate in hertz of the monitor showing the main window.</summary>
    private static volatile float RefreshRate = 60;

    /// <summary>Seconds between refreshes of the monitor showing the main window, readable from any thread.</summary>
    public static double RefreshInterval => 1.0 / RefreshRate;

    /// <summary>Framebuffer pixels per logical pixel in the main window.</summary>
    public static float UiScale => Ui.Scale;

    /// <summary>Seconds since the app started, readable from any thread.</summary>
    public static double Now => Stopwatch.GetElapsedTime(StartTimestamp).TotalSeconds;

    public static int Run(UiApp app, string[] args)
    {
        Mark("main entered");
        App = app;

        SetHints();

        if (!SDL_Init(SDL_InitFlags.SDL_INIT_VIDEO))
        {
            Console.Error.WriteLine($"SDL init failed: {SDL_GetError()}");
            return 1;
        }

        WakeEvent = SDL_RegisterEvents(1);
        var scale = SDL_GetDisplayContentScale(SDL_GetPrimaryDisplay());
        Mark("sdl init");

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
                font = new Font(SystemFonts.Find(FontStyle.Regular), (int)MathF.Round(BaseFontSize * scale), Atlas);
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

        try
        {
            CreateWindow(scale);
        }
        catch (InvalidOperationException e)
        {
            Console.Error.WriteLine(e.Message);
            SDL_ShowSimpleMessageBox(SDL_MessageBoxFlags.SDL_MESSAGEBOX_ERROR, App.Title, e.Message, null);
            return 1;
        }

        Mark("window + context");

        Gl.Load();
        Renderer = new QuadRenderer(coldShaders);
        Mark("gl loaded + shader");

        fontThread.Join();
        if (fontError != null)
        {
            Console.Error.WriteLine(fontError);
            SDL_ShowSimpleMessageBox(SDL_MessageBoxFlags.SDL_MESSAGEBOX_ERROR, App.Title, fontError.Message, null);
            return 1;
        }

        Ui = new Ui { Scale = scale };
        Input = new WindowInput(Ui);
        CurrentList = new DrawList(Atlas);
        PreviousList = new DrawList(Atlas);
        App.Initialize(Ui, font!);
        CreateCursors();
        Ui.Window = new SdlHostWindow();
        SDL_SetWindowHitTest(MainWindow, &HitTest, 0);
        AdoptSizeMoveFrames(MainWindow);
        UpdateRefreshRate();
        UpdateWindowFrame();

        // A present made while the window is hidden is discarded, so show first and then draw
        SDL_ShowWindow(MainWindow);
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
            return 0;
        }

        if (benchAllocations)
        {
            WaitUntilReady();
            BenchAllocations();
            return 0;
        }

        while (true)
        {
            if (CloseRequested)
            {
                CloseRequested = false;

                if (App.CanClose())
                {
                    break;
                }
            }

            WaitForEvents(Math.Min(TimedFrameAt, NextChildTimedFrame()));
            RunWindowFrames();
            TrackRestoredBounds();
            UpdateWindowFrame();
            RunSystemMove();
        }

        TrackRestoredBounds();
        App.SaveWindowPlacement(RestoredBounds, HasFlag(MainWindow, SDL_WindowFlags.SDL_WINDOW_MAXIMIZED));

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{FrameCount} frames built, {PresentCount} presented, last present {LastFrameMicroseconds:0} us CPU"));
        return 0;
    }

    /// <summary>Behavior of a desktop app where SDL defaults to that of a game.</summary>
    private static void SetHints()
    {
        SDL_SetAppMetadata(App.Title, null, App.AppId);
        SDL_SetHint(SDL_HINT_VIDEO_ALLOW_SCREENSAVER, "1"u8);
        SDL_SetHint(SDL_HINT_VIDEO_X11_NET_WM_BYPASS_COMPOSITOR, "0"u8);
        SDL_SetHint(SDL_HINT_VIDEO_MINIMIZE_ON_FOCUS_LOSS, "0"u8);

        // A click that activates the window also presses what is under it
        SDL_SetHint(SDL_HINT_MOUSE_FOCUS_CLICKTHROUGH, "1"u8);

        // .NET handles the termination signals
        SDL_SetHint(SDL_HINT_NO_SIGNAL_HANDLERS, "1"u8);
    }

    /// <summary>Outlines a borderless window, which only Windows does by itself.</summary>
    private static void OutlineWindow(SDL_Window* window, Ui ui, DrawList list, int width, int height)
    {
        const SDL_WindowFlags FillsScreen = SDL_WindowFlags.SDL_WINDOW_MAXIMIZED | SDL_WindowFlags.SDL_WINDOW_FULLSCREEN;

        if (!OperatingSystem.IsWindows() && HasFlag(window, SDL_WindowFlags.SDL_WINDOW_BORDERLESS) && !HasFlag(window, FillsScreen))
        {
            list.Border(0, 0, width, height, App.WindowBorderColor, ui.Px(1), 0);
        }
    }

    private static bool HasFlag(SDL_Window* window, SDL_WindowFlags flag) => (SDL_GetWindowFlags(window) & flag) != 0;

    /// <summary>Whether the title bar area of a saved window position is on a connected monitor, so it can be dragged.</summary>
    private static bool IsOnAMonitor((int X, int Y, int Width, int Height) bounds)
    {
        using var displays = SDL_GetDisplays();

        if (displays == null)
        {
            return false;
        }

        for (var i = 0; i < displays.Count; i++)
        {
            SDL_Rect area;

            if (SDL_GetDisplayUsableBounds(displays[i], &area)
                && bounds.X + 64 > area.x && bounds.X + 64 < area.x + area.w
                && bounds.Y + 8 > area.y && bounds.Y + 8 < area.y + area.h)
            {
                return true;
            }
        }

        return false;
    }

    private static void UpdateRefreshRate()
    {
        var mode = SDL_GetCurrentDisplayMode(SDL_GetDisplayForWindow(MainWindow));

        if (mode != null && mode->refresh_rate > 0)
        {
            RefreshRate = mode->refresh_rate;
        }
    }

    /// <summary>Position and size of the window when last neither maximized, minimized nor fullscreen.</summary>
    private static (int X, int Y, int Width, int Height) RestoredBounds;

    private static void TrackRestoredBounds()
    {
        if (HasFlag(MainWindow, SDL_WindowFlags.SDL_WINDOW_MAXIMIZED | SDL_WindowFlags.SDL_WINDOW_MINIMIZED | SDL_WindowFlags.SDL_WINDOW_FULLSCREEN))
        {
            return;
        }

        int x;
        int y;
        int width;
        int height;
        SDL_GetWindowPosition(MainWindow, &x, &y);
        SDL_GetWindowSize(MainWindow, &width, &height);
        RestoredBounds = (x, y, width, height);
    }

    /// <summary>Waits for an event unless a frame is wanted, at most until <paramref name="timedFrameAt"/>, then applies every event queued.</summary>
    private static void WaitForEvents(double timedFrameAt)
    {
        SDL_Event e;

        if (!WantsFrame)
        {
            var timeout = -1;

            if (double.IsFinite(timedFrameAt))
            {
                timeout = (int)Math.Clamp(Math.Ceiling((timedFrameAt - Now) * 1000), 0, int.MaxValue);
            }

            if (SDL_WaitEventTimeout(&e, timeout))
            {
                ApplyEvent(&e);
            }
        }

        SDL_PumpEvents();
        ApplyQueuedEvents();
    }

    /// <summary>Applies the events already queued, without asking the system for more.</summary>
    private static void ApplyQueuedEvents()
    {
        const int BatchSize = 32;
        var events = stackalloc SDL_Event[BatchSize];

        while (true)
        {
            var count = SDL_PeepEvents(events, BatchSize, SDL_EventAction.SDL_GETEVENT, (uint)SDL_EventType.SDL_EVENT_FIRST, (uint)SDL_EventType.SDL_EVENT_LAST);

            for (var i = 0; i < count; i++)
            {
                ApplyEvent(&events[i]);
            }

            if (count < BatchSize)
            {
                return;
            }
        }
    }

    private static void ApplyEvent(SDL_Event* e)
    {
        if (e->type == WakeEvent)
        {
            Volatile.Write(ref WakePosted, 0);
            return;
        }

        switch ((SDL_EventType)e->type)
        {
            case SDL_EventType.SDL_EVENT_QUIT:
                CloseRequested = true;
                return;
            case SDL_EventType.SDL_EVENT_SYSTEM_THEME_CHANGED:
                InputArrived = true;
                App.SystemThemeChanged();
                return;
            case SDL_EventType.SDL_EVENT_WINDOW_DISPLAY_CHANGED:
            case SDL_EventType.SDL_EVENT_DISPLAY_CURRENT_MODE_CHANGED:
                UpdateRefreshRate();
                return;
        }

        var window = SDL_GetWindowFromEvent(e);

        if (window == null)
        {
            return;
        }

        if (window == MainWindow)
        {
            ApplyMainWindowEvent(e);
            return;
        }

        foreach (var child in Children)
        {
            if (child.Window == window)
            {
                child.ApplyEvent(e);
                return;
            }
        }
    }

    private static void ApplyMainWindowEvent(SDL_Event* e)
    {
        switch ((SDL_EventType)e->type)
        {
            case SDL_EventType.SDL_EVENT_WINDOW_CLOSE_REQUESTED:
                CloseRequested = true;
                return;
            case SDL_EventType.SDL_EVENT_WINDOW_EXPOSED:
                ForcePresent = true;
                return;
            case SDL_EventType.SDL_EVENT_WINDOW_MINIMIZED:
                InputArrived = true;
                Ui.RaiseWindowMinimized();
                return;
            case SDL_EventType.SDL_EVENT_WINDOW_MAXIMIZED:
            case SDL_EventType.SDL_EVENT_WINDOW_RESTORED:
            case SDL_EventType.SDL_EVENT_WINDOW_ENTER_FULLSCREEN:
            case SDL_EventType.SDL_EVENT_WINDOW_LEAVE_FULLSCREEN:
            case SDL_EventType.SDL_EVENT_WINDOW_DISPLAY_SCALE_CHANGED:
                InputArrived = true;
                return;
            case SDL_EventType.SDL_EVENT_WINDOW_HIT_TEST:
                CountTitleBarPress();
                return;
        }

        // Not every window manager keeps input from the owner of a modal window
        if (ModalChild is { } modal && IsPointerOrKey((SDL_EventType)e->type))
        {
            if ((SDL_EventType)e->type == SDL_EventType.SDL_EVENT_MOUSE_BUTTON_DOWN)
            {
                modal.Activate();
            }

            return;
        }

        InputArrived |= Input.Apply(MainWindow, e);
    }

    private static bool IsPointerOrKey(SDL_EventType type) => type
        is (>= SDL_EventType.SDL_EVENT_KEY_DOWN and <= SDL_EventType.SDL_EVENT_KEYBOARD_LAST)
        or (>= SDL_EventType.SDL_EVENT_MOUSE_MOTION and <= SDL_EventType.SDL_EVENT_MOUSE_LAST)
        or (>= SDL_EventType.SDL_EVENT_FINGER_DOWN and <= SDL_EventType.SDL_EVENT_PINCH_LAST)
        or SDL_EventType.SDL_EVENT_DROP_FILE;

    /// <summary>
    /// Toggles maximize on the second press of a double-click on the title bar, where the system takes the presses to
    /// move the window. Windows reports hovering this way too, but gets its title bar presses as input.
    /// </summary>
    private static void CountTitleBarPress()
    {
        if (OperatingSystem.IsWindows() || !Ui.Window.CanDrag)
        {
            return;
        }

        float x;
        float y;
        SDL_GetMouseState(&x, &y);

        if (Input.CountPress(new Vector2(x, y) * SDL_GetWindowPixelDensity(MainWindow)))
        {
            Ui.Window.ToggleMaximize();
        }
    }

    /// <summary>Tells the system which parts of a borderless window resize or move it.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static SDL_HitTestResult HitTest(SDL_Window* window, SDL_Point* point, nint data)
    {
        if (!App.CustomTitleBar || HasFlag(window, SDL_WindowFlags.SDL_WINDOW_FULLSCREEN))
        {
            return SDL_HitTestResult.SDL_HITTEST_NORMAL;
        }

        if (!HasFlag(window, SDL_WindowFlags.SDL_WINDOW_MAXIMIZED))
        {
            var edge = HitEdge(window, point->x, point->y);

            if (edge != SDL_HitTestResult.SDL_HITTEST_NORMAL)
            {
                return edge;
            }
        }

        // Windows would keep hover from a title bar it moves, so there BeginMove starts the drag
        if (!OperatingSystem.IsWindows() && Ui.Window.CanDrag)
        {
            return SDL_HitTestResult.SDL_HITTEST_DRAGGABLE;
        }

        return SDL_HitTestResult.SDL_HITTEST_NORMAL;
    }

    private static SDL_HitTestResult HitEdge(SDL_Window* window, int x, int y)
    {
        int width;
        int height;
        SDL_GetWindowSize(window, &width, &height);
        var border = ResizeBorder * Ui.Scale / SDL_GetWindowPixelDensity(window);
        var left = x < border;
        var right = x >= width - border;
        var top = y < border;
        var bottom = y >= height - border;

        return (left, right, top, bottom) switch
        {
            (true, _, true, _) => SDL_HitTestResult.SDL_HITTEST_RESIZE_TOPLEFT,
            (true, _, _, true) => SDL_HitTestResult.SDL_HITTEST_RESIZE_BOTTOMLEFT,
            (true, _, _, _) => SDL_HitTestResult.SDL_HITTEST_RESIZE_LEFT,
            (_, true, true, _) => SDL_HitTestResult.SDL_HITTEST_RESIZE_TOPRIGHT,
            (_, true, _, true) => SDL_HitTestResult.SDL_HITTEST_RESIZE_BOTTOMRIGHT,
            (_, true, _, _) => SDL_HitTestResult.SDL_HITTEST_RESIZE_RIGHT,
            (_, _, true, _) => SDL_HitTestResult.SDL_HITTEST_RESIZE_TOP,
            (_, _, _, true) => SDL_HitTestResult.SDL_HITTEST_RESIZE_BOTTOM,
            _ => SDL_HitTestResult.SDL_HITTEST_NORMAL,
        };
    }

    private static void WaitUntilReady()
    {
        // Maps take tens of seconds to load in Debug builds
        var deadline = Now + 60;
        while (!App.IsReady && Now < deadline)
        {
            WantsFrame = false;
            WaitForEvents(Now + 0.05);

            // Views may only start loading once built, such as file tabs whose viewer is made on first build
            RunFrame(force: false);
        }
    }

    /// <summary>Drives frames with synthetic hover, scroll and key input and reports managed allocations on this thread.</summary>
    private static void BenchAllocations()
    {
        const int WarmupFrames = 2000;
        const int MeasuredFrames = 1000;

        var (width, height) = PixelSize(MainWindow);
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

    private static (int Width, int Height) PixelSize(SDL_Window* window)
    {
        int width;
        int height;
        SDL_GetWindowSizeInPixels(window, &width, &height);
        return (width, height);
    }

    /// <summary>
    /// Creates a hidden window of a size in logical pixels with the OpenGL 4.6 core context every window uses, in the
    /// share group of the main window's, and leaves the context current.
    /// </summary>
    private static GlWindow CreateGlWindow(string title, float width, float height, float scale, SDL_WindowFlags flags)
    {
        SDL_GL_SetAttribute(SDL_GLAttr.SDL_GL_CONTEXT_MAJOR_VERSION, 4);
        SDL_GL_SetAttribute(SDL_GLAttr.SDL_GL_CONTEXT_MINOR_VERSION, 6);
        SDL_GL_SetAttribute(SDL_GLAttr.SDL_GL_CONTEXT_PROFILE_MASK, (int)SDL_GLProfile.SDL_GL_CONTEXT_PROFILE_CORE);
        SDL_GL_SetAttribute(SDL_GLAttr.SDL_GL_CONTEXT_FLAGS, (int)SDL_GLContextFlag.SDL_GL_CONTEXT_FORWARD_COMPATIBLE_FLAG);
        SDL_GL_SetAttribute(SDL_GLAttr.SDL_GL_DEPTH_SIZE, 0);
        SDL_GL_SetAttribute(SDL_GLAttr.SDL_GL_STENCIL_SIZE, 0);

        if (MainContext != null)
        {
            SDL_GL_MakeCurrent(MainWindow, MainContext);
            SDL_GL_SetAttribute(SDL_GLAttr.SDL_GL_SHARE_WITH_CURRENT_CONTEXT, 1);
        }

        flags |= SDL_WindowFlags.SDL_WINDOW_OPENGL | SDL_WindowFlags.SDL_WINDOW_HIDDEN | SDL_WindowFlags.SDL_WINDOW_HIGH_PIXEL_DENSITY;
        var window = SDL_CreateWindow(title, (int)(width * scale), (int)(height * scale), flags);

        if (window == null)
        {
            throw new InvalidOperationException($"Failed to create a window: {SDL_GetError()}");
        }

        var context = SDL_GL_CreateContext(window);

        if (context == null)
        {
            throw new InvalidOperationException($"This app needs a graphics driver with OpenGL 4.6: {SDL_GetError()}");
        }

        return new GlWindow(window, context);
    }

    /// <summary>Window units per logical pixel: the content scale where windows are sized in pixels, 1 where they are sized in points.</summary>
    private static float WindowUnits(SDL_Window* window) => SDL_GetWindowDisplayScale(window) / SDL_GetWindowPixelDensity(window);

    private static void CreateWindow(float scale)
    {
        var flags = SDL_WindowFlags.SDL_WINDOW_RESIZABLE;

        if (App.CustomTitleBar)
        {
            flags |= SDL_WindowFlags.SDL_WINDOW_BORDERLESS;
        }

        var created = CreateGlWindow(App.Title, 1100, 700, scale, flags);
        MainWindow = created.Window;
        MainContext = created.Context;

        var minimumSize = (int)(MinimumWindowSize * WindowUnits(MainWindow));
        SDL_SetWindowMinimumSize(MainWindow, minimumSize, minimumSize);

        if (App.WindowBounds is { } bounds && IsOnAMonitor(bounds))
        {
            SDL_SetWindowPosition(MainWindow, bounds.X, bounds.Y);
            SDL_SetWindowSize(MainWindow, bounds.Width, bounds.Height);
        }

        if (App.WindowMaximized)
        {
            SDL_MaximizeWindow(MainWindow);
        }

        SDL_GL_SetSwapInterval(1);
    }

    private static void CreateCursors()
    {
        foreach (var cursor in Enum.GetValues<UiCursor>())
        {
            Cursors[(int)cursor] = SDL_CreateSystemCursor(cursor switch
            {
                UiCursor.Hand => SDL_SystemCursor.SDL_SYSTEM_CURSOR_POINTER,
                UiCursor.ResizeHorizontal => SDL_SystemCursor.SDL_SYSTEM_CURSOR_EW_RESIZE,
                UiCursor.ResizeVertical => SDL_SystemCursor.SDL_SYSTEM_CURSOR_NS_RESIZE,
                UiCursor.Text => SDL_SystemCursor.SDL_SYSTEM_CURSOR_TEXT,
                _ => SDL_SystemCursor.SDL_SYSTEM_CURSOR_DEFAULT,
            });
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

    /// <summary>Type of the event that wakes the main loop, registered with SDL.</summary>
    private static uint WakeEvent;

    /// <summary>1 while a wake event waits in the queue, set from any thread.</summary>
    private static int WakePosted;

    private static void WakeMainLoop()
    {
        if (Interlocked.Exchange(ref WakePosted, 1) == 0)
        {
            var e = new SDL_Event { type = WakeEvent };

            if (!SDL_PushEvent(&e))
            {
                Volatile.Write(ref WakePosted, 0);
            }
        }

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
        var build = WantsFrame || InputArrived || Interlocked.Exchange(ref BuildRequested, 0) != 0 || Now >= timedFrameAt;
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
        var exposed = ForcePresent;
        ForcePresent = false;

        foreach (var texture in PreviousList.LiveTextures)
        {
            newImages |= texture.TakeImage();
        }

        var (width, height) = PixelSize(MainWindow);

        if (build || width != PresentedWidth || height != PresentedHeight)
        {
            return RunFrame(force: newImages || exposed);
        }

        if (newImages || exposed)
        {
            Renderer.Render(PreviousList, width, height, App.ClearColor);
            SDL_GL_SwapWindow(MainWindow);
            PresentCount++;
        }

        return false;
    }

    /// <summary>Builds the UI and presents only when the draw data changed. Returns true when another frame is wanted.</summary>
    private static bool RunFrame(bool force)
    {
        force |= CapturePath != null;

        var (width, height) = PixelSize(MainWindow);
        if (width == 0 || height == 0)
        {
            // Restoring a minimized window builds it, so wait for nothing until then
            TimedFrameAt = double.PositiveInfinity;
            return false;
        }

        var start = Stopwatch.GetTimestamp();
        FrameCount++;
        var now = Now;
        var deltaTime = (float)(now - LastFrameTime);
        LastFrameTime = now;

        Ui.Scale = SDL_GetWindowDisplayScale(MainWindow);

        Ui.BeginFrame(width, height, deltaTime);
        App.Build(Ui);
        CurrentList.Begin(width, height);
        Ui.EndFrame(CurrentList);
        OutlineWindow(MainWindow, Ui, CurrentList, width, height);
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

            SDL_GL_SwapWindow(MainWindow);
            PresentCount++;
            PresentedWidth = width;
            PresentedHeight = height;
            (CurrentList, PreviousList) = (PreviousList, CurrentList);
        }

        TimedFrameAt = Now + Ui.NextTimedFrame;
        UpdateCursorCapture();
        UpdateCursor(MainWindow, Ui);
        UpdateTextInput(MainWindow, Ui);
        return Ui.WantsAnotherFrame;
    }

    private static void UpdateCursorCapture()
    {
        if (Ui.WantsCursorCaptured != Input.Captured)
        {
            Input.Captured = Ui.WantsCursorCaptured;
            SDL_SetWindowRelativeMouseMode(MainWindow, Input.Captured);
        }
    }

    /// <summary>Shows the cursor a window wants while the mouse is over it.</summary>
    private static void UpdateCursor(SDL_Window* window, Ui ui)
    {
        if (SDL_GetMouseFocus() == window && ui.WantedCursor != ShownCursor)
        {
            ShownCursor = ui.WantedCursor;
            SDL_SetCursor(Cursors[(int)ShownCursor]);
        }
    }

    /// <summary>Takes typed text, with input methods, only while a control reads it, so keys that move the camera compose nothing.</summary>
    private static void UpdateTextInput(SDL_Window* window, Ui ui)
    {
        if (ui.WantsText != SDL_TextInputActive(window))
        {
            if (ui.WantsText)
            {
                SDL_StartTextInput(window);
            }
            else
            {
                SDL_StopTextInput(window);
            }
        }

        if (ui.WantsText)
        {
            var density = SDL_GetWindowPixelDensity(window);
            var caret = ui.CaretRect;
            var area = new SDL_Rect
            {
                x = (int)(caret.X / density),
                y = (int)(caret.Y / density),
                w = (int)(caret.Width / density),
                h = (int)(caret.Height / density),
            };
            SDL_SetTextInputArea(window, &area, 0);
        }
    }

    private sealed class SdlHostWindow : IHostWindow
    {
        public nint Handle => (nint)MainWindow;

        public nint NativeHandle => Win32Handle(MainWindow);

        public bool CanDrag { get; set; }

        public bool IsMaximized => HasFlag(MainWindow, SDL_WindowFlags.SDL_WINDOW_MAXIMIZED);

        public bool IsFullscreen => HasFlag(MainWindow, SDL_WindowFlags.SDL_WINDOW_FULLSCREEN);

        public void Activate()
        {
            if (HasFlag(MainWindow, SDL_WindowFlags.SDL_WINDOW_MINIMIZED))
            {
                SDL_RestoreWindow(MainWindow);
            }

            SDL_RaiseWindow(MainWindow);
        }

        public void SetFullscreen(bool fullscreen) => SDL_SetWindowFullscreen(MainWindow, fullscreen);

        public void Minimize() => SDL_MinimizeWindow(MainWindow);

        public void Close()
        {
            CloseRequested = true;
            WakeMainLoop();
        }

        public void ToggleMaximize()
        {
            if (IsMaximized)
            {
                SDL_RestoreWindow(MainWindow);
            }
            else
            {
                SDL_MaximizeWindow(MainWindow);
            }
        }

        public void SetIcon(byte[] pixels, int size)
        {
            fixed (byte* pointer = pixels)
            {
                // The window keeps a copy
                var surface = SDL_CreateSurfaceFrom(size, size, SDL_PIXELFORMAT_RGBA32, (nint)pointer, size * 4);
                SDL_SetWindowIcon(MainWindow, surface);
                SDL_DestroySurface(surface);
            }
        }

        public void SetProgress(float? progress)
        {
            SDL_SetWindowProgressState(MainWindow, progress != null ? SDL_ProgressState.SDL_PROGRESS_STATE_NORMAL : SDL_ProgressState.SDL_PROGRESS_STATE_NONE);
            SDL_SetWindowProgressValue(MainWindow, progress ?? 0);
        }

        public void BeginMove() => SystemMovePending = OperatingSystem.IsWindows();

        public GlWindow CreateSharedContext()
        {
            var window = CreateGlWindow(string.Empty, 1, 1, 1, 0);
            SDL_GL_MakeCurrent(MainWindow, MainContext);
            return window;
        }

        public void SetVerticalSync(bool enabled)
        {
            SDL_GL_MakeCurrent(MainWindow, MainContext);
            SDL_GL_SetSwapInterval(enabled ? 1 : 0);
        }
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
