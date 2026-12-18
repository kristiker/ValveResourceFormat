using System.Globalization;

namespace FastUi;

/// <summary>
/// Example screen: places sidebar, breadcrumb toolbar and a virtualized file list.
/// </summary>
internal sealed class FileBrowser : UiApp
{
    private static readonly uint Background = Rgba.Hex(0x17181C);
    private static readonly uint Panel = Rgba.Hex(0x1E1F24);
    private static readonly uint PanelBorder = Rgba.Hex(0x2A2C33);
    private static readonly uint TextColor = Rgba.Hex(0xE4E6EB);
    private static readonly uint SoftText = Rgba.Hex(0xC2C5CC);
    private static readonly uint DimText = Rgba.Hex(0x8B8F99);
    private static readonly uint DisabledText = Rgba.Hex(0x8B8F99, 128);
    private static readonly uint Accent = Rgba.Hex(0x3D7BFF);
    private static readonly uint Hover = Rgba.Hex(0xFFFFFF, 18);
    private static readonly uint FolderColor = Rgba.Hex(0xE8B44C);
    private static readonly uint FolderShade = Rgba.Hex(0xC9932E);
    private static readonly uint FileColor = Rgba.Hex(0x9AA0AC);

    /// <summary>Row height in logical pixels.</summary>
    private const float RowHeight = 24;

    /// <summary>Rows built past each edge of the view, covering the frame scroll lags behind layout.</summary>
    private const int OverscanRows = 2;

    private Ui Ui = null!;
    private Font Font = null!;
    private Action Wake = null!;
    private readonly List<(string Name, string Path, string Key)> Places = [];
    private readonly Stack<string> BackHistory = new();
    private readonly Stack<string> ForwardHistory = new();
    private readonly List<(string Name, string Path)> Crumbs = [];

    private DirectoryListing Listing = null!;
    private int Selected;
    private bool ScrollToSelection;
    private bool ResetScroll;
    private string CountText = string.Empty;
    private string SelectedName = string.Empty;
    private (int Count, bool Done, string? Error) CountInputs = (-1, false, null);
    private string? ParentPath;
    private string CurrentKey = string.Empty;

    public override string Title => "FastUi";
    public override uint ClearColor => Background;
    public override bool IsReady => Listing.Done;

    public override void Prepare(IReadOnlyList<string> args, Action wake)
    {
        Wake = wake;
        var startPath = args.Count > 0 ? Path.GetFullPath(args[0]) : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Listing = DirectoryListing.Start(startPath, wake);
    }

