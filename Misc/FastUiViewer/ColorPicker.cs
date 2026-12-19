using System.Globalization;

namespace FastUi;

/// <summary>
/// A color swatch that opens a hue, saturation and value picker below it with a hex field, as Source 2 Viewer's
/// color picker. Colors are red, green and blue from 0 to 1.
/// </summary>
internal sealed class ColorPicker(Vector3 color)
{
    private const float FieldHeight = 120;
    private const float HueWidth = 16;

    // Columns the saturation gradient is drawn in, each fading to black for value
    private const int SaturationColumns = 32;

    private static readonly Vector3[] HueStops = [new(1, 0, 0), new(1, 1, 0), new(0, 1, 0), new(0, 1, 1), new(0, 0, 1), new(1, 0, 1), new(1, 0, 0)];

    private float Hue;
    private float Saturation;
    private float Value;
    private string HexText = string.Empty;

    /// <summary>Color when the picker was opened, which Revert goes back to.</summary>
    private Vector3 Original = color;

    public Vector3 Color { get; private set; } = color;
    public bool Open { get; private set; }

    /// <summary>Builds the swatch row, and the picker while open; returns true when the color changed.</summary>
    public bool Build(Ui ui, string label)
    {
        using (ui.Node().ExpandWidth().Height(Sidebar.ControlHeight).AlignContentY(0.5f).Enter())
        {
            ui.SetFont(Sidebar.SmallFont);
            ui.Text(label).ExpandWidth().TextColor(Theme.ContrastSoft);

            var swatch = ui.Node(56, 20).Background(Rgba.FromVector3(Color), 4).Border(Theme.Border, 1, 4);

            if (swatch.OnClick())
            {
                Toggle();
            }
        }

        return Open && BuildPicker(ui);
    }

    private void Toggle()
    {
        Open = !Open;

        if (!Open)
        {
            return;
        }

        Original = Color;
        (Hue, Saturation, Value) = ToHsv(Color);
        HexText = FormatHex(Color);
    }

    private bool BuildPicker(Ui ui)
    {
        var changed = false;

        using (ui.Node().ExpandWidth().Gap(6).Enter())
        {
            var field = ui.Node().ExpandWidth().Height(FieldHeight);

            if (field.OnDrag(out _) && field.Rect.Width > 0)
            {
                Saturation = Math.Clamp((ui.Input.MouseX - field.Rect.X) / field.Rect.Width, 0, 1);
                Value = 1 - Math.Clamp((ui.Input.MouseY - field.Rect.Y) / field.Rect.Height, 0, 1);
                changed = true;
            }

            var hueBar = ui.Node(HueWidth, FieldHeight);

            if (hueBar.OnDrag(out _) && hueBar.Rect.Height > 0)
            {
                Hue = Math.Clamp((ui.Input.MouseY - hueBar.Rect.Y) / hueBar.Rect.Height, 0, 1);
                changed = true;
            }

            DrawField(ui, field);
            DrawHueBar(hueBar);
        }

        if (changed)
        {
            Color = FromHsv(Hue, Saturation, Value);
            HexText = FormatHex(Color);
        }

        using (Sidebar.ButtonRow(ui))
        {
            ui.Node(28, Sidebar.ControlHeight).Background(Rgba.FromVector3(Original), 4).Border(Theme.Border, 1, 4);
            ui.Node(28, Sidebar.ControlHeight).Background(Rgba.FromVector3(Color), 4).Border(Theme.Border, 1, 4);

            if (Sidebar.NumberField(ui, ref HexText, Size.Expand(16)) && TryParseHex(HexText, out var typed))
            {
                Color = typed;
                (Hue, Saturation, Value) = ToHsv(typed);
                changed = true;
            }

            if (Sidebar.Button(ui, "Revert"))
            {
                Color = Original;
                (Hue, Saturation, Value) = ToHsv(Original);
                HexText = FormatHex(Original);
                changed = true;
            }
        }

        return changed;
    }

    private void DrawField(Ui ui, Node field)
    {
        var width = field.Rect.Width > 0 ? field.Rect.Width / ui.Scale : Sidebar.Width;
        var column = width / SaturationColumns;

        for (var i = 0; i < SaturationColumns; i++)
        {
            var top = FromHsv(Hue, (i + 0.5f) / SaturationColumns, 1);

            // Columns overlap by a pixel so no seams show between them
            field.FillGradient(i * column, 0, column + 1, FieldHeight, Rgba.FromVector3(top), Rgba.FromVector3(Vector3.Zero));
        }

        var x = (Saturation * width) - 4;
        var y = ((1 - Value) * FieldHeight) - 4;
        field.FillRect(x, y, 8, 8, Rgba.Hex(0x000000), 4);
        field.FillRect(x + 1, y + 1, 6, 6, Rgba.Hex(0xFFFFFF), 3);
    }

    private void DrawHueBar(Node hueBar)
    {
        var segment = FieldHeight / (HueStops.Length - 1);

        for (var i = 0; i < HueStops.Length - 1; i++)
        {
            hueBar.FillGradient(0, i * segment, HueWidth, segment + 1, Rgba.FromVector3(HueStops[i]), Rgba.FromVector3(HueStops[i + 1]));
        }

        hueBar.FillRect(0, (Hue * FieldHeight) - 1, HueWidth, 3, Rgba.Hex(0xFFFFFF));
    }

    /// <summary>Hue, saturation and value from 0 to 1.</summary>
    private static (float Hue, float Saturation, float Value) ToHsv(Vector3 color)
    {
        var max = MathF.Max(color.X, MathF.Max(color.Y, color.Z));
        var min = MathF.Min(color.X, MathF.Min(color.Y, color.Z));
        var delta = max - min;

        if (delta <= 0)
        {
            return (0, 0, max);
        }

        float hue;

        if (max == color.X)
        {
            hue = (color.Y - color.Z) / delta;
        }
        else if (max == color.Y)
        {
            hue = 2 + ((color.Z - color.X) / delta);
        }
        else
        {
            hue = 4 + ((color.X - color.Y) / delta);
        }

        hue /= 6;

        if (hue < 0)
        {
            hue += 1;
        }

        return (hue, delta / max, max);
    }

    private static Vector3 FromHsv(float hue, float saturation, float value)
    {
        var scaled = hue * (HueStops.Length - 1);
        var index = Math.Min((int)scaled, HueStops.Length - 2);
        var pure = Vector3.Lerp(HueStops[index], HueStops[index + 1], scaled - index);
        return Vector3.Lerp(Vector3.One, pure, saturation) * value;
    }

    private static string FormatHex(Vector3 color)
    {
        var packed = Rgba.FromVector3(color);
        return string.Create(CultureInfo.InvariantCulture, $"{packed & 0xFF:X2}{(packed >> 8) & 0xFF:X2}{(packed >> 16) & 0xFF:X2}");
    }

    private static bool TryParseHex(string text, out Vector3 color)
    {
        color = default;
        var digits = text.AsSpan().TrimStart('#');

        if (digits.Length != 6 || !uint.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
        {
            return false;
        }

        color = new Vector3((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF) / 255f;
        return true;
    }
}
