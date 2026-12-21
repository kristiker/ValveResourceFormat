using System.Globalization;
using ValvePak;
using ValveResourceFormat.IO;

namespace FastUi;

/// <summary>Work on a package that runs on a worker thread while its view shows the progress.</summary>
internal sealed class PackageJob(string title, bool canCancel)
{
    private volatile string status = string.Empty;
    private volatile bool done;

    public string Title => title;
    public bool CanCancel => canCancel;
    public CancellationTokenSource Cancel { get; } = new();

    /// <summary>Line under the title, set from the worker thread.</summary>
    public string Status
    {
        get => status;
        set => status = value;
    }

    /// <summary>Progress bar position out of <see cref="Max"/>, 0 for no bar.</summary>
    public int Value { get; set; }
    public int Max { get; set; }

    /// <summary>Runs on the UI thread once the work is done.</summary>
    public Action? Finish { get; init; }

    public bool Done
    {
        get => done;
        set => done = value;
    }
}

/// <summary>Source 2 Viewer's package editing: adding, removing and renaming files and folders, and recovering deleted files.</summary>
internal sealed partial class PackageView
{
    // Client width of Source 2 Viewer's prompt form
    private const float PromptWidth = 406;
    private const float PromptHeight = 127;
    private const float JobWidth = 420;

    private enum PromptAction
    {
        CreateFolder,
        Rename,
    }

    private PackageJob? Job;
    private readonly Dialog PromptDialog = new();
    private bool FocusPrompt;
    private string PromptLabel = string.Empty;
    private string PromptText = string.Empty;
    private PromptAction PromptKind;
    private PackageFolder? PromptFolder;
    private PackageEntry? PromptEntry;

    /// <summary>Root of the recovered deleted files, shown in the tree below the package.</summary>
    private PackageFolder? DeletedRoot;
    private bool DeletedFilesRecovered;

    /// <summary>Whether adding files or a scan is running on a worker thread.</summary>
    public bool IsBusy => Job != null;

    /// <summary>Adds the files in a folder and its subfolders to the root of the package.</summary>
    public void AddFilesFromFolder(string folder) => AddFiles(Tree.Root, PackageFileNames.GetFilesToPack(folder, Tree.FileOnDisk));

    private void AddExistingFolders(Ui ui, PackageFolder folder)
        => FileDialog.PickFolders(ui.Window.NativeHandle, "Choose which folders to add to the VPK", multiple: true, folders => AddPickedFolders(folder, folders));

    private void AddPickedFolders(PackageFolder folder, string[] folders)
    {
        var files = new List<(string PathOnDisk, string EntryPath)>();

        foreach (var pickedFolder in folders)
        {
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(pickedFolder));
            files.AddRange(PackageFileNames.GetFilesToPack(pickedFolder, Tree.FileOnDisk, name + "/"));
        }

