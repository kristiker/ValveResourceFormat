namespace FastUi;

/// <summary>
/// Package browser: folder tree on the left and the selected folder's contents on the right, both virtualized.
/// </summary>
internal sealed class PackageView(PackageTree tree, IconSet icons)
{
    private const float TreeRowHeight = 22;
    private const float ListRowHeight = 22;
    private const float IndentWidth = 14;
    private const float GridCellWidth = 104;
    private const float GridCellHeight = 96;
    private const float IconSize = 16;
    private const float GridIconSize = 48;

    private enum ContentMode
    {
        List,
        Grid,
    }

    private readonly List<PackageFolder> VisibleFolders = [];
    private bool VisibleFoldersDirty = true;
    private PackageFolder? SelectedFolder;
    private int SelectedItem = -1;
    private ContentMode Mode = ContentMode.List;

    public bool GridMode
    {
        get => Mode == ContentMode.Grid;
        set => Mode = value ? ContentMode.Grid : ContentMode.List;
    }

    public PackageTree Tree => tree;

    public void Build(Ui ui)
    {
        SelectedFolder ??= tree.Root;

        using var split = ui.Node().Expand().Enter();
        BuildTree(ui);
        ui.Node(Size.Pixels(1), Size.Expand()).Background(Theme.Border);
        BuildContents(ui);
    }

    private void BuildTree(Ui ui)
    {
        if (VisibleFoldersDirty)
        {
            VisibleFolders.Clear();
            AddVisible(tree.Root);
            VisibleFoldersDirty = false;
        }

        var scroll = ui.Node().Width(320).ExpandHeight().FlowDir(Axis.Y).PaddingY(4).ScrollY();
        var (first, last) = ui.VisibleRows(scroll, VisibleFolders.Count, TreeRowHeight);

        using var scope = scroll.Enter();
        ui.DrawBackground(Theme.AppMiddle);
        ui.Node(1, first * TreeRowHeight);

        for (var i = first; i < last; i++)
        {
            BuildTreeRow(ui, VisibleFolders[i]);
        }

        ui.Node(1, (VisibleFolders.Count - last) * TreeRowHeight);
    }

    private void AddVisible(PackageFolder folder)
    {
        VisibleFolders.Add(folder);

        if (!folder.Expanded)
        {
            return;
        }

        foreach (var child in folder.Folders)
        {
            AddVisible(child);
        }
    }

    private void BuildTreeRow(Ui ui, PackageFolder folder)
    {
        var row = ui.Node().ExpandWidth().Height(TreeRowHeight).MarginX(4).PaddingLeft(4 + (folder.Depth * IndentWidth)).Gap(4).AlignContentY(0.5f);
        var selected = folder == SelectedFolder;

        if (selected)
        {
            row.Background(Theme.HoverAccent, 3);
        }
        else if (row.OnHover())
        {
            row.Background(Theme.Border, 3);
        }

        if (row.OnPress())
        {
            SelectFolder(folder);
        }

        if (row.OnDoubleClick())
        {
            Toggle(folder);
        }

        using var scope = row.Enter();
        var expander = ui.Node(12, 12);

        if (folder.Folders.Count > 0)
        {
            Theme.Expander(expander, folder.Expanded);

            if (expander.OnClick())
            {
                Toggle(folder);
            }
        }

        ItemIcon(ui, null, IconSize);
        ui.Text(folder.Name).ExpandWidth().TextColor(selected ? Theme.Contrast : Theme.ContrastSoft);
    }

    private void Toggle(PackageFolder folder)
    {
        folder.Expanded = !folder.Expanded;
        VisibleFoldersDirty = true;
    }

    private void SelectFolder(PackageFolder folder)
    {
        if (SelectedFolder == folder)
        {
            return;
        }

        SelectedFolder = folder;
        SelectedItem = -1;
        ResetListScroll = true;

        for (var parent = folder.Parent; parent != null; parent = parent.Parent)
        {
            if (!parent.Expanded)
            {
                parent.Expanded = true;
                VisibleFoldersDirty = true;
            }
        }
    }

    private bool ResetListScroll;

