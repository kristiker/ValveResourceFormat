using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace FastUi;

/// <summary>
/// Installs the app for the current user, as Source 2 Viewer's installer does: copies it and its libraries next to the settings, adds a
/// Start menu shortcut, the .vpk file association, the vpk: link handler and an uninstall entry, and removes them again.
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class AppInstaller
{
    /// <summary>Starts the app as an uninstaller.</summary>
    public const string UninstallArgument = "--uninstall";

    private const string Extension = ".vpk";
    private const string ProgId = $"VRF.FastUiViewer{Extension}";
    private const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\FastUiViewer";
    private const string Publisher = "ValveResourceFormat Contributors";
    private const int CLSCTX_INPROC_SERVER = 1;
    private const int SHCNE_ASSOCCHANGED = 0x08000000;
    private const int SHCNF_FLUSH = 0x1000;

    private static readonly Guid ShellLinkClass = new("00021401-0000-0000-C000-000000000046");
    private static readonly Guid ShellLinkInterface = new("000214F9-0000-0000-C000-000000000046");
    private static readonly Guid PersistFileInterface = new("0000010B-0000-0000-C000-000000000046");

    /// <summary>Executable an install puts in the settings folder.</summary>
    public static string InstallPath { get; } = Path.Join(AppSettings.Folder, "FastUiViewer.exe");

    /// <summary>Whether the running executable is the installed copy.</summary>
    public static bool IsInstalledCopy => string.Equals(Environment.ProcessPath, InstallPath, StringComparison.OrdinalIgnoreCase);

    private static string ShortcutPath => Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "FastUiViewer.lnk");

    // A native AOT build has only native libraries next to it, while a debug build runs from its managed assembly next to it
    private static bool IsSingleFile => !File.Exists(Path.ChangeExtension(Environment.ProcessPath, ".dll"));

    [LibraryImport("ole32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static unsafe partial int CoCreateInstance(Guid* classId, nint outer, int context, Guid* interfaceId, void** instance);

    [LibraryImport("shell32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial void SHChangeNotify(int eventId, int flags, nint item1, nint item2);

    /// <summary>
    /// Registers the app, and installs it unless it is the installed copy or a build that cannot be copied.
    /// </summary>
    /// <returns>Whether the running executable was copied to <see cref="InstallPath"/>.</returns>
    public static bool Install()
    {
        var exePath = Environment.ProcessPath!;

        if (IsInstalledCopy)
        {
            Register(exePath);
            WriteUninstallEntry();
            return false;
        }

        if (!IsSingleFile)
        {
            Register(exePath);
            return false;
        }

        Directory.CreateDirectory(AppSettings.Folder);
        File.Copy(exePath, InstallPath, overwrite: true);

        foreach (var library in Directory.GetFiles(AppContext.BaseDirectory, "*.dll"))
        {
            File.Copy(library, Path.Join(AppSettings.Folder, Path.GetFileName(library)), overwrite: true);
        }

        CreateShortcut();
        Register(InstallPath);
        WriteUninstallEntry();

        return true;
    }

    /// <summary>Removes what <see cref="Install"/> added; the installed copy also deletes its folder, settings included.</summary>
    public static void Uninstall()
    {
        Unregister();

        if (!IsInstalledCopy)
        {
            return;
        }

        File.Delete(ShortcutPath);
        Registry.CurrentUser.DeleteSubKey(UninstallKeyPath, throwOnMissingSubKey: false);

        // The running executable cannot be deleted but can be moved out of the folder
        var tempPath = Path.GetTempPath();
        Directory.SetCurrentDirectory(tempPath);
        File.Move(InstallPath, Path.Join(tempPath, Path.GetRandomFileName()));
        Directory.Delete(AppSettings.Folder, recursive: true);
    }

    private static void Register(string exePath)
    {
        using (var openWith = Registry.CurrentUser.CreateSubKey(@$"Software\Classes\{Extension}\OpenWithProgids"))
        {
            openWith.SetValue(ProgId, Array.Empty<byte>(), RegistryValueKind.None);
        }

        using (var progId = Registry.CurrentUser.CreateSubKey(@$"Software\Classes\{ProgId}"))
        {
            progId.SetValue(null, "Valve Pak File");

            using var command = progId.CreateSubKey(@"shell\open\command");
            command.SetValue(null, $"\"{exePath}\" \"%1\"");

            using var icon = progId.CreateSubKey("DefaultIcon");
            icon.SetValue(null, $"\"{exePath}\",0");
        }

        using (var protocol = Registry.CurrentUser.CreateSubKey(@"Software\Classes\vpk"))
        {
            protocol.SetValue(string.Empty, "URL:Valve Pak protocol");
            protocol.SetValue("URL Protocol", string.Empty);

            using var command = protocol.CreateSubKey(@"shell\open\command");
            command.SetValue(null, $"\"{exePath}\" \"%1\"");
        }

        SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_FLUSH, 0, 0);
    }

    private static void Unregister()
    {
        Registry.CurrentUser.DeleteSubKeyTree(@$"Software\Classes\{ProgId}", throwOnMissingSubKey: false);

        // The vpk: links are only removed when they still open this app
        using (var command = Registry.CurrentUser.OpenSubKey(@"Software\Classes\vpk\shell\open\command"))
        {
            if (command?.GetValue(null) is string value && value.Contains(Path.GetFileName(Environment.ProcessPath!), StringComparison.OrdinalIgnoreCase))
            {
                Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\vpk", throwOnMissingSubKey: false);
            }
        }

        using (var openWith = Registry.CurrentUser.OpenSubKey(@$"Software\Classes\{Extension}\OpenWithProgids", writable: true))
        {
            openWith?.DeleteValue(ProgId, throwOnMissingValue: false);
        }

        SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_FLUSH, 0, 0);
    }

    /// <summary>Saves a Start menu shortcut to the installed copy, through the IShellLinkW and IPersistFile function tables.</summary>
    private static unsafe void CreateShortcut()
    {
        void** link = null;
        void** persist = null;
        var classId = ShellLinkClass;
        var interfaceId = ShellLinkInterface;
        var persistId = PersistFileInterface;

        if (CoCreateInstance(&classId, 0, CLSCTX_INPROC_SERVER, &interfaceId, (void**)&link) < 0)
        {
            return;
        }

        try
        {
            var vtable = (void**)*link;

            // IShellLinkW.SetDescription and SetPath, after IUnknown's three methods
            fixed (char* description = "FastUiViewer")
            fixed (char* path = InstallPath)
            {
                ((delegate* unmanaged[Stdcall]<void*, char*, int>)vtable[7])(link, description);
                ((delegate* unmanaged[Stdcall]<void*, char*, int>)vtable[20])(link, path);
            }

            if (((delegate* unmanaged[Stdcall]<void*, Guid*, void***, int>)vtable[0])(link, &persistId, &persist) < 0)
            {
                return;
            }

            // IPersistFile.Save, after IUnknown and IPersist.GetClassID, IsDirty and Load
            fixed (char* shortcut = ShortcutPath)
            {
                ((delegate* unmanaged[Stdcall]<void*, char*, int, int>)((void**)*persist)[6])(persist, shortcut, 1);
            }
        }
        finally
        {
            Release(persist);
            Release(link);
        }
    }

    private static unsafe void Release(void** instance)
    {
        if (instance != null)
        {
            ((delegate* unmanaged[Stdcall]<void*, uint>)((void**)*instance)[2])(instance);
        }
    }

    private static void WriteUninstallEntry()
    {
        var uninstallCommand = $"\"{InstallPath}\" {UninstallArgument}";
        var sizeInKilobytes = (int)(new FileInfo(InstallPath).Length / 1024);

        using var key = Registry.CurrentUser.CreateSubKey(UninstallKeyPath);
        key.SetValue("DisplayName", "FastUiViewer");
        key.SetValue("DisplayVersion", AboutView.Version);
        key.SetValue("Publisher", Publisher);
        key.SetValue("DisplayIcon", InstallPath);
        key.SetValue("InstallLocation", AppSettings.Folder);
        key.SetValue("UninstallString", uninstallCommand);
        key.SetValue("QuietUninstallString", uninstallCommand);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        key.SetValue("EstimatedSize", sizeInKilobytes, RegistryValueKind.DWord);
    }
}
