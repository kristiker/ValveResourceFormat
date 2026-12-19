using ValvePak;

namespace FastUi;

/// <summary>
/// Package browser: folder tree on the left and the selected folder's contents on the right, both virtualized.
/// </summary>
internal sealed class PackageView : IDisposable
{
    private const float MinTreeWidth = 160;
    private const float MinContentWidth = 240;
    private const float TreeRowHeight = 26;
    private const float ListRowHeight = 24;
    private const float IndentWidth = 16;
    private const float IconSize = 16;
    private const float TreeIconSize = 20;
    private const float ToolbarHeight = 40;

    /// <summary>Grid icon sizes the slider snaps to, in logical pixels.</summary>
    private static readonly float[] GridIconSizes = [32, 48, 64, 96, 128];

    private enum ContentMode
    {
        List,
        Grid,
    }

    private readonly PackageTree Tree;
    private readonly IconSet Icons;
    private readonly Font SmallFont;
    private readonly string RootLabel;
    private readonly List<PackageFolder> VisibleFolders = [];
    private readonly Stack<PackageFolder> BackHistory = [];
    private readonly Stack<PackageFolder> ForwardHistory = [];
    private bool VisibleFoldersDirty = true;
    private PackageFolder SelectedFolder;
    private int SelectedItem = -1;
    private ContentMode Mode = ContentMode.List;
    private int GridSizeIndex = 1;
    private bool DraggingSlider;
    private bool ResetListScroll;
    private float TreeWidth = 300;
    private float? SplitterDragStartWidth;

    /// <summary>Called when a file is double-clicked.</summary>
    public Action<PackageEntry>? OpenEntry { get; init; }

    public PackageView(PackageTree tree, IconSet icons, Font smallFont)
    {
        Tree = tree;
        Icons = icons;
        SmallFont = smallFont;
        SelectedFolder = tree.Root;

        // Same as the GUI: the package file name with its parent folder
        var parent = Path.GetFileName(Path.GetDirectoryName(tree.Path));
        RootLabel = string.IsNullOrEmpty(parent) ? tree.Root.Name : $"{parent}/{tree.Root.Name}";
    }

    /// <summary>Selects the folder at a path inside the package, if it exists.</summary>
    public void OpenFolder(string path)
    {
        var folder = Tree.Root;

        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var child = folder.Folders.Find(candidate => candidate.Name.Equals(part, StringComparison.OrdinalIgnoreCase));
            if (child == null)
            {
                return;
            }

            folder = child;
        }

