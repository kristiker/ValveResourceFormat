using System.Runtime.InteropServices;
using OpenTK.Windowing.GraphicsLibraryFramework;

namespace FastUi;

/// <summary>Windows integration of the borderless window: system frame behavior, DWM corners, touch input and gestures.</summary>
internal static unsafe partial class AppHost
{
    private const int StyleIndex = -16;
    private const int WindowProcIndex = -4;
    private const uint CaptionStyle = 0x00C00000;
    private const uint ResizeFrameStyle = 0x00040000;
    private const uint MaximizeBoxStyle = 0x00010000;
    private const uint SystemFrameStyles = CaptionStyle | ResizeFrameStyle | MaximizeBoxStyle;

    /// <summary>
    /// Window procedure GLFW gives all its windows, which <see cref="FrameWindowProc"/> and <see cref="ChildWindowProc"/>
    /// forward to, or 0 before a window is subclassed.
    /// </summary>
    private static nint GlfwWindowProc;

    /// <summary>Border color last given to the window, as a COLORREF, or <see cref="uint.MaxValue"/> before the first.</summary>
    private static uint AppliedBorderColor = uint.MaxValue;

    /// <summary>
    /// Gives a borderless window the caption and resize frame styles, with no visible frame, so Windows animates
    /// minimize, maximize and restore and snaps the window when <see cref="MoveWithSystem"/> drags it.
    /// </summary>
    private static void AdoptSystemFrame()
    {
        if (!OperatingSystem.IsWindows() || !App.CustomTitleBar)
        {
            return;
        }

        var window = GLFW.GetWin32Window(MainWindow);
        GlfwWindowProc = SetWindowLongPtr(window, WindowProcIndex, (nint)(delegate* unmanaged<nint, uint, nint, nint, nint>)&FrameWindowProc);

        var style = (uint)GetWindowLongPtr(window, StyleIndex);
        _ = SetWindowLongPtr(window, StyleIndex, (nint)(style | SystemFrameStyles));
        _ = SetWindowPos(window, 0, 0, 0, 0, 0, FrameChangedNoSizeMove);
        EnableTouchGestures(window);
    }

    private const uint ZoomGesture = 3;
    private const uint PanGesture = 4;
    private const uint RotateGesture = 5;
    private const uint PointerUpdate = 0x0245;
    private const uint PointerDown = 0x0246;
    private const uint PointerUp = 0x0247;

    /// <summary>Touch contacts held on the window by pointer id, in client pixels; the first two make a pinch.</summary>
    private static readonly Dictionary<uint, Vector2> TouchContacts = [];

    /// <summary>Point between the two pinching fingers and their distance at the last pointer message, 0 between pinches.</summary>
    private static Vector2 LastPinchCenter;
    private static float LastPinchDistance;

    /// <summary>Leaves one finger to arrive as the mouse, which a single-finger pan gesture would take over.</summary>
    private static void EnableTouchGestures(nint window)
    {
        const uint Want = 1;
        const uint SingleFingerPanAndInertia = 0x02 | 0x04 | 0x08 | 0x10;

        var configs = stackalloc GestureConfig[2];
        configs[0] = new GestureConfig { Id = ZoomGesture, Want = Want };
        configs[1] = new GestureConfig { Id = PanGesture, Want = Want, Block = SingleFingerPanAndInertia };
        _ = SetGestureConfig(window, 0, 2, configs, (uint)sizeof(GestureConfig));
    }

    /// <summary>
    /// Takes the pinch, pan and rotate gestures Windows recognizes, which arrive only after a delay and would otherwise
    /// turn into wheel and scroll input; <see cref="TrackTouch"/> reads the fingers instead.
    /// </summary>
    private static bool SwallowGesture(nint gesture)
    {
        var info = new GestureInfo { Size = (uint)sizeof(GestureInfo) };

        if (!GetGestureInfo(gesture, &info) || info.Id is not (ZoomGesture or PanGesture or RotateGesture))
        {
            return false;
        }

        _ = CloseGestureInfoHandle(gesture);
        return true;
    }

