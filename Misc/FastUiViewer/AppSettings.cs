using System.Globalization;
using ValvePak;
using ValveResourceFormat.IO;
using ValveResourceFormat.Utils;

namespace FastUi;

/// <summary>
/// Settings kept between runs as <c>key=value</c> lines in the user's application data folder, with recent files as
/// repeated <c>recent</c> keys. Defaults and ranges are Source 2 Viewer's.
/// </summary>
internal static class AppSettings
{
    private const int MaxRecentFiles = 20;

    /// <summary>Folder of the settings file, which an installed copy of the app shares. Its parent may not exist yet on Linux.</summary>
    public static string Folder { get; } = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify), "FastUiViewer");

#if DEBUG
    // Test runs point this at a copy, so they never change the settings of the installed app
    private static readonly string FilePath = Environment.GetEnvironmentVariable("FASTUIVIEWER_SETTINGS") ?? Path.Join(Folder, "settings.txt");
#else
    private static readonly string FilePath = Path.Join(Folder, "settings.txt");
#endif

    private static readonly List<string> Recent = [];

    public static bool OpenExplorerOnStart { get; set; } = true;
    public static bool QuickFilePreview { get; set; } = true;
    public static bool AutoPlaySounds { get; set; }
    public static bool SmoothCamera { get; set; } = true;
    public static bool VerticalSync { get; set; } = true;
    public static bool DisplayFps { get; set; } = true;

    /// <summary>Point size of the text viewer font, from 8 to 24.</summary>
    public static int TextViewerFontSize { get; set; } = 10;
    public static int MaxTextureSize { get; set; } = 10240;
    public static int ShadowResolution { get; set; } = 2048;
    public static int AntiAliasingSamples { get; set; } = 8;

    /// <summary>Horizontal field of view at 4:3, in degrees.</summary>
    public static float FieldOfView { get; set; } = 90;
    public static float ViewmodelFieldOfView { get; set; } = 64;
    public static float MouseSensitivity { get; set; } = 4;
    public static float Volume { get; set; } = 0.5f;

    /// <summary>0 follows the system, 1 is light and 2 is dark, as in Source 2 Viewer.</summary>
    public static int Theme { get; set; }

    /// <summary>Whether packages list their files as a grid of thumbnails rather than rows.</summary>
    public static bool PackageGridView { get; set; }

    /// <summary>Thumbnail size step of the package grid.</summary>
    public static int PackageGridSize { get; set; } = 1;

    /// <summary>Folders last used to open and to save files, for the file dialogs to start in.</summary>
    public static string OpenDirectory { get; set; } = string.Empty;
    public static string SaveDirectory { get; set; } = string.Empty;

    /// <summary>Position and size of the restored window, in screen pixels, or zero size before the first save.</summary>
    public static (int X, int Y, int Width, int Height) WindowBounds { get; set; }
    public static bool WindowMaximized { get; set; }

    public static bool CheckForUpdates { get; set; } = true;

    /// <summary>Update channel: 0 for stable releases, 1 for dev builds.</summary>
    public static int UpdateChannel { get; set; }

    /// <summary>When the next automatic update check is due, as a UTC sortable date.</summary>
    public static string UpdateNextCheck { get; set; } = string.Empty;

    /// <summary>Latest stable release seen by the last update check, empty when unknown.</summary>
    public static string LatestStableVersion { get; set; } = string.Empty;

    /// <summary>Latest dev build number seen by the last update check, 0 when unknown.</summary>
    public static int LatestDevBuild { get; set; }

    private static readonly List<string> SearchPaths = [];

    /// <summary>Folders, packages and gameinfo.gi files searched for files a resource refers to.</summary>
    public static IReadOnlyList<string> GameSearchPaths => SearchPaths;

    public static void AddGameSearchPath(string path)
    {
        if (!SearchPaths.Contains(path))
        {
            SearchPaths.Add(path);
            Save();
        }
    }

    public static void RemoveGameSearchPath(string path)
    {
        SearchPaths.Remove(path);
        Save();
    }

    /// <summary>Loader for files of a package, or of the disk without one, that also searches the game paths.</summary>
    public static GameFileLoader CreateFileLoader(Package? package, string? packagePath)
    {
        var loader = new GameFileLoader(package, packagePath, new ConsoleLogger(nameof(GameFileLoader)));
        ApplyGameSearchPaths(loader);
        return loader;
    }

    /// <summary>Adds the game search paths to a loader, gameinfo.gi files with the paths they list.</summary>
    public static void ApplyGameSearchPaths(GameFileLoader loader)
    {
        foreach (var path in SearchPaths)
        {
            try
            {
                if (path.EndsWith("gameinfo.gi", StringComparison.OrdinalIgnoreCase))
                {
                    loader.FindAndLoadSearchPaths(path);
                }
                else if (path.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase))
                {
                    loader.AddPackageToSearch(path);
                }
                else
                {
                    loader.AddDiskPathToSearch(path);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Console.Error.WriteLine($"Failed to add search path {path}: {e.Message}");
            }
        }
    }

    /// <summary>Most recently opened first.</summary>
    public static IReadOnlyList<string> RecentFiles => Recent;

    private static readonly List<string> Bookmarks = [];

    /// <summary>Bookmarked files, as paths on disk or vpk: links to files in packages.</summary>
    public static IReadOnlyList<string> BookmarkedFiles => Bookmarks;

    public static void AddBookmark(string path)
    {
        if (!Bookmarks.Contains(path))
        {
            Bookmarks.Add(path);
            Save();
        }
    }

    public static void RemoveBookmark(string path)
    {
        Bookmarks.Remove(path);
        Save();
    }

    /// <summary>Saved camera positions by name: location, pitch positive upwards, and yaw.</summary>
    private static readonly List<(string Name, float[] Values)> Cameras = [];
    private static readonly Lock CamerasLock = new();

    /// <summary>Names of the saved cameras, in the order they were saved.</summary>
    public static string[] SavedCameraNames
    {
        get
        {
            lock (CamerasLock)
            {
                return [.. Cameras.Select(static camera => camera.Name)];
            }
        }
    }

    /// <summary>Saves a camera under a name made from its location, unique among the saved ones.</summary>
    public static void SaveCamera(Vector3 location, float pitch, float yaw)
    {
        var name = string.Create(CultureInfo.InvariantCulture, $"Camera at {location.X:F0} {location.Y:F0} {location.Z:F0}");

        lock (CamerasLock)
        {
            var unique = name;

            for (var i = 1; Cameras.Exists(camera => camera.Name == unique); i++)
            {
                unique = string.Create(CultureInfo.InvariantCulture, $"{name} (#{i})");
            }

            Cameras.Add((unique, [location.X, location.Y, location.Z, pitch, yaw]));
        }

        Save();
    }

    public static float[]? GetCamera(string name)
    {
        lock (CamerasLock)
        {
            return Cameras.Find(camera => camera.Name == name).Values;
        }
    }

    public static void DeleteCamera(string name)
    {
        lock (CamerasLock)
        {
            Cameras.RemoveAll(camera => camera.Name == name);
        }

        Save();
    }

    /// <summary>Whether no settings were saved yet, for showing the welcome page.</summary>
    public static bool IsFirstStartup { get; private set; }

    static AppSettings()
    {
        string[] lines;

        try
        {
            lines = File.ReadAllLines(FilePath);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            IsFirstStartup = true;
            return;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var line in lines)
        {
            var separator = line.IndexOf('=', StringComparison.Ordinal);

            if (separator > 0)
            {
                Apply(line[..separator], line[(separator + 1)..]);
            }
        }
    }

    private static void Apply(string key, string value)
    {
        switch (key)
        {
            case "recent": Recent.Add(value); break;
            case "bookmark": Bookmarks.Add(value); break;
            case "search_path": SearchPaths.Add(value); break;
            case "theme" when ValueParsing.TryParseInt(value, out var theme): Theme = Math.Clamp(theme, 0, 2); break;
            case "grid_view": PackageGridView = ValueParsing.ParseBool(value, PackageGridView); break;
            case "grid_size" when ValueParsing.TryParseInt(value, out var gridSize): PackageGridSize = Math.Max(0, gridSize); break;
            case "open_dir": OpenDirectory = value; break;
            case "save_dir": SaveDirectory = value; break;
            case "window_maximized": WindowMaximized = ValueParsing.ParseBool(value, WindowMaximized); break;
            case "window": WindowBounds = ParseBounds(value); break;
            case "check_updates": CheckForUpdates = ValueParsing.ParseBool(value, CheckForUpdates); break;
            case "update_channel" when ValueParsing.TryParseInt(value, out var channel): UpdateChannel = Math.Clamp(channel, 0, 1); break;
            case "update_next_check": UpdateNextCheck = value; break;
            case "latest_stable": LatestStableVersion = value; break;
            case "latest_dev" when ValueParsing.TryParseInt(value, out var devBuild): LatestDevBuild = devBuild; break;
            case "camera": AddCameraLine(value); break;
            case "explorer_on_start": OpenExplorerOnStart = ValueParsing.ParseBool(value, OpenExplorerOnStart); break;
            case "quick_preview": QuickFilePreview = ValueParsing.ParseBool(value, QuickFilePreview); break;
            case "autoplay_sounds": AutoPlaySounds = ValueParsing.ParseBool(value, AutoPlaySounds); break;
            case "smooth_camera": SmoothCamera = ValueParsing.ParseBool(value, SmoothCamera); break;
            case "vsync": VerticalSync = ValueParsing.ParseBool(value, VerticalSync); break;
            case "display_fps": DisplayFps = ValueParsing.ParseBool(value, DisplayFps); break;
            case "text_font_size" when ValueParsing.TryParseInt(value, out var fontSize): TextViewerFontSize = Math.Clamp(fontSize, 8, 24); break;
            case "max_texture_size" when ValueParsing.TryParseInt(value, out var size): MaxTextureSize = Math.Clamp(size, 64, 10240); break;
            case "shadow_resolution" when ValueParsing.TryParseInt(value, out var resolution): ShadowResolution = Math.Clamp(resolution, 512, 4096); break;
            case "msaa" when ValueParsing.TryParseInt(value, out var samples): AntiAliasingSamples = Math.Clamp(samples, 0, 16); break;
            case "fov": FieldOfView = Math.Clamp(ValueParsing.ParseFloat(value, FieldOfView), 1, 170); break;
            case "viewmodel_fov": ViewmodelFieldOfView = Math.Clamp(ValueParsing.ParseFloat(value, ViewmodelFieldOfView), 40, 80); break;
            case "mouse_sensitivity": MouseSensitivity = Math.Clamp(ValueParsing.ParseFloat(value, MouseSensitivity), 0, 8); break;
            case "volume": Volume = Math.Clamp(ValueParsing.ParseFloat(value, Volume), 0, 1); break;
        }
    }

    // A window line is "x y width height"
    private static (int, int, int, int) ParseBounds(string value)
    {
        var parts = value.Split(' ');

        if (parts.Length == 4
            && ValueParsing.TryParseInt(parts[0], out var x)
            && ValueParsing.TryParseInt(parts[1], out var y)
            && ValueParsing.TryParseInt(parts[2], out var width)
            && ValueParsing.TryParseInt(parts[3], out var height))
        {
            return (x, y, width, height);
        }

        return default;
    }

    // A camera line is "x y z pitch yaw|name"
    private static void AddCameraLine(string value)
    {
        var separator = value.IndexOf('|', StringComparison.Ordinal);

        if (separator < 0)
        {
            return;
        }

        var values = new float[5];

        if (ValueParsing.ParseVector(value.AsSpan(0, separator), values) == values.Length)
        {
            Cameras.Add((value[(separator + 1)..], values));
        }
    }

    public static void AddRecentFile(string path)
    {
        Recent.RemoveAll(file => string.Equals(file, path, StringComparison.OrdinalIgnoreCase));
        Recent.Insert(0, path);

        if (Recent.Count > MaxRecentFiles)
        {
            Recent.RemoveRange(MaxRecentFiles, Recent.Count - MaxRecentFiles);
        }

        Save();
    }

    public static void RemoveRecentFile(string path)
    {
        Recent.Remove(path);
        Save();
    }

    public static void ClearRecentFiles()
    {
        Recent.Clear();
        Save();
    }

    public static void Save()
    {
        var lines = new List<string>
        {
            "explorer_on_start=" + Flag(OpenExplorerOnStart),
            "quick_preview=" + Flag(QuickFilePreview),
            "autoplay_sounds=" + Flag(AutoPlaySounds),
            "smooth_camera=" + Flag(SmoothCamera),
            "vsync=" + Flag(VerticalSync),
            "display_fps=" + Flag(DisplayFps),
            string.Create(CultureInfo.InvariantCulture, $"text_font_size={TextViewerFontSize}"),
            string.Create(CultureInfo.InvariantCulture, $"max_texture_size={MaxTextureSize}"),
            string.Create(CultureInfo.InvariantCulture, $"shadow_resolution={ShadowResolution}"),
            string.Create(CultureInfo.InvariantCulture, $"msaa={AntiAliasingSamples}"),
            string.Create(CultureInfo.InvariantCulture, $"fov={FieldOfView}"),
            string.Create(CultureInfo.InvariantCulture, $"viewmodel_fov={ViewmodelFieldOfView}"),
            string.Create(CultureInfo.InvariantCulture, $"mouse_sensitivity={MouseSensitivity}"),
            string.Create(CultureInfo.InvariantCulture, $"volume={Volume}"),
            string.Create(CultureInfo.InvariantCulture, $"theme={Theme}"),
            "grid_view=" + Flag(PackageGridView),
            string.Create(CultureInfo.InvariantCulture, $"grid_size={PackageGridSize}"),
            "open_dir=" + OpenDirectory,
            "save_dir=" + SaveDirectory,
            "window_maximized=" + Flag(WindowMaximized),
            "check_updates=" + Flag(CheckForUpdates),
            string.Create(CultureInfo.InvariantCulture, $"update_channel={UpdateChannel}"),
            "update_next_check=" + UpdateNextCheck,
            "latest_stable=" + LatestStableVersion,
            string.Create(CultureInfo.InvariantCulture, $"latest_dev={LatestDevBuild}"),
        };

        if (WindowBounds.Width > 0)
        {
            var (x, y, width, height) = WindowBounds;
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"window={x} {y} {width} {height}"));
        }

        lines.AddRange(SearchPaths.Select(static path => "search_path=" + path));

        lines.AddRange(Recent.Select(static path => "recent=" + path));
        lines.AddRange(Bookmarks.Select(static path => "bookmark=" + path));

        lock (CamerasLock)
        {
            foreach (var (name, values) in Cameras)
            {
                lines.Add("camera=" + string.Join(' ', values.Select(static value => value.ToString(CultureInfo.InvariantCulture))) + "|" + name);
            }
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllLines(FilePath, lines);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Settings are a convenience, so a read-only profile only loses them
        }
    }

    private static string Flag(bool value) => value ? "1" : "0";
}