        SelectFolder(folder);
    }

    public bool GridMode
    {
        get => Mode == ContentMode.Grid;
        set => Mode = value ? ContentMode.Grid : ContentMode.List;
    }

    /// <summary>Starts a render thread for previews, which are made the first time the grid shows.</summary>
    public Func<RenderThread>? StartRenderThread { get; init; }

    private Thumbnails? Previews;

    public void Build(Ui ui)
    {
        if (Mode == ContentMode.Grid && Previews == null && StartRenderThread != null)
        {
            Previews = new Thumbnails(StartRenderThread(), Tree.Package!, (int)ui.Px(GridIconSizes[^1]));
        }

        Previews?.BeginFrame(ui);

        using var split = ui.Node().Expand().Enter();
        BuildTree(ui);
        BuildSplitter(ui);
        BuildContents(ui);
    }

    private void BuildTree(Ui ui)
    {
        if (VisibleFoldersDirty)
        {
            VisibleFolders.Clear();
            AddVisible(Tree.Root);
            VisibleFoldersDirty = false;
        }

        using var pane = ui.Node().Width(TreeWidth).ExpandHeight().FlowDir(Axis.Y).Enter();
        ui.DrawBackground(Theme.AppMiddle);

        using (ui.Node().ExpandWidth().Height(26).PaddingX(6).AlignContentY(0.5f).Enter())
        {
            ui.Text("Search\u2026").TextColor(Theme.ContrastSoft);
        }

        var scroll = ui.Node().Expand().FlowDir(Axis.Y).PaddingY(2).ScrollY();
        var (first, last) = ui.VisibleRows(scroll, VisibleFolders.Count, TreeRowHeight);

        using var scope = scroll.Enter();
        ui.Node(1, first * TreeRowHeight);

        for (var i = first; i < last; i++)
        {
            BuildTreeRow(ui, VisibleFolders[i]);
        }

        ui.Node(1, (VisibleFolders.Count - last) * TreeRowHeight);
    }

    /// <summary>Divider between tree and contents that resizes the tree when dragged.</summary>
    private void BuildSplitter(Ui ui)
    {
        var splitter = ui.Node().Width(5).ExpandHeight().AlignContentX(1).Background(Theme.AppMiddle).Cursor(UiCursor.ResizeHorizontal);
        var active = splitter.OnHover();

        if (splitter.OnDrag(out var delta))
        {
            SplitterDragStartWidth ??= TreeWidth;
            var maxWidth = MathF.Max(MinTreeWidth, (ui.WindowWidth / ui.Scale) - MinContentWidth);
            TreeWidth = Math.Clamp(SplitterDragStartWidth.Value + delta.X, MinTreeWidth, maxWidth);
            active = true;
        }
        else
        {
            SplitterDragStartWidth = null;
        }

        using var scope = splitter.Enter();
        ui.Node(Size.Pixels(1), Size.Expand()).Background(active ? Theme.Accent : Theme.Border);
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
        var isRoot = folder.Parent == null;
        var indent = isRoot ? 4 : 4 + ((folder.Depth - 1) * IndentWidth);
        var row = ui.Node().ExpandWidth().Height(TreeRowHeight).MarginX(2).PaddingLeft(indent).Gap(4).AlignContentY(0.5f);

        if (folder == SelectedFolder)
        {
            row.Background(Theme.Border, 2);
        }
        else if (row.OnHover())
        {
            row.Background(Theme.AppSoft, 2);
        }

        if (row.OnPress())
        {
            SelectFolder(folder);
        }

        if (row.OnDoubleClick() && !isRoot)
        {
            Toggle(folder);
        }

        using var scope = row.Enter();

        if (isRoot)
        {
            ui.Node(TreeIconSize, TreeIconSize).Image(Icons.ForExtension("vpk", (int)ui.Px(TreeIconSize)));
            ui.Text(RootLabel).ExpandWidth();
            return;
        }

        var expander = ui.Node(IndentWidth, IndentWidth);

        if (folder.Folders.Count > 0)
        {
            var chevron = folder.Expanded ? "ChevronDown" : "ChevronRight";
            expander.Image(Icons.Get(chevron, (int)ui.Px(10)), Theme.ContrastSoft);

            if (expander.OnClick())
            {
                Toggle(folder);
            }
        }

        ui.Node(TreeIconSize, TreeIconSize).Image(Icons.Get("Folder", (int)ui.Px(TreeIconSize)));
        ui.Text(folder.Name).ExpandWidth();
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

        BackHistory.Push(SelectedFolder);
        ForwardHistory.Clear();
        ShowFolder(folder);
    }

    private void ShowFolder(PackageFolder folder)
    {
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

    private void BuildContents(Ui ui)
    {
        var items = SelectedFolder.Items;

        using var pane = ui.Node().Expand().FlowDir(Axis.Y).Enter();
        ui.DrawBackground(Theme.AppSoft);
        BuildToolbar(ui);

        if (Mode == ContentMode.List)
        {
            using (ui.Node().ExpandWidth().Height(26).PaddingX(14).Gap(16).AlignContentY(0.5f).Enter())
            {
                ui.SetTextColor(Theme.ContrastSoft);
                ui.Node(IconSize, 1);
                ui.Text("Name").ExpandWidth();
                ui.Text("Size").Width(80).TextAlign(1);
                ui.Text("Type").Width(110);
            }

            ui.Node(Size.Expand(), 1).Background(Theme.Border);
        }

        var list = ui.Node().Expand().FlowDir(Axis.Y).PaddingY(4).ScrollY();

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

    private void BuildToolbar(Ui ui)
    {
        using var toolbar = ui.Node().ExpandWidth().Height(ToolbarHeight).PaddingX(8).Gap(4).AlignContentY(0.5f).Enter();

        if (NavigationButton(ui, "NavigateBack", BackHistory.Count > 0))
        {
            ForwardHistory.Push(SelectedFolder);
            ShowFolder(BackHistory.Pop());
        }

        if (NavigationButton(ui, "NavigateForward", ForwardHistory.Count > 0))
        {
            BackHistory.Push(SelectedFolder);
            ShowFolder(ForwardHistory.Pop());
        }

        ui.Node(8, 1);
        RadioButton(ui, "List", ContentMode.List);
        RadioButton(ui, "Grid", ContentMode.Grid);
        ui.Node(12, 1);
        BuildSizeSlider(ui);
        ui.Node(12, 1);

        var path = SelectedFolder.Parent == null ? RootLabel : SelectedFolder.FullPath;
        ui.Text(path).ExpandWidth().TextColor(Theme.ContrastSoft);
    }

    private bool NavigationButton(Ui ui, string icon, bool enabled)
    {
        var pixels = (int)ui.Px(18);
        var image = enabled ? Icons.Get(icon, pixels) : Icons.GetGrayscale(icon, pixels);
        var button = ui.Node(28, 28).Background(Theme.AppMiddle, 4).Border(Theme.Border, 1, 4).Image(image, enabled ? Theme.Contrast : Theme.Disabled);

        if (enabled && button.OnHover())
        {
            button.Background(Theme.HoverAccent, 4);
        }

        return enabled && button.OnClick();
    }

    private void RadioButton(Ui ui, string label, ContentMode mode)
    {
        var active = Mode == mode;
        var radio = ui.Node().Height(28).PaddingX(4).Gap(5).AlignContentY(0.5f);
        var ring = radio.OnHover() ? Theme.Accent : Theme.ContrastSoft;

        if (radio.OnClick() && !active)
        {
            Mode = mode;
            ResetListScroll = true;
        }

        using var scope = radio.Enter();
        var circle = ui.Node(14, 14).StrokeRect(0, 0, 14, 14, ring, 1, 7);

        if (active)
        {
            circle.FillRect(4, 4, 6, 6, Theme.Accent, 3);
        }

        ui.Text(label);
    }

    private void BuildSizeSlider(Ui ui)
    {
        const float Width = 120;
        const float Inset = 6;

        var slider = ui.Node(Width, 28);

        if (slider.OnPress())
        {
            DraggingSlider = true;
        }

        if (!ui.Input.MouseDown)
        {
            DraggingSlider = false;
        }

        var steps = GridIconSizes.Length - 1;

        if (DraggingSlider && slider.Rect.Width > 0)
        {
            var inset = ui.Px(Inset);
            var t = Math.Clamp((ui.Input.MouseX - slider.Rect.X - inset) / (slider.Rect.Width - (2 * inset)), 0, 1);
            var index = (int)MathF.Round(t * steps);

            if (index != GridSizeIndex)
            {
                GridSizeIndex = index;
                Mode = ContentMode.Grid;
            }
        }

        var track = Width - (2 * Inset);
        slider.FillRect(Inset, 10, track, 3, Theme.ContrastSoft, 1.5f);

        for (var i = 0; i <= steps; i++)
        {
            slider.FillRect(Inset + (track * i / steps), 19, 1, 3, Theme.ContrastSoft);
        }

        var thumbX = Inset + (track * GridSizeIndex / steps);
        slider.FillRect(thumbX - 4, 4, 8, 15, Theme.Accent, 3);
    }

    private void BuildGrid(Ui ui, Node list, FolderItem[] items)
    {
        var iconSize = GridIconSizes[GridSizeIndex];
        var cellWidth = iconSize + 64;
        var cellHeight = iconSize + 46;

        var width = list.Rect.Width > 0 ? list.Rect.Width : ui.WindowWidth - ui.Px(TreeWidth);
        var columns = Math.Max(1, (int)((width - ui.Px(16)) / ui.Px(cellWidth)));
        var rows = (items.Length + columns - 1) / columns;
        var (first, last) = ui.VisibleRows(list, rows, cellHeight);

        using var scope = list.Enter();
        ui.Node(1, first * cellHeight);

        for (var row = first; row < last; row++)
        {
            using var gridRow = ui.Node().ExpandWidth().Height(cellHeight).PaddingX(8).Enter();
            var end = Math.Min(items.Length, (row + 1) * columns);

            for (var i = row * columns; i < end; i++)
            {
                BuildGridCell(ui, items[i], i, cellWidth, cellHeight, iconSize);
            }
        }

        ui.Node(1, (rows - last) * cellHeight);
    }

    private void BuildGridCell(Ui ui, FolderItem item, int index, float width, float height, float iconSize)
    {
        var cell = ui.Node(width, height).FlowDir(Axis.Y).Padding(8).Gap(4).AlignContentX(0.5f);
        HandleItemInput(cell, item, index);

        using var scope = cell.Enter();
        GridIcon(ui, item.Entry, iconSize);

        // Pull every name up by the empty rows under the reference icon, the same for all icons so names stay on one line
        ui.Text(item.Name).ExpandWidth().TextAlign(0.5f).MarginTop(-Icons.BalancedBottomInset * iconSize);
        ui.SetFont(SmallFont);
        ui.Text(item.SizeText).ExpandWidth().TextAlign(0.5f).TextColor(Theme.ContrastSoft);
    }

    /// <summary>Preview of the entry once rendered, otherwise its icon.</summary>
    private void GridIcon(Ui ui, PackageEntry? entry, float size)
    {
        if (entry != null && Previews is { Atlas: not 0 } previews && Thumbnails.Supports(entry) && previews.TryGet(entry, out var uv))
        {
            ui.Node(size, size).Texture(previews.Atlas, uv);
            return;
        }

        ItemIcon(ui, entry, size);
    }

    public void Dispose() => Previews?.Dispose();

    public bool IsReady => Previews == null || !Previews.Busy;

    /// <summary>Folder icon for null, otherwise the asset type icon of the entry.</summary>
    private void ItemIcon(Ui ui, PackageEntry? entry, float size)
    {
        // Balanced icons are centered in the node, so one larger than its slot keeps its center and spills evenly
        var pixels = (int)ui.Px(size);
        var image = entry == null ? Icons.Get("Folder", pixels, balanced: true) : Icons.ForExtension(entry.TypeName, pixels, balanced: true);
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

        if (!node.OnDoubleClick())
        {
            return;
        }

        if (item.Folder != null)
        {
            SelectFolder(item.Folder);
        }
        else if (item.Entry != null)
        {
            OpenEntry?.Invoke(item.Entry);
        }
    }

    private void BuildListRow(Ui ui, FolderItem item, int index)
    {
        var row = ui.Node().ExpandWidth().Height(ListRowHeight).MarginX(4).PaddingX(10).Gap(16).AlignContentY(0.5f);
        HandleItemInput(row, item, index);

        using var scope = row.Enter();

        ItemIcon(ui, item.Entry, IconSize);

        ui.Text(item.Name).ExpandWidth();
        ui.SetTextColor(Theme.ContrastSoft);
        ui.Text(item.SizeText).Width(80).TextAlign(1);
        ui.Text(item.TypeText).Width(110);
    }
}
