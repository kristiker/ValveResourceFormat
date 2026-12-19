using System.Globalization;
using System.Text;
using ValveKeyValue;
using ValveResourceFormat.ResourceTypes;
using static ValveResourceFormat.ResourceTypes.EntityLump;

namespace FastUi;

/// <summary>
/// Entity List tab of an entity lump: the entities sorted by class and name with class, key and value filters, beside
/// the properties, outputs, inputs and references of the selected entity. Double-clicking a row that names entities
/// shows them, and one naming a file opens it through <see cref="OpenFile"/>.
/// </summary>
internal sealed class EntityListView : IResourceViewer
{
    private const float MinListWidth = 260;
    private const float MinDetailsWidth = 320;
    private const float RowHeight = 24;
    private const float HeaderHeight = 26;
    private const float IconSize = 16;
    private const float FieldHeight = 26;

    private static readonly string[] IncludeNames = ["Everything", "Mesh entities", "Point entities"];

    private enum Include
    {
        Everything,
        MeshEntities,
        PointEntities,
    }

    /// <summary>An entity of the list, with the text it is shown and filtered by.</summary>
    private sealed record EntityRow(Entity Entity, string Classname, string Name, string IconExtension, string[] Keys, string[] Values);

    private readonly List<Entity> Entities;
    private readonly EntityRow[] AllRows;
    private readonly List<EntityRow> Rows = [];
    private readonly string LumpName;
    private readonly EntityDetails Details;
    private readonly string TitleSuffix;

    private string ClassFilter = string.Empty;
    private string KeyFilter = string.Empty;
    private string ValueFilter = string.Empty;
    private int IncludeIndex;
    private bool MatchWholeValue;
    private string CountText = string.Empty;

    private int SelectedRow = -1;
    private bool RevealSelection;
    private bool ResetListScroll;

    private float ListWidth = 420;
    private float? SplitterDragStartWidth;

    /// <summary>Opens a file named by a property, given its path as written in the property.</summary>
    public Action<string>? OpenFile { get; init; }

    public string TabName => "Entity List";

    public IResourceViewer? CompanionViewer { get; init; }

    public EntityListView(EntityLump lump, string? fileName) : this(lump.GetEntities(), fileName)
    {
    }

    public EntityListView(List<Entity> entities, string? fileName)
    {
        Entities = entities;
        Details = new EntityDetails(Entities)
        {
            ShowLinked = ShowLinkedEntities,
            OpenFile = file => OpenFile?.Invoke(file),
        };
        LumpName = fileName ?? string.Empty;
        TitleSuffix = LumpName.Length > 0 ? " - Entity Lump: " + LumpName : string.Empty;

        var rows = new EntityRow[Entities.Count];

        for (var i = 0; i < rows.Length; i++)
        {
            rows[i] = CreateRow(Entities[i]);
        }

        Array.Sort(rows, CompareRows);
        AllRows = rows;
        ApplyFilter();
    }

    private static EntityRow CreateRow(Entity entity)
    {
        var keys = new string[entity.Count];
        var values = new string[entity.Count];
        var index = 0;

        foreach (var (key, value) in entity.Properties)
        {
            keys[index] = key;
            values[index] = value.ToString() ?? string.Empty;
            index++;
        }

        var icon = "ents";

        if (entity.ContainsKey("model"))
        {
            icon = "mdl";
        }
        else if (entity.ContainsKey("effect_name"))
        {
            icon = "pcf";
        }

        return new EntityRow(entity, entity.GetStringProperty("classname", string.Empty), entity.TargetName ?? string.Empty, icon, keys, values);
    }

    private static int CompareRows(EntityRow a, EntityRow b)
    {
        var order = StringComparer.OrdinalIgnoreCase.Compare(a.Classname, b.Classname);
        return order != 0 ? order : StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
    }

