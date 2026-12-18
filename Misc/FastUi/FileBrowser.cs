using System.Globalization;
using Sandbox.Layout;

namespace FastUi;

/// <summary>
/// Example screen: places sidebar, breadcrumb toolbar and a virtualized file list.
/// </summary>
internal sealed class FileBrowser
{
    private static readonly uint Background = Rgba.Hex(0x17181C);
    private static readonly uint Panel = Rgba.Hex(0x1E1F24);
    private static readonly uint PanelBorder = Rgba.Hex(0x2A2C33);
    private static readonly uint TextColor = Rgba.Hex(0xE4E6EB);
    private static readonly uint DimText = Rgba.Hex(0x8B8F99);
    private static readonly uint Accent = Rgba.Hex(0x3D7BFF);
    private static readonly uint Hover = Rgba.Hex(0xFFFFFF, 18);
    private static readonly uint FolderColor = Rgba.Hex(0xE8B44C);
    private static readonly uint FileColor = Rgba.Hex(0x9AA0AC);

    private readonly Ui Ui;
    private readonly Font Font;
    private readonly Action Wake;
    private readonly List<(string Name, string Path, string Key)> Places = [];
    private readonly Stack<string> BackHistory = new();
    private readonly Stack<string> ForwardHistory = new();
    private readonly List<(string Name, string Path)> Crumbs = [];

    private DirectoryListing Listing;
    private int Selected;
    private bool ScrollToSelection;
    private bool ResetScroll;
    private string CountText = string.Empty;
    private string SelectedName = string.Empty;
    private (int Count, bool Done, string? Error) CountInputs = (-1, false, null);
    private string? ParentPath;
    private string CurrentKey = string.Empty;
    private readonly Action<Box, DrawList> DrawHeaderAction;
    private readonly Action<Box, DrawList> DrawRowsAction;

    /// <summary>Right-aligned status text, set by the host.</summary>
    public string HostStatus { get; set; } = string.Empty;

    public static uint ClearColor => Background;

