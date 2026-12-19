using ValvePak;

namespace FastUi;

/// <summary>Source 2 Viewer's context menu of package files.</summary>
internal sealed partial class PackageView
{
    private static readonly MenuItem[] FileMenuItems =
    [
        new("Open"),
        MenuItem.Separator,
        new("Export as is"),
        new("Decompile & export"),
        MenuItem.Separator,
        new("Copy name"),
        new("Copy path"),
    ];

    private readonly PopupMenu FileMenu = new();
    private PackageEntry? MenuEntry;

    /// <summary>Called to save a file, decompiled when the flag is set.</summary>
    public Action<PackageEntry, bool>? ExportEntry { get; init; }

    private void OpenFileMenu(Ui ui, PackageEntry entry)
    {
        MenuEntry = entry;
        FileMenu.Open(new Vector2(ui.Input.MouseX, ui.Input.MouseY));
    }

    private void BuildFileMenu(Ui ui)
    {
        var entry = MenuEntry;

        switch (FileMenu.Build(ui, FileMenuItems))
        {
            case 0:
                OpenEntry?.Invoke(entry!);
                break;
            case 2:
                ExportEntry?.Invoke(entry!, false);
                break;
            case 3:
                ExportEntry?.Invoke(entry!, true);
                break;
            case 5:
                ui.Window.SetClipboard(entry!.GetFileName());
                break;
            case 6:
                ui.Window.SetClipboard(entry!.GetFullPath());
                break;
        }
    }
}