    private void ApplyFilter()
    {
        Rows.Clear();
        var include = (Include)IncludeIndex;

        foreach (var row in AllRows)
        {
            if (ClassFilter.Length > 0 && !row.Classname.Contains(ClassFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var hasModel = row.Entity.ContainsKey("model");

            if ((include == Include.MeshEntities && !hasModel) || (include == Include.PointEntities && hasModel))
            {
                continue;
            }

            if ((KeyFilter.Length > 0 || ValueFilter.Length > 0) && !MatchesKeyValue(row))
            {
                continue;
            }

            Rows.Add(row);
        }

        CountText = string.Create(CultureInfo.InvariantCulture, $"{Rows.Count} of {AllRows.Length}");
        ResetListScroll = true;

        if (Rows.Count > 0)
        {
            SelectRow(0);
        }
        else
        {
            SelectedRow = -1;
        }
    }

    /// <summary>A property whose key contains the key filter and whose value matches the value filter, either may be empty.</summary>
    private bool MatchesKeyValue(EntityRow row)
    {
        for (var i = 0; i < row.Keys.Length; i++)
        {
            if (KeyFilter.Length > 0 && !row.Keys[i].Contains(KeyFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (ValueFilter.Length == 0)
            {
                return true;
            }

            var value = row.Values[i];
            var matches = MatchWholeValue ? value == ValueFilter : value.Contains(ValueFilter, StringComparison.OrdinalIgnoreCase);

            if (matches)
            {
                return true;
            }
        }

        return false;
    }

    private void SelectRow(int index)
    {
        SelectedRow = index;
        ShowEntity(Rows[index].Entity);
    }

    private void ShowEntity(Entity entity)
    {
        Details.Show(entity, TitleSuffix);
    }

    /// <summary>Selects the first listed entity of a link, or shows the first one when the filter hides them all.</summary>
    private void ShowLinkedEntities(List<Entity> entities)
    {
        for (var i = 0; i < Rows.Count; i++)
        {
            if (entities.Contains(Rows[i].Entity))
            {
                SelectRow(i);
                RevealSelection = true;
                return;
            }
        }

        SelectedRow = -1;
        ShowEntity(entities[0]);
    }

    public void Build(Ui ui)
    {
        using var split = ui.Node().Expand().Enter();
        ui.SetFont(Sidebar.BodyFont);
        BuildList(ui);
        BuildSplitter(ui);
        Details.Build(ui);
    }

    private void BuildList(Ui ui)
    {
        using var pane = ui.Node().Width(ListWidth).ExpandHeight().FlowDir(Axis.Y).Background(Theme.AppMiddle).Enter();
        BuildFilters(ui);

        using (ui.Node().ExpandWidth().Height(HeaderHeight).PaddingX(10).Gap(8).AlignContentY(0.5f).Enter())
        {
            ui.SetTextColor(Theme.ContrastSoft);
            ui.Node(IconSize, 1);
            ui.Text("Class").ExpandWidth();
            ui.Text("Name").ExpandWidth();
            ui.SetFont(Sidebar.SmallFont);
            ui.Text(CountText);
        }

        ui.Node(Size.Expand(), 1).Background(Theme.Border);
        HandleListKeys(ui);

        var list = ui.Node().Expand().FlowDir(Axis.Y).ScrollY();

        if (ResetListScroll)
        {
            list.ResetScroll();
            ResetListScroll = false;
        }

        if (RevealSelection && list.Rect.Height > 0)
        {
            RevealSelection = false;

            if (SelectedRow >= 0)
            {
                list.ScrollIntoView(ui.Px(SelectedRow * RowHeight), ui.Px(RowHeight));
            }
        }

        var (first, last) = ui.VisibleRows(list, Rows.Count, RowHeight);

        using var scope = list.Enter();
        ui.Node(1, first * RowHeight);

        for (var i = first; i < last; i++)
        {
            using var id = ui.PushId(i);
            BuildEntityRow(ui, Rows[i], i);
        }

        ui.Node(1, (Rows.Count - last) * RowHeight);
    }

    private void BuildFilters(Ui ui)
    {
        using var filters = ui.Node().ExpandWidth().FlowDir(Axis.Y).Padding(10).Gap(8).Enter();
        var changed = false;

        Label(ui, "Classname");
        changed |= Field(ui, ref ClassFilter, "Filter by class\u2026", Size.Expand());
        changed |= Sidebar.Segmented(ui, "Objects to include", IncludeNames, ref IncludeIndex);

        Label(ui, "Key / Value");

        using (ui.Node().ExpandWidth().Gap(6).Enter())
        {
            changed |= Field(ui, ref KeyFilter, "Key", Size.Expand());
            changed |= Field(ui, ref ValueFilter, "Value", Size.Expand());
        }

        changed |= Sidebar.Checkbox(ui, "Match whole value", ref MatchWholeValue);

        if (changed)
        {
            ApplyFilter();
        }
    }

    private static void Label(Ui ui, string text)
    {
        ui.SetFont(Sidebar.SmallFont);
        ui.Text(text).TextColor(Theme.ContrastSoft);
    }

    private static bool Field(Ui ui, ref string text, string placeholder, Size width)
    {
        ui.SetFont(Sidebar.BodyFont);
        var field = ui.Node().Width(width).Height(FieldHeight).PaddingX(6).AlignContentY(0.5f).Clip().Background(Theme.AppSoft, 4).Border(Theme.Border, 1, 4);
        return ui.TextField(field, ref text, placeholder, Theme.Contrast, Theme.ContrastSoft, Theme.Accent, out _);
    }

    /// <summary>Moves the selection with the arrow keys while no text field has the keyboard.</summary>
    private void HandleListKeys(Ui ui)
    {
        if (ui.TextFocused || Rows.Count == 0)
        {
            return;
        }

        var index = SelectedRow;

        foreach (var key in ui.Input.Keys)
        {
            index = key switch
            {
                UiKey.Up => index - 1,
                UiKey.Down => index + 1,
                UiKey.Home => 0,
                UiKey.End => Rows.Count - 1,
                _ => index,
            };
        }

        index = Math.Clamp(index, 0, Rows.Count - 1);

        if (index != SelectedRow)
        {
            SelectRow(index);
            RevealSelection = true;
        }
    }

    private void BuildEntityRow(Ui ui, EntityRow entity, int index)
    {
        var row = ui.Node().ExpandWidth().Height(RowHeight).PaddingX(10).Gap(8).AlignContentY(0.5f);

        if (index == SelectedRow)
        {
            row.Background(Theme.HoverAccent);
        }
        else if (row.OnHover())
        {
            row.Background(Theme.Border);
        }
        else if (index % 2 == 0)
        {
            row.Background(Theme.AppSoft);
        }

        if (row.OnPress())
        {
            SelectRow(index);
        }

        using var scope = row.Enter();
        ui.Node(IconSize, IconSize).Image(Sidebar.Icons.ForExtension(entity.IconExtension, (int)ui.Px(IconSize)));
        ui.Text(entity.Classname).ExpandWidth();
        ui.Text(entity.Name).ExpandWidth();
    }

    /// <summary>Divider between the list and the details that resizes the list when dragged.</summary>
    private void BuildSplitter(Ui ui)
    {
        var splitter = ui.Node().Width(5).ExpandHeight().AlignContentX(1).Background(Theme.AppMiddle).Cursor(UiCursor.ResizeHorizontal);
        var active = splitter.OnHover();

        if (splitter.OnDrag(out var delta))
        {
            SplitterDragStartWidth ??= ListWidth;
            var maxWidth = MathF.Max(MinListWidth, (ui.WindowWidth / ui.Scale) - MinDetailsWidth);
            ListWidth = Math.Clamp(SplitterDragStartWidth.Value + delta.X, MinListWidth, maxWidth);
            active = true;
        }
        else
        {
            SplitterDragStartWidth = null;
        }

        using var scope = splitter.Enter();
        ui.Node(Size.Pixels(1), Size.Expand()).Background(active ? Theme.Accent : Theme.Border);
    }

    public void Dispose()
    {
    }
}
