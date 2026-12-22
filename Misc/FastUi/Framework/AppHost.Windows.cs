using System.Runtime.InteropServices;
using SDL;
using static SDL.SDL3;

namespace FastUi;

/// <summary>Windows integration: frames during the move and size loop, title bar drags and DWM colors.</summary>
internal static unsafe partial class AppHost
{
    /// <summary>Window procedure SDL gives all its windows, which <see cref="SizeMoveWindowProc"/> forwards to, or 0 before a window is subclassed.</summary>
    private static nint SdlWindowProc;

    /// <summary>Border color last given to the window, as a COLORREF, or <see cref="uint.MaxValue"/> before the first.</summary>
    private static uint AppliedBorderColor = uint.MaxValue;

    /// <summary>The window's HWND on Windows, 0 elsewhere.</summary>
    private static nint Win32Handle(SDL_Window* window)
        => OperatingSystem.IsWindows() ? SDL_GetPointerProperty(SDL_GetWindowProperties(window), SDL_PROP_WINDOW_WIN32_HWND_POINTER, 0) : 0;

    /// <summary>Keeps frames running while Windows moves or sizes a window, which blocks the thread that started it.</summary>
    private static void AdoptSizeMoveFrames(SDL_Window* window)
    {
        const int WindowProcIndex = -4;

        if (OperatingSystem.IsWindows())
        {
            SdlWindowProc = SetWindowLongPtr(Win32Handle(window), WindowProcIndex, (nint)(delegate* unmanaged<nint, uint, nint, nint, nint>)&SizeMoveWindowProc);
        }
    }

    [UnmanagedCallersOnly]
    private static nint SizeMoveWindowProc(nint window, uint message, nint wParam, nint lParam)
    {
        if (HandleSizeMove(window, message, wParam, lParam, out var handled))
        {
            return handled;
        }

        return CallWindowProc(SdlWindowProc, window, message, wParam, lParam);
    }

    /// <summary>Runs frames through the move and size loop; returns true when the message was handled, as <paramref name="result"/>.</summary>
    private static bool HandleSizeMove(nint window, uint message, nint wParam, nint lParam, out nint result)
    {
        const uint Timer = 0x0113;
        const uint Sizing = 0x0214;
        const uint Moving = 0x0216;
        const uint NonClientLeftDown = 0x00A1;
        const uint SystemCommand = 0x0112;
        const nint SizeCommand = 0xF000;
        const nint MoveCommand = 0xF010;

        result = 0;

        switch (message)
        {
            // A press on the frame blocks in the move and size loop until release, held still or not
            case NonClientLeftDown:
            case SystemCommand when (wParam & 0xFFF0) is SizeCommand or MoveCommand:
                result = CallWithSizeMoveFrames(window, message, wParam, lParam);
                return true;

            case Timer when wParam == SizeMoveTimer:
                PostSizeMoveFrame(window);
                return true;

            // The window moving means the loop took the input, so the next frame can run
            case Sizing or Moving:
                PostSizeMoveFrame(window);
                return false;

            case SizeMoveFrame:
                RunSizeMoveFrame(window);
                return true;
        }

        return false;
    }

    /// <summary>Window message that runs one frame inside the move and size loop.</summary>
    private const uint SizeMoveFrame = 0x8001;

    /// <summary>Depth of messages blocking in the move and size loop, 0 outside it.</summary>
    private static volatile int SizeMoveDepth;

    /// <summary>Window in the move and size loop, for render threads to post frames to.</summary>
    private static nint SizeMoveWindow;

    /// <summary>1 while a <see cref="SizeMoveFrame"/> message waits in the queue, set from any thread.</summary>
    private static int SizeMoveFramePosted;

    /// <summary>
    /// Forwards a message that can block in the move and size loop, running frames meanwhile from posted messages.
    /// Window timers tick at most every 15.6 ms, so the timer only restarts frames that stopped.
    /// </summary>
    private static nint CallWithSizeMoveFrames(nint window, uint message, nint wParam, nint lParam)
    {
        BeginSystemLoop(window);
        var result = CallWindowProc(SdlWindowProc, window, message, wParam, lParam);
        EndSystemLoop(window);
        return result;
    }

    /// <summary>Keeps frames running through a message loop of Windows, such as that of a menu. Never call it while a frame builds.</summary>
    public static void BeginSystemLoop(nint window)
    {
        SizeMoveWindow = window;
        SizeMoveDepth++;
        _ = SetTimer(window, SizeMoveTimer, 1, 0);
        PostSizeMoveFrame(window);
    }

