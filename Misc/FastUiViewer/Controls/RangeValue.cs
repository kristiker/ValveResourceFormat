using System.Globalization;
using ValveResourceFormat.Utils;

namespace FastUi;

/// <summary>
/// A number edited with a slider over its range and a field to type it in, the range widening to include typed values,
/// as Source 2 Viewer's ranged editors do.
/// </summary>
internal sealed class RangeValue
{
    private const float FieldWidth = 64;

    private bool Editing;

    public RangeValue(float min, float max, float value, bool wholeNumbers = false)
    {
        Min = min;
        Max = MathF.Max(max, min);
        Value = value;
        WholeNumbers = wholeNumbers;
        Text = Format(value);
    }

    public float Min { get; private set; }
    public float Max { get; private set; }
    public float Value { get; private set; }
    public bool WholeNumbers { get; }

    /// <summary>The value as the field shows it.</summary>
    public string Text;

    /// <summary>Builds the label, slider and field; returns true when the value changed.</summary>
    public bool Build(Ui ui, string label, bool enabled = true, Size? labelColumn = null)
    {
        using var row = Sidebar.LabeledRow(ui, label, enabled, labelColumn);

        if (!enabled)
        {
            Sidebar.DisabledSlider(ui);
            Sidebar.ReadOnlyField(ui, Text, FieldWidth);
            return false;
        }

        var position = Max > Min ? (Value - Min) / (Max - Min) : 0;
        var changed = false;

        if (Sidebar.SliderBar(ui, ui.Node().ExpandWidth().Height(18), ref position))
        {
            SetValue(Min + (position * (Max - Min)));
            Text = Format(Value);
            changed = true;
        }

        if (Sidebar.NumberField(ui, ref Text, FieldWidth))
        {
            Editing = true;

            if (ValueParsing.TryParseFloat(Text, out var typed) && float.IsFinite(typed))
            {
                SetValue(typed);
                changed = true;
            }
        }
        else if (Editing && !ui.TextFocused)
        {
            // Text that did not parse goes back to the value once the field is left
            Editing = false;
            Text = Format(Value);
        }

        return changed;
    }

    /// <summary>Sets the value from elsewhere, such as a reset, and shows it in the field.</summary>
    public void Set(float value)
    {
        SetValue(value);
        Text = Format(Value);
    }

    /// <summary>Sets the value, widening the range to hold it.</summary>
    private void SetValue(float value)
    {
        Value = WholeNumbers ? MathF.Round(value) : value;
        Min = MathF.Min(Min, Value);
        Max = MathF.Max(Max, Value);
    }

    private static string Format(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
