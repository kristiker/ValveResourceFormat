using System.Diagnostics;
using System.Globalization;
using ValvePak;
using ValveResourceFormat.IO;

namespace FastUi;

/// <summary>One row shown for a folder's contents: a subfolder or a package entry, with its display strings.</summary>
internal sealed record FolderItem(string Name, long Size, string SizeText, string TypeText, PackageFolder? Folder, PackageEntry? Entry);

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

    /// <summary>Follows a folder path below this folder, adding the missing folders when <paramref name="create"/> is set.</summary>
    public PackageFolder? Walk(ReadOnlySpan<char> path, bool create)
    {
        var folder = this;

        foreach (var range in path.Split('/'))
        {
            var part = path[range];

            if (part.Length == 0)
            {
                continue;
            }

            if (create)
            {
                folder = folder.GetOrAddFolder(part);
            }
            else if (!folder.FoldersBySpan.TryGetValue(part, out folder))
            {
                return null;
            }
        }

        return folder;
    }

    /// <summary>Adds an entry to the folder of its directory path below this folder.</summary>
    public void AddFile(PackageEntry entry) => Walk(entry.GetDirectoryPath(), create: true)!.Files.Add(entry);

    public void RemoveFolder(PackageFolder folder)
    {
        FoldersByName.Remove(folder.Name);
        Folders.Remove(folder);
    }

    /// <summary>Whether this folder is still in the tree, not removed along with itself or a parent.</summary>
    public bool IsAttached
    {
        get
        {
            for (var folder = this; folder.Parent != null; folder = folder.Parent)
            {
                if (!folder.Parent.FoldersByName.TryGetValue(folder.Name, out var child) || child != folder)
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>Sorts children by name and sums sizes, depth first.</summary>
    public void Finish()
    {
        items = null;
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

    /// <summary>Adds the files of this folder and of all folders inside it.</summary>
    public void CollectFiles(List<PackageEntry> entries)
    {
        entries.AddRange(Files);

        foreach (var child in Folders)
        {
            child.CollectFiles(entries);
        }
    }

    private FolderItem[] CreateItems()
    {
        var result = new FolderItem[Folders.Count + Files.Count];
        var index = 0;

        foreach (var folder in Folders)
        {
            result[index++] = new FolderItem(folder.Name, folder.TotalSize, FormatSize(folder.TotalSize), "Folder", folder, null);
        }

        foreach (var file in Files)
        {
            result[index++] = new FolderItem(file.GetFileName(), file.TotalLength, FormatSize(file.TotalLength), file.TypeName, null, file);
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

    /// <summary>Full path of the package file, or only a file name for a new package that was never saved.</summary>
    public string Path { get; }

    /// <summary>The vpk: link to the package, or to a file or folder inside it when <paramref name="innerPath"/> is set.</summary>
    public string GetLink(string? innerPath)
    {
        var link = VpkLink.Create([GetDisplayPath(Path)]);
        return innerPath == null ? link : link + ":" + VpkLink.EscapePath(innerPath);
    }

    /// <summary>A path on disk as a portable steam: path when it is inside an installed Steam app.</summary>
    public static string GetDisplayPath(string path)
        => System.IO.Path.IsPathRooted(path) ? GameFolderLocator.GetSteamAppPath(path) ?? path : path;

    /// <summary>File a package was read from, which its file name leaves the extension and _dir suffix off.</summary>
    public static string FilePath(Package package) => package.FileName + (package.IsDirVPK ? "_dir.vpk" : ".vpk");
    public Package? Package { get; private set; }

    /// <summary>Whether the package is opened for editing.</summary>
    public bool IsEditing { get; }

    /// <summary>Tab title, with a trailing "*" while an edited package has unsaved changes.</summary>
    public string Title { get; private set; }

    /// <summary>Whether files were added, removed or renamed since the package was opened for editing.</summary>
    public bool HasUnsavedChanges
    {
        get;
        set
        {
            field = value;
            Title = CreateTitle();
        }
    }

    /// <summary>Full path of the package file, or null for a new package that was never saved.</summary>
    public string? FileOnDisk => System.IO.Path.IsPathRooted(Path) ? Path : null;

    /// <summary>Whether the package is being written by a save; its tab shows only that meanwhile.</summary>
    public bool IsSaving { get; set; }

    /// <summary>Folder whose files are added to a new package once its tab is shown.</summary>
    public string? PendingFolder { get; set; }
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

    private PackageTree(string path, bool editing)
    {
        Path = path;
        IsEditing = editing;
        LoadingLabel = "Loading " + System.IO.Path.GetFileName(path);
        Root = new PackageFolder(System.IO.Path.GetFileName(path), null) { Expanded = true };
        Title = CreateTitle();
    }

    private string CreateTitle()
    {
        var name = System.IO.Path.GetFileName(Path);

        if (!IsEditing)
        {
            return name;
        }

        var title = FileOnDisk != null ? "Editing " + name : "New VPK";
        return HasUnsavedChanges ? title + "*" : title;
    }

    /// <summary>Starts reading a package file, for editing when <paramref name="editing"/> is set.</summary>
    public static PackageTree Load(string path, Action wake, bool editing = false)
    {
        var tree = new PackageTree(path, editing);
        var thread = new Thread(() => tree.Run(wake))
        {
            IsBackground = true,
            Name = "PackageLoad",
        };
        thread.Start();
        return tree;
    }

    /// <summary>A new empty package to edit, named <paramref name="fileName"/> until it is saved.</summary>
    public static PackageTree CreateNew(string fileName)
    {
        var package = new Package();
        package.OptimizeEntriesForBinarySearch();

        var tree = new PackageTree(fileName, editing: true)
        {
            Package = package,
        };
        tree.done = true;
        return tree;
    }

    /// <summary>Adds an entry to the folder tree; call <see cref="PackageFolder.Finish"/> on the root after changes.</summary>
    public void AddEntry(PackageEntry entry)
    {
        Root.AddFile(entry);
        EntryCount++;
    }

    /// <summary>Removes an entry from the folder of <paramref name="directoryPath"/>, its directory before a rename.</summary>
    public void RemoveEntry(PackageEntry entry, string directoryPath)
    {
        if (Root.Walk(directoryPath, create: false)?.Files.Remove(entry) == true)
        {
            EntryCount--;
        }
    }

    /// <summary>Removes a folder with everything in it from the folder tree.</summary>
    public void RemoveFolder(PackageFolder folder)
    {
        folder.Parent!.RemoveFolder(folder);
        EntryCount -= CountFiles(folder);
    }

    private static int CountFiles(PackageFolder folder)
    {
        var count = folder.Files.Count;

        foreach (var child in folder.Folders)
        {
            count += CountFiles(child);
        }

        return count;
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
}
