using System.Runtime.InteropServices;

namespace FastUi;

/// <summary>
/// Source 2 Viewer's window menu: Website, Settings and About after the standard commands, opened from the title bar
/// logo, Alt+Space or the taskbar button.
/// </summary>
internal static unsafe partial class SystemMenu
{
    public const int Website = 0x1000;
    public const int Settings = 0x1010;
    public const int About = 0x1020;

    /// <summary>System command of Alt pressed with another key.</summary>
    private const int KeyMenu = 0xF100;

    private const uint WM_SYSCOMMAND = 0x0112;
    private const uint MF_STRING = 0x0000;
    private const uint MF_SEPARATOR = 0x0800;
    private const uint TPM_RETURNCMD = 0x0100;
    private const int GWLP_WNDPROC = -4;

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GetSystemMenu(nint window, [MarshalAs(UnmanagedType.Bool)] bool revert);

    [LibraryImport("user32.dll", EntryPoint = "AppendMenuW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AppendMenu(nint menu, uint flags, nint id, string? text);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint window, nint rect);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint SendMessage(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ClientToScreen(nint window, Point* point);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint SetWindowLongPtr(nint window, int index, nint value);

    [LibraryImport("user32.dll", EntryPoint = "CallWindowProcW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint CallWindowProc(nint previous, nint window, uint message, nint wParam, nint lParam);

    // The window procedure the menu commands are taken from before it, and where they go
    private static nint PreviousWindowProc;
    private static Action<int>? Command;

    /// <summary>Adds the items to the window menu and calls <paramref name="command"/> with the id of one picked.</summary>
    public static void Install(nint window, Action<int> command)
    {
        if (!OperatingSystem.IsWindows() || PreviousWindowProc != 0)
        {
            return;
        }

        var menu = GetSystemMenu(window, false);
        AppendMenu(menu, MF_SEPARATOR, 0, null);
        AppendMenu(menu, MF_STRING, Website, "Website");
        AppendMenu(menu, MF_STRING, Settings, "Settings");
        AppendMenu(menu, MF_STRING, About, "About");

        Command = command;
        delegate* unmanaged<nint, uint, nint, nint, nint> windowProc = &WindowProc;
        PreviousWindowProc = SetWindowLongPtr(window, GWLP_WNDPROC, (nint)windowProc);
    }

    /// <summary>Opens the window menu below a point of the window's client area, in framebuffer pixels. Never call it while a frame builds.</summary>
    public static void Open(nint window, float x, float y)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var point = new Point { X = (int)x, Y = (int)y };
        ClientToScreen(window, &point);

        AppHost.BeginSystemLoop(window);
        var picked = TrackPopupMenu(GetSystemMenu(window, false), TPM_RETURNCMD, point.X, point.Y, 0, window, 0);
        AppHost.EndSystemLoop(window);

        if (picked != 0)
        {
            SendMessage(window, WM_SYSCOMMAND, picked, 0);
        }
    }

    [UnmanagedCallersOnly]
    private static nint WindowProc(nint window, uint message, nint wParam, nint lParam)
    {
        if (message == WM_SYSCOMMAND)
        {
            // The low four bits of a system command are used by Windows
            var command = (int)wParam & 0xFFF0;

            if (command is Website or Settings or About)
            {
                Command?.Invoke(command);
                return 0;
            }

            // SDL blocks every menu key, so Alt+Space opens the menu here
            if (command == KeyMenu && lParam == ' ')
            {
                Open(window, 0, 0);
                return 0;
            }
        }

        return CallWindowProc(PreviousWindowProc, window, message, wParam, lParam);
    }
}