    /// <summary>Follows touch contacts from pointer messages, adding the travel and spread of two fingers to the input.</summary>
    private static void TrackTouch(nint window, uint message, nint wParam, nint lParam)
    {
        const uint TouchPointer = 2;

        var id = (uint)(wParam & 0xFFFF);

        if (!GetPointerType(id, out var type) || type != TouchPointer)
        {
            return;
        }

        var point = new Point { X = (short)(lParam & 0xFFFF), Y = (short)((lParam >> 16) & 0xFFFF) };
        _ = ScreenToClient(window, &point);

        if (message == PointerUp)
        {
            TouchContacts.Remove(id);
        }
        else
        {
            TouchContacts[id] = new Vector2(point.X, point.Y);
        }

        var input = Ui.Input;
        InputArrived = true;

        if (TouchContacts.Count < 2)
        {
            input.GestureActive = false;
            LastPinchDistance = 0;
            return;
        }

        Vector2 first = default;
        Vector2 second = default;
        var index = 0;

        foreach (var contact in TouchContacts.Values)
        {
            if (index == 0)
            {
                first = contact;
            }
            else if (index == 1)
            {
                second = contact;
            }

            index++;
        }

        var center = (first + second) / 2;
        var distance = Vector2.Distance(first, second);

        // A finger landing or lifting moves the pair, which is no pinch
        if (message == PointerUpdate && LastPinchDistance > 0 && distance > 0)
        {
            input.GesturePan += center - LastPinchCenter;
            input.GestureZoom *= distance / LastPinchDistance;
        }

        input.GestureActive = true;
        input.GestureCenter = center;
        LastPinchCenter = center;
        LastPinchDistance = distance;
    }

    /// <summary>Gives the window the icon embedded in the exe, which GLFW leaves as the system default for the taskbar.</summary>
    private static void UseExeIcon(Window* glfwWindow)
    {
        const uint SetIconMessage = 0x0080;
        const nint SmallIcon = 0;
        const nint LargeIcon = 1;

        if (!OperatingSystem.IsWindows() || Environment.ProcessPath is not { } exe)
        {
            return;
        }

        nint large;
        nint small;

        if (ExtractIconEx(exe, 0, &large, &small, 1) == 0)
        {
            return;
        }

        var window = GLFW.GetWin32Window(glfwWindow);
        _ = SendMessage(window, SetIconMessage, LargeIcon, large);
        _ = SendMessage(window, SetIconMessage, SmallIcon, small);
    }

    [UnmanagedCallersOnly]
    private static nint FrameWindowProc(nint window, uint message, nint wParam, nint lParam)
    {
        const uint StyleChanging = 0x007C;
        const uint NonClientCalcSize = 0x0083;
        const uint Gesture = 0x0119;
        const uint QuerySystemGestureStatus = 0x02CC;
        const nint NoPressAndHoldOrFlicks = 0x01 | 0x08 | 0x10 | 0x100 | 0x10000;

        if (HandleSizeMove(window, message, wParam, lParam, out var handled))
        {
            return handled;
        }

        switch (message)
        {
            // Pointer messages go on to the default handling, which still turns one finger into the mouse
            case PointerUpdate or PointerDown or PointerUp:
                TrackTouch(window, message, wParam, lParam);
                break;

            case Gesture when SwallowGesture(lParam):
                return 0;

            // A resting finger would otherwise wait for press and hold, and a quick swipe would flick
            case QuerySystemGestureStatus:
                return NoPressAndHoldOrFlicks;

            // GLFW rewrites the style when leaving fullscreen, which would drop the frame styles again
            case StyleChanging when wParam == StyleIndex:
                ((StyleChange*)lParam)->New |= SystemFrameStyles;
                break;

            // The whole window is client area, so the frame the styles bring is never drawn
            case NonClientCalcSize when wParam != 0:
                if (IsZoomed(window))
                {
                    FitToWorkArea(window, (Rect*)lParam);
                }

                return 0;
        }

        return CallWindowProc(GlfwWindowProc, window, message, wParam, lParam);
    }

    /// <summary>Window procedure of child windows, which keeps frames running while Windows moves them.</summary>
    [UnmanagedCallersOnly]
    private static nint ChildWindowProc(nint window, uint message, nint wParam, nint lParam)
    {
        if (HandleSizeMove(window, message, wParam, lParam, out var handled))
        {
            return handled;
        }

        return CallWindowProc(GlfwWindowProc, window, message, wParam, lParam);
    }

