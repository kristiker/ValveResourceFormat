using System.ComponentModel;
using System.Diagnostics;
using System.Threading.Tasks;
using SDL;

namespace FastUi;

/// <summary>Opens links, files and folders with the apps the system associates with them. Call from the main thread.</summary>
internal static class Shell
{
    public static void OpenUrl(string url)
    {
        if (!SDL3.SDL_OpenURL(url))
        {
            var hint = OperatingSystem.IsLinux() ? " (it needs xdg-utils)" : string.Empty;
            Log.Error(nameof(Shell), $"Failed to open {url}{hint}: {SDL3.SDL_GetError()}");
        }
    }

    /// <summary>Opens a file with its default app, or a folder in the file manager.</summary>
    public static void OpenPath(string path)
    {
        path = Path.GetFullPath(path);
        OpenUrl(OperatingSystem.IsWindows() ? path : new Uri(path).AbsoluteUri);
    }

    /// <summary>Selects a file in the file manager, or opens its folder when the file manager cannot.</summary>
    public static void Reveal(string path)
    {
        path = Path.GetFullPath(path);

        if (OperatingSystem.IsWindows())
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\""))?.Dispose();
            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            Process.Start("open", ["-R", path]).Dispose();
            return;
        }

        Task.Run(() =>
        {
            if (!ShowInFileManager(path))
            {
                AppHost.Post(() => OpenPath(Path.GetDirectoryName(path)!));
            }
        });
    }

    /// <summary>Asks the desktop's file manager over D-Bus to select a file; returns whether one answered.</summary>
    private static bool ShowInFileManager(string path)
    {
        // Commas separate the items of a dbus-send array
        var uri = new Uri(path).AbsoluteUri.Replace(",", "%2C", StringComparison.Ordinal);

        var start = new ProcessStartInfo("dbus-send",
        [
            "--session",
            "--print-reply",
            "--dest=org.freedesktop.FileManager1",
            "/org/freedesktop/FileManager1",
            "org.freedesktop.FileManager1.ShowItems",
            "array:string:" + uri,
            "string:",
        ])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        try
        {
            using var process = Process.Start(start)!;
            process.WaitForExit();
            return process.ExitCode == 0;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }
}
