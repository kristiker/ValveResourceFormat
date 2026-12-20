using System.Collections.Concurrent;
using System.Globalization;
using ValvePak;
using ValveResourceFormat.CompiledShader;
using ValveResourceFormat.IO;
using ValveResourceFormat.Utils;
using static ValveResourceFormat.CompiledShader.ShaderUtilHelpers;

namespace FastUi;

/// <summary>
/// Compiled shader collection of a vcs file: the vfx, its programs, their static combos and the shader files of an
/// opened combo as a tree, beside the text of the selected item. Static combos are read when first selected.
/// </summary>
internal sealed class ShaderView : IResourceViewer
{
    private const float RowHeight = 26;
    private const float IndentWidth = 16;
    private const float IconSize = 20;

    /// <summary>A tree row; <see cref="Tag"/> is what selecting it shows.</summary>
    private sealed class TreeItem(string label, string icon, int depth, object? tag)
    {
        public string Label { get; } = label;

        /// <summary>Asset type extension of the icon, or the FolderShaders icon when empty.</summary>
        public string Icon { get; } = icon;

        public int Depth { get; } = depth;
        public object? Tag { get; set; } = tag;
        public List<TreeItem> Children { get; set; } = [];
        public bool Expanded { get; set; }
    }

    private readonly Action Wake;
    private readonly TextPane Text;
    private readonly SplitPane Split = new(380, 200, 320);
    private readonly List<TreeItem> Visible = [];

    // Program files hold one stream each, so reads from worker threads take turns
    private readonly Lock ReadLock = new();

    /// <summary>Static combos read on a worker, attached to the tree on the UI thread.</summary>
    private readonly ConcurrentQueue<(TreeItem Item, VfxStaticComboData Combo, List<TreeItem> Children)> ReadCombos = new();

    private volatile bool Loaded;
    private volatile CodeView? LoadError;
    private ShaderCollection? Collection;
    private VfxProgramData? FeaturesProgram;
    private TreeItem? Root;
    private TreeItem? Selected;
    private bool ShowedRoot;

    public ShaderView(string fileName, Package? package, Action wake)
    {
        Wake = wake;
        Text = new TextPane(wake);
        ThreadPool.QueueUserWorkItem(_ => Load(fileName, package));
    }

    public string TabName => "SHADER";

    public bool IsReady => LoadError != null || (Loaded && Text.IsReady);

    private void Load(string fileName, Package? package)
    {
        try
        {
            var name = Path.GetFileName(fileName);
            var leadProgramType = ComputeVCSFileName(name).ProgramType;
            var collectionName = name[..name.LastIndexOf('_')];

            Collection = ShaderCollection.GetShaderCollection(fileName, package);
            FeaturesProgram = Collection.Features;
            Root = CreateTree(Collection, collectionName, leadProgramType);
            Loaded = true;
        }
        catch (Exception e)
        {
            LoadError = new CodeView(e.ToString());
        }

        Wake();
    }

    private static TreeItem CreateTree(ShaderCollection collection, string collectionName, VcsProgramType leadProgramType)
    {
        var root = new TreeItem(collectionName + ".vfx", string.Empty, 0, null) { Expanded = true };

        foreach (var program in collection.OrderBy(static program => program.VcsProgramType))
        {
            var programName = program.FilenamePath ?? string.Empty;

            if (programName.StartsWith(collectionName, StringComparison.Ordinal))
            {
                programName = programName[(collectionName.Length + 1)..];
            }

            var programItem = new TreeItem(programName, "vcs", 1, program)
            {
                Expanded = program.VcsProgramType == leadProgramType,
            };
            root.Children.Add(programItem);

            if (program.StaticComboEntries.Count == 0)
            {
                continue;
            }

            var configMapping = new ComboConfigMapping(program);

            foreach (var (comboId, entry) in program.StaticComboEntries)
            {
                var label = ComboLabel(comboId.ToString("x08", CultureInfo.InvariantCulture), program.StaticComboArray, configMapping.GetConfigState(comboId));
                programItem.Children.Add(new TreeItem(label, "pdi", 2, entry));
            }
        }

        // The vfx can only be reconstructed with the features file present
        if (collection.Features != null)
        {
            root.Tag = new ShaderExtract(collection);
        }

        return root;
    }

