using System.Globalization;
using ValveResourceFormat.Utils;

namespace FastUi;

/// <summary>
/// Settings kept between runs as <c>key=value</c> lines in the user's application data folder, with recent files as
/// repeated <c>recent</c> keys. Defaults and ranges are Source 2 Viewer's.
/// </summary>
internal static class AppSettings
{
    private const int MaxRecentFiles = 20;

    private static readonly string FilePath = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FastUiViewer", "settings.txt");

    private static readonly List<string> Recent = [];

    public static bool OpenExplorerOnStart { get; set; } = true;
    public static bool QuickFilePreview { get; set; } = true;
    public static bool AutoPlaySounds { get; set; }
    public static bool SmoothCamera { get; set; } = true;
    public static int MaxTextureSize { get; set; } = 10240;
    public static int ShadowResolution { get; set; } = 2048;
    public static int AntiAliasingSamples { get; set; } = 8;

    /// <summary>Horizontal field of view at 4:3, in degrees.</summary>
    public static float FieldOfView { get; set; } = 90;
    public static float ViewmodelFieldOfView { get; set; } = 64;
    public static float MouseSensitivity { get; set; } = 4;
    public static float Volume { get; set; } = 0.5f;

    /// <summary>Most recently opened first.</summary>
    public static IReadOnlyList<string> RecentFiles => Recent;

    static AppSettings()
    {
        string[] lines;

        try
        {
            lines = File.ReadAllLines(FilePath);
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
            case "explorer_on_start": OpenExplorerOnStart = ValueParsing.ParseBool(value, OpenExplorerOnStart); break;
            case "quick_preview": QuickFilePreview = ValueParsing.ParseBool(value, QuickFilePreview); break;
            case "autoplay_sounds": AutoPlaySounds = ValueParsing.ParseBool(value, AutoPlaySounds); break;
            case "smooth_camera": SmoothCamera = ValueParsing.ParseBool(value, SmoothCamera); break;
            case "max_texture_size" when ValueParsing.TryParseInt(value, out var size): MaxTextureSize = Math.Clamp(size, 64, 10240); break;
            case "shadow_resolution" when ValueParsing.TryParseInt(value, out var resolution): ShadowResolution = Math.Clamp(resolution, 512, 4096); break;
            case "msaa" when ValueParsing.TryParseInt(value, out var samples): AntiAliasingSamples = Math.Clamp(samples, 0, 16); break;
            case "fov": FieldOfView = Math.Clamp(ValueParsing.ParseFloat(value, FieldOfView), 1, 170); break;
            case "viewmodel_fov": ViewmodelFieldOfView = Math.Clamp(ValueParsing.ParseFloat(value, ViewmodelFieldOfView), 40, 80); break;
            case "mouse_sensitivity": MouseSensitivity = Math.Clamp(ValueParsing.ParseFloat(value, MouseSensitivity), 0, 8); break;
            case "volume": Volume = Math.Clamp(ValueParsing.ParseFloat(value, Volume), 0, 1); break;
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
            string.Create(CultureInfo.InvariantCulture, $"max_texture_size={MaxTextureSize}"),
            string.Create(CultureInfo.InvariantCulture, $"shadow_resolution={ShadowResolution}"),
            string.Create(CultureInfo.InvariantCulture, $"msaa={AntiAliasingSamples}"),
            string.Create(CultureInfo.InvariantCulture, $"fov={FieldOfView}"),
            string.Create(CultureInfo.InvariantCulture, $"viewmodel_fov={ViewmodelFieldOfView}"),
            string.Create(CultureInfo.InvariantCulture, $"mouse_sensitivity={MouseSensitivity}"),
            string.Create(CultureInfo.InvariantCulture, $"volume={Volume}"),
        };

        lines.AddRange(Recent.Select(static path => "recent=" + path));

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