    /// <summary>Subclasses a child window with <see cref="ChildWindowProc"/>.</summary>
    private static void AdoptSizeMoveFrames(nint window)
        => GlfwWindowProc = SetWindowLongPtr(window, WindowProcIndex, (nint)(delegate* unmanaged<nint, uint, nint, nint, nint>)&ChildWindowProc);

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
        SizeMoveWindow = window;
        SizeMoveDepth++;
        _ = SetTimer(window, SizeMoveTimer, 1, 0);
        PostSizeMoveFrame(window);

        var result = CallWindowProc(GlfwWindowProc, window, message, wParam, lParam);

        _ = KillTimer(window, SizeMoveTimer);
        SizeMoveDepth--;
        return result;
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
        RunWindowFrames();

        if (PresentCount != presented && (GetQueueStatus(AnyInput) >> 16) == 0)
        {
            PostSizeMoveFrame(window);
        }
    }

    /// <summary>Clips a maximized window to its monitor's work area, which Windows overhangs by the frame thickness.</summary>
    private static void FitToWorkArea(nint window, Rect* rect)
    {
        const uint DefaultToNearest = 2;

        var info = new MonitorInfo { Size = sizeof(MonitorInfo) };
        if (!GetMonitorInfo(MonitorFromWindow(window, DefaultToNearest), &info))
        {
            return;
        }

        rect->Left = Math.Max(rect->Left, info.Work.Left);
        rect->Top = Math.Max(rect->Top, info.Work.Top);
        rect->Right = Math.Min(rect->Right, info.Work.Right);
        rect->Bottom = Math.Min(rect->Bottom, info.Work.Bottom);
    }

    /// <summary>Timer id that runs frames during the move and size loop.</summary>
    private const nint SizeMoveTimer = 1;

    /// <summary>Whether a title bar drag waits for <see cref="RunSystemMove"/>.</summary>
    private static bool SystemMovePending;

    /// <summary>Whether the system can move the window, snapping it to screen edges and restoring it from maximized.</summary>
    private static bool HasSystemMove => OperatingSystem.IsWindows() && App.CustomTitleBar;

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

        var window = GLFW.GetWin32Window(MainWindow);
        _ = ReleaseCapture();
        _ = SendMessage(window, NonClientLeftDown, CaptionHit, 0);

        // The move loop takes the button release, so post one for GLFW and the UI to see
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

        var window = GLFW.GetWin32Window(MainWindow);

        if (AppliedBorderColor == uint.MaxValue)
        {
            var corners = RoundCorners;
            _ = DwmSetWindowAttribute(window, CornerPreferenceAttribute, &corners, sizeof(int));
        }

        _ = DwmSetWindowAttribute(window, BorderColorAttribute, &color, sizeof(uint));
        AppliedBorderColor = color;
    }

    /// <summary>Whether the mouse message being handled was synthesized from a touch or pen contact.</summary>
    private static bool IsTouchMessage()
    {
        const uint SignatureMask = 0xFFFFFF00;
        const uint TouchOrPenSignature = 0xFF515700;

        return OperatingSystem.IsWindows() && ((uint)GetMessageExtraInfo() & SignatureMask) == TouchOrPenSignature;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StyleChange
    {
        public uint Old;
        public uint New;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GestureConfig
    {
        public uint Id;
        public uint Want;
        public uint Block;
    }

    /// <summary>GESTUREINFO, with the location in screen pixels.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct GestureInfo
    {
        public uint Size;
        public uint Flags;
        public uint Id;
        public nint Target;
        public short X;
        public short Y;
        public uint Instance;
        public uint Sequence;
        public ulong Arguments;
        public uint ExtraArgumentsSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
    }

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GetWindowLongPtr(nint window, int index);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint SetWindowLongPtr(nint window, int index, nint value);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "CallWindowProcW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint CallWindowProc(nint previous, nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsZoomed(nint window);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint MonitorFromWindow(nint window, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(nint monitor, MonitorInfo* info);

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
    private static partial nint GetMessageExtraInfo();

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

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetGestureConfig(nint window, uint reserved, uint count, GestureConfig* configs, uint size);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetGestureInfo(nint gesture, GestureInfo* info);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseGestureInfoHandle(nint gesture);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ScreenToClient(nint window, Point* point);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetPointerType(uint pointerId, out uint type);

    [LibraryImport("shell32.dll", EntryPoint = "ExtractIconExW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint ExtractIconEx(string file, int index, nint* large, nint* small, uint count);

    [LibraryImport("dwmapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int DwmSetWindowAttribute(nint window, int attribute, void* value, int size);
}