    public override void Initialize(Ui ui, Font font)
    {
        Ui = ui;
        Font = font;

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        AddPlace("Home", home);
        AddPlace("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        AddPlace("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        AddPlace("Downloads", Path.Combine(home, "Downloads"));

        foreach (var drive in Directory.GetLogicalDrives())
        {
            Places.Add((drive, drive, PathKey(drive)));
        }

        UpdateCrumbs();
    }

    private void AddPlace(string name, string path)
    {
        if (path.Length > 0 && Directory.Exists(path))
        {
            Places.Add((name, path, PathKey(path)));
        }
    }

    /// <summary>Path without trailing separators, for comparing places to the current directory.</summary>
    private static string PathKey(string path) => path.TrimEnd('\\', '/');

    public void Navigate(string path, bool recordHistory = true)
    {
        if (string.Equals(path, Listing.Path, StringComparison.Ordinal))
        {
            return;
        }

        if (recordHistory)
        {
            BackHistory.Push(Listing.Path);
            ForwardHistory.Clear();
        }

        Listing.Cancel();
        Listing = DirectoryListing.Start(path, Wake);
        Selected = 0;
        ResetScroll = true;
        UpdateCrumbs();
    }

    private void UpdateCrumbs()
    {
        Crumbs.Clear();
        ParentPath = Directory.GetParent(Listing.Path)?.FullName;
        CurrentKey = PathKey(Listing.Path);

        for (var directory = new DirectoryInfo(Listing.Path); directory != null; directory = directory.Parent)
        {
            var name = directory.Parent == null ? directory.FullName.TrimEnd('\\', '/') : directory.Name;
            Crumbs.Insert(0, (name.Length == 0 ? "/" : name, directory.FullName));
        }
    }

    public override void Build(Ui ui)
    {
        var entries = Listing.Entries;
        Ui.SetFont(Font);
        Ui.SetTextColor(TextColor);
        Ui.CurrentNode.FlowDir(Axis.Y);

        BuildToolbar();

        using (Ui.Node().Expand().Enter())
        {
            BuildSidebar();
            BuildList(entries);
        }

        BuildStatusBar();
    }

    private void BuildToolbar()
    {
        using var toolbar = Ui.Node().ExpandWidth().Height(44).PaddingX(8).Gap(4).AlignContentY(0.5f).Enter();
        Ui.DrawBackground(Panel);

        if (IconButton("\u2190", BackHistory.Count > 0))
        {
            GoBack();
        }

        if (IconButton("\u2192", ForwardHistory.Count > 0))
        {
            GoForward();
        }

        if (IconButton("\u2191", ParentPath != null))
        {
            Navigate(ParentPath!);
        }

        using var crumbs = Ui.Node().ExpandWidth().Height(30).MarginLeft(8).PaddingX(4).AlignContentY(0.5f).Clip().Enter();
        Ui.DrawBackground(Background, 6);
        Ui.DrawBorder(PanelBorder, 1, 6);

        for (var i = 0; i < Crumbs.Count; i++)
        {
            if (i > 0)
            {
                Ui.Text("\u203A").MarginX(2).TextColor(DimText);
            }

            var isLast = i == Crumbs.Count - 1;
            var crumb = Ui.Text(Crumbs[i].Name).Padding(6, 3).TextColor(isLast ? TextColor : DimText);
            crumb.Background(Rgba.WithAlpha(Hover, Ui.AnimateBool01(crumb.OnHover())), 4);

            if (crumb.OnClick())
            {
                Navigate(Crumbs[i].Path);
            }
        }
    }

    private bool IconButton(string glyph, bool enabled)
    {
        var button = Ui.Text(glyph).Size(30, 30).TextAlign(0.5f, 0.5f).TextColor(enabled ? TextColor : DisabledText);

        if (!enabled)
        {
            return false;
        }

        button.Background(Rgba.WithAlpha(Hover, Ui.AnimateBool01(button.OnHover())), 6);
        return button.OnClick();
    }

    private void BuildSidebar()
    {
        using var sidebar = Ui.Node().Width(200).ExpandHeight().FlowDir(Axis.Y).Padding(8).Gap(2).Enter();
        Ui.DrawBackground(Panel);

        Ui.Text("PLACES").PaddingX(8).PaddingBottom(6).TextColor(DimText);

        foreach (var (name, path, key) in Places)
        {
            var active = string.Equals(key, CurrentKey, StringComparison.OrdinalIgnoreCase);
            var item = Ui.Text(name).ExpandWidth().Padding(8, 5).TextColor(active ? TextColor : SoftText);

            if (active)
            {
                item.Background(Rgba.WithAlpha(Accent, 0.35f), 6);
            }

            item.Background(Rgba.WithAlpha(Hover, Ui.AnimateBool01(item.OnHover())), 6);

            if (item.OnClick())
            {
                Navigate(path);
            }
        }
    }

    private void BuildList(FileEntry[] entries)
    {
        using var main = Ui.Node().Expand().FlowDir(Axis.Y).Enter();

        using (Ui.Node().ExpandWidth().Height(28).PaddingX(12).Gap(16).AlignContentY(0.5f).Enter())
        {
            Ui.DrawBackground(Background);
            Ui.SetTextColor(DimText);
            Ui.Node(16, 1);
            Ui.Text("Name").ExpandWidth();
            Ui.Text("Size").Width(90).TextAlign(1);
            Ui.Text("Modified").Width(140);
        }

        Ui.Node(Size.Expand(), 1).Background(PanelBorder);

        var list = Ui.Node().Expand().FlowDir(Axis.Y).ScrollY();
        var rowPixels = Ui.Px(RowHeight);

        if (ResetScroll)
        {
            list.ResetScroll();
            ResetScroll = false;
        }

        HandleKeys(entries, list);

        if (ScrollToSelection)
        {
            list.ScrollIntoView(Selected * rowPixels, rowPixels);
            ScrollToSelection = false;
        }

        // Only rows near the view become nodes; spacers stand in for the rest
        var first = Math.Max(0, (int)(list.ScrollOffset / rowPixels) - OverscanRows);
        var last = Math.Min(entries.Length, first + (int)MathF.Ceiling(list.Rect.Height / rowPixels) + OverscanRows * 2);

        using (list.Enter())
        {
            Ui.Node(1, first * RowHeight);

            for (var i = first; i < last; i++)
            {
                BuildRow(entries[i], i);
            }

            Ui.Node(1, (entries.Length - last) * RowHeight);
        }

        UpdateStatus(entries);
    }

    private void BuildRow(FileEntry entry, int index)
    {
        var row = Ui.Node().ExpandWidth().Height(RowHeight).MarginX(4).PaddingX(8).Gap(16).AlignContentY(0.5f);

        if (index == Selected)
        {
            row.Background(Rgba.WithAlpha(Accent, 0.45f), 4);
        }
        else if (row.OnHover())
        {
            row.Background(Hover, 4);
        }

        if (row.OnPress())
        {
            Selected = index;
        }

        if (row.OnDoubleClick())
        {
            Open(entry);
        }

        using var scope = row.Enter();
        var icon = Ui.Node(16, 14);

        if (entry.IsDirectory)
        {
            icon.FillRect(0, 0, 7, 3, FolderColor, 1).FillGradient(0, 2, 16, 12, FolderColor, FolderShade, 2);
        }
        else
        {
            icon.StrokeRect(2, 0, 11, 14, FileColor, 1.25f, 2);
        }

        Ui.Text(entry.Name).ExpandWidth();
        Ui.SetTextColor(DimText);
        Ui.Text(entry.SizeText).Width(90).TextAlign(1);
        Ui.Text(entry.ModifiedText).Width(140);
    }

    private void HandleKeys(FileEntry[] entries, Node list)
    {
        var pageRows = Math.Max(1, (int)(list.Rect.Height / Ui.Px(RowHeight)) - 1);

        foreach (var key in Ui.Input.Keys)
        {
            var previous = Selected;

            switch (key)
            {
                case UiKey.Up: Selected--; break;
                case UiKey.Down: Selected++; break;
                case UiKey.PageUp: Selected -= pageRows; break;
                case UiKey.PageDown: Selected += pageRows; break;
                case UiKey.Home: Selected = 0; break;
                case UiKey.End: Selected = entries.Length - 1; break;
                case UiKey.Enter:
                    if (Selected < entries.Length)
                    {
                        Open(entries[Selected]);
                    }

                    return;
                case UiKey.Backspace:
                    if (ParentPath != null)
                    {
                        Navigate(ParentPath);
                    }

                    return;
                case UiKey.Back: GoBack(); return;
                case UiKey.Forward: GoForward(); return;
            }

            Selected = Math.Clamp(Selected, 0, Math.Max(0, entries.Length - 1));
            ScrollToSelection |= previous != Selected;
        }
    }

    private void Open(FileEntry entry)
    {
        if (entry.IsDirectory)
        {
            Navigate(entry.FullPath);
        }
    }

    private void GoBack()
    {
        if (BackHistory.TryPop(out var path))
        {
            ForwardHistory.Push(Listing.Path);
            Navigate(path, recordHistory: false);
        }
    }

    private void GoForward()
    {
        if (ForwardHistory.TryPop(out var path))
        {
            BackHistory.Push(Listing.Path);
            Navigate(path, recordHistory: false);
        }
    }

    private void UpdateStatus(FileEntry[] entries)
    {
        SelectedName = Selected < entries.Length ? entries[Selected].Name : string.Empty;

        var inputs = (entries.Length, Listing.Done, Listing.Error);
        if (inputs == CountInputs)
        {
            return;
        }

        CountInputs = inputs;
        var state = Listing.Error ?? (Listing.Done ? string.Empty : "  (loading)");
        CountText = string.Create(CultureInfo.InvariantCulture, $"{entries.Length} items{state}");
    }

    private void BuildStatusBar()
    {
        using var bar = Ui.Node().ExpandWidth().Height(26).PaddingX(12).Gap(24).AlignContentY(0.5f).Enter();
        Ui.DrawBackground(Panel);
        Ui.SetTextColor(DimText);

        Ui.Text(CountText);
        Ui.Text(SelectedName).ExpandWidth();
        Ui.Text(HostStatus);
    }
}
