using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Enumeration;
using ValveKeyValue;
using ValveResourceFormat.IO;

namespace FastUi;

/// <summary>
/// Source 2 Viewer's Explorer: recent files and the packages of every installed Steam game, filtered by name and
/// opened with a double click.
/// </summary>
internal sealed class ExplorerView
{
    private const float RowHeight = 26;
    private const float IconSize = 24;

    // Respawn games customized the VPK format, so their packages cannot be opened
    private static readonly int[] UnsupportedApps = [1237970, 1454890, 1172470];

    /// <summary>The icon of a row: a game's icon when it has one, else a named icon, else the icon of an extension.</summary>
    private readonly record struct RowIcon(int AppId, string? Name, string? Extension);

    /// <summary>A group of files: bookmarks, recent files, or the packages of one game.</summary>
    private sealed class Group(string title, RowIcon icon, string[] paths, string[] labels, RowIcon[] icons)
    {
        public string Title { get; } = title;
        public RowIcon Icon { get; } = icon;
        public string[] Paths { get; } = paths;
        public string[] Labels { get; } = labels;
        public RowIcon[] Icons { get; } = icons;
        public bool Expanded = true;
    }

    /// <summary>A package found in a game folder, with its label and sort priority among the game's packages.</summary>
    private readonly record struct GameFile(string Path, string Label, RowIcon Icon, int Priority);

    /// <summary>Installed Steam games, empty until the first scan finishes.</summary>
    private static GameFolderLocator.SteamLibraryGameInfo[] SteamGames = [];

    /// <summary>Titles of installed workshop addons by the path of their package.</summary>
    private static readonly ConcurrentDictionary<string, string> WorkshopAddons = new(StringComparer.Ordinal);

    private static readonly Group ScanningGroup = new("Scanning game folders\u2026", default, [], [], []);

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

    private static Group CreateBookmarksGroup() => CreateFileGroup("Bookmarks", "Bookmarks", AppSettings.BookmarkedFiles);

    private static Group CreateRecentGroup() => CreateFileGroup("Recent files", "History", AppSettings.RecentFiles);

    /// <summary>
    /// Labels files as <c>[Game] path/in/game</c>, with the game icon on packages, the title of a workshop addon, and
    /// the path inside a <c>vpk:</c> link after a colon.
    /// </summary>
    private static Group CreateFileGroup(string title, string icon, IReadOnlyList<string> files)
    {
        var paths = files.ToArray();
        var labels = new string[paths.Length];
        var icons = new RowIcon[paths.Length];

        for (var i = 0; i < paths.Length; i++)
        {
            var path = paths[i];
            var (pathOnDisk, entryPath) = SplitPackageLink(path);
            var label = pathOnDisk.Replace(Path.DirectorySeparatorChar, '/');
            var isVpk = false;
            RowIcon fileIcon;

            if (WorkshopAddons.TryGetValue(path, out var addonTitle))
            {
                fileIcon = new RowIcon(0, "FolderPlugin", null);
                label = $"{label} {addonTitle}";
            }
            else
            {
                var extension = Path.GetExtension(entryPath ?? path).TrimStart('.').ToLowerInvariant();
                isVpk = entryPath == null && extension == "vpk";
                fileIcon = new RowIcon(0, PackageIcon(Path.GetFileName(path), label, isVpk), extension);
            }

            if (GameFolderLocator.FindSteamGameContainingPath(pathOnDisk, SteamGames) is { } game)
            {
                label = $"[{game.AppName}] {label.AsSpan(Math.Min(game.GamePath.Length, label.Length))}";

                if (isVpk)
                {
                    fileIcon = fileIcon with { AppId = game.AppID };
                }
            }

            if (entryPath != null)
            {
                label = $"{label}:{entryPath}";
            }

            labels[i] = label;
            icons[i] = fileIcon;
        }

        return new Group(title, new RowIcon(0, icon, null), paths, labels, icons);
    }

    /// <summary>FolderShaders for a shader package, FolderMap for a map package, or null for other files.</summary>
    private static string? PackageIcon(string fileName, string label, bool isVpk)
    {
        if (!isVpk)
        {
            return null;
        }

        if (fileName.StartsWith("shaders_", StringComparison.Ordinal))
        {
            return "FolderShaders";
        }

        return label.Contains("/maps/", StringComparison.Ordinal) ? "FolderMap" : null;
    }

