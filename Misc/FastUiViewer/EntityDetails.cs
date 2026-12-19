using System.Globalization;
using System.Text;
using ValveKeyValue;
using ValveResourceFormat.ResourceTypes;
using static ValveResourceFormat.ResourceTypes.EntityLump;

namespace FastUi;

/// <summary>
/// The properties, outputs, inputs and references of an entity, as tabs of tables. Double-clicking a row that names
/// entities hands them to <see cref="ShowLinked"/>, and one naming a file opens it through <see cref="OpenFile"/>.
/// </summary>
internal sealed class EntityDetails
{
    private const float RowHeight = 24;
    private const float HeaderHeight = 26;

    /// <summary>Entities a row names, or a file path when it names none.</summary>
    private sealed record Link(List<Entity>? Entities, string? File);

    /// <summary>A tab of the details pane: a table whose rows may each carry a link.</summary>
    private sealed class DetailTable(string name, string[] headers, float[] weights, int linkColumn)
    {
        public string Name { get; } = name;
        public string[] Headers { get; } = headers;
        public float[] Weights { get; } = weights;

        /// <summary>Column drawn as a link on rows that name entities.</summary>
        public int LinkColumn { get; } = linkColumn;

        public List<string[]> Rows { get; } = [];
        public List<Link?> Links { get; } = [];

        public void Add(Link? link, params string[] cells)
        {
            Rows.Add(cells);
            Links.Add(link);
        }

        public void Clear()
        {
            Rows.Clear();
            Links.Clear();
        }
    }

    private readonly DetailTable Properties = new("Properties", ["Name", "Value"], [1, 2], 1);
    private readonly DetailTable Outputs = new("Outputs", ["Output", "Target Entity", "Target Input", "Parameter", "Delay", "Times To Fire"], [1.2f, 1.2f, 1.2f, 1, 0.5f, 0.8f], 1);
    private readonly DetailTable Inputs = new("Inputs", ["Source", "Output", "Target Input", "Parameter", "Delay", "Times To Fire"], [1.2f, 1.2f, 1.2f, 1, 0.5f, 0.8f], 0);
    private readonly DetailTable References = new("References", ["Source", "Class", "Property", "Value"], [1, 1, 1, 1], 0);

    private readonly DetailTable[] Tables;
    private readonly List<Entity> Entities;
    private string DetailsTitle = "Entity Properties";
    private int SelectedTable;
    private int SelectedDetailRow = -1;
    private bool ResetDetailsScroll;

    /// <summary>Link double-clicked in the details, followed once the rows built from the current tables are done.</summary>
    private Link? PendingLink;

    /// <summary>Entity shown, or null before one is.</summary>
    public Entity? Selected { get; private set; }

    /// <summary>Shows the entities a double-clicked row names.</summary>
    public Action<List<Entity>>? ShowLinked { get; init; }

    /// <summary>Opens a file named by a property, given its path as written in the property.</summary>
    public Action<string>? OpenFile { get; init; }

    /// <summary>Closes the pane, shown as a button in its title bar when set.</summary>
    public Action? Close { get; init; }

    /// <summary>Whether the I/O graph has a node for an entity, to offer showing it there.</summary>
    public Func<Entity, bool>? HasGraphNode { get; init; }

    /// <summary>Shows an entity in the I/O graph tab.</summary>
    public Action<Entity>? ShowInGraph { get; init; }

    /// <summary>Whether anything is shown, an entity or the properties of a scene node.</summary>
    public bool HasContent { get; private set; }

    /// <param name="entities">Entities that connections and names are looked up in.</param>
    public EntityDetails(List<Entity> entities)
    {
        Entities = entities;
        Tables = [Properties, Outputs, Inputs, References];
    }

    /// <summary>
    /// Lists the properties, connections and references of an entity, titled with an optional suffix, with extra rows
    /// such as its physics after its keyvalues.
    /// </summary>
    public void Show(Entity entity, string titleSuffix = "", IReadOnlyList<(string Name, string Value, string? File)>? extraProperties = null)
    {
        if (Selected == entity)
        {
            return;
        }

        Selected = entity;
        HasContent = true;
        SelectedTable = 0;
        SelectedDetailRow = -1;
        ResetDetailsScroll = true;

        foreach (var table in Tables)
        {
            table.Clear();
        }

        AddProperties(entity);

        foreach (var (name, value, file) in extraProperties ?? [])
        {
            Properties.Add(file == null ? null : new Link(null, file), name, value);
        }

        AddConnections(entity);
        AddReferences(entity);

        var title = new StringBuilder("Entity Properties");
        var targetname = entity.GetStringProperty("targetname", string.Empty);
        var classname = entity.GetStringProperty("classname", string.Empty);

        if (targetname.Length > 0)
        {
            title.Append(" - ").Append(targetname);
        }
        else if (classname.Length > 0)
        {
            title.Append(" - ").Append(classname);
        }

        title.Append(titleSuffix);

        DetailsTitle = title.ToString();
    }

