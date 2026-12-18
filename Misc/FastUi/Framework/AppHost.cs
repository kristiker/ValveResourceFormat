using System.Diagnostics;
using System.Globalization;
using OpenTK.Windowing.GraphicsLibraryFramework;

namespace FastUi;

/// <summary>
/// Owns the window, GL context, font and frame loop for one <see cref="UiApp"/>. Also handles the
/// --screenshot, --bench-allocs and --cold-shaders flags and prints the startup timeline.
/// </summary>
internal static unsafe class AppHost
{
    private const float BaseFontSize = 13;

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
    private static bool HandCursorShown;
    private static double LastFrameTime;
    private static double LastPressTime;
    private static int PresentedWidth;
    private static int PresentedHeight;
    private static double LastFrameMicroseconds;
    private static int PresentCount;
    private static int FrameCount;
    private static string? ScreenshotPath;

    // GLFW keeps raw pointers to these, so they must stay rooted
    private static GLFWCallbacks.CursorPosCallback? CursorPosCallback;
    private static GLFWCallbacks.MouseButtonCallback? MouseButtonCallback;
    private static GLFWCallbacks.ScrollCallback? ScrollCallback;
    private static GLFWCallbacks.KeyCallback? KeyCallback;
    private static GLFWCallbacks.WindowRefreshCallback? RefreshCallback;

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

        App.Prepare(appArgs, GLFW.PostEmptyEvent);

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
        InstallCallbacks();

        // A present made while the window is hidden is discarded, so show first and then draw
        GLFW.ShowWindow(MainWindow);
        Mark("window shown");
        RunFrame(force: true);
        Mark("first frame presented");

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

        var wantsFrame = true;

