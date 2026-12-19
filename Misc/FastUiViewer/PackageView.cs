using ValvePak;

namespace FastUi;

/// <summary>
/// Package browser: folder tree on the left and the selected folder's contents on the right, both virtualized.
/// </summary>
internal sealed partial class PackageView : IDisposable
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
    /// <summary>A tree row: a folder, or a file of the folder above it.</summary>
    private readonly record struct TreeRow(PackageFolder Folder, FolderItem? File);

    private readonly List<TreeRow> VisibleRows = [];
    private readonly Stack<PackageFolder> BackHistory = [];
    private readonly Stack<PackageFolder> ForwardHistory = [];
    private bool VisibleRowsDirty = true;

    /// <summary>Scrolls the tree to the selected row on the next build, after a selection made from outside the tree.</summary>
    private bool RevealSelection;
    private string PathText = string.Empty;
    private PackageFolder SelectedFolder;

    // Whether the tree has the keyboard focus this frame, so Shift+F10 opens its selected row's menu
    private bool TreeFocused;
    /// <summary>Selected rows of the listing, and the one a Shift click extends the selection from.</summary>
    private readonly HashSet<FolderItem> Selection = [];
    private FolderItem? SelectionAnchor;
    private ContentMode Mode = AppSettings.PackageGridView ? ContentMode.Grid : ContentMode.List;
    private int GridSizeIndex = Math.Min(AppSettings.PackageGridSize, GridIconSizes.Length - 1);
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
        Expand(tree.Root);

        // Deleted files are only searched for between the files of chunk files
        DeletedFilesRecovered = tree.Package?.HasChunkFiles != true;

        // Same as the GUI: the package file name with its parent folder
        var parent = Path.GetFileName(Path.GetDirectoryName(tree.Path));
        RootLabel = string.IsNullOrEmpty(parent) ? tree.Root.Name : $"{parent}/{tree.Root.Name}";
    }

    /// <summary>Selects the folder at a path inside the package, if it exists.</summary>
    /// <summary>Shows a folder, or the folder of a file with the file selected.</summary>
    public void OpenFolder(string path)
    {
        RevealSelection = true;
        var folder = Tree.Root;

        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var child = folder.Folders.Find(candidate => candidate.Name.Equals(part, StringComparison.OrdinalIgnoreCase));

            if (child != null)
            {
                folder = child;
                continue;
            }

            var file = folder.Files.Find(candidate => candidate.GetFileName().Equals(part, StringComparison.OrdinalIgnoreCase));

            if (file != null)
            {
                folder.Expanded = true;
                VisibleRowsDirty = true;
                SelectFile(folder, file);
            }

            return;
        }

        SelectFolder(folder);
    }

    public bool GridMode
    {
        get => Mode == ContentMode.Grid;
        set => Mode = value ? ContentMode.Grid : ContentMode.List;
    }

    /// <summary>Starts a render thread, for grid previews and for files selected in the tree.</summary>
    public Func<RenderThread>? StartRenderThread { get; init; }

    /// <summary>Opens a file selected in the tree for the contents pane, rendering on the given thread.</summary>
    public Func<PackageEntry, RenderThread, FileView>? CreatePreview { get; init; }

    private Thumbnails? Previews;
    private FileView? Preview;
    private RenderThread? PreviewThread;

    /// <summary>File selected in the tree, previewed in <see cref="Preview"/> when it gets a quick preview.</summary>
    private PackageEntry? SelectedEntry;

    public void Build(Ui ui)
    {
        if (Job is { Done: true })
        {
            FinishJob();
        }

        if (Job != null)
        {
            BuildJob(ui);
            return;
        }

        if (Mode == ContentMode.Grid && Previews == null && StartRenderThread != null)
        {
            Previews = new Thumbnails(StartRenderThread(), Tree.Package!, (int)ui.Px(GridIconSizes[^1]));
        }

        Previews?.BeginFrame(ui);

        using var split = ui.Node().Expand().Enter();
        BuildTree(ui);
        BuildSplitter(ui);
        BuildContents(ui);
        BuildContextMenus(ui);
    }

    private void UpdateVisibleRows()
    {
        if (!VisibleRowsDirty)
        {
            return;
        }

        VisibleRows.Clear();
        AddVisible(Tree.Root);

        if (DeletedRoot != null)
        {
            AddVisible(DeletedRoot);
        }

        VisibleRowsDirty = false;
    }

    private void BuildTree(Ui ui)
    {
        UpdateVisibleRows();

        using var pane = ui.Node().Width(TreeWidth).ExpandHeight().FlowDir(Axis.Y).Enter();
        ui.DrawBackground(Theme.AppMiddle);

        // Shows the selected path; Enter goes to a typed folder or file path
        var pathBox = ui.Node().ExpandWidth().Height(26).PaddingX(6).AlignContentY(0.5f).Clip();
        ui.TextField(pathBox, ref PathText, "Search\u2026", Theme.Contrast, Theme.ContrastSoft, Theme.Accent, out var submitted);

        if (submitted)
        {
            OpenFolder(PathText.Replace('\\', '/'));
        }

        var scroll = ui.Node().Expand().FlowDir(Axis.Y).PaddingY(2).ScrollY();

        TreeFocused = scroll.Focusable(FocusKind.Keys);

        if (TreeFocused)
        {
            HandleTreeKeys(ui, ListKeys.PageRows(ui, scroll, TreeRowHeight));
        }

        var (first, last) = ui.VisibleRows(scroll, VisibleRows.Count, TreeRowHeight);

        if (RevealSelection && scroll.Rect.Height > 0)
        {
            RevealSelection = false;
            var index = FindSelectedRow();

            if (index >= 0)
            {
                scroll.ScrollIntoView(ui.Px(index * TreeRowHeight), ui.Px(TreeRowHeight));
            }
        }

        using var scope = scroll.Enter();
        ui.Node(1, first * TreeRowHeight);

        for (var i = first; i < last; i++)
        {
            var row = VisibleRows[i];

            if (row.File != null)
            {
                BuildTreeFileRow(ui, row.Folder, row.File);
            }
            else
            {
                BuildTreeRow(ui, row.Folder);
            }
        }

        ui.Node(1, (VisibleRows.Count - last) * TreeRowHeight);
    }

    /// <summary>
    /// Keys of the focused tree: arrows, Page Up, Page Down, Home and End move the selection, Left collapses a folder or
    /// goes to its parent, Right expands a folder or goes to its first child, and Enter opens a file or toggles a folder.
    /// </summary>
    private void HandleTreeKeys(Ui ui, int pageRows)
    {
        foreach (var key in ui.Input.Keys)
        {
            var index = FindSelectedRow();

            if (ListKeys.TryMove(key, index, VisibleRows.Count, pageRows, out var target))
            {
                SelectRow(target);
            }
            else if (index >= 0)
            {
                HandleTreeRowKey(key, index);
            }

            UpdateVisibleRows();
        }
    }

    private void HandleTreeRowKey(UiKey key, int index)
    {
        var row = VisibleRows[index];
        var folder = row.Folder;
        var isFolderRow = row.File == null;
        var canToggle = isFolderRow && folder.Parent != null;

        switch (key)
        {
            case UiKey.Left when canToggle && folder.Expanded:
                Toggle(folder);
                break;
            case UiKey.Left:
                SelectRow(ParentRow(index));
                break;
            case UiKey.Right when canToggle && !folder.Expanded && (folder.Folders.Count > 0 || folder.Files.Count > 0):
                Toggle(folder);
                break;
            case UiKey.Right when isFolderRow && folder.Expanded && index + 1 < VisibleRows.Count && RowDepth(VisibleRows[index + 1]) > RowDepth(row):
                SelectRow(index + 1);
                break;
            case UiKey.Enter when row.File != null:
                OpenEntry?.Invoke(row.File.Entry!);
                break;
            case UiKey.Enter when canToggle:
                Toggle(folder);
                break;
        }
    }

    private static int RowDepth(TreeRow row) => row.File == null ? row.Folder.Depth : row.Folder.Depth + 1;

    /// <summary>The closest folder row above <paramref name="index"/> that holds it, or <paramref name="index"/> for a top row.</summary>
    private int ParentRow(int index)
    {
        var depth = RowDepth(VisibleRows[index]);

        for (var i = index - 1; i >= 0; i--)
        {
            if (VisibleRows[i].File == null && VisibleRows[i].Folder.Depth < depth)
            {
                return i;
            }
        }

        return index;
    }

    private void SelectRow(int index)
    {
        var row = VisibleRows[index];

        if (row.File != null)
        {
            SelectFile(row.Folder, row.File.Entry!);
        }
        else
        {
            SelectFolder(row.Folder);
        }

        RevealSelection = true;
    }

    private int FindSelectedRow()
    {
        for (var i = 0; i < VisibleRows.Count; i++)
        {
            var row = VisibleRows[i];

            if (SelectedEntry != null && row.File?.Entry == SelectedEntry)
            {
                return i;
            }

            if (SelectedEntry == null && row.File == null && row.Folder == SelectedFolder)
            {
                return i;
            }
        }

        return -1;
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

        if (active)
        {
            using var scope = splitter.Enter();
            ui.Node(Size.Pixels(1), Size.Expand()).Background(Theme.Accent);
        }
    }

    private void AddVisible(PackageFolder folder)
    {
        VisibleRows.Add(new TreeRow(folder, null));

        if (!folder.Expanded)
        {
            return;
        }

        foreach (var child in folder.Folders)
        {
            AddVisible(child);
        }

        foreach (var item in folder.Items)
        {
            if (item.Entry != null)
            {
                VisibleRows.Add(new TreeRow(folder, item));
            }
        }
    }

    private void BuildTreeRow(Ui ui, PackageFolder folder)
    {
        var isRoot = folder.Parent == null;
        var indent = isRoot ? 4 : 4 + ((folder.Depth - 1) * IndentWidth);
        var row = ui.Node().ExpandWidth().Height(TreeRowHeight).MarginX(2).PaddingLeft(indent).Gap(4).AlignContentY(0.5f);

        if (folder == SelectedFolder && SelectedEntry == null)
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

        if (row.OnRightClick())
        {
            OpenFolderMenu(ui, folder);
        }
        else if (TreeFocused && SelectedEntry == null && folder == SelectedFolder && ui.TakeContextMenuKey())
        {
            KeyboardMenuPosition = new Vector2(row.Rect.X, row.Rect.Bottom);
            OpenFolderMenu(ui, folder);
        }

        if (row.OnDoubleClick() && !isRoot)
        {
            Toggle(folder);
        }

        using var scope = row.Enter();

        if (folder == Tree.Root)
        {
            ui.Node(TreeIconSize, TreeIconSize).Image(Icons.ForExtension("vpk", (int)ui.Px(TreeIconSize)));
            ui.Text(RootLabel).ExpandWidth();
            return;
        }

        if (isRoot)
        {
            ui.Node(TreeIconSize, TreeIconSize).Image(Icons.Get("Recover", (int)ui.Px(TreeIconSize)));
            ui.Text(folder.Name).ExpandWidth();
            return;
        }

        var expander = ui.Node(IndentWidth, IndentWidth);

        if (folder.Folders.Count > 0 || folder.Files.Count > 0)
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

    private void BuildTreeFileRow(Ui ui, PackageFolder folder, FolderItem file)
    {
        var indent = 4 + (folder.Depth * IndentWidth);
        var row = ui.Node().ExpandWidth().Height(TreeRowHeight).MarginX(2).PaddingLeft(indent).Gap(4).AlignContentY(0.5f);

        if (SelectedEntry == file.Entry)
        {
            row.Background(Theme.Border, 2);
        }
        else if (row.OnHover())
        {
            row.Background(Theme.AppSoft, 2);
        }

        if (row.OnPress())
        {
            SelectFile(folder, file.Entry!);
        }

        if (row.OnDoubleClick())
        {
            OpenEntry?.Invoke(file.Entry!);
        }

        if (row.OnRightClick())
        {
            OpenFileMenu(ui, file.Entry!);
        }
        else if (TreeFocused && file.Entry == SelectedEntry && ui.TakeContextMenuKey())
        {
            KeyboardMenuPosition = new Vector2(row.Rect.X, row.Rect.Bottom);
            OpenFileMenu(ui, file.Entry!);
        }

        using var scope = row.Enter();
        ui.Node(IndentWidth, IndentWidth);
        ui.Node(TreeIconSize, TreeIconSize).Image(Icons.ForExtension(file.Entry!.TypeName, (int)ui.Px(TreeIconSize)));
        ui.Text(file.Name).ExpandWidth();
    }

    /// <summary>Selects a file, showing it in the contents pane through its viewer when it gets a quick preview.</summary>
    private void SelectFile(PackageFolder folder, PackageEntry entry)
    {
        if (SelectedEntry == entry)
        {
            return;
        }

        if (SelectedFolder != folder)
        {
            SelectFolder(folder);
        }

        ClosePreview();
        SelectedEntry = entry;
        PathText = entry.GetFullPath();

        // Maps take long to load and nested packages would nest previews, so both only open in a tab
        if (CreatePreview == null || !AppSettings.QuickFilePreview || entry.TypeName is "vpk" or "vmap_c")
        {
            return;
        }

        if (PreviewThread == null)
        {
            PreviewThread = StartRenderThread!();
            PreviewThread.KeepAlive();
        }

        Preview = CreatePreview(entry, PreviewThread);
    }

    private void ClosePreview()
    {
        Preview?.Dispose();
        Preview = null;
        SelectedEntry = null;
    }

    private void Toggle(PackageFolder folder)
    {
        if (folder.Expanded)
        {
            folder.Expanded = false;
            VisibleRowsDirty = true;
            return;
        }

        Expand(folder);
    }

    /// <summary>Expands <paramref name="folder"/> and every lone subfolder below it, down to the first with a choice.</summary>
    private void Expand(PackageFolder folder)
    {
        folder.Expanded = true;

        while (folder.Files.Count == 0 && folder.Folders.Count == 1)
        {
            folder = folder.Folders[0];
            folder.Expanded = true;
        }

        VisibleRowsDirty = true;
    }

    private void SelectFolder(PackageFolder folder)
    {
        if (SelectedFolder == folder)
        {
            ClosePreview();
            return;
        }

        BackHistory.Push(SelectedFolder);
        ForwardHistory.Clear();
        ShowFolder(folder);
    }

    private void ShowFolder(PackageFolder folder)
    {
        ClosePreview();
        SearchResults = null;
        SelectedFolder = folder;
        PathText = folder.Parent == null ? string.Empty : folder.FullPath + "/";
        ClearSelection();
        ResetListScroll = true;

        for (var parent = folder.Parent; parent != null; parent = parent.Parent)
        {
            if (!parent.Expanded)
            {
                parent.Expanded = true;
                VisibleRowsDirty = true;
            }
        }
    }

    private void BuildContents(Ui ui)
    {
        using var pane = ui.Node().Expand().MarginTop(Theme.PaneGap).MarginRight(Theme.PaneGap).MarginBottom(Theme.PaneGap).FlowDir(Axis.Y).Enter();
        ui.DrawBackground(Theme.AppSoft, Theme.PaneRadius);
        BuildContentsBody(ui);
        ui.Node().Absolute(0, 0, 0, 0).MaskCorners(Theme.AppMiddle, Theme.PaneRadius);
    }

    private void BuildContentsBody(Ui ui)
    {
        BuildFind(ui);
        var items = ContentItems;

        // A selected file fills the pane with its viewer; the toolbar only serves the folder listing
        if (Preview != null)
        {
            Preview.Build(ui);
            return;
        }

        BuildToolbar(ui);

        if (Mode == ContentMode.List)
        {
            using (ui.Node().ExpandWidth().Height(26).PaddingX(14).Gap(16).AlignContentY(0.5f).Enter())
            {
                ui.SetTextColor(Theme.ContrastSoft);
                ui.Node(IconSize, 1);
                ColumnHeader(ui, "Name", SortColumn.Name, Size.Expand(), 0);
                ColumnHeader(ui, "Size", SortColumn.Size, 80, 1);
                ColumnHeader(ui, "Type", SortColumn.Type, 110, 0);
            }

            ui.Node(Size.Expand(), 1).Background(Theme.Border);
        }

        var list = ui.Node().Expand().FlowDir(Axis.Y).PaddingY(4).ScrollY();

        // A press on the empty part of the list acts on the shown folder, as rows take their own presses
        if (Tree.IsEditing && SearchResults == null && list.OnRightClick())
        {
            OpenFolderMenu(ui, SelectedFolder, hasItem: false);
        }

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

        if (SearchResults != null)
        {
            ui.Text(SearchSummary).ExpandWidth().TextColor(Theme.ContrastSoft);
            using var clear = ui.Node().Width(110).Enter();

            if (Sidebar.Button(ui, "Clear results"))
            {
                CloseSearchResults();
            }

            return;
        }

        var path = SelectedFolder.FullPath;

        if (SelectedFolder == Tree.Root)
        {
            path = RootLabel;
        }
        else if (SelectedFolder.Parent == null)
        {
            path = SelectedFolder.Name;
        }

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
            AppSettings.PackageGridView = mode == ContentMode.Grid;
            AppSettings.Save();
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
                AppSettings.PackageGridView = true;
                AppSettings.PackageGridSize = index;
                AppSettings.Save();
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
        HandleItemInput(ui, cell, item, index);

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

    public void Dispose()
    {
        FindDialog.Close();
        PromptDialog.Close();
        SearchCancel?.Cancel();
        SearchCancel?.Dispose();
        Previews?.Dispose();
        ClosePreview();
        PreviewThread?.Stop();
    }

    public bool IsReady => Job == null && !Searching && PendingResult == null && (Previews == null || !Previews.Busy) && (Preview == null || Preview.IsReady);

    /// <summary>Folder icon for null, otherwise the asset type icon of the entry.</summary>
    private void ItemIcon(Ui ui, PackageEntry? entry, float size)
    {
        // Balanced icons are centered in the node, so one larger than its slot keeps its center and spills evenly
        var pixels = (int)ui.Px(size);
        var image = entry == null ? Icons.Get("Folder", pixels, balanced: true) : Icons.ForExtension(entry.TypeName, pixels, balanced: true);
        ui.Node(size, size).Image(image);
    }

    private void ClearSelection()
    {
        Selection.Clear();
        SelectionAnchor = null;
    }

    /// <summary>A press selects the row, Ctrl adds or removes it and Shift selects the rows from the last one pressed.</summary>
    private void PressItem(Ui ui, FolderItem item, int index)
    {
        var input = ui.Input;

        if (input.Ctrl)
        {
            if (!Selection.Remove(item))
            {
                Selection.Add(item);
            }

            SelectionAnchor = item;
            return;
        }

        var items = ContentItems;

        if (input.Shift && SelectionAnchor != null && Array.IndexOf(items, SelectionAnchor) is >= 0 and var anchor)
        {
            Selection.Clear();

            for (var i = Math.Min(anchor, index); i <= Math.Max(anchor, index); i++)
            {
                Selection.Add(items[i]);
            }

            return;
        }

        Selection.Clear();
        Selection.Add(item);
        SelectionAnchor = item;
    }

    private void HandleItemInput(Ui ui, Node node, FolderItem item, int index)
    {
        if (node.OnRightClick())
        {
            // A right click outside the selection acts on that row alone
            if (!Selection.Contains(item))
            {
                Selection.Clear();
                Selection.Add(item);
                SelectionAnchor = item;
            }

            if (Selection.Count > 1 && !Tree.IsEditing)
            {
                OpenSelectionMenu(ui);
            }
            else if (item.Entry != null)
            {
                OpenFileMenu(ui, item.Entry);
            }
            else
            {
                OpenFolderMenu(ui, item.Folder!);
            }
        }

        if (Selection.Contains(item))
        {
            node.Background(Theme.HoverAccent, 4);
        }
        else if (node.OnHover())
        {
            node.Background(Theme.Border, 4);
        }

        if (node.OnPress())
        {
            PressItem(ui, item, index);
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

    private enum SortColumn
    {
        Name,
        Size,
        Type,
    }

    private SortColumn SortBy;
    private bool SortDescending;

    // The listing last sorted and its sorted copy, rebuilt when either or the order changes
    private FolderItem[]? SortSource;
    private FolderItem[] SortedItems = [];
    private (SortColumn, bool) SortedOrder;

    /// <summary>A column title that sorts by the column when clicked, and flips the order when clicked again.</summary>
    private void ColumnHeader(Ui ui, string title, SortColumn column, Size width, float align)
    {
        var header = ui.Node().Width(width).AlignContentX(align).AlignContentY(0.5f);

        if (header.OnClick())
        {
            SortDescending = SortBy == column && !SortDescending;
            SortBy = column;
        }

        using var scope = header.Enter();
        var active = SortBy == column && (column != SortColumn.Name || SortDescending);
        ui.Text(title).TextColor(active || header.OnHover() ? Theme.Contrast : Theme.ContrastSoft);
    }

    /// <summary>
    /// The listing in the chosen order. Sorting by name keeps folders first; size and type sort folders with the files,
    /// as Source 2 Viewer's list does.
    /// </summary>
    private FolderItem[] Sorted(FolderItem[] items)
    {
        if (SortBy == SortColumn.Name && !SortDescending)
        {
            return items;
        }

        if (items == SortSource && SortedOrder == (SortBy, SortDescending))
        {
            return SortedItems;
        }

        SortSource = items;
        SortedOrder = (SortBy, SortDescending);
        SortedItems = [.. items];
        SortItems(SortedItems, SortBy, SortDescending ? -1 : 1);
        return SortedItems;
    }

    private static void SortItems(FolderItem[] items, SortColumn column, int sign)
    {
        switch (column)
        {
            case SortColumn.Name:
                Array.Sort(items, (a, b) =>
                {
                    var folders = (a.Folder == null).CompareTo(b.Folder == null);
                    return folders != 0 ? folders : sign * string.CompareOrdinal(a.Name, b.Name);
                });
                break;
            case SortColumn.Size:
                Array.Sort(items, (a, b) => sign * ThenByName(a.Size.CompareTo(b.Size), a, b));
                break;
            case SortColumn.Type:
                Array.Sort(items, (a, b) => sign * ThenByName(string.CompareOrdinal(a.TypeText, b.TypeText), a, b));
                break;
        }
    }

    /// <summary>Orders equal rows by name, as Array.Sort is not stable.</summary>
    private static int ThenByName(int order, FolderItem a, FolderItem b) => order != 0 ? order : string.CompareOrdinal(a.Name, b.Name);

    private void BuildListRow(Ui ui, FolderItem item, int index)
    {
        var row = ui.Node().ExpandWidth().Height(ListRowHeight).MarginX(4).PaddingX(10).Gap(16).AlignContentY(0.5f);
        HandleItemInput(ui, row, item, index);

        using var scope = row.Enter();

        ItemIcon(ui, item.Entry, IconSize);

        ui.Text(item.Name).ExpandWidth();
        ui.SetTextColor(Theme.ContrastSoft);
        ui.Text(item.SizeText).Width(80).TextAlign(1);
        ui.Text(item.TypeText).Width(110);
    }
}