    /// <summary>Combo id followed by the shortened names of the combos set in <paramref name="config"/>.</summary>
    private static string ComboLabel(string id, VfxCombo[] combos, int[] config)
    {
        List<string> names = [];

        for (var i = 0; i < combos.Length; i++)
        {
            if (config[i] == 0)
            {
                continue;
            }

            var shortName = ShortenShaderParam(combos[i].Name).ToLowerInvariant();

            if (config[i] > 1)
            {
                names.Add(string.Create(CultureInfo.InvariantCulture, $"{shortName}={config[i]}"));
            }
            else
            {
                names.Add(shortName);
            }
        }

        if (names.Count == 0)
        {
            return id;
        }

        return string.Concat(id, " (", string.Join(", ", names), ")");
    }

    private static List<TreeItem> CreateShaderFileItems(VfxStaticComboData combo, int depth)
    {
        var program = combo.ParentProgramData!;
        var renderStates = new Dictionary<int, VfxRenderStateInfo>(combo.ShaderFiles.Length);

        // Only the first render state of each shader file is used
        foreach (var renderState in combo.DynamicComboRenderStates)
        {
            renderStates.TryAdd(renderState.ShaderFileId, renderState);
        }

        List<TreeItem> items = [];

        foreach (var shaderFile in combo.ShaderFiles)
        {
            // KV3 resources may leave unreferenced shader file slots null
            if (shaderFile is null || shaderFile.Size == 0)
            {
                continue;
            }

            var config = program.GetDynamicComboConfig(renderStates[shaderFile.ShaderFileId].DynamicComboId);
            var label = ComboLabel(shaderFile.ShaderFileId.ToString("X2", CultureInfo.InvariantCulture), program.DynamicComboArray, config);
            items.Add(new TreeItem(label, "ini", depth, shaderFile));
        }

        return items;
    }

    private void Select(TreeItem item)
    {
        Selected = item;

        if (item.Tag is not { } tag)
        {
            return;
        }

        Text.Show(() =>
        {
            lock (ReadLock)
            {
                return Describe(item, tag);
            }
        });
    }

    /// <summary>Text shown for a tree item, on a worker thread.</summary>
    private string Describe(TreeItem item, object tag)
    {
        switch (tag)
        {
            case ShaderExtract shaderExtract:
                return shaderExtract.ToVFX();
            case VfxProgramData program:
            {
                using var output = new IndentedTextWriter();
                program.PrintSummary(output, FeaturesProgram);
                return output.ToString();
            }
            case VfxStaticComboVcsEntry entry:
            {
                var combo = entry.Unserialize();
                ReadCombos.Enqueue((item, combo, CreateShaderFileItems(combo, item.Depth + 1)));
                return StaticComboSummary(combo);
            }
            case VfxStaticComboData combo:
                return StaticComboSummary(combo);
            case VfxShaderFile shaderFile:
                return shaderFile.GetDecompiledFile();
            default:
                return string.Empty;
        }
    }

    private static string StaticComboSummary(VfxStaticComboData combo)
    {
        using var output = new IndentedTextWriter();
        _ = new PrintStaticComboSummary(combo, output);
        return output.ToString();
    }

    private void UpdateVisible()
    {
        Visible.Clear();
        AddVisible(Root!);
    }

    private void AddVisible(TreeItem item)
    {
        Visible.Add(item);

        if (!item.Expanded)
        {
            return;
        }

        foreach (var child in item.Children)
        {
            AddVisible(child);
        }
    }

    public void Build(Ui ui)
    {
        if (LoadError is { } error)
        {
            error.Build(ui);
            return;
        }

        if (!Loaded)
        {
            return;
        }

        if (!ShowedRoot)
        {
            ShowedRoot = true;
            UpdateVisible();
            Select(Root!);
        }

        while (ReadCombos.TryDequeue(out var read))
        {
            // A combo selected twice before its read finished is attached once
            if (read.Item.Tag is VfxStaticComboVcsEntry)
            {
                read.Item.Tag = read.Combo;
                read.Item.Children = read.Children;
                read.Item.Expanded = true;
                UpdateVisible();
            }
        }

        using var row = ui.Node().Expand().Enter();
        ui.SetFont(Sidebar.BodyFont);

        using (ui.Node().Width(Split.Width).ExpandHeight().Background(Theme.AppMiddle).Enter())
        {
            BuildTree(ui);
        }

        Split.BuildSplitter(ui);

        using var text = ui.Node().Expand().Enter();
        Text.Build(ui);
    }

