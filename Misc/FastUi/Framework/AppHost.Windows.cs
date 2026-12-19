using System.Runtime.InteropServices;
using OpenTK.Windowing.GraphicsLibraryFramework;

namespace FastUi;

/// <summary>Windows integration of the borderless window: system frame behavior, DWM corners and touch input.</summary>
internal static unsafe partial class AppHost
{
    private const int StyleIndex = -16;
    private const int WindowProcIndex = -4;
    private const uint CaptionStyle = 0x00C00000;
    private const uint ResizeFrameStyle = 0x00040000;
    private const uint MaximizeBoxStyle = 0x00010000;
    private const uint SystemFrameStyles = CaptionStyle | ResizeFrameStyle | MaximizeBoxStyle;

    /// <summary>Window procedure of GLFW that <see cref="FrameWindowProc"/> forwards to, or 0 before the window is subclassed.</summary>
    private static nint GlfwWindowProc;

    /// <summary>Border color last given to the window, as a COLORREF, or <see cref="uint.MaxValue"/> before the first.</summary>
    private static uint AppliedBorderColor = uint.MaxValue;

    /// <summary>
    /// Gives a borderless window the caption and resize frame styles, with no visible frame, so Windows animates
    /// minimize, maximize and restore and snaps the window when <see cref="MoveWithSystem"/> drags it.
    /// </summary>
    private static void AdoptSystemFrame()
    {
        const uint FrameChanged = 0x0020;
        const uint NoSizeMoveZOrderActivate = 0x0001 | 0x0002 | 0x0004 | 0x0010;

        if (!OperatingSystem.IsWindows() || !App.CustomTitleBar)
        {
            return;
        }

        var window = GLFW.GetWin32Window(MainWindow);
        GlfwWindowProc = SetWindowLongPtr(window, WindowProcIndex, (nint)(delegate* unmanaged<nint, uint, nint, nint, nint>)&FrameWindowProc);

        var style = (uint)GetWindowLongPtr(window, StyleIndex);
        _ = SetWindowLongPtr(window, StyleIndex, (nint)(style | SystemFrameStyles));
        _ = SetWindowPos(window, 0, 0, 0, 0, 0, FrameChanged | NoSizeMoveZOrderActivate);
    }

    /// <summary>Gives the window the icon embedded in the exe, which GLFW leaves as the system default for the taskbar.</summary>
    private static void UseExeIcon()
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

        var window = GLFW.GetWin32Window(MainWindow);
        _ = SendMessage(window, SetIconMessage, LargeIcon, large);
        _ = SendMessage(window, SetIconMessage, SmallIcon, small);
    }

    [UnmanagedCallersOnly]
    private static nint FrameWindowProc(nint window, uint message, nint wParam, nint lParam)
    {
        const uint StyleChanging = 0x007C;
        const uint NonClientCalcSize = 0x0083;

        switch (message)
        {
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

    /// <summary>Whether a title bar drag waits for <see cref="RunSystemMove"/>.</summary>
    private static bool SystemMovePending;

    /// <summary>Whether the system can move the window, snapping it to screen edges and restoring it from maximized.</summary>
    private static bool HasSystemMove => GlfwWindowProc != 0;

    /// <summary>
    /// Hands a requested title bar drag to the system move loop, outside a frame since the loop draws frames through the
    /// refresh callback. Blocks until the button is released.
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

    [LibraryImport("shell32.dll", EntryPoint = "ExtractIconExW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint ExtractIconEx(string file, int index, nint* large, nint* small, uint count);

    [LibraryImport("dwmapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int DwmSetWindowAttribute(nint window, int attribute, void* value, int size);
}