        while (!GLFW.WindowShouldClose(MainWindow))
        {
            if (wantsFrame)
            {
                GLFW.PollEvents();
            }
            else
            {
                GLFW.WaitEvents();
            }

            wantsFrame = RunFrame(force: false);
        }

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{FrameCount} frames built, {PresentCount} presented, last present {LastFrameMicroseconds:0} us CPU"));
        GLFW.Terminate();
        return 0;
    }

    private static void WaitUntilReady()
    {
        var deadline = GLFW.GetTime() + 10;
        while (!App.IsReady && GLFW.GetTime() < deadline)
        {
            GLFW.WaitEventsTimeout(0.05);
        }
    }

    /// <summary>Drives frames with synthetic hover, scroll and key input and reports managed allocations on this thread.</summary>
    private static void BenchAllocations()
    {
        const int WarmupFrames = 200;
        const int MeasuredFrames = 1000;

        GLFW.GetFramebufferSize(MainWindow, out var width, out var height);
        var collectionsBefore = 0;
        var keyFrames = 0;
        var keyBytes = 0L;
        var plainBytes = 0L;

        for (var frame = 0; frame < WarmupFrames + MeasuredFrames; frame++)
        {
            if (frame == WarmupFrames)
            {
                collectionsBefore = GC.CollectionCount(0);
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
        var plainFrames = MeasuredFrames - keyFrames;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{plainFrames} hover/scroll frames: {plainBytes} bytes ({(double)plainBytes / plainFrames:0.0} per frame)"));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{keyFrames} selection-change frames: {keyBytes} bytes ({(double)keyBytes / keyFrames:0.0} per frame)"));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{collections} gen0 collections, last frame {PreviousList.Count} quads in {PreviousList.Batches.Count} draws"));
    }

    private static void CreateWindow()
    {
        GLFW.WindowHint(WindowHintClientApi.ClientApi, ClientApi.OpenGlApi);
        GLFW.WindowHint(WindowHintInt.ContextVersionMajor, 4);
        GLFW.WindowHint(WindowHintInt.ContextVersionMinor, 6);
        GLFW.WindowHint(WindowHintOpenGlProfile.OpenGlProfile, OpenGlProfile.Core);
        GLFW.WindowHint(WindowHintBool.OpenGLForwardCompat, true);
        GLFW.WindowHint(WindowHintInt.DepthBits, 0);
        GLFW.WindowHint(WindowHintInt.StencilBits, 0);
        GLFW.WindowHint(WindowHintBool.Visible, false);
        GLFW.WindowHint(WindowHintBool.ScaleToMonitor, true);

        MainWindow = GLFW.CreateWindow(1100, 700, App.Title, null, null);
        if (MainWindow == null)
        {
            throw new InvalidOperationException("Failed to create an OpenGL 4.6 core window");
        }

        GLFW.MakeContextCurrent(MainWindow);
        GLFW.SwapInterval(1);
    }

    private static void InstallCallbacks()
    {
        CursorPosCallback = (_, x, y) =>
        {
            var (scaleX, scaleY) = FramebufferScale();
            Ui.Input.MouseX = (float)x * scaleX;
            Ui.Input.MouseY = (float)y * scaleY;
        };

        MouseButtonCallback = (_, button, action, mods) =>
        {
            switch (button)
            {
                case MouseButton.Left when action == InputAction.Press:
                    var now = GLFW.GetTime();
                    Ui.Input.MouseDown = true;
                    Ui.Input.MousePressed = true;
                    Ui.Input.DoubleClick = now - LastPressTime < 0.4;
                    LastPressTime = Ui.Input.DoubleClick ? 0 : now;
                    break;
                case MouseButton.Left when action == InputAction.Release:
                    Ui.Input.MouseDown = false;
                    Ui.Input.MouseReleased = true;
                    break;
                case MouseButton.Button4 when action == InputAction.Press:
                    Ui.Input.Keys.Add(UiKey.Back);
                    break;
                case MouseButton.Button5 when action == InputAction.Press:
                    Ui.Input.Keys.Add(UiKey.Forward);
                    break;
            }
        };

        ScrollCallback = (_, _, y) => Ui.Input.WheelY += (float)y;

        KeyCallback = (_, key, _, action, mods) =>
        {
            if (action == InputAction.Release)
            {
                return;
            }

            var alt = (mods & KeyModifiers.Alt) != 0;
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
                _ => null,
            };

            if (mapped is { } uiKey)
            {
                Ui.Input.Keys.Add(uiKey);
            }
        };

        // Windows blocks the event loop while resizing, so draw from the refresh callback
        RefreshCallback = _ => RunFrame(force: true);

        GLFW.SetCursorPosCallback(MainWindow, CursorPosCallback);
        GLFW.SetMouseButtonCallback(MainWindow, MouseButtonCallback);
        GLFW.SetScrollCallback(MainWindow, ScrollCallback);
        GLFW.SetKeyCallback(MainWindow, KeyCallback);
        GLFW.SetWindowRefreshCallback(MainWindow, RefreshCallback);
    }

    private static (float X, float Y) FramebufferScale()
    {
        GLFW.GetWindowSize(MainWindow, out var windowWidth, out var windowHeight);
        GLFW.GetFramebufferSize(MainWindow, out var width, out var height);
        return windowWidth == 0 || windowHeight == 0 ? (1, 1) : ((float)width / windowWidth, (float)height / windowHeight);
    }

    /// <summary>Builds the UI and presents only when the draw data changed. Returns true when another frame is wanted.</summary>
    private static bool RunFrame(bool force)
    {
        GLFW.GetFramebufferSize(MainWindow, out var width, out var height);
        if (width == 0 || height == 0)
        {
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
        var present = force || sizeChanged || !CurrentList.ContentEquals(PreviousList);

        if (present)
        {
            Renderer.Render(CurrentList, width, height, App.ClearColor);
            LastFrameMicroseconds = Stopwatch.GetElapsedTime(start).TotalMicroseconds;

            if (ScreenshotPath != null)
            {
                Screenshot.Save(ScreenshotPath, width, height);
                Console.WriteLine($"Saved {ScreenshotPath}");
            }

            GLFW.SwapBuffers(MainWindow);
            PresentCount++;
            PresentedWidth = width;
            PresentedHeight = height;
            (CurrentList, PreviousList) = (PreviousList, CurrentList);
        }

        if (Ui.WantsHandCursor != HandCursorShown)
        {
            HandCursorShown = Ui.WantsHandCursor;
            GLFW.SetCursor(MainWindow, HandCursorShown ? HandCursor : null);
        }

        return Ui.WantsAnotherFrame;
    }

    private static void Mark(string stage)
    {
        lock (Timeline)
        {
            Timeline.Add((stage, Stopwatch.GetElapsedTime(StartTimestamp).TotalMilliseconds));
        }
    }

    private static void PrintTimeline(double sinceProcessStart)
    {
        lock (Timeline)
        {
            foreach (var (stage, milliseconds) in Timeline.OrderBy(entry => entry.Milliseconds))
            {
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{milliseconds,8:0.0} ms  {stage}"));
            }
        }

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{sinceProcessStart,8:0.0} ms  since process start"));
    }
}
