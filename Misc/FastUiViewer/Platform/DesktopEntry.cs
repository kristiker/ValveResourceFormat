using System.ComponentModel;
using System.Diagnostics;
using System.Security;

namespace FastUi;

/// <summary>
/// Registers the app on a Linux desktop for the current user: its entry in the app menu, its icon, the type of .vpk
/// files and the vpk: link handler. The executable stays where it is.
/// </summary>
internal static class DesktopEntry
{
    private const string MimeType = "application/x-valve-pak";

    /// <summary>Folder of the user's desktop entries, icons and file types.</summary>
    private static string DataFolder => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);

    /// <summary>Writes the files and has the desktop read them, which takes too long for the UI thread.</summary>
    public static void Install(string appId)
    {
        var entryName = appId + ".desktop";

        // Quoted, with the characters escaped that a desktop entry reads itself; a percent sign starts a field
        var executable = Environment.ProcessPath!
            .Replace(@"\", @"\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\\\"", StringComparison.Ordinal)
            .Replace("$", @"\\$", StringComparison.Ordinal)
            .Replace("`", @"\\`", StringComparison.Ordinal)
            .Replace("%", "%%", StringComparison.Ordinal);

        Write(Path.Join(DataFolder, "applications", entryName), $"""
            [Desktop Entry]
            Type=Application
            Name=Source 2 Viewer
            Comment=View the files of Source 2 games
            Exec="{executable}" %u
            Icon={appId}
            Terminal=false
            Categories=Development;Graphics;
            MimeType={MimeType};x-scheme-handler/vpk;
            StartupWMClass={appId}

            """);

        Write(Path.Join(DataFolder, "mime", "packages", appId + ".xml"), $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <mime-info xmlns="http://www.freedesktop.org/standards/shared-mime-info">
              <mime-type type="{SecurityElement.Escape(MimeType)}">
                <comment>Valve Pak</comment>
                <glob pattern="*.vpk"/>
              </mime-type>
            </mime-info>

            """);

        using (var icon = typeof(DesktopEntry).Assembly.GetManifestResourceStream("Icons/Logo.svg")!)
        using (var reader = new StreamReader(icon))
        {
            Write(Path.Join(DataFolder, "icons", "hicolor", "scalable", "apps", appId + ".svg"), reader.ReadToEnd());
        }

        Run("update-mime-database", Path.Join(DataFolder, "mime"));
        Run("update-desktop-database", Path.Join(DataFolder, "applications"));
        Run("xdg-mime", "default", entryName, MimeType);
        Run("xdg-mime", "default", entryName, "x-scheme-handler/vpk");
    }

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text.ReplaceLineEndings("\n"));
    }

    /// <summary>Runs a desktop tool, which desktops that read the files themselves may not have.</summary>
    private static void Run(string tool, params string[] arguments)
    {
        try
        {
            using var process = Process.Start(tool, arguments);
            process.WaitForExit();
        }
        catch (Win32Exception e)
        {
            Log.Warn(nameof(DesktopEntry), $"Failed to run {tool}: {e.Message}");
        }
    }
}
