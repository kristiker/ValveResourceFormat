using System.Runtime.InteropServices;
using System.Text;
using ValveResourceFormat.IO;

namespace FastUi;

/// <summary>
/// Source 2 Viewer's single instance: a second launch with files hands them to the running app through a hidden
/// message-only window, and exits.
/// </summary>
internal static unsafe partial class Ipc
{
    private const string WindowTitle = "FastUiViewer_IPC";
    private const string ClassName = "FastUiViewer_IPC_Window";
    private const uint WM_COPYDATA = 0x004A;
    private const uint SMTO_ABORTIFHUNG = 0x0002;

    // Parent of message-only windows
    private static readonly nint HWND_MESSAGE = -3;

    [StructLayout(LayoutKind.Sequential)]
    private struct CopyDataStruct
    {
        public nint Data;
        public uint Size;
        public nint Pointer;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Size;
        public uint Style;
        public delegate* unmanaged<nint, uint, nint, nint, nint> WindowProc;
        public int ClassExtra;
        public int WindowExtra;
        public nint Instance;
        public nint Icon;
        public nint Cursor;
        public nint Background;
        public char* MenuName;
        public char* ClassName;
        public nint SmallIcon;
    }

    [LibraryImport("user32.dll", EntryPoint = "FindWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint FindWindowEx(nint parent, nint childAfter, string? className, string windowName);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint GetWindowThreadProcessId(nint window, out uint processId);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(uint processId);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint SendMessageTimeout(nint window, uint message, nint wParam, nint lParam, uint flags, uint timeout, out nint result);

    [LibraryImport("user32.dll", EntryPoint = "RegisterClassExW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial ushort RegisterClassEx(WindowClass* windowClass);

    [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint CreateWindowEx(uint exStyle, string className, string windowName, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [LibraryImport("user32.dll", EntryPoint = "DefWindowProcW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint DefWindowProc(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GetModuleHandle(string? moduleName);

    // Called on the UI thread while the sending process waits, so it only queues the files
    private static Action<string[]>? Received;

    /// <summary>Whether the arguments only name files to open, which a running app can take over.</summary>
    public static bool AreForwardable(string[] args)
    {
        if (args.Length == 0)
        {
            return false;
        }

        foreach (var arg in args)
        {
            if (arg.StartsWith('-') || arg == "validate_shaders")
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Sends the files to a running app; false when none runs or it did not answer.</summary>
    public static bool TryForwardToExistingInstance(string[] args)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        var window = FindWindowEx(HWND_MESSAGE, 0, null, WindowTitle);

        if (window == 0 || GetWindowThreadProcessId(window, out var processId) == 0)
        {
            return false;
        }

        // Windows only lets the running app take the foreground when this process allows it
        AllowSetForegroundWindow(processId);

        // The working folder of the running app may differ, so files are sent as full paths
        var paths = new string[args.Length];

        for (var i = 0; i < args.Length; i++)
        {
            paths[i] = !VpkLink.IsVpkLink(args[i]) && File.Exists(args[i]) ? Path.GetFullPath(args[i]) : args[i];
        }

        var bytes = Encoding.UTF8.GetBytes(string.Join('\0', paths));

        fixed (byte* pointer = bytes)
        {
            var data = new CopyDataStruct { Size = (uint)bytes.Length, Pointer = (nint)pointer };
            return SendMessageTimeout(window, WM_COPYDATA, 0, (nint)(&data), SMTO_ABORTIFHUNG, 1000, out _) != 0;
        }
    }

    /// <summary>Creates the window that receives files from later launches, on the thread that pumps window messages.</summary>
    public static void Listen(Action<string[]> received)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Received = received;
        var instance = GetModuleHandle(null);

        fixed (char* className = ClassName)
        {
            var windowClass = new WindowClass
            {
                Size = (uint)sizeof(WindowClass),
                WindowProc = &WindowProc,
                Instance = instance,
                ClassName = className,
            };

            if (RegisterClassEx(&windowClass) == 0)
            {
                return;
            }
        }

        CreateWindowEx(0, ClassName, WindowTitle, 0, 0, 0, 0, 0, HWND_MESSAGE, 0, instance, 0);
    }

    [UnmanagedCallersOnly]
    private static nint WindowProc(nint window, uint message, nint wParam, nint lParam)
    {
        if (message != WM_COPYDATA)
        {
            return DefWindowProc(window, message, wParam, lParam);
        }

        var data = (CopyDataStruct*)lParam;
        var text = Marshal.PtrToStringUTF8(data->Pointer, (int)data->Size);
        var args = text.Split('\0', StringSplitOptions.RemoveEmptyEntries);

        if (args.Length > 0)
        {
            Received?.Invoke(args);
        }

        return 1;
    }
}