    /// <summary>The path of the outermost package on disk and the path inside it, or the path itself and null.</summary>
    private static (string PathOnDisk, string? EntryPath) SplitPackageLink(string path)
    {
        if (!VpkLink.IsVpkLink(path))
        {
            return (path, null);
        }

        var (packagePaths, innerPath) = VpkLink.Parse(path);
        return (packagePaths[0], string.Join(':', packagePaths.Skip(1).Append(innerPath)));
    }

    private static Group[] ScanGames()
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MaxRecursionDepth = 6,
            BufferSize = 65536,
        };

        var installed = GameFolderLocator.FindAllSteamGames().OrderBy(static game => game.AppID).ToArray();
        var games = installed
            .Where(static game => !UnsupportedApps.Contains(game.AppID))
            .DistinctBy(static game => game.GamePath, StringComparer.OrdinalIgnoreCase)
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

            var files = new List<GameFile>();

            foreach (var vpk in vpks)
            {
                var label = vpk[game.GamePath.Length..].Replace(Path.DirectorySeparatorChar, '/');
                var icon = PackageIcon(Path.GetFileName(vpk), label, isVpk: true);
                var priority = icon switch
                {
                    "FolderShaders" => 9,
                    "FolderMap" => 8,
                    _ => 10,
                };
                files.Add(new GameFile(vpk, label, new RowIcon(0, icon, "vpk"), priority));
            }

            if (files.Count == 0)
            {
                return;
            }

            AddWorkshopAddons(game, files);

            files.Sort(static (a, b) =>
            {
                var priority = b.Priority.CompareTo(a.Priority);
                return priority != 0 ? priority : string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase);
            });

            var title = string.Create(CultureInfo.InvariantCulture, $"[{game.AppID}] {game.AppName} - {game.GamePath.Replace(Path.DirectorySeparatorChar, '/')}");
            var paths = files.Select(static file => file.Path).ToArray();
            var labels = files.Select(static file => file.Label).ToArray();
            var icons = files.Select(static file => file.Icon).ToArray();
            groups[i] = new Group(title, new RowIcon(game.AppID, "Folder", null), paths, labels, icons) { Expanded = false };
        });

        SteamGames = installed;
        return [.. groups.OfType<Group>()];
    }

    /// <summary>Adds the installed workshop addons of a game, labelled with their titles.</summary>
    private static void AddWorkshopAddons(GameFolderLocator.SteamLibraryGameInfo game, List<GameFile> files)
    {
        var appId = game.AppID.ToString(CultureInfo.InvariantCulture);
        var manifest = GameFolderLocator.ReadSteamKeyValues(Path.Join(game.SteamPath, "workshop", $"appworkshop_{appId}.acf"));

        if (manifest == null || GameFolderLocator.GetChild(manifest, "WorkshopItemsInstalled") is not { } installedItems)
        {
            return;
        }

        var deserializer = KVSerializer.Create(KVSerializationFormat.KeyValues1Text);

        foreach (var item in installedItems.Children)
        {
            var addonPath = Path.Join(game.SteamPath, "workshop", "content", appId, item.Key);

            if (PackageFileNames.FindAddonPackage(addonPath, item.Key) is not { } vpk)
            {
                continue;
            }

            var title = $"[Workshop {item.Key}]";

            try
            {
                using var stream = File.Open(Path.Join(addonPath, "publish_data.txt"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

                if (deserializer.Deserialize(stream).Root.TryGetValue("title", out var addonTitle))
                {
                    title = $"{title} {addonTitle}";
                }
            }
            catch (Exception e) when (e is IOException or KeyValueException)
            {
                // Addons without publish data keep their id as the title
            }

            files.Add(new GameFile(vpk, title, new RowIcon(0, "FolderPlugin", null), 0));
            WorkshopAddons[vpk] = title;
        }
    }

    public void Build(Ui ui)
    {
        if (ScannedGames is { } scanned)
        {
            ScannedGames = null;
            Scanning = false;
            Games.AddRange(scanned);

            // Recent files are labelled by the games they belong to, known only now
            RefreshRecent();
        }

        using var pane = ui.Node().Expand().FlowDir(Axis.Y).Enter();
        ui.DrawBackground(Theme.AppSoft);

        var field = ui.Node().ExpandWidth().Height(22).MarginX(4).MarginTop(2).MarginBottom(2).PaddingX(4).AlignContentY(0.5f).Clip()
            .Background(Theme.AppMiddle).Border(Theme.Border, 1);
        ui.TextField(field, ref FilterText, string.Empty, Theme.Contrast, Theme.ContrastSoft, Theme.Accent, out _);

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

    /// <summary>Selects the file on disk in File Explorer, or opens its folder on other systems; a vpk: link reveals its outermost package.</summary>
    private static void RevealInFileExplorer(string path)
    {
        if (VpkLink.IsVpkLink(path))
        {
            path = VpkLink.Parse(path).PackagePaths[0];
        }

        GameFolderLocator.TryResolveSteamAppPath(path, out path, out _);

        // File Explorer does not select a file named with forward slashes
        path = Path.GetFullPath(path);

        if (File.Exists(path) && OperatingSystem.IsWindows())
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\""))?.Dispose();
            return;
        }

        // Other file managers have no common way to select a file, so open its folder
        if (File.Exists(path))
        {
            path = Path.GetDirectoryName(path)!;
        }

        if (Directory.Exists(path))
        {
            AboutView.OpenWithShell(path + Path.DirectorySeparatorChar);
        }
    }

    private void CollectRows()
    {
        Rows.Clear();

        AddGroup(Bookmarks);
        AddGroup(Recent);

        foreach (var game in Games)
        {
            AddGroup(game);
        }

        if (Scanning && AppliedFilter.Length == 0)
        {
            Rows.Add(new Row(ScanningGroup, -1));
        }
    }

    private void AddGroup(Group group)
    {
        var filtering = AppliedFilter.Length > 0;
        var titleMatches = !filtering || group.Title.Contains(AppliedFilter, StringComparison.OrdinalIgnoreCase);
        var header = Rows.Count;

        // Bookmarks and recent files keep their header while empty
        if (!filtering && (group == Recent || group == Bookmarks))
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
        var node = ui.Node().ExpandWidth().Height(RowHeight).MarginX(4).Gap(5).AlignContentY(0.5f);

        if (row.File < 0)
        {
            node.PaddingLeft(14).PaddingRight(6);

            if (index == Selected)
            {
                node.Background(Theme.HoverAccent, 4);
            }
            else if (node.OnHover())
            {
                node.Background(Theme.Border, 4);
            }

            var hasFiles = row.Group.Paths.Length > 0;

            if (hasFiles && node.OnClick())
            {
                row.Group.Expanded = !row.Group.Expanded;
                RowsDirty = true;
            }

            using var header = node.Enter();

            if (hasFiles)
            {
                var chevron = row.Group.Expanded ? "ChevronDown" : "ChevronRight";
                ui.Node(10, 10).Image(Icons.Get(chevron, (int)ui.Px(10)), Theme.ContrastSoft);
            }
            else
            {
                ui.Node(10, 10);
            }

            if (row.Group.Icon.Name != null || row.Group.Icon.AppId != 0)
            {
                ui.Node(IconSize, IconSize).Image(GetIcon(ui, row.Group.Icon));
            }

            ui.Text(row.Group.Title).TextColor(Theme.Contrast);
            return;
        }

        node.PaddingLeft(57).PaddingRight(6);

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
        ui.Node(IconSize, IconSize).Image(GetIcon(ui, row.Group.Icons[row.File]));
        ui.Text(row.Group.Labels[row.File]).ExpandWidth();
    }

    private AtlasImage GetIcon(Ui ui, RowIcon icon)
    {
        var size = (int)ui.Px(IconSize);

        if (icon.AppId != 0 && Icons.GetGame(icon.AppId, size) is { } gameIcon)
        {
            return gameIcon;
        }

        if (icon.Name != null)
        {
            return Icons.Get(icon.Name, size);
        }

        return Icons.ForExtension(icon.Extension ?? string.Empty, size);
    }
}
