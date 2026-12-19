using ValveResourceFormat.Blocks;

namespace FastUi;

/// <summary>
/// Source 2 Viewer's References tab: the files a resource refers to, grouped under their top folder.
/// Double click opens a file and Ctrl+C copies the selected path.
/// </summary>
internal sealed class ReferenceTree : IResourceViewer
{
    private const float RowHeight = 24;
    private const float IconSize = 16;
    private const float Indent = 20;

    /// <summary>A folder heading with the number of files under it, or a file with its path.</summary>
    private sealed record Row(string Text, string? Path, string Extension, int Children);

    private readonly List<Row> Groups = [];
    private readonly HashSet<string> CollapsedFolders = [];
    private readonly List<Row> Shown = [];
    private bool ShownDirty = true;
    private Row? Selected;

    public ReferenceTree(ResourceExtRefList references)
    {
        var byFolder = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var loose = new List<string>();

        foreach (var reference in references.ResourceRefInfoList)
        {
            var slash = reference.Name.IndexOf('/', StringComparison.Ordinal);

            if (slash < 0)
            {
                loose.Add(reference.Name);
                continue;
            }

            var folder = reference.Name[..slash];

            if (!byFolder.TryGetValue(folder, out var files))
            {
                files = [];
                byFolder.Add(folder, files);
            }

            files.Add(reference.Name);
        }

        foreach (var (folder, files) in byFolder)
        {
            Groups.Add(new Row(folder, null, string.Empty, files.Count));

            foreach (var file in files)
            {
                Groups.Add(FileRow(file));
            }
        }

        foreach (var file in loose)
        {
            Groups.Add(FileRow(file));
        }
    }

    /// <summary>Opens a referenced file by its path.</summary>
    public Action<string>? OpenFile { get; init; }

    public string TabName => "References";

    private static Row FileRow(string path) => new(path, path, Path.GetExtension(path).TrimStart('.'), 0);

    /// <summary>Lists the rows outside collapsed folders.</summary>
    private void UpdateShown()
    {
        ShownDirty = false;
        Shown.Clear();

        for (var i = 0; i < Groups.Count; i++)
        {
            var row = Groups[i];
            Shown.Add(row);

            if (row.Path == null && CollapsedFolders.Contains(row.Text))
            {
                i += row.Children;
            }
        }
    }

    public void Build(Ui ui)
    {
        if (ShownDirty)
        {
            UpdateShown();
        }

        if (Selected?.Path is { } selectedPath && !ui.TextFocused && ui.Input.CtrlPressed(UiKey.C))
        {
            ui.Window.SetClipboard(selectedPath);
        }

        var list = ui.Node().Expand().FlowDir(Axis.Y).PaddingY(4).ScrollY().Background(Theme.AppMiddle);
        var (first, last) = ui.VisibleRows(list, Shown.Count, RowHeight);

        using var scope = list.Enter();
        ui.Node(1, first * RowHeight);

        for (var i = first; i < last; i++)
        {
            BuildRow(ui, Shown[i]);
        }

        ui.Node(1, (Shown.Count - last) * RowHeight);
    }

    private void BuildRow(Ui ui, Row row)
    {
        var isFolder = row.Path == null;
        var nested = !isFolder && row.Text.Contains('/', StringComparison.Ordinal);
        var node = ui.Node().ExpandWidth().Height(RowHeight).MarginX(4).PaddingLeft(nested ? 8 + Indent : 8).Gap(6).AlignContentY(0.5f);

        if (row == Selected)
        {
            node.Background(Theme.HoverAccent, 4);
        }
        else if (node.OnHover())
        {
            node.Background(Theme.Border, 4);
        }

        if (node.OnPress())
        {
            Selected = row;
        }

        if (isFolder && node.OnClick())
        {
            if (!CollapsedFolders.Remove(row.Text))
            {
                CollapsedFolders.Add(row.Text);
            }

            ShownDirty = true;
        }
        else if (!isFolder && node.OnDoubleClick())
        {
            OpenFile?.Invoke(row.Path!);
        }

        using var scope = node.Enter();
        var pixels = (int)ui.Px(IconSize);
        var icon = isFolder ? Sidebar.Icons.Get("Folder", pixels, balanced: true) : Sidebar.Icons.ForExtension(row.Extension, pixels, balanced: true);
        ui.Node(IconSize, IconSize).Image(icon);
        ui.Text(row.Text);
    }

    public void Dispose()
    {
    }
}