    public FileBrowser(Ui ui, Font font, DirectoryListing initial, Action wake)
    {
        Ui = ui;
        Font = font;
        Wake = wake;
        Listing = initial;
        DrawHeaderAction = DrawHeader;
        DrawRowsAction = DrawRows;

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

    public void Build()
    {
        var root = Ui.Root;
        root.Style.FlexDirection = FlexDirection.Column;

        BuildToolbar();

        var body = Ui.Begin("body");
        body.Style.FlexDirection = FlexDirection.Row;
        body.Style.FlexGrow = 1;
        body.Style.MinHeight = 0;
        BuildSidebar();
        BuildList();
        Ui.End();

        BuildStatusBar();
    }

    private void BuildToolbar()
    {
        var bar = Ui.Begin("toolbar");
        bar.Style.FlexDirection = FlexDirection.Row;
        bar.Style.AlignItems = Align.Center;
        bar.Style.Height = Ui.Px(44);
        bar.Style.SetPadding(Edge.Horizontal, Ui.Px(8));
        bar.Style.SetGap(Gutter.All, Ui.Px(4));
        bar.Background = Panel;

        if (IconButton("back", "\u2190", BackHistory.Count > 0))
        {
            GoBack();
        }

        if (IconButton("forward", "\u2192", ForwardHistory.Count > 0))
        {
            GoForward();
        }

        if (IconButton("up", "\u2191", ParentPath != null))
        {
            Navigate(ParentPath!);
        }

        var crumbs = Ui.Begin("crumbs");
        crumbs.Style.FlexDirection = FlexDirection.Row;
        crumbs.Style.AlignItems = Align.Center;
        crumbs.Style.FlexGrow = 1;
        crumbs.Style.FlexShrink = 1;
        crumbs.Style.MinWidth = 0;
        crumbs.Style.Height = Ui.Px(30);
        crumbs.Style.SetMargin(Edge.Left, Ui.Px(8));
        crumbs.Style.SetPadding(Edge.Horizontal, Ui.Px(4));
        crumbs.Style.Overflow = Overflow.Hidden;
        crumbs.Background = Background;
        crumbs.BorderColor = PanelBorder;
        crumbs.BorderWidth = Ui.Px(1);
        crumbs.Radius = Ui.Px(6);
        crumbs.Flags |= BoxFlags.Clip;

        for (var i = 0; i < Crumbs.Count; i++)
        {
            if (i > 0)
            {
                var separator = Ui.Leaf("separator", i);
                separator.Font = Font;
                separator.Text = "\u203A";
                separator.TextColor = DimText;
                separator.Style.SetMargin(Edge.Horizontal, Ui.Px(2));
            }

            var crumb = Ui.Leaf("crumb", i);
            crumb.Font = Font;
            crumb.Text = Crumbs[i].Name;
            crumb.TextColor = i == Crumbs.Count - 1 ? TextColor : DimText;
            crumb.Style.SetPadding(Edge.Horizontal, Ui.Px(6));
            crumb.Style.SetPadding(Edge.Vertical, Ui.Px(3));
            crumb.Style.FlexShrink = i == Crumbs.Count - 1 ? 1 : 0;
            crumb.Style.MinWidth = 0;
            crumb.Radius = Ui.Px(4);
            crumb.HoverBackground = Hover;

            if (Ui.Interact(crumb).Clicked)
            {
                Navigate(Crumbs[i].Path);
            }
        }

        Ui.End();
        Ui.End();
    }

    private bool IconButton(string id, string glyph, bool enabled)
    {
        var button = Ui.Leaf(id);
        button.Font = Font;
        button.Text = glyph;
        button.TextColor = enabled ? TextColor : Rgba.WithAlpha(DimText, 0.5f);
        button.Style.Width = Ui.Px(30);
        button.Style.Height = Ui.Px(30);
        button.Style.SetPadding(Edge.Left, MathF.Round((Ui.Px(30) - Font.Measure(glyph)) / 2));
        button.Style.SetPadding(Edge.Top, MathF.Round((Ui.Px(30) - Font.LineHeight) / 2));
        button.Radius = Ui.Px(6);

        if (!enabled)
        {
            return false;
        }

        button.HoverBackground = Hover;
        return Ui.Interact(button).Clicked;
    }

    private void BuildSidebar()
    {
        var sidebar = Ui.Begin("sidebar");
        sidebar.Style.FlexDirection = FlexDirection.Column;
        sidebar.Style.Width = Ui.Px(200);
        sidebar.Style.SetPadding(Edge.All, Ui.Px(8));
        sidebar.Style.SetGap(Gutter.Row, Ui.Px(2));
        sidebar.Background = Panel;

        var heading = Ui.Label("heading", "PLACES", Font, DimText);
        heading.Style.SetPadding(Edge.Horizontal, Ui.Px(8));
        heading.Style.SetPadding(Edge.Bottom, Ui.Px(6));

        for (var i = 0; i < Places.Count; i++)
        {
            var (name, path, key) = Places[i];
            var active = string.Equals(key, CurrentKey, StringComparison.OrdinalIgnoreCase);

            var item = Ui.Leaf("place", i);
            item.Font = Font;
            item.Text = name;
            item.TextColor = active ? TextColor : Rgba.Hex(0xC2C5CC);
            item.Style.SetPadding(Edge.Horizontal, Ui.Px(8));
            item.Style.SetPadding(Edge.Vertical, Ui.Px(5));
            item.Radius = Ui.Px(6);
            item.Background = active ? Rgba.WithAlpha(Accent, 0.35f) : 0;
            item.HoverBackground = Hover;

            if (Ui.Interact(item).Clicked)
            {
                Navigate(path);
            }
        }

        Ui.End();
    }

    private float RowHeight => Ui.Px(24);
    private float SizeColumn => Ui.Px(90);
    private float DateColumn => Ui.Px(140);

    private void BuildList()
    {
        var entries = Listing.Entries;
        var main = Ui.Begin("main");
        main.Style.FlexDirection = FlexDirection.Column;
        main.Style.FlexGrow = 1;
        main.Style.MinWidth = 0;

        var header = Ui.Leaf("header");
        header.Style.Height = Ui.Px(28);
        header.Background = Background;
        header.CustomDraw = DrawHeaderAction;

        var list = Ui.Leaf("list");
        list.Style.FlexGrow = 1;
        list.Style.MinHeight = 0;
        list.Flags |= BoxFlags.Clip | BoxFlags.Scroll;
        list.ContentHeight = entries.Length * RowHeight;
        list.CustomDraw = DrawRowsAction;

        var interaction = Ui.Interact(list);
        var hoveredRow = RowAt(list, Ui.Input.MouseY);

        if (interaction.Pressed && hoveredRow >= 0 && hoveredRow < entries.Length)
        {
            Selected = hoveredRow;
        }

        if (interaction.DoubleClicked && Selected < entries.Length)
        {
            Open(entries[Selected]);
        }

        HandleKeys(entries, list);

        if (ResetScroll)
        {
            list.ScrollTarget = 0;
            list.ScrollY = 0;
            ResetScroll = false;
        }

        if (ScrollToSelection && list.Rect.Height > 0)
        {
            var top = Selected * RowHeight;
            if (top < list.ScrollTarget)
            {
                list.ScrollTarget = top;
            }
            else if (top + RowHeight > list.ScrollTarget + list.Rect.Height)
            {
                list.ScrollTarget = top + RowHeight - list.Rect.Height;
            }

            ScrollToSelection = false;
        }

        Ui.End();

        UpdateStatus(entries);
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

    private int RowAt(Box list, float mouseY)
    {
        if (!list.Rect.Contains(Ui.Input.MouseX, mouseY))
        {
            return -1;
        }

        return (int)MathF.Floor((mouseY - list.Rect.Y + list.ScrollY) / RowHeight);
    }

    private void HandleKeys(FileEntry[] entries, Box list)
    {
        var pageRows = Math.Max(1, (int)(list.Rect.Height / RowHeight) - 1);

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

    private void DrawHeader(Box box, DrawList list)
    {
        var r = box.Rect;
        var y = r.Y + MathF.Round((r.Height - Font.LineHeight) / 2);
        var (nameX, sizeRight, dateX) = Columns(r);

        list.Text(Font, "Name", nameX, y, DimText);
        list.Text(Font, "Size", sizeRight - Font.Measure("Size"), y, DimText);
        list.Text(Font, "Modified", dateX, y, DimText);
        list.Rect(r.X, r.Bottom - Ui.Px(1), r.Width, Ui.Px(1), PanelBorder);
    }

    private (float NameX, float SizeRight, float DateX) Columns(RectI r)
    {
        var padding = Ui.Px(12);
        var dateX = r.Right - padding - DateColumn;
        var sizeRight = dateX - Ui.Px(24);
        return (r.X + padding + Ui.Px(24), sizeRight, dateX);
    }

    private void DrawRows(Box box, DrawList list)
    {
        var entries = Listing.Entries;
        var r = box.Rect;
        var rowHeight = RowHeight;
        var scroll = MathF.Round(box.ScrollY);
        var first = Math.Max(0, (int)(scroll / rowHeight));
        var last = Math.Min(entries.Length, (int)MathF.Ceiling((scroll + r.Height) / rowHeight));
        var hovered = RowAt(box, Ui.Input.MouseY);
        var (nameX, sizeRight, dateX) = Columns(r);
        var textOffset = MathF.Round((rowHeight - Font.LineHeight) / 2);
        var inset = Ui.Px(4);

        list.PushClip(r);

        for (var i = first; i < last; i++)
        {
            var entry = entries[i];
            var y = r.Y + i * rowHeight - scroll;

            if (i == Selected)
            {
                list.Rect(r.X + inset, y, r.Width - inset * 2, rowHeight, Rgba.WithAlpha(Accent, 0.45f), Ui.Px(4));
            }
            else if (i == hovered)
            {
                list.Rect(r.X + inset, y, r.Width - inset * 2, rowHeight, Hover, Ui.Px(4));
            }

            DrawIcon(list, nameX - Ui.Px(22), y + MathF.Round((rowHeight - Ui.Px(14)) / 2), entry.IsDirectory);

            var textY = y + textOffset;
            list.Text(Font, entry.Name, nameX, textY, TextColor, sizeRight - Ui.Px(90) - nameX);

            if (entry.SizeText.Length > 0)
            {
                list.Text(Font, entry.SizeText, sizeRight - Font.Measure(entry.SizeText), textY, DimText);
            }

            list.Text(Font, entry.ModifiedText, dateX, textY, DimText);
        }

        list.PopClip();
    }

    private void DrawIcon(DrawList list, float x, float y, bool isDirectory)
    {
        var size = Ui.Px(14);

        if (isDirectory)
        {
            list.Rect(x, y, MathF.Round(size * 0.45f), Ui.Px(3), FolderColor, Ui.Px(1));
            list.Gradient(x, y + Ui.Px(2), size + Ui.Px(2), size - Ui.Px(3), FolderColor, Rgba.Hex(0xC9932E), Ui.Px(2));
            return;
        }

        list.Border(x + Ui.Px(2), y, size - Ui.Px(3), size, FileColor, Ui.Px(1.25f), Ui.Px(2));
    }

    private void BuildStatusBar()
    {
        var bar = Ui.Begin("status");
        bar.Style.FlexDirection = FlexDirection.Row;
        bar.Style.AlignItems = Align.Center;
        bar.Style.Height = Ui.Px(26);
        bar.Style.SetPadding(Edge.Horizontal, Ui.Px(12));
        bar.Background = Panel;

        Ui.Label("count", CountText, Font, DimText);

        var selected = Ui.Label("selected", SelectedName, Font, DimText);
        selected.Style.FlexGrow = 1;
        selected.Style.SetMargin(Edge.Left, Ui.Px(24));

        Ui.Label("host", HostStatus, Font, DimText);
        Ui.End();
    }
}
