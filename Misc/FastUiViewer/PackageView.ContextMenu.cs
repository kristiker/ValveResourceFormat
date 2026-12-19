using System.Runtime.InteropServices;
using ValvePak;

namespace FastUi;

/// <summary>Source 2 Viewer's context menus of package files and folders, and of an edited package.</summary>
internal sealed partial class PackageView
{
    private enum MenuCommand
    {
        None,
        Open,
        OpenWithoutViewer,
        OpenWithDefaultApp,
        Export,
        ExportFolder,
        DecompileFolder,
        Decompile,
        AssetInfo,
        PackageMetadata,
        VerifyPackage,
        RecoverDeleted,
        EditPackage,
        Bookmark,
        CopyName,
        CopyPath,
        CopyUrl,
        SearchInFolder,
        CreateFolder,
        AddFolder,
        AddFiles,
        Rename,
        Remove,
        Save,
        SaveAs,
    }

    private readonly PopupMenu ContextMenu = new();
    private readonly List<MenuItem> ContextItems = [];
    private readonly List<MenuCommand> ContextCommands = [];
    private PackageEntry? MenuEntry;
    private PackageFolder? MenuFolder;

    /// <summary>Called to save a file, decompiled when the flag is set.</summary>
    public Action<PackageEntry, bool>? ExportEntry { get; init; }

    /// <summary>Called to save the files of a folder, decompiled when the flag is set.</summary>
    public Action<PackageFolder, bool>? ExportFolder { get; init; }

    /// <summary>Called to open a file showing only its blocks and text.</summary>
    public Action<PackageEntry>? OpenEntryWithoutViewer { get; init; }

    /// <summary>Called to open a file in the app the system associates with its extension.</summary>
    public Action<PackageEntry>? OpenEntryWithDefaultApp { get; init; }

    /// <summary>Called to show the asset info of a file.</summary>
    public Action<PackageEntry>? ShowAssetInfo { get; init; }

    /// <summary>Called to show the package metadata.</summary>
    public Action? ShowPackageMetadata { get; init; }

    /// <summary>Called to check the package's checksums and signature.</summary>
    public Action? VerifyPackage { get; init; }

    /// <summary>Called to bookmark a file.</summary>
    public Action<PackageEntry>? BookmarkEntry { get; init; }

    /// <summary>Called to open this package for editing.</summary>
    public Action? EditPackage { get; init; }

    /// <summary>Called to save the edited package, asking for a file when the flag is set.</summary>
    public Action<bool>? SavePackage { get; init; }

    /// <summary>Whether this package can be opened for editing: read from a file and not edited already.</summary>
    private bool CanEdit => !Tree.IsEditing && Tree.FileOnDisk != null && Tree.Package != null;

    private void AddMenuItem(string label, MenuCommand command)
    {
        ContextItems.Add(new MenuItem(label));
        ContextCommands.Add(command);
    }

    private void AddMenuSeparator()
    {
        if (ContextCommands.Count > 0 && ContextCommands[^1] != MenuCommand.None)
        {
            ContextItems.Add(MenuItem.Separator);
            ContextCommands.Add(MenuCommand.None);
        }
    }

    private void OpenContextMenu(Ui ui)
    {
        ContextMenu.Open(new Vector2(ui.Input.MouseX, ui.Input.MouseY));
    }

    private void OpenFileMenu(Ui ui, PackageEntry entry)
    {
        MenuEntry = entry;
        MenuFolder = null;
        ContextItems.Clear();
        ContextCommands.Clear();

        if (Tree.IsEditing)
        {
            AddEditingItems(isFolder: false, isRoot: false, hasItem: true);
            OpenContextMenu(ui);
            return;
        }

        AddMenuItem("Open", MenuCommand.Open);
        AddMenuItem("Open without viewer", MenuCommand.OpenWithoutViewer);
        AddMenuItem("Open with default app", MenuCommand.OpenWithDefaultApp);
        AddMenuSeparator();
        AddMenuItem("Export as is", MenuCommand.Export);
        AddMenuItem("Decompile & export", MenuCommand.Decompile);
        AddMenuSeparator();
        AddMenuItem("View asset info", MenuCommand.AssetInfo);
        AddMenuItem("View package metadata", MenuCommand.PackageMetadata);
        AddMenuItem("Verify package contents", MenuCommand.VerifyPackage);
        AddMenuSeparator();
        AddMenuItem("Add to bookmarks", MenuCommand.Bookmark);
        AddMenuItem("Copy name", MenuCommand.CopyName);
        AddMenuItem("Copy path", MenuCommand.CopyPath);
        AddMenuItem("Copy URL", MenuCommand.CopyUrl);
        OpenContextMenu(ui);
    }

