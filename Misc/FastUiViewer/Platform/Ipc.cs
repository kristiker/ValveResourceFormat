using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using ValveResourceFormat.IO;

namespace FastUi;

/// <summary>
/// Source 2 Viewer's single instance: a second launch with files hands them to the running app through a named pipe of
/// the user, and exits.
/// </summary>
internal static partial class Ipc
{
    /// <summary>Name of the pipe on Windows, or the path of a socket elsewhere, both of the current user.</summary>
    private static readonly string PipeName = CreatePipeName();

    /// <summary>Reply of the running app once it took the files.</summary>
    private const byte Accepted = 1;

    /// <summary>Milliseconds a launch waits for a running app that is busy with another launch.</summary>
    private const int BusyTimeout = 500;

    private static string CreatePipeName()
    {
        var name = "FastUiViewer_" + Environment.UserName;

        if (OperatingSystem.IsWindows())
        {
            return name;
        }

        return Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") ?? Path.GetTempPath(), name);
    }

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
        // The working folder of the running app may differ, so files are sent as full paths
        var paths = new string[args.Length];

        for (var i = 0; i < args.Length; i++)
        {
            paths[i] = !VpkLink.IsVpkLink(args[i]) && File.Exists(args[i]) ? Path.GetFullPath(args[i]) : args[i];
        }

        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            Connect(pipe);

            if (OperatingSystem.IsWindows())
            {
                // Windows only lets the running app take the foreground when this process allows it
                const uint AnyProcess = uint.MaxValue;
                AllowSetForegroundWindow(AnyProcess);
            }

            using var writer = new BinaryWriter(pipe, Encoding.UTF8);
            writer.Write(string.Join('\0', paths));
            writer.Flush();
            return pipe.ReadByte() == Accepted;
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Connects at once, or after a wait when the running app is busy, throwing when none runs.</summary>
    private static void Connect(NamedPipeClientStream pipe)
    {
        try
        {
            pipe.Connect(0);
        }
        catch (TimeoutException) when (OperatingSystem.IsWindows() && Directory.GetFiles(@"\\.\pipe\", PipeName).Length > 0)
        {
            pipe.Connect(BusyTimeout);
        }
    }

    /// <summary>Whether another window listens. Only asked off Windows, where a second listener would take over the socket.</summary>
    private static bool IsTaken()
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            pipe.Connect(0);
            return true;
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Takes files from later launches, handing them to <paramref name="received"/> on another thread.</summary>
    public static void Listen(Action<string[]> received)
    {
        var thread = new Thread(() =>
        {
            if (!OperatingSystem.IsWindows() && IsTaken())
            {
                return;
            }

            try
            {
                using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);

                while (true)
                {
                    pipe.WaitForConnection();
                    Receive(pipe, received);
                    pipe.Disconnect();
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or SocketException)
            {
                // Another window already listens, so later launches go to that one
            }
        })
        {
            IsBackground = true,
            Name = "Ipc",
        };
        thread.Start();
    }

    private static void Receive(NamedPipeServerStream pipe, Action<string[]> received)
    {
        try
        {
            using var reader = new BinaryReader(pipe, Encoding.UTF8, leaveOpen: true);
            var paths = reader.ReadString().Split('\0', StringSplitOptions.RemoveEmptyEntries);

            if (paths.Length > 0)
            {
                received(paths);
            }

            pipe.WriteByte(Accepted);
            pipe.Flush();
        }
        catch (IOException)
        {
            // The launch went away before it sent everything
        }
    }

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(uint processId);
}
