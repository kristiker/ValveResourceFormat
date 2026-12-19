using ValvePak;

namespace FastUi;

/// <summary>Source 2 Viewer's context menus of package files and folders.</summary>
internal sealed partial class PackageView
{
    private static readonly MenuItem[] FileMenuItems =
    [
        new("Open"),
        new("Open without viewer"),
        new("Open with default app"),
        MenuItem.Separator,
        new("Export as is"),
        new("Decompile & export"),
        MenuItem.Separator,
        new("View asset info"),
        new("View package metadata"),
        new("Verify package contents"),
        MenuItem.Separator,
        new("Add to bookmarks"),
        new("Copy name"),
        new("Copy path"),
    ];

    private static readonly MenuItem[] FolderMenuItems =
    [
        new("Search in this folder"),
        new("View package metadata"),
        new("Verify package contents"),
        MenuItem.Separator,
        new("Copy name"),
        new("Copy path"),
    ];

    private readonly PopupMenu FileMenu = new();
    private readonly PopupMenu FolderMenu = new();
    private PackageEntry? MenuEntry;
    private PackageFolder? MenuFolder;

    /// <summary>Called to save a file, decompiled when the flag is set.</summary>
    public Action<PackageEntry, bool>? ExportEntry { get; init; }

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

    private void OpenFileMenu(Ui ui, PackageEntry entry)
    {
        MenuEntry = entry;
        FileMenu.Open(new Vector2(ui.Input.MouseX, ui.Input.MouseY));
    }

    private void OpenFolderMenu(Ui ui, PackageFolder folder)
    {
        MenuFolder = folder;
        FolderMenu.Open(new Vector2(ui.Input.MouseX, ui.Input.MouseY));
    }

    private void BuildContextMenus(Ui ui)
    {
        var entry = MenuEntry;

        switch (FileMenu.Build(ui, FileMenuItems))
        {
            case 0:
                OpenEntry?.Invoke(entry!);
                break;
            case 1:
                OpenEntryWithoutViewer?.Invoke(entry!);
                break;
            case 2:
                OpenEntryWithDefaultApp?.Invoke(entry!);
                break;
            case 4:
                ExportEntry?.Invoke(entry!, false);
                break;
            case 5:
                ExportEntry?.Invoke(entry!, true);
                break;
            case 7:
                ShowAssetInfo?.Invoke(entry!);
                break;
            case 8:
                ShowPackageMetadata?.Invoke();
                break;
            case 9:
                VerifyPackage?.Invoke();
                break;
            case 11:
                BookmarkEntry?.Invoke(entry!);
                break;
            case 12:
                ui.Window.SetClipboard(entry!.GetFileName());
                break;
            case 13:
                ui.Window.SetClipboard(entry!.GetFullPath());
                break;
        }

        var folder = MenuFolder;

        switch (FolderMenu.Build(ui, FolderMenuItems))
        {
            case 0:
                SelectFolder(folder!);
                OnlyInFolder = folder!.Parent != null;
                ShowFind();
                break;
            case 1:
                ShowPackageMetadata?.Invoke();
                break;
            case 2:
                VerifyPackage?.Invoke();
                break;
            case 4:
                ui.Window.SetClipboard(folder!.Name);
                break;
            case 5:
                ui.Window.SetClipboard(folder!.FullPath);
                break;
        }
    }
}