    private void AddProperties(Entity entity)
    {
        foreach (var (key, value) in entity.Properties)
        {
            var text = BareText(value);
            Link? link = null;

            if (!string.IsNullOrEmpty(text))
            {
                var named = FindEntities(text);
                link = named.Count > 0 ? new Link(named, null) : new Link(null, text);
            }

            Properties.Add(link, key, SingleLine(text ?? StringifyValue(value)));
        }
    }

    private void AddConnections(Entity entity)
    {
        if (entity.Connections != null)
        {
            foreach (var connection in entity.Connections)
            {
                var targets = FindEntities(connection.TargetName);
                var link = targets.Count > 0 ? new Link(targets, null) : null;
                Outputs.Add(link, connection.OutputName, connection.TargetName, connection.InputName, connection.OverrideParam,
                    connection.Delay.ToString(CultureInfo.InvariantCulture), TimesToFireText(connection.TimesToFire));
            }
        }

        foreach (var connection in entity.GetInputConnections(Entities))
        {
            Inputs.Add(new Link([connection.SourceEntity], null), connection.SourceEntity.TargetName ?? string.Empty, connection.OutputName,
                connection.InputName, connection.OverrideParam, connection.Delay.ToString(CultureInfo.InvariantCulture), TimesToFireText(connection.TimesToFire));
        }
    }