        AddFiles(folder, files);
    }

    private void AddExistingFiles(Ui ui, PackageFolder folder)
        => FileDialog.OpenFiles(ui.Window.NativeHandle, paths => AddPickedFiles(folder, paths));

    private void AddPickedFiles(PackageFolder folder, string[] paths)
    {
        var files = new List<(string PathOnDisk, string EntryPath)>(paths.Length);

        foreach (var path in paths)
        {
            files.Add((path, Path.GetFileName(path)));
        }

        AddFiles(folder, files);
    }

    /// <summary>Adds files to a folder, asking whether files already in the package are replaced or skipped.</summary>
    private void AddFiles(PackageFolder folder, List<(string PathOnDisk, string EntryPath)> files)
    {
        var package = Tree.Package!;

        if (files.Count == 0)
        {
            MessageDialog.Info("Nothing was added, there are no files to add.", "No files added");
            return;
        }

        var folderPath = folder.FullPath;
        var filesByPath = new Dictionary<string, string>();
        var invalidFiles = new List<string>();

        foreach (var (pathOnDisk, entryPath) in files)
        {
            if (!Package.TryParseEntryPath(JoinPath(folderPath, entryPath), out var normalizedPath))
            {
                invalidFiles.Add($"{pathOnDisk}: \"{entryPath}\" is not a valid path in a VPK.");
            }
            else if (!filesByPath.TryAdd(normalizedPath, pathOnDisk))
            {
                invalidFiles.Add($"{pathOnDisk}: \"{normalizedPath}\" is also the path of {filesByPath[normalizedPath]}.");
            }
        }

        if (invalidFiles.Count > 0)
        {
            MessageDialog.Warning($"Nothing was added:\n{ListLines(invalidFiles, 10)}", "Failed to add files");
            return;
        }

        var existingFiles = new List<string>();

        foreach (var entryPath in filesByPath.Keys)
        {
            if (package.FindEntry(entryPath) is { } existingEntry)
            {
                existingFiles.Add(existingEntry.GetFullPath());
            }
        }

        if (existingFiles.Count == 0)
        {
            StartAddingFiles(folder, filesByPath, hasExistingFiles: false, replace: true);
            return;
        }

        var question = existingFiles.Count == 1 ? "Replace 1 existing file?" : string.Create(CultureInfo.InvariantCulture, $"Replace {existingFiles.Count} existing files?");
        MessageDialog.AskYesNoCancel($"{question}\n\n{ListLines(existingFiles, 5)}\n\nYes replaces them, No skips them.", "Files already exist", answer =>
        {
            if (answer != DialogAnswer.Cancel)
            {
                StartAddingFiles(folder, filesByPath, hasExistingFiles: true, replace: answer == DialogAnswer.Yes);
            }
        });
    }

    /// <summary>Adds files on a worker thread, replacing files already in the package when <paramref name="replace"/> is set and skipping them otherwise.</summary>
    private void StartAddingFiles(PackageFolder folder, Dictionary<string, string> filesByPath, bool hasExistingFiles, bool replace)
    {
        var package = Tree.Package!;
        var multiChunk = package.HasChunkFiles;

        if (!multiChunk && !FitsIntoSingleFile(package, filesByPath, hasExistingFiles, replace))
        {
            return;
        }

        var filesToAdd = new List<(string EntryPath, string PathOnDisk)>(filesByPath.Count);

        foreach (var (entryPath, pathOnDisk) in filesByPath)
        {
            if (replace || package.FindEntry(entryPath) == null)
            {
                filesToAdd.Add((entryPath, pathOnDisk));
            }
        }

        var addedFiles = new List<(PackageEntry Entry, PackageEntry? ReplacedEntry)>();
        var failedFiles = new List<string>();

        StartJob(new PackageJob("Adding files\u2026", canCancel: true)
        {
            Max = filesToAdd.Count,
            Finish = () => FinishAddingFiles(folder, addedFiles, failedFiles),
        }, job =>
        {
            for (var i = 0; i < filesToAdd.Count && !job.Cancel.IsCancellationRequested; i++)
            {
                var (entryPath, pathOnDisk) = filesToAdd[i];
                job.Value = i;
                job.Status = entryPath;

                try
                {
                    var replacedEntry = package.FindEntry(entryPath);
                    using var stream = File.Open(pathOnDisk, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    var entry = package.AddFile(entryPath, stream, multiChunk);
                    var removed = replacedEntry != null && package.RemoveFile(replacedEntry);
                    addedFiles.Add((entry, removed ? replacedEntry : null));
                }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
                {
                    failedFiles.Add($"{pathOnDisk}: {e.Message}");
                }
            }
        });
    }

    /// <summary>Whether the files fit into a package that is not split into chunk files, telling why not when they do not.</summary>
    private static bool FitsIntoSingleFile(Package package, Dictionary<string, string> filesByPath, bool hasExistingFiles, bool replace)
    {
        var lengths = new List<(string EntryPath, long Length)>(filesByPath.Count);

        foreach (var (entryPath, pathOnDisk) in filesByPath)
        {
            lengths.Add((entryPath, new FileInfo(pathOnDisk).Length));
        }

        if (PackageFileNames.FitsIntoSingleFile(lengths, package, replace))
        {
            return true;
        }

        var hint = string.Empty;

        if (hasExistingFiles && PackageFileNames.FitsIntoSingleFile(lengths, package, !replace))
        {
            hint = replace ? "\n\nSkipping the existing files would fit." : "\n\nReplacing the existing files would fit.";
        }

        MessageDialog.Warning($"These files do not fit into a VPK that is not split into chunk files, which holds at most 2 GiB. Save it with Save As and the \"Valve Pak split into chunk files\" type first.{hint}", "Failed to add files");
        return false;
    }

    private void FinishAddingFiles(PackageFolder folder, List<(PackageEntry Entry, PackageEntry? ReplacedEntry)> addedFiles, List<string> failedFiles)
    {
        foreach (var (entry, replacedEntry) in addedFiles)
        {
            if (replacedEntry != null)
            {
                Tree.RemoveEntry(replacedEntry, replacedEntry.GetDirectoryPath());
            }

            Tree.AddEntry(entry);
        }

        if (addedFiles.Count > 0)
        {
            Tree.HasUnsavedChanges = true;
        }

        if (folder.IsAttached)
        {
            folder.Expanded = true;
        }

        OnTreeChanged();

        if (failedFiles.Count > 0)
        {
            MessageDialog.Error($"Failed to add {Plural.Count(failedFiles.Count, "file", "files")}:\n{ListLines(failedFiles, 10)}", "Failed to add files");
        }
    }

    private static string ListLines(List<string> lines, int maxLines)
    {
        if (lines.Count <= maxLines)
        {
            return string.Join('\n', lines);
        }

        return string.Create(CultureInfo.InvariantCulture, $"{string.Join('\n', lines.Take(maxLines))}\nand {lines.Count - maxLines} more");
    }

    private void CreateFolder(PackageFolder folder, string name)
    {
        var folderPath = Package.NormalizeDirectoryPath(JoinPath(folder.FullPath, name));

        if (folderPath.Length == 0)
        {
            MessageDialog.Warning($"\"{name}\" is not a valid folder name.", "Failed to create folder");
            return;
        }

        Tree.Root.Walk(folderPath, create: true);
        folder.Expanded = true;
        OnTreeChanged();
    }

    /// <summary>Removes a file, or a folder with all of the files in it, from the package.</summary>
    private void RemoveItem(PackageFolder? folder, PackageEntry? entry)
    {
        var package = Tree.Package!;

        if (entry != null)
        {
            var directoryPath = entry.GetDirectoryPath();

            if (package.RemoveFile(entry))
            {
                Tree.RemoveEntry(entry, directoryPath);
                Tree.HasUnsavedChanges = true;
                OnTreeChanged();
            }

            return;
        }

        var folderPath = folder!.FullPath;

        if (HasFiles(folder))
        {
            if (!IsNormalizedFolderPath(folderPath))
            {
                MessageDialog.Warning(GetNotNormalizedFolderMessage(folderPath, "deleted"), "Failed to delete");
                return;
            }

            if (package.RemoveDirectory(folderPath).Count > 0)
            {
                Tree.HasUnsavedChanges = true;
            }
        }

        Tree.RemoveFolder(folder);
        OnTreeChanged();
    }

    /// <summary>Renames a file or a folder, keeping it in the same folder.</summary>
    private void Rename(PackageFolder? folder, PackageEntry? entry, string newName)
    {
        if (newName is "." or ".." || newName.AsSpan().IndexOfAny(Package.DirectorySeparatorChar, '\\') >= 0)
        {
            RenameFailed($"\"{newName}\" is not a valid name.");
            return;
        }

        if (entry != null)
        {
            RenameFile(entry, JoinPath(entry.GetDirectoryPath(), newName));
        }
        else if (folder?.Parent != null)
        {
            RenameFolder(folder, JoinPath(folder.Parent.FullPath, newName));
        }
    }

    private void RenameFile(PackageEntry entry, string newPath)
    {
        var package = Tree.Package!;
        var oldDirectoryPath = entry.GetDirectoryPath();

        if (Package.TryParseEntryPath(newPath, out var normalizedPath))
        {
            if (normalizedPath == entry.GetFullPath())
            {
                return;
            }

            if (package.FindEntry(normalizedPath) is { } conflict && conflict != entry)
            {
                RenameFailed($"\"{conflict.GetFullPath()}\" already exists.");
                return;
            }
        }

        try
        {
            package.RenameFile(entry, newPath);
        }
        catch (ArgumentException e)
        {
            RenameFailed(e.Message);
            return;
        }

        Tree.RemoveEntry(entry, oldDirectoryPath);
        Tree.AddEntry(entry);
        Tree.HasUnsavedChanges = true;
        OnTreeChanged();
    }

    /// <summary>Moves the files of a folder into another folder, along with the empty folders in it, which only exist in the tree.</summary>
    private void RenameFolder(PackageFolder folder, string newFolderPath)
    {
        var package = Tree.Package!;
        var oldFolderPath = folder.FullPath;
        var targetFolderPath = Package.NormalizeDirectoryPath(newFolderPath);

        if (targetFolderPath.Length == 0)
        {
            RenameFailed($"\"{newFolderPath}\" is not a valid folder.");
            return;
        }

        if (targetFolderPath == oldFolderPath)
        {
            return;
        }

        var fileList = new List<PackageEntry>();
        CollectFiles(folder, fileList);
        var files = fileList.ToHashSet();

        if (files.Count > 0 && !IsNormalizedFolderPath(oldFolderPath))
        {
            RenameFailed(GetNotNormalizedFolderMessage(oldFolderPath, "renamed"));
            return;
        }

        var emptyFolders = new List<string>();
        CollectEmptyFolders(folder, oldFolderPath.Length, emptyFolders);
        var newPaths = new HashSet<string>(files.Count, Package.PathComparer);

        foreach (var file in files)
        {
            var newPath = string.Create(CultureInfo.InvariantCulture, $"{targetFolderPath}{file.GetDirectoryPath().AsSpan(oldFolderPath.Length)}{Package.DirectorySeparatorChar}{file.FileName}.{file.TypeName}");

            if (!Package.TryParseEntryPath(newPath, out var normalizedPath))
            {
                continue;
            }

            if (package.FindEntry(normalizedPath) is { } conflict && !files.Contains(conflict))
            {
                RenameFailed($"\"{conflict.GetFullPath()}\" already exists.");
                return;
            }

            if (!newPaths.Add(normalizedPath))
            {
                RenameFailed($"\"{file.GetFullPath()}\" and another file in the folder would both be moved to \"{normalizedPath}\".");
                return;
            }
        }

        if (Tree.Root.Walk(targetFolderPath, create: false) is { } existingFolder && existingFolder != folder)
        {
            MessageDialog.AskYesNo($"\"{existingFolder.Name}\" already exists. Merge the folders?", "Rename folder",
                () => MoveFolder(folder, oldFolderPath, targetFolderPath, files.Count > 0, emptyFolders));
            return;
        }

        MoveFolder(folder, oldFolderPath, targetFolderPath, files.Count > 0, emptyFolders);
    }

    private void MoveFolder(PackageFolder folder, string oldFolderPath, string targetFolderPath, bool hasFiles, List<string> emptyFolders)
    {
        var package = Tree.Package!;
        IReadOnlyList<PackageEntry> movedFiles = [];

        if (hasFiles)
        {
            try
            {
                movedFiles = package.RenameDirectory(oldFolderPath, targetFolderPath);
            }
            catch (ArgumentException e)
            {
                RenameFailed(e.Message);
                return;
            }
        }

        Tree.RemoveFolder(folder);

        foreach (var file in movedFiles)
        {
            Tree.AddEntry(file);
        }

        foreach (var emptyFolder in emptyFolders)
        {
            Tree.Root.Walk(Package.NormalizeDirectoryPath(string.Concat(targetFolderPath, emptyFolder)), create: true);
        }

        if (movedFiles.Count > 0)
        {
            Tree.HasUnsavedChanges = true;
        }

        OnTreeChanged();
    }

    /// <summary>Adds the paths of the empty folders in a folder, without the first <paramref name="prefixLength"/> characters.</summary>
    private static void CollectEmptyFolders(PackageFolder folder, int prefixLength, List<string> paths)
    {
        if (folder.Files.Count == 0 && folder.Folders.Count == 0)
        {
            paths.Add(folder.FullPath[prefixLength..]);
        }

        foreach (var child in folder.Folders)
        {
            CollectEmptyFolders(child, prefixLength, paths);
        }
    }

    private static bool HasFiles(PackageFolder folder)
    {
        if (folder.Files.Count > 0)
        {
            return true;
        }

        foreach (var child in folder.Folders)
        {
            if (HasFiles(child))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether the folder path is normalized, so removing or renaming the directory acts on exactly the files in the folder.</summary>
    private static bool IsNormalizedFolderPath(string folderPath)
        => folderPath.Length > 0 && Package.NormalizeDirectoryPath(folderPath) == folderPath;

    private static string GetNotNormalizedFolderMessage(string folderPath, string action)
        => $"\"{folderPath}\" cannot be {action} because its stored name is not normalized, such as having upper case letters.";

    private static void RenameFailed(string message) => MessageDialog.Warning(message, "Failed to rename");

    private static string JoinPath(string folderPath, string path)
    {
        if (folderPath.Length == 0)
        {
            return path;
        }

        return string.Concat(folderPath, "/", path);
    }

    /// <summary>Shows the folder tree again after files or folders changed, leaving folders that no longer exist.</summary>
    private void OnTreeChanged()
    {
        Tree.Root.Finish();
        VisibleRowsDirty = true;
        SearchResults = null;
        ClearSelection();
        BackHistory.Clear();
        ForwardHistory.Clear();

        if (SelectedEntry is { } selectedEntry && Tree.Package!.FindEntry(selectedEntry.GetFullPath()) != selectedEntry)
        {
            ClosePreview();
        }

        if (!SelectedFolder.IsAttached)
        {
            ShowFolder(Tree.Root);
        }
    }

    private void RecoverDeletedFiles()
    {
        DeletedFilesRecovered = true;

        var package = Tree.Package!;
        var log = new List<string>();
        List<PackageEntry>? found = null;
        string? error = null;

        StartJob(new PackageJob("Scanning for deleted files\u2026", canCancel: false)
        {
            Status = "Scanning for deleted files. This may take a while\u2026",
            Finish = () =>
            {
                foreach (var line in log)
                {
                    Log.Info(nameof(PackageView), line);
                }

                if (found == null)
                {
                    MessageDialog.Error(error!, "Failed to recover deleted files");
                    return;
                }

                ShowDeletedFiles(found);
            },
        }, job =>
        {
            try
            {
                found = DeletedFiles.Find(package, job, log);
            }
            catch (Exception e)
            {
                error = e.Message;
            }
        });
    }

    private void ShowDeletedFiles(List<PackageEntry> files)
    {
        if (files.Count == 0)
        {
            DeletedRoot = new PackageFolder("No deleted files found", null);
            VisibleRowsDirty = true;
            return;
        }

        DeletedRoot = new PackageFolder($"Deleted files ({Plural.Count(files.Count, "file", "files")} found, names are guessed)", null) { Expanded = true };

        foreach (var file in files)
        {
            DeletedRoot.AddFile(file);
        }

        DeletedRoot.Finish();
        VisibleRowsDirty = true;
        SelectFolder(DeletedRoot);
    }

    /// <summary>Runs <paramref name="work"/> on a worker thread; the view shows only the progress until it is done.</summary>
    private void StartJob(PackageJob job, Action<PackageJob> work)
    {
        // Previews read the package, which the work may change
        ClosePreview();
        Previews?.Dispose();
        Previews = null;
        Job = job;

        var thread = new Thread(() =>
        {
            work(job);
            job.Done = true;
            Wake?.Invoke();
        })
        {
            IsBackground = true,
            Name = "PackageEdit",
        };
        thread.Start();
    }

    /// <summary>Runs the finish step of a job whose work is done.</summary>
    private void FinishJob()
    {
        var job = Job!;
        Job = null;
        job.Cancel.Dispose();
        job.Finish?.Invoke();
    }

    /// <summary>Shows the progress of the running job in place of the tree and contents.</summary>
    private void BuildJob(Ui ui)
    {
        var job = Job!;
        ui.RequestFrame();

        using var pane = ui.Node().Expand().AlignContent(0.5f).Enter();
        ui.DrawBackground(Theme.AppSoft);

        using var panel = ui.Node().Width(JobWidth).FlowDir(Axis.Y).Padding(16).Gap(10)
            .Background(Theme.AppMiddle, 6).Border(Theme.Border, 1, 6).Enter();
        ui.SetFont(Sidebar.BodyFont);
        ui.Text(job.Title).TextColor(Theme.Contrast);
        ui.Text(job.Status).ExpandWidth().TextColor(Theme.ContrastSoft);

        if (job.Max > 0)
        {
            var bar = ui.Node().ExpandWidth().Height(6).Background(Theme.AppSoft, 3);
            bar.FillRect(0, 0, (JobWidth - 32) * Math.Clamp((float)job.Value / job.Max, 0, 1), 6, Theme.Accent, 3);
        }

        if (job.CanCancel)
        {
            using var row = Sidebar.ButtonRow(ui);

            if (!job.Cancel.IsCancellationRequested && Sidebar.Button(ui, "Cancel"))
            {
                job.Cancel.Cancel();
            }
        }
    }

    private void OpenPrompt(string title, string text, PromptAction kind, PackageFolder? folder, PackageEntry? entry)
    {
        FocusPrompt = true;
        PromptLabel = title + ":";
        PromptText = text;
        PromptKind = kind;
        PromptFolder = folder;
        PromptEntry = entry;
        PromptDialog.Open(title, PromptWidth, PromptHeight, BuildPrompt);
    }

    /// <summary>Asks for a folder name or a new name, laid out like Source 2 Viewer's prompt form.</summary>
    private void BuildPrompt(Ui ui)
    {
        var cancelled = false;
        var accepted = false;

        ui.Text(PromptLabel).TextColor(Theme.Contrast);

        var field = ui.Node().ExpandWidth().Height(Sidebar.ControlHeight).PaddingX(8).AlignContentY(0.5f).Clip()
            .Background(Theme.AppSoft, 4).Border(Theme.Border, 1, 4);

        if (FocusPrompt)
        {
            FocusPrompt = false;
            ui.Focus(field);
        }

        ui.TextField(field, ref PromptText, string.Empty, Theme.Contrast, Theme.ContrastSoft, Theme.Accent, out accepted);

        using var buttons = ui.Node().ExpandWidth().Height(31).Enter();

        using (ui.Node().Width(88).Enter())
        {
            cancelled |= Sidebar.Button(ui, "Cancel");
        }

        ui.Node().ExpandWidth();

        using (ui.Node().Width(88).Enter())
        {
            accepted |= Sidebar.Button(ui, "Submit");
        }

        if (cancelled)
        {
            PromptDialog.Close();
            return;
        }

        if (!accepted)
        {
            return;
        }

        PromptDialog.Close();
        var text = PromptText.Trim();

        if (text.Length == 0)
        {
            return;
        }

        if (PromptKind == PromptAction.CreateFolder)
        {
            CreateFolder(PromptFolder!, text);
            return;
        }

        var currentName = PromptEntry?.GetFileName() ?? PromptFolder!.Name;

        if (text != currentName)
        {
            Rename(PromptFolder, PromptEntry, text);
        }
    }
}
