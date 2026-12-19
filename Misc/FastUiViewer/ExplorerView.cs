using System.Diagnostics;
using System.Globalization;
using System.IO.Enumeration;
using ValveResourceFormat.IO;

namespace FastUi;

/// <summary>
/// Source 2 Viewer's Explorer: recent files and the packages of every installed Steam game, filtered by name and
/// opened with a double click.
/// </summary>
internal sealed class ExplorerView
{
    private const float RowHeight = 24;
    private const float IconSize = 16;

    // Respawn games customized the VPK format, so their packages cannot be opened
    private static readonly int[] UnsupportedApps = [1237970, 1454890, 1172470];

    /// <summary>A group of files: recent files, or the packages of one game.</summary>
    private sealed class Group(string title, string[] paths, string[] labels, int appId = 0)
    {
        public string Title { get; } = title;
        public int AppId { get; } = appId;
        public string[] Paths { get; } = paths;
        public string[] Labels { get; } = labels;
        public string[] Extensions { get; } = [.. paths.Select(static path => Path.GetExtension(path).TrimStart('.'))];
        public string CountText { get; } = Count(paths.Length);
        public bool Expanded = true;
    }

    /// <summary>A visible row: a group header, or one of its files.</summary>
    private readonly record struct Row(Group Group, int File);

    private readonly IconSet Icons;
    private readonly List<Group> Games = [];
    private readonly List<Row> Rows = [];
    private volatile Group[]? ScannedGames;
    private Group Recent;
    private Group Bookmarks;
    private readonly PopupMenu FileMenu = new();
    private string? MenuPath;
    private MenuItem[] FileMenuItems = [];
    private static readonly MenuItem[] BookmarkMenuItems = [new("Remove from bookmarks"), MenuItem.Separator, new("Reveal in File Explorer")];
    private static readonly MenuItem[] RecentMenuItems = [new("Add to bookmarks"), new("Remove from recent"), MenuItem.Separator, new("Reveal in File Explorer")];
    private static readonly MenuItem[] RecentBookmarkedMenuItems = [new("Remove from bookmarks"), new("Remove from recent"), MenuItem.Separator, new("Reveal in File Explorer")];
    private static readonly MenuItem[] GameMenuItems = [new("Add to bookmarks"), MenuItem.Separator, new("Reveal in File Explorer")];
    private static readonly MenuItem[] GameBookmarkedMenuItems = [new("Remove from bookmarks"), MenuItem.Separator, new("Reveal in File Explorer")];
    private string FilterText = string.Empty;
    private string AppliedFilter = string.Empty;
    private bool RowsDirty = true;
    private bool Scanning = true;
    private int Selected = -1;

    // Whether the list has the keyboard focus this frame, so Shift+F10 opens its selected row's menu
    private bool ListFocused;

    public ExplorerView(IconSet icons, Action wake)
    {
        Icons = icons;
        Recent = CreateRecentGroup();
        Bookmarks = CreateBookmarksGroup();

        var thread = new Thread(() =>
        {
            ScannedGames = ScanGames();
            wake();
        })
        {
            IsBackground = true,
            Name = "SteamScan",
        };
        thread.Start();
    }

    /// <summary>Called with the path of a file to open.</summary>
    public Action<string>? OpenFile { get; init; }

    public bool IsReady => !Scanning;

    /// <summary>Lists recent files again, after a file was opened.</summary>
    public void RefreshRecent()
    {
        Recent = CreateRecentGroup();
        Bookmarks = CreateBookmarksGroup();
        RowsDirty = true;
    }

    private static Group CreateBookmarksGroup()
    {
        var paths = AppSettings.BookmarkedFiles.ToArray();
        var labels = paths.Select(static path => VpkLink.IsVpkLink(path) ? path[VpkLink.Prefix.Length..] : path).ToArray();
        return new Group("Bookmarks", paths, labels);
    }

    private static Group CreateRecentGroup()
    {
        var paths = AppSettings.RecentFiles.ToArray();
        return new Group("Recent files", paths, paths);
    }