    /// <summary>Lists the properties of other entities that name this one.</summary>
    private void AddReferences(Entity entity)
    {
        if (string.IsNullOrEmpty(entity.TargetName))
        {
            return;
        }

        foreach (var source in Entities)
        {
            if (source == entity)
            {
                continue;
            }

            foreach (var (key, value) in source.Properties)
            {
                if (key.Equals("targetname", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var text = BareText(value);

                if (string.IsNullOrEmpty(text) || !EntityNameMatches(text, entity.TargetName))
                {
                    continue;
                }

                References.Add(new Link([source], null), source.TargetName ?? string.Empty, source.GetStringProperty("classname", string.Empty), key, text);
            }
        }
    }

    /// <summary>Shows properties of something that is not an entity, each optionally naming a file to open.</summary>
    public void ShowProperties(string title, IReadOnlyList<(string Name, string Value, string? File)> properties)
    {
        Selected = null;
        HasContent = true;
        SelectedTable = 0;
        SelectedDetailRow = -1;
        ResetDetailsScroll = true;

        foreach (var table in Tables)
        {
            table.Clear();
        }

        foreach (var (name, value, file) in properties)
        {
            var link = file == null ? null : new Link(null, file);
            Properties.Add(link, name, value);
        }

        DetailsTitle = title;
    }

    private List<Entity> FindEntities(string targetPattern)
        => Entities.FindAll(candidate => candidate.TargetName is { } targetName && EntityNameMatches(targetPattern, targetName));

    /// <summary>Text of a string property, without the quotes and type prefix its serialized form carries.</summary>
    private static string? BareText(KVObject value) => value.ValueType == KVValueType.String ? (string)value : null;

    private static string SingleLine(string text) => text.ReplaceLineEndings(" ");

    private static string TimesToFireText(int timesToFire) => timesToFire switch
    {
        1 => "Only Once",
        >= 2 => string.Create(CultureInfo.InvariantCulture, $"Only {timesToFire} Times"),
        _ => "Infinite",
    };

    private void Activate(Link link)
    {
        if (link.Entities != null)
        {
            ShowLinked?.Invoke(link.Entities);
        }
        else if (link.File != null)
        {
            OpenFile?.Invoke(link.File);
        }
    }

    private static bool CloseButton(Ui ui)
    {
        var button = ui.Node(22, 22).AlignContent(0.5f);

        if (button.OnHover())
        {
            button.Background(Theme.Border, 4);
        }

        var clicked = button.OnClick();

        using var scope = button.Enter();
        ui.Node(14, 14).Image(Sidebar.Icons.Get("CloseTab", (int)ui.Px(14)), Theme.ContrastSoft);
        return clicked;
    }

    public void Build(Ui ui)
    {
        using var pane = ui.Node().Expand().FlowDir(Axis.Y).Background(Theme.AppSoft).Enter();

        using (ui.Node().ExpandWidth().Height(30).PaddingX(10).Gap(6).AlignContentY(0.5f).Background(Theme.AppMiddle).Enter())
        {
            ui.Text(DetailsTitle).ExpandWidth();

            if (Selected is { } entity && ShowInGraph != null && HasGraphNode?.Invoke(entity) != false)
            {
                using (ui.Node().Width(130).Enter())
                {
                    if (Sidebar.Button(ui, "Show in I/O graph"))
                    {
                        ShowInGraph(entity);
                    }
                }
            }

            if (Close != null && CloseButton(ui))
            {
                Close();
            }
        }

        if (!HasContent)
        {
            return;
        }

        BuildDetailTabs(ui);

        var table = Tables[SelectedTable];
        HandleCopy(ui, table);

        using (ui.Node().ExpandWidth().Height(HeaderHeight).PaddingX(10).Gap(12).AlignContentY(0.5f).Enter())
        {
            ui.SetTextColor(Theme.ContrastSoft);

            for (var i = 0; i < table.Headers.Length; i++)
            {
                using var id = ui.PushId(i);
                ui.Text(table.Headers[i]).ExpandWidth(table.Weights[i]);
            }
        }

        ui.Node(Size.Expand(), 1).Background(Theme.Border);

        var list = ui.Node().Expand().FlowDir(Axis.Y).ScrollY();

        if (ResetDetailsScroll)
        {
            list.ResetScroll();
            ResetDetailsScroll = false;
        }

        var (first, last) = ui.VisibleRows(list, table.Rows.Count, RowHeight);

        using var scope = list.Enter();
        ui.Node(1, first * RowHeight);

        for (var i = first; i < last; i++)
        {
            using var id = ui.PushId(i);
            BuildDetailRow(ui, table, i);
        }

        ui.Node(1, (table.Rows.Count - last) * RowHeight);

        if (PendingLink != null)
        {
            Activate(PendingLink);
            PendingLink = null;
            ui.RequestFrame();
        }
    }

    /// <summary>Tabs of the tables that have rows, with Properties always shown.</summary>
    private void BuildDetailTabs(Ui ui)
    {
        using (ui.Node().ExpandWidth().Height(30).PaddingX(4).Background(Theme.AppMiddle).Enter())
        {
            for (var i = 0; i < Tables.Length; i++)
            {
                if (i > 0 && Tables[i].Rows.Count == 0)
                {
                    continue;
                }

                using var id = ui.PushId(i);
                var selected = i == SelectedTable;
                var tab = ui.Node().ExpandHeight().PaddingX(12).AlignContentY(0.5f);

                if (tab.OnPress() && !selected)
                {
                    SelectedTable = i;
                    SelectedDetailRow = -1;
                    ResetDetailsScroll = true;
                }

                if (!selected && tab.OnHover())
                {
                    tab.Background(Theme.AppSoft);
                }

                if (selected)
                {
                    tab.FillRect(0, 28, tab.Rect.Width / ui.Scale, 2, Theme.Accent);
                }

                using var scope = tab.Enter();
                ui.Text(Tables[i].Name).TextColor(selected ? Theme.Contrast : Theme.ContrastSoft);
            }
        }

        ui.Node(Size.Expand(), 1).Background(Theme.Border);
    }

    private void BuildDetailRow(Ui ui, DetailTable table, int index)
    {
        var row = ui.Node().ExpandWidth().Height(RowHeight).PaddingX(10).Gap(12).AlignContentY(0.5f);
        var link = table.Links[index];

        if (index == SelectedDetailRow)
        {
            row.Background(Theme.HoverAccent);
        }
        else if (row.OnHover())
        {
            row.Background(Theme.Border);
        }
        else if (index % 2 == 0)
        {
            row.Background(Theme.AppMiddle);
        }

        if (row.OnPress())
        {
            SelectedDetailRow = index;
        }

        if (link != null && row.OnDoubleClick())
        {
            PendingLink = link;
        }

        using var scope = row.Enter();
        var cells = table.Rows[index];

        for (var i = 0; i < cells.Length; i++)
        {
            using var id = ui.PushId(i);
            var isLink = i == table.LinkColumn && link?.Entities != null;
            ui.Text(cells[i]).ExpandWidth(table.Weights[i]).TextColor(isLink ? Theme.Accent : Theme.Contrast);
        }
    }

    /// <summary>Copies the selected detail row as tab separated cells on Ctrl+C.</summary>
    private void HandleCopy(Ui ui, DetailTable table)
    {
        if (ui.TextFocused || SelectedDetailRow < 0 || SelectedDetailRow >= table.Rows.Count || !ui.Input.CtrlPressed(UiKey.C))
        {
            return;
        }

        ui.Window.SetClipboard(string.Join('\t', table.Rows[SelectedDetailRow]));
    }
}
