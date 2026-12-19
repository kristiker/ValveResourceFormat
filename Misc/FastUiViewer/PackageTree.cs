using System.Diagnostics;
using System.Globalization;
using ValvePak;

namespace FastUi;

/// <summary>One row shown for a folder's contents: a subfolder or a package entry, with its display strings.</summary>
internal sealed record FolderItem(string Name, string SizeText, string TypeText, PackageFolder? Folder, PackageEntry? Entry);

/// <summary>
/// A directory inside a package, built once from the flat entry list. Display rows are created the first time the folder is shown.
/// </summary>
internal sealed class PackageFolder
{
    private readonly Dictionary<string, PackageFolder> FoldersByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PackageFolder>.AlternateLookup<ReadOnlySpan<char>> FoldersBySpan;
    private FolderItem[]? items;

    public string Name { get; }
    public PackageFolder? Parent { get; }
    public int Depth { get; }
    public List<PackageFolder> Folders { get; } = [];
    public List<PackageEntry> Files { get; } = [];
    public long TotalSize { get; private set; }
    public bool Expanded { get; set; }

    public PackageFolder(string name, PackageFolder? parent)
    {
        Name = name;
        Parent = parent;
        Depth = parent == null ? 0 : parent.Depth + 1;
        FoldersBySpan = FoldersByName.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    public PackageFolder GetOrAddFolder(ReadOnlySpan<char> name)
    {
        if (!FoldersBySpan.TryGetValue(name, out var folder))
        {
            folder = new PackageFolder(name.ToString(), this);
            FoldersByName.Add(folder.Name, folder);
            Folders.Add(folder);
        }

        return folder;
    }

    /// <summary>Sorts children by name and sums sizes, depth first.</summary>
    public void Finish()
    {
        Folders.Sort(static (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        Files.Sort(static (a, b) => string.Compare(a.GetFileName(), b.GetFileName(), StringComparison.OrdinalIgnoreCase));
        TotalSize = 0;

        foreach (var folder in Folders)
        {
            folder.Finish();
            TotalSize += folder.TotalSize;
        }

        foreach (var file in Files)
        {
            TotalSize += file.TotalLength;
        }
    }

    /// <summary>Path inside the package, empty for the root.</summary>
    public string FullPath => fullPath ??= CreateFullPath();

    private string? fullPath;

    private string CreateFullPath()
    {
        if (Parent == null)
        {
            return string.Empty;
        }

        return Parent.Parent == null ? Name : $"{Parent.FullPath}/{Name}";
    }

    public FolderItem[] Items => items ??= CreateItems();

    private FolderItem[] CreateItems()
    {
        var result = new FolderItem[Folders.Count + Files.Count];
        var index = 0;

        foreach (var folder in Folders)
        {
            result[index++] = new FolderItem(folder.Name, FormatSize(folder.TotalSize), "Folder", folder, null);
        }

        foreach (var file in Files)
        {
            result[index++] = new FolderItem(file.GetFileName(), FormatSize(file.TotalLength), file.TypeName, null, file);
        }

        return result;
    }

    public static string FormatSize(long bytes)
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

/// <summary>An opened package and its folder tree, loaded on a worker thread.</summary>
internal sealed class PackageTree
{
    private volatile bool done;

    public string Path { get; }
    public Package? Package { get; private set; }
    public PackageFolder Root { get; }
    public int EntryCount { get; private set; }
    public double LoadMilliseconds { get; private set; }
    public string? Error { get; private set; }
    public bool Done => done;

    /// <summary>File to open once the package has loaded, from a vpk: link.</summary>
    public string? StartEntry { get; set; }

    /// <summary>When loading started, from <see cref="Stopwatch.GetTimestamp"/>.</summary>
    public long StartedAt { get; } = Stopwatch.GetTimestamp();

    /// <summary>Message shown while loading takes long.</summary>
    public string LoadingLabel { get; }

    private PackageTree(string path)
    {
        Path = path;
        LoadingLabel = "Loading " + System.IO.Path.GetFileName(path);
        Root = new PackageFolder(System.IO.Path.GetFileName(path), null) { Expanded = true };
    }

    public static PackageTree Load(string path, Action wake)
    {
        var tree = new PackageTree(path);
        var thread = new Thread(() => tree.Run(wake))
        {
            IsBackground = true,
            Name = "PackageLoad",
        };
        thread.Start();
        return tree;
    }

    private void Run(Action wake)
    {
        var start = Stopwatch.GetTimestamp();

        try
        {
            var package = Package.Open(Path);

            foreach (var entries in package.Entries?.Values ?? Enumerable.Empty<List<PackageEntry>>())
            {
                foreach (var entry in entries)
                {
                    AddEntry(entry);
                }
            }

            Root.Finish();
            Package = package;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Error = e.Message;
        }

        LoadMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        done = true;
        wake();
    }

    private void AddEntry(PackageEntry entry)
    {
        var folder = Root;
        var directory = entry.GetDirectoryPath().AsSpan();

        foreach (var range in directory.Split('/'))
        {
            var part = directory[range];
            if (part.Length > 0)
            {
                folder = folder.GetOrAddFolder(part);
            }
        }

        folder.Files.Add(entry);
        EntryCount++;
    }
}