    private static Group[] ScanGames()
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MaxRecursionDepth = 6,
            BufferSize = 65536,
        };

        var games = GameFolderLocator.FindAllSteamGames()
            .Where(static game => !UnsupportedApps.Contains(game.AppID))
            .DistinctBy(static game => game.GamePath, StringComparer.OrdinalIgnoreCase)
            .OrderBy(static game => game.AppName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var groups = new Group?[games.Length];

        Parallel.For(0, games.Length, i =>
        {
            var game = games[i];
            var vpks = new FileSystemEnumerable<string>(game.GamePath, static (ref entry) => entry.ToSpecifiedFullPath(), options)
            {
                ShouldIncludePredicate = static (ref entry) => !entry.IsDirectory
                    && entry.FileName.EndsWith(".vpk", StringComparison.Ordinal)
                    && !entry.FileName.EndsWith("_bakeresourcecache.vpk", StringComparison.Ordinal)
                    && !PackageFileNames.IsArchiveChunk(entry.ToFullPath()),
            };

            var paths = vpks.Order(StringComparer.OrdinalIgnoreCase).ToArray();

            if (paths.Length > 0)
            {
                var labels = paths.Select(path => path[game.GamePath.Length..].Replace('\\', '/').TrimStart('/')).ToArray();
                groups[i] = new Group(game.AppName, paths, labels, game.AppID) { Expanded = false };
            }
        });

        return [.. groups.OfType<Group>()];
    }

    public void Build(Ui ui)
    {
        if (ScannedGames is { } scanned)
        {
            ScannedGames = null;
            Scanning = false;
            Games.AddRange(scanned);
            RowsDirty = true;
        }

        using var pane = ui.Node().Expand().FlowDir(Axis.Y).Enter();
        ui.DrawBackground(Theme.AppSoft);

        using (ui.Node().ExpandWidth().Height(40).PaddingX(10).Gap(10).AlignContentY(0.5f).Enter())
        {
            var field = ui.Node().ExpandWidth().Height(Sidebar.ControlHeight).PaddingX(8).AlignContentY(0.5f).Clip()
                .Background(Theme.AppMiddle, 4).Border(Theme.Border, 1, 4);
            ui.TextField(field, ref FilterText, "Filter packages\u2026", Theme.Contrast, Theme.ContrastSoft, Theme.Accent, out _);

            if (Scanning)
            {
                ui.Text("Scanning Steam libraries\u2026").TextColor(Theme.ContrastSoft);
            }
        }

        if (!string.Equals(FilterText, AppliedFilter, StringComparison.Ordinal))
        {
            AppliedFilter = FilterText;
            RowsDirty = true;
        }

        if (RowsDirty)
        {
            RowsDirty = false;
            Selected = -1;
            CollectRows();
        }

        var picked = FileMenu.Build(ui, FileMenuItems);

        if (picked >= 0 && FileMenuItems[picked].Label is { } label)
        {
            HandleFileMenu(label, MenuPath!);
        }

        var list = ui.Node().Expand().FlowDir(Axis.Y).PaddingY(4).ScrollY();

        ListFocused = list.Focusable(FocusKind.Keys);

        if (ListFocused && HandleKeys(ui, ListKeys.PageRows(ui, list, RowHeight)))
        {
            list.ScrollIntoView(ui.Px(4 + (Selected * RowHeight)), ui.Px(RowHeight));
        }

        var (first, last) = ui.VisibleRows(list, Rows.Count, RowHeight);

        using var scope = list.Enter();
        ui.Node(1, first * RowHeight);

        for (var i = first; i < last; i++)
        {
            using var id = ui.PushId(i);
            BuildRow(ui, Rows[i], i);
        }

        ui.Node(1, (Rows.Count - last) * RowHeight);
    }

    /// <summary>
    /// Keys of the focused list: arrows, Page Up, Page Down, Home and End move the selection, Left folds a group or
    /// goes to it from a file, Right unfolds a group or goes to its first file, and Enter toggles a group or opens a
    /// file. Returns true when the selection moved.
    /// </summary>
    private bool HandleKeys(Ui ui, int pageRows)
    {
        var moved = false;

        foreach (var key in ui.Input.Keys)
        {
            if (ListKeys.TryMove(key, Selected, Rows.Count, pageRows, out var target))
            {
                moved |= target != Selected;
                Selected = target;
                continue;
            }

            if (Selected < 0)
            {
                continue;
            }

            var row = Rows[Selected];
            var isHeader = row.File < 0;

            switch (key)
            {
                case UiKey.Left when isHeader && row.Group.Expanded:
                case UiKey.Right when isHeader && !row.Group.Expanded:
                case UiKey.Enter when isHeader:
                    // Folding changes only the rows below the header, so the selection stays on it
                    row.Group.Expanded = !row.Group.Expanded;
                    CollectRows();
                    break;
                case UiKey.Left when !isHeader:
                    while (Rows[Selected].File >= 0)
                    {
                        Selected--;
                    }

                    moved = true;
                    break;
                case UiKey.Right when isHeader && Selected + 1 < Rows.Count && Rows[Selected + 1].File >= 0:
                    Selected++;
                    moved = true;
                    break;
                case UiKey.Enter when !isHeader:
                    OpenFile?.Invoke(row.Group.Paths[row.File]);
                    break;
            }
        }

        return moved;
    }

    private MenuItem[] MenuItemsFor(Group group, string path)
    {
        var bookmarked = AppSettings.BookmarkedFiles.Contains(path);

        if (group == Bookmarks)
        {
            return BookmarkMenuItems;
        }

        if (group == Recent)
        {
            return bookmarked ? RecentBookmarkedMenuItems : RecentMenuItems;
        }

        return bookmarked ? GameBookmarkedMenuItems : GameMenuItems;
    }

    private void HandleFileMenu(string label, string path)
    {
        switch (label)
        {
            case "Add to bookmarks":
                AppSettings.AddBookmark(path);
                RefreshRecent();
                break;
            case "Remove from bookmarks":
                AppSettings.RemoveBookmark(path);
                RefreshRecent();
                break;
            case "Remove from recent":
                AppSettings.RemoveRecentFile(path);
                RefreshRecent();
                break;
            case "Reveal in File Explorer":
                RevealInFileExplorer(path);
                break;
        }
    }

    /// <summary>Selects the file on disk in File Explorer; a vpk: link reveals its outermost package.</summary>
    private static void RevealInFileExplorer(string path)
    {
        if (VpkLink.IsVpkLink(path))
        {
            path = VpkLink.Parse(path).PackagePaths[0];
        }

        GameFolderLocator.TryResolveSteamAppPath(path, out path, out _);

        // File Explorer does not select a file named with forward slashes
        path = Path.GetFullPath(path);

        if (File.Exists(path))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\""))?.Dispose();
        }
        else if (Directory.Exists(path))
        {
            Process.Start(new ProcessStartInfo(path + Path.DirectorySeparatorChar) { UseShellExecute = true, Verb = "open" })?.Dispose();
        }
    }

    private void CollectRows()
    {
        Rows.Clear();

        if (Bookmarks.Paths.Length > 0)
        {
            AddGroup(Bookmarks);
        }

        AddGroup(Recent);

        foreach (var game in Games)
        {
            AddGroup(game);
        }
    }

    private void AddGroup(Group group)
    {
        var filtering = AppliedFilter.Length > 0;
        var titleMatches = !filtering || group.Title.Contains(AppliedFilter, StringComparison.OrdinalIgnoreCase);
        var header = Rows.Count;

        // Recent files keep their header while empty, so the list says there are none
        if (!filtering && group == Recent)
        {
            Rows.Add(new Row(group, -1));
        }

        for (var i = 0; i < group.Labels.Length; i++)
        {
            if (!titleMatches && !group.Labels[i].Contains(AppliedFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (Rows.Count == header)
            {
                Rows.Add(new Row(group, -1));
            }

            // A filter shows every match, folded or not
            if (group.Expanded || filtering)
            {
                Rows.Add(new Row(group, i));
            }
        }
    }

    private void BuildRow(Ui ui, Row row, int index)
    {
        var node = ui.Node().ExpandWidth().Height(RowHeight).MarginX(4).Gap(6).AlignContentY(0.5f);

        if (row.File < 0)
        {
            node.PaddingX(6);

            if (index == Selected)
            {
                node.Background(Theme.HoverAccent, 4);
            }
            else if (node.OnHover())
            {
                node.Background(Theme.Border, 4);
            }

            if (node.OnClick())
            {
                row.Group.Expanded = !row.Group.Expanded;
                RowsDirty = true;
            }

            using var header = node.Enter();
            var chevron = row.Group.Expanded ? "ChevronDown" : "ChevronRight";
            ui.Node(10, 10).Image(Icons.Get(chevron, (int)ui.Px(10)), Theme.ContrastSoft);

            if (row.Group.AppId != 0 && Icons.GetGame(row.Group.AppId, (int)ui.Px(IconSize)) is { } gameIcon)
            {
                ui.Node(IconSize, IconSize).Image(gameIcon);
            }
            ui.Text(row.Group.Title).TextColor(Theme.Contrast);
            ui.Text(row.Group.CountText).TextColor(Theme.ContrastSoft);
            return;
        }

        node.PaddingLeft(26).PaddingRight(6);

        if (index == Selected)
        {
            node.Background(Theme.HoverAccent, 4);
        }
        else if (node.OnHover())
        {
            node.Background(Theme.Border, 4);
        }

        if (node.OnPress())
        {
            Selected = index;
        }

        if (node.OnDoubleClick())
        {
            OpenFile?.Invoke(row.Group.Paths[row.File]);
        }

        var rightClicked = node.OnRightClick();

        // Shift+F10 or the Menu key open the selected row's menu below it, with the first item highlighted
        if (rightClicked || (ListFocused && index == Selected && ui.TakeContextMenuKey()))
        {
            Selected = index;
            MenuPath = row.Group.Paths[row.File];
            FileMenuItems = MenuItemsFor(row.Group, MenuPath);

            if (rightClicked)
            {
                FileMenu.Open(new Vector2(ui.Input.MouseX, ui.Input.MouseY));
            }
            else
            {
                FileMenu.Open(new Vector2(node.Rect.X, node.Rect.Bottom), highlightFirst: true);
            }
        }

        using var scope = node.Enter();
        ui.Node(IconSize, IconSize).Image(Icons.ForExtension(row.Group.Extensions[row.File], (int)ui.Px(IconSize)));
        ui.Text(row.Group.Labels[row.File]).ExpandWidth();
    }

    private static string Count(int files) => files switch
    {
        0 => "(none)",
        1 => "(1 file)",
        _ => string.Create(CultureInfo.InvariantCulture, $"({files} files)"),
    };
}