    /// <param name="hasItem">False for a press on the empty part of the list, which acts on the shown folder.</param>
    private void OpenFolderMenu(Ui ui, PackageFolder folder, bool hasItem = true)
    {
        MenuEntry = null;
        MenuFolder = folder;
        ContextItems.Clear();
        ContextCommands.Clear();

        var isRoot = folder == Tree.Root;

        if (Tree.IsEditing)
        {
            AddEditingItems(isFolder: true, isRoot, hasItem);
            OpenContextMenu(ui);
            return;
        }

        AddMenuItem("Search in this folder", MenuCommand.SearchInFolder);
        AddMenuSeparator();
        AddMenuItem("Export as is", MenuCommand.ExportFolder);
        AddMenuItem("Decompile & export", MenuCommand.DecompileFolder);
        AddMenuSeparator();
        AddMenuItem("View package metadata", MenuCommand.PackageMetadata);
        AddMenuItem("Verify package contents", MenuCommand.VerifyPackage);

        if (isRoot && !DeletedFilesRecovered)
        {
            AddMenuItem("Recover deleted files", MenuCommand.RecoverDeleted);
        }

        if (isRoot && CanEdit)
        {
            AddMenuItem("Edit this VPK", MenuCommand.EditPackage);
        }

        AddMenuSeparator();
        AddMenuItem("Copy name", MenuCommand.CopyName);
        AddMenuItem("Copy path", MenuCommand.CopyPath);
        AddMenuItem("Copy URL", MenuCommand.CopyUrl);
        OpenContextMenu(ui);
    }

    private void AddEditingItems(bool isFolder, bool isRoot, bool hasItem)
    {
        if (isFolder)
        {
            AddMenuItem("Create folder", MenuCommand.CreateFolder);
            AddMenuItem("Add existing folder", MenuCommand.AddFolder);
            AddMenuItem("Add existing files", MenuCommand.AddFiles);
        }

        if (hasItem && !isRoot)
        {
            AddMenuItem("Rename", MenuCommand.Rename);

            if (isFolder)
            {
                AddMenuItem("Remove this folder", MenuCommand.Remove);
            }
            else
            {
                AddMenuItem("Remove this file", MenuCommand.Remove);
            }
        }

        // Folders of an edited package may hold files not written to it yet, so only files are exported
        if (hasItem && !isFolder)
        {
            AddMenuSeparator();
            AddMenuItem("Export as is", MenuCommand.Export);
            AddMenuItem("Decompile & export", MenuCommand.Decompile);
        }

        AddMenuSeparator();
        AddMenuItem("Save", MenuCommand.Save);
        AddMenuItem("Save as", MenuCommand.SaveAs);
    }

    private void BuildContextMenus(Ui ui)
    {
        var picked = ContextMenu.Build(ui, CollectionsMarshal.AsSpan(ContextItems));

        if (picked < 0)
        {
            return;
        }

        var entry = MenuEntry;
        var folder = MenuFolder;

        switch (ContextCommands[picked])
        {
            case MenuCommand.Open:
                OpenEntry?.Invoke(entry!);
                break;
            case MenuCommand.OpenWithoutViewer:
                OpenEntryWithoutViewer?.Invoke(entry!);
                break;
            case MenuCommand.OpenWithDefaultApp:
                OpenEntryWithDefaultApp?.Invoke(entry!);
                break;
            case MenuCommand.Export:
                ExportEntry?.Invoke(entry!, false);
                break;
            case MenuCommand.ExportFolder:
                ExportFolder?.Invoke(folder!, false);
                break;
            case MenuCommand.DecompileFolder:
                ExportFolder?.Invoke(folder!, true);
                break;
            case MenuCommand.Decompile:
                ExportEntry?.Invoke(entry!, true);
                break;
            case MenuCommand.AssetInfo:
                ShowAssetInfo?.Invoke(entry!);
                break;
            case MenuCommand.PackageMetadata:
                ShowPackageMetadata?.Invoke();
                break;
            case MenuCommand.VerifyPackage:
                VerifyPackage?.Invoke();
                break;
            case MenuCommand.RecoverDeleted:
                RecoverDeletedFiles();
                break;
            case MenuCommand.EditPackage:
                EditPackage?.Invoke();
                break;
            case MenuCommand.Bookmark:
                BookmarkEntry?.Invoke(entry!);
                break;
            case MenuCommand.CopyName:
                var name = entry?.GetFileName() ?? folder!.Name;
                ui.Window.SetClipboard(name);
                break;
            case MenuCommand.CopyPath:
                var path = entry?.GetFullPath() ?? folder!.FullPath;
                ui.Window.SetClipboard(path);
                break;
            case MenuCommand.CopyUrl:
                var innerPath = entry?.GetFullPath() ?? folder!.FullPath;
                ui.Window.SetClipboard(Tree.GetLink(innerPath.Length == 0 ? null : innerPath));
                break;
            case MenuCommand.SearchInFolder:
                SelectFolder(folder!);
                OnlyInFolder = folder!.Parent != null;
                ShowFind();
                break;
            case MenuCommand.CreateFolder:
                OpenPrompt("New folder name", string.Empty, PromptAction.CreateFolder, folder!, null);
                break;
            case MenuCommand.AddFolder:
                AddExistingFolders(ui, folder!);
                break;
            case MenuCommand.AddFiles:
                AddExistingFiles(ui, folder!);
                break;
            case MenuCommand.Rename:
                var currentName = entry?.GetFileName() ?? folder!.Name;
                OpenPrompt("New name", currentName, PromptAction.Rename, folder, entry);
                break;
            case MenuCommand.Remove:
                RemoveItem(folder, entry);
                break;
            case MenuCommand.Save:
                SavePackage?.Invoke(false);
                break;
            case MenuCommand.SaveAs:
                SavePackage?.Invoke(true);
                break;
        }
    }
}
