namespace FastUi;

/// <summary>Recent files kept between runs, one path per line in the user's application data folder.</summary>
internal static class AppSettings
{
    private const int MaxRecentFiles = 20;

    private static readonly string FilePath = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FastUiViewer", "recent.txt");

    private static List<string>? recentFiles;

    /// <summary>Most recently opened first.</summary>
    public static IReadOnlyList<string> RecentFiles => recentFiles ??= Load();

    public static void AddRecentFile(string path)
    {
        var files = recentFiles ??= Load();
        files.RemoveAll(file => string.Equals(file, path, StringComparison.OrdinalIgnoreCase));
        files.Insert(0, path);

        if (files.Count > MaxRecentFiles)
        {
            files.RemoveRange(MaxRecentFiles, files.Count - MaxRecentFiles);
        }

        Save(files);
    }

    public static void ClearRecentFiles()
    {
        recentFiles = [];
        Save(recentFiles);
    }

    private static List<string> Load()
    {
        try
        {
            return [.. File.ReadAllLines(FilePath).Where(static line => line.Length > 0)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static void Save(List<string> files)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllLines(FilePath, files);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Recent files are a convenience, so a read-only profile only loses them
        }
    }
}
