#if DEBUG
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.Json;
using ValveResourceFormat.Utils;

namespace FastUi.Automation;

/// <summary>
/// Lets automation read and change the sidebar, which is immediate mode and keeps no control objects. While a
/// listing is asked for, the <see cref="Sidebar"/> helpers report each control they build, under the section
/// it sits in. A change is queued by group and name, and the helper that builds that control applies it on the
/// next frame, returning that it changed as a click would. Used on the UI thread only.
/// </summary>
internal static class ControlProbe
{
    /// <summary>A queued change: the control's group (null matches any) and name, and the value, or null for a press.</summary>
    public sealed record Change(string? Group, string Name, string? Item, JsonNode? Value)
    {
        public bool Applied { get; set; }

        public JsonObject? Result { get; set; }

        /// <summary>Why the change could not apply; it runs inside the UI build, which must not throw.</summary>
        public string? Error { get; set; }
    }

    private static List<JsonObject>? Recorded;
    private static List<Change> Pending = [];
    private static string Group = string.Empty;
    private static string? RowLabel;
    private static int Unnamed;
    private static bool WithItems;

    public static bool IsActive => Recorded != null || Pending.Count > 0;

    /// <summary>Starts recording the controls built from now on.</summary>
    public static void BeginListing(bool items)
    {
        Recorded = [];
        WithItems = items;
    }

    /// <summary>Ends the recording; returns the controls built since <see cref="BeginListing"/>.</summary>
    public static List<JsonObject> EndListing()
    {
        var recorded = Recorded ?? [];
        Recorded = null;
        return recorded;
    }

    public static void Queue(List<Change> changes) => Pending = changes;

    /// <summary>Takes the queued changes back once a frame has built the sidebar.</summary>
    public static List<Change> TakeChanges()
    {
        var changes = Pending;
        Pending = [];
        return changes;
    }

    /// <summary>Called at the start of a frame, before any sidebar is built.</summary>
    public static void BeginFrame()
    {
        Group = "Toolbar";
        RowLabel = null;
        Unnamed = 0;
    }

    public static void EnterSection(string title)
    {
        Group = title;
        Unnamed = 0;
    }

    /// <summary>Remembers the label of a row, which names the unlabeled control built in it.</summary>
    public static void LabelRow(string? label) => RowLabel = label;

    private static string TakeName(string? label)
    {
        var name = label ?? RowLabel ?? string.Create(CultureInfo.InvariantCulture, $"Dropdown {++Unnamed}");
        RowLabel = null;
        return name;
    }

    private static Change? Find(string name, string? item = null)
    {
        foreach (var change in Pending)
        {
            if (!change.Applied && change.Name == name && (change.Group == null || change.Group == Group) && (item == null || change.Item != null))
            {
                return change;
            }
        }

        return null;
    }

    private static JsonObject Record(string kind, string name, bool enabled)
    {
        var control = new JsonObject
        {
            ["group"] = Group,
            ["name"] = name,
            ["kind"] = kind,
        };

        if (!enabled)
        {
            control["disabled"] = true;
        }

        return control;
    }

    /// <summary>Reads the value of a change, or records that it has the wrong type for the control.</summary>
    private static bool TryRead<T>(Change change, T fallback, string expected, out T value)
    {
        value = fallback;

        if (change.Value == null)
        {
            return true;
        }

        try
        {
            value = change.Value.GetValue<T>();
            return true;
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException)
        {
            change.Applied = true;
            change.Error = $"'{change.Name}' takes {expected}.";
            return false;
        }
    }

    private static void Applied(Change change, JsonObject control)
    {
        change.Applied = true;
        change.Result = control;
    }

    public static void Checkbox(string label, ref bool value, bool enabled, ref bool changed)
    {
        if (enabled && Find(label) is { } change && TryRead(change, !value, "true or false", out var wanted))
        {
            changed |= wanted != value;
            value = wanted;
            Applied(change, Record("checkbox", label, enabled));
            change.Result!["value"] = value;
        }

        if (Recorded != null)
        {
            var control = Record("checkbox", label, enabled);
            control["value"] = value;
            Recorded.Add(control);
        }
    }

    public static void Button(string text, bool enabled, ref bool clicked)
    {
        if (enabled && Find(text) is { } change)
        {
            clicked = true;
            Applied(change, Record("button", text, enabled));
        }

        Recorded?.Add(Record("button", text, enabled));
    }

