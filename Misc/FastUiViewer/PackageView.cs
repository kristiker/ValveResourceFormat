namespace FastUi;

/// <summary>
/// Package browser: folder tree on the left and the selected folder's contents on the right, both virtualized.
/// </summary>
internal sealed class PackageView(PackageTree tree)
{
    private const float TreeRowHeight = 22;
    private const float ListRowHeight = 22;
    private const float IndentWidth = 14;

    private readonly List<PackageFolder> VisibleFolders = [];
    private bool VisibleFoldersDirty = true;
    private PackageFolder? SelectedFolder;
    private int SelectedItem = -1;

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
            row.Background(Theme.Hover, 3);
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

        Theme.FolderIcon(ui.Node(16, 14));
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

        using (ui.Node().ExpandWidth().Height(36).PaddingX(12).AlignContentY(0.5f).Enter())
        {
            ui.DrawBackground(Theme.AppMiddle);
            ui.Text(folder.Parent == null ? tree.Root.Name : folder.FullPath).ExpandWidth();
        }

        using (ui.Node().ExpandWidth().Height(26).PaddingX(12).Gap(16).AlignContentY(0.5f).Enter())
        {
            ui.SetTextColor(Theme.ContrastSoft);
            ui.Node(16, 1);
            ui.Text("Name").ExpandWidth();
            ui.Text("Size").Width(80).TextAlign(1);
            ui.Text("Type").Width(110);
        }

        ui.Node(Size.Expand(), 1).Background(Theme.Border);

        var list = ui.Node().Expand().FlowDir(Axis.Y).PaddingY(2).ScrollY();

        if (ResetListScroll)
        {
            list.ResetScroll();
            ResetListScroll = false;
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

    private void BuildListRow(Ui ui, FolderItem item, int index)
    {
        var row = ui.Node().ExpandWidth().Height(ListRowHeight).MarginX(4).PaddingX(8).Gap(16).AlignContentY(0.5f);

        if (index == SelectedItem)
        {
            row.Background(Theme.HoverAccent, 3);
        }
        else if (row.OnHover())
        {
            row.Background(Theme.Hover, 3);
        }

        if (row.OnPress())
        {
            SelectedItem = index;
        }

        if (row.OnDoubleClick() && item.Folder != null)
        {
            SelectFolder(item.Folder);
        }

        using var scope = row.Enter();

        if (item.Folder != null)
        {
            Theme.FolderIcon(ui.Node(16, 14));
        }
        else
        {
            Theme.FileIcon(ui.Node(16, 14));
        }

        ui.Text(item.Name).ExpandWidth();
        ui.SetTextColor(Theme.ContrastSoft);
        ui.Text(item.SizeText).Width(80).TextAlign(1);
        ui.Text(item.TypeText).Width(110);
    }
}