    /// <summary>Ends what <see cref="BeginSystemLoop"/> began.</summary>
    public static void EndSystemLoop(nint window)
    {
        _ = KillTimer(window, SizeMoveTimer);
        SizeMoveDepth--;
    }

    private static void PostSizeMoveFrame(nint window)
    {
        if (SizeMoveDepth > 0 && Interlocked.Exchange(ref SizeMoveFramePosted, 1) == 0 && !PostMessage(window, SizeMoveFrame, 0, 0))
        {
            Volatile.Write(ref SizeMoveFramePosted, 0);
        }
    }

    /// <summary>
    /// Runs a frame, then posts the next after a present, which vsync paces. Without a present, the next waits for a
    /// render thread image, input or the timer. Pending input waits too, since posted messages go first and would
    /// starve the drag.
    /// </summary>
    private static void RunSizeMoveFrame(nint window)
    {
        const uint AnyInput = 0x0407;

        Volatile.Write(ref SizeMoveFramePosted, 0);

        if (SizeMoveDepth == 0)
        {
            return;
        }

        var presented = PresentCount;
        ApplyQueuedEvents();
        RunWindowFrames();

        if (PresentCount != presented && (GetQueueStatus(AnyInput) >> 16) == 0)
        {
            PostSizeMoveFrame(window);
        }
    }

    /// <summary>Timer id that runs frames during the move and size loop.</summary>
    private const nint SizeMoveTimer = 1;

    /// <summary>Whether a title bar drag waits for <see cref="RunSystemMove"/>.</summary>
    private static bool SystemMovePending;

    /// <summary>
    /// Hands a requested title bar drag to the system move loop, outside a frame since the loop draws frames through
    /// <see cref="SizeMoveTimer"/>. Blocks until the button is released.
    /// </summary>
    private static void RunSystemMove()
    {
        const uint NonClientLeftDown = 0x00A1;
        const uint LeftUp = 0x0202;
        const nint CaptionHit = 2;
        const int LeftButtonKey = 0x01;

        if (!SystemMovePending)
        {
            return;
        }

        SystemMovePending = false;

        // A quick click is released before the loop would start, which would then wait for another click
        if (GetAsyncKeyState(LeftButtonKey) >= 0)
        {
            return;
        }

        var window = Win32Handle(MainWindow);
        _ = ReleaseCapture();
        _ = SendMessage(window, NonClientLeftDown, CaptionHit, 0);

        // The move loop takes the button release, so post one for SDL and the UI to see
        _ = PostMessage(window, LeftUp, 0, 0);
    }

    /// <summary>
    /// Has Windows 11 round the corners of a borderless window and outline it in <see cref="UiApp.WindowBorderColor"/>,
    /// both of which it leaves out while the window is maximized.
    /// </summary>
    private static void UpdateWindowFrame()
    {
        const int CornerPreferenceAttribute = 33;
        const int BorderColorAttribute = 34;
        const int RoundCorners = 2;

        if (!OperatingSystem.IsWindows() || !App.CustomTitleBar)
        {
            return;
        }

        // RGBA8 keeps red in the low byte like a COLORREF
        var color = App.WindowBorderColor & 0x00FFFFFF;
        if (color == AppliedBorderColor)
        {
            return;
        }

        var window = Win32Handle(MainWindow);

        if (AppliedBorderColor == uint.MaxValue)
        {
            var corners = RoundCorners;
            _ = DwmSetWindowAttribute(window, CornerPreferenceAttribute, &corners, sizeof(int));
        }

        _ = DwmSetWindowAttribute(window, BorderColorAttribute, &color, sizeof(uint));
        AppliedBorderColor = color;
    }

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint SetWindowLongPtr(nint window, int index, nint value);

    [LibraryImport("user32.dll", EntryPoint = "CallWindowProcW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint CallWindowProc(nint previous, nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReleaseCapture();

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint SendMessage(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessage(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial short GetAsyncKeyState(int key);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nuint SetTimer(nint window, nint id, uint milliseconds, nint callback);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool KillTimer(nint window, nint id);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint GetQueueStatus(uint flags);

    [LibraryImport("dwmapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int DwmSetWindowAttribute(nint window, int attribute, void* value, int size);
}