    private void BuildTree(Ui ui)
    {
        var list = ui.Node().Expand().FlowDir(Axis.Y).ScrollY();

        if (list.Focusable(FocusKind.Keys) && HandleTreeKeys(ui, ListKeys.PageRows(ui, list, RowHeight)))
        {
            list.ScrollIntoView(ui.Px(Visible.IndexOf(Selected!) * RowHeight), ui.Px(RowHeight));
        }

        var (first, last) = ui.VisibleRows(list, Visible.Count, RowHeight);

        using var scope = list.Enter();
        ui.Node(1, first * RowHeight);

        for (var i = first; i < last; i++)
        {
            using var id = ui.PushId(i);

            if (BuildTreeRow(ui, Visible[i]))
            {
                UpdateVisible();
                ui.RequestFrame();
                break;
            }
        }

        ui.Node(1, (Visible.Count - last) * RowHeight);
    }

    /// <summary>
    /// Keys of the focused tree: arrows, Page Up, Page Down, Home and End move the selection, Left collapses an item or
    /// goes to its parent, Right expands an item or goes to its first child, and Enter toggles an item. Returns true
    /// when the selection moved.
    /// </summary>
    private bool HandleTreeKeys(Ui ui, int pageRows)
    {
        var moved = false;

        foreach (var key in ui.Input.Keys)
        {
            var index = Selected == null ? -1 : Visible.IndexOf(Selected);

            if (ListKeys.TryMove(key, index, Visible.Count, pageRows, out var target))
            {
                if (target != index)
                {
                    Select(Visible[target]);
                    moved = true;
                }

                continue;
            }

            if (index < 0)
            {
                continue;
            }

            var item = Visible[index];
            var hasChildren = item.Children.Count > 0;

            switch (key)
            {
                case UiKey.Left when hasChildren && item.Expanded:
                case UiKey.Right when hasChildren && !item.Expanded:
                case UiKey.Enter when hasChildren:
                    item.Expanded = !item.Expanded;
                    UpdateVisible();
                    break;
                case UiKey.Left when ParentIndex(index) is var parent and >= 0:
                    Select(Visible[parent]);
                    moved = true;
                    break;
                case UiKey.Right when hasChildren:
                    Select(Visible[index + 1]);
                    moved = true;
                    break;
            }
        }

        return moved;
    }

    /// <summary>Index of the closest visible item above <paramref name="index"/> that holds it, or -1 for the root.</summary>
    private int ParentIndex(int index)
    {
        var depth = Visible[index].Depth;

        for (var i = index - 1; i >= 0; i--)
        {
            if (Visible[i].Depth < depth)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Builds a row, returning true when it was expanded or collapsed.</summary>
    private bool BuildTreeRow(Ui ui, TreeItem item)
    {
        var row = ui.Node().ExpandWidth().Height(RowHeight).MarginX(2).PaddingLeft(4 + (item.Depth * IndentWidth)).Gap(4).AlignContentY(0.5f).Clip();
        var toggled = false;

        if (item == Selected)
        {
            row.Background(Theme.Border, 2);
        }
        else if (row.OnHover())
        {
            row.Background(Theme.AppSoft, 2);
        }

        if (row.OnPress() && item != Selected)
        {
            Select(item);
        }

        if (row.OnDoubleClick() && item.Children.Count > 0)
        {
            item.Expanded = !item.Expanded;
            toggled = true;
        }

        using var scope = row.Enter();
        var expander = ui.Node(IndentWidth, IndentWidth);

        if (item.Children.Count > 0)
        {
            var chevron = item.Expanded ? "ChevronDown" : "ChevronRight";
            expander.Image(Sidebar.Icons.Get(chevron, (int)ui.Px(10)), Theme.ContrastSoft);

            if (expander.OnClick())
            {
                item.Expanded = !item.Expanded;
                toggled = true;
            }
        }

        var iconSize = (int)ui.Px(IconSize);
        var icon = item.Icon.Length == 0 ? Sidebar.Icons.Get("FolderShaders", iconSize) : Sidebar.Icons.ForExtension(item.Icon, iconSize);
        ui.Node(IconSize, IconSize).Image(icon);
        ui.Text(item.Label).ExpandWidth();

        return toggled;
    }

    public void Dispose()
    {
        lock (ReadLock)
        {
            Collection?.Dispose();
        }
    }
}