    /// <summary>A slider over 0 to 1.</summary>
    public static void Slider(string label, string valueText, ref float value, bool enabled, ref bool changed)
    {
        if (enabled && Find(label) is { Value: not null } change && TryRead(change, value, "a number from 0 to 1", out var wanted))
        {
            value = MathUtils.Saturate(wanted);
            changed = true;
            Applied(change, Record("slider", label, enabled));
            change.Result!["value"] = value;
        }

        if (Recorded != null)
        {
            var control = Record("slider", label, enabled);
            control["value"] = MathF.Round(value, 4);

            if (valueText.Length > 0)
            {
                control["text"] = valueText;
            }

            Recorded.Add(control);
        }
    }

    /// <summary>A slider snapping to <paramref name="count"/> ticks, set by tick index.</summary>
    public static void Ticks(string label, string valueText, ref int value, int count, ref bool changed)
    {
        if (Find(label) is { Value: not null } change && TryRead(change, value, "a whole number", out var wanted))
        {
            value = Math.Clamp(wanted, 0, count - 1);
            changed = true;
            Applied(change, Record("number", label, true));
            change.Result!["value"] = value;
        }

        if (Recorded != null)
        {
            var control = Record("number", label, true);
            control["value"] = value;
            control["min"] = 0;
            control["max"] = count - 1;
            control["text"] = valueText;
            Recorded.Add(control);
        }
    }

    /// <summary>A choice among <paramref name="options"/>, set by option text or index.</summary>
    public static void Choice(string? label, ReadOnlySpan<string> options, ref int selected, ref bool changed)
    {
        var name = TakeName(label);

        if (Find(name) is { Value: not null } change)
        {
            var index = IndexOf(options, change.Value);

            if (index < 0)
            {
                change.Applied = true;
                change.Error = $"'{name}' has no option {change.Value.ToJsonString()}; list_controls with items lists them.";
            }
            else
            {
                changed |= index != selected;
                selected = index;
                Applied(change, Record("dropdown", name, true));
                change.Result!["value"] = options[index];
            }
        }

        if (Recorded != null)
        {
            var control = Record("dropdown", name, true);

            if ((uint)selected < (uint)options.Length)
            {
                control["value"] = options[selected];
            }

            if (WithItems)
            {
                var items = new JsonArray();

                foreach (var option in options)
                {
                    items.Add((JsonNode)option);
                }

                control["items"] = items;
            }

            Recorded.Add(control);
        }
    }

    private static int IndexOf(ReadOnlySpan<string> options, JsonNode value)
    {
        if (value.GetValueKind() == JsonValueKind.Number)
        {
            return value.AsValue().TryGetValue<int>(out var index) && (uint)index < (uint)options.Length ? index : -1;
        }

        if (value.GetValueKind() != JsonValueKind.String)
        {
            return -1;
        }

        var text = value.GetValue<string>();

        for (var i = 0; i < options.Length; i++)
        {
            if (string.Equals(options[i], text, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>A checkbox tree named after its section; changes name an item by its path.</summary>
    public static void Tree(CheckTree tree, ref bool changed)
    {
        foreach (var change in Pending)
        {
            if (change.Applied || change.Name != Group || change.Item == null || (change.Group != null && change.Group != Group))
            {
                continue;
            }

            if (!tree.HasPath(change.Item))
            {
                change.Applied = true;
                change.Error = $"'{Group}' has no item '{change.Item}'; list_controls with items lists them.";
                continue;
            }

            if (!TryRead(change, true, "true or false", out var value))
            {
                continue;
            }

            tree.SetChecked(change.Item, value);
            changed = true;
            Applied(change, Record("tree", Group, true));
            change.Result!["item"] = change.Item;
            change.Result["value"] = value;
        }

        if (Recorded != null)
        {
            var control = Record("tree", Group, true);
            var paths = tree.CheckedPaths();
            control["checked"] = paths.Count;

            if (WithItems)
            {
                var items = new JsonArray();

                foreach (var path in tree.AllPaths)
                {
                    items.Add((JsonNode)new JsonObject { ["path"] = path, ["checked"] = paths.Contains(path) });
                }

                control["items"] = items;
            }

            Recorded.Add(control);
        }
    }
}
#endif