    private void BuildContents(Ui ui)
    {
        var folder = SelectedFolder!;
        var items = folder.Items;

        using var pane = ui.Node().Expand().FlowDir(Axis.Y).Enter();
        ui.DrawBackground(Theme.AppSoft);

        using (ui.Node().ExpandWidth().Height(36).PaddingX(12).Gap(4).AlignContentY(0.5f).Enter())
        {
            ui.DrawBackground(Theme.AppMiddle);
            ui.Text(folder.Parent == null ? tree.Root.Name : folder.FullPath).ExpandWidth();
            ModeButton(ui, "List", ContentMode.List);
            ModeButton(ui, "Grid", ContentMode.Grid);
        }

        if (Mode == ContentMode.List)
        {
            using (ui.Node().ExpandWidth().Height(26).PaddingX(12).Gap(16).AlignContentY(0.5f).Enter())
            {
                ui.SetTextColor(Theme.ContrastSoft);
                ui.Node(16, 1);
                ui.Text("Name").ExpandWidth();
                ui.Text("Size").Width(80).TextAlign(1);
                ui.Text("Type").Width(110);
            }

            ui.Node(Size.Expand(), 1).Background(Theme.Border);
        }

        var list = ui.Node().Expand().FlowDir(Axis.Y).PaddingY(2).ScrollY();

        if (ResetListScroll)
        {
            list.ResetScroll();
            ResetListScroll = false;
        }

        if (Mode == ContentMode.Grid)
        {
            BuildGrid(ui, list, items);
            return;
        }

        var (first, last) = ui.VisibleRows(list, items.Length, ListRowHeight);

        using var scope = list.Enter();
        ui.Node(1, first * ListRowHeight);

        for (var i = first; i < last; i++)
        {
            BuildListRow(ui, items[i], i);
        }

        ui.Node(1, (items.Length - last) * ListRowHeight);
    }

    private void ModeButton(Ui ui, string label, ContentMode mode)
    {
        var active = Mode == mode;
        var button = ui.Text(label).Padding(10, 4).TextColor(active ? Theme.Contrast : Theme.ContrastSoft);

        if (active)
        {
            button.Background(Theme.AppSoft, 4);
        }
        else if (button.OnHover())
        {
            button.Background(Theme.Border, 4);
        }

        if (button.OnClick() && !active)
        {
            Mode = mode;
            ResetListScroll = true;
        }
    }

    private void BuildGrid(Ui ui, Node list, FolderItem[] items)
    {
        var width = list.Rect.Width > 0 ? list.Rect.Width : ui.WindowWidth - ui.Px(320);
        var columns = Math.Max(1, (int)(width / ui.Px(GridCellWidth)));
        var rows = (items.Length + columns - 1) / columns;
        var (first, last) = ui.VisibleRows(list, rows, GridCellHeight);

        using var scope = list.Enter();
        ui.Node(1, first * GridCellHeight);

        for (var row = first; row < last; row++)
        {
            using var gridRow = ui.Node().ExpandWidth().Height(GridCellHeight).PaddingX(4).Enter();
            var end = Math.Min(items.Length, (row + 1) * columns);

            for (var i = row * columns; i < end; i++)
            {
                BuildGridCell(ui, items[i], i);
            }
        }

        ui.Node(1, (rows - last) * GridCellHeight);
    }

    private void BuildGridCell(Ui ui, FolderItem item, int index)
    {
        var cell = ui.Node(GridCellWidth, GridCellHeight).FlowDir(Axis.Y).Padding(6).Gap(6).AlignContentX(0.5f);
        HandleItemInput(cell, item, index);

        using var scope = cell.Enter();
        ItemIcon(ui, item.Entry, GridIconSize);

        ui.Text(item.Name).ExpandWidth().TextAlign(0.5f);
        ui.Text(item.SizeText).ExpandWidth().TextAlign(0.5f).TextColor(Theme.ContrastSoft);
    }

    /// <summary>Folder icon for null, otherwise the asset type icon of the entry.</summary>
    private void ItemIcon(Ui ui, ValvePak.PackageEntry? entry, float size)
    {
        var pixels = (int)ui.Px(size);
        var image = entry == null ? icons.Get("Folder", pixels) : icons.ForExtension(entry.TypeName, pixels);
        ui.Node(size, size).Image(image);
    }

    private void HandleItemInput(Node node, FolderItem item, int index)
    {
        if (index == SelectedItem)
        {
            node.Background(Theme.HoverAccent, 4);
        }
        else if (node.OnHover())
        {
            node.Background(Theme.Border, 4);
        }

        if (node.OnPress())
        {
            SelectedItem = index;
        }

        if (node.OnDoubleClick() && item.Folder != null)
        {
            SelectFolder(item.Folder);
        }
    }

    private void BuildListRow(Ui ui, FolderItem item, int index)
    {
        var row = ui.Node().ExpandWidth().Height(ListRowHeight).MarginX(4).PaddingX(8).Gap(16).AlignContentY(0.5f);
        HandleItemInput(row, item, index);

        using var scope = row.Enter();

        ItemIcon(ui, item.Entry, IconSize);

        ui.Text(item.Name).ExpandWidth();
        ui.SetTextColor(Theme.ContrastSoft);
        ui.Text(item.SizeText).Width(80).TextAlign(1);
        ui.Text(item.TypeText).Width(110);
    }
}
