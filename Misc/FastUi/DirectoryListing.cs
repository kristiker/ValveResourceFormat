using System.Globalization;
using System.IO.Enumeration;

namespace FastUi;

internal sealed record FileEntry(string Name, string FullPath, bool IsDirectory, string SizeText, string ModifiedText);

/// <summary>
/// Enumerates one directory on a worker thread, publishing snapshots as it goes and a sorted list when done.
/// </summary>
internal sealed class DirectoryListing
{
    private const int PublishEvery = 2048;

    private FileEntry[] Snapshot = [];
    private volatile bool Finished;
    private volatile bool Cancelled;

    public string Path { get; }
    public string? Error { get; private set; }
    public bool Done => Finished;
    public FileEntry[] Entries => Volatile.Read(ref Snapshot);

    private DirectoryListing(string path)
    {
        Path = path;
    }

    /// <summary>Starts enumerating; <paramref name="wake"/> runs on the worker whenever new entries are visible.</summary>
    public static DirectoryListing Start(string path, Action wake)
    {
        var listing = new DirectoryListing(path);
        var thread = new Thread(() => listing.Run(wake))
        {
            IsBackground = true,
            Name = "DirectoryListing",
        };
        thread.Start();
        return listing;
    }

    public void Cancel() => Cancelled = true;

    private void Run(Action wake)
    {
        var entries = new List<FileEntry>();

        try
        {
            var options = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.System,
                ReturnSpecialDirectories = false,
            };

            var enumerable = new FileSystemEnumerable<FileEntry>(Path, ToEntry, options);

            foreach (var entry in enumerable)
            {
                if (Cancelled)
                {
                    return;
                }

                entries.Add(entry);

                if (entries.Count % PublishEvery == 0)
                {
                    Volatile.Write(ref Snapshot, [.. entries]);
                    wake();
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Error = e.Message;
        }

        entries.Sort(Compare);
        Volatile.Write(ref Snapshot, [.. entries]);
        Finished = true;
        wake();
    }

    private static FileEntry ToEntry(ref FileSystemEntry entry)
    {
        var modified = entry.LastWriteTimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        var size = entry.IsDirectory ? string.Empty : FormatSize(entry.Length);
        return new FileEntry(entry.FileName.ToString(), entry.ToFullPath(), entry.IsDirectory, size, modified);
    }

    private static int Compare(FileEntry a, FileEntry b)
    {
        if (a.IsDirectory != b.IsDirectory)
        {
            return a.IsDirectory ? -1 : 1;
        }

        return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var value = (double)bytes;
        var unit = 0;

        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        var format = unit == 0 ? "0" : "0.0";
        return string.Create(CultureInfo.InvariantCulture, $"{value.ToString(format, CultureInfo.InvariantCulture)} {units[unit]}");
    }
}
