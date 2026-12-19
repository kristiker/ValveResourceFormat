namespace FastUi;

/// <summary>Controls for the sidebar of a viewer: titled sections of small labels, pill segmented choices and tick sliders.</summary>
internal static class Sidebar
{
    private const float Width = 248;
    private const float ControlHeight = 26;
    private const float SliderInset = 6;

    /// <summary>Fonts for captions and labels, and for values, set once at startup.</summary>
    public static Font SmallFont { get; set; } = null!;
    public static Font BodyFont { get; set; } = null!;

    /// <summary>Starts the sidebar column; build an optional <see cref="FileHeader"/> and then <see cref="BeginControls"/> inside it.</summary>
    public static NodeScope Begin(Ui ui)
        => ui.Node().Width(Width).ExpandHeight().FlowDir(Axis.Y).Background(Theme.AppMiddle).Enter();

    /// <summary>Starts the scrolling list of sections under the header.</summary>
    public static NodeScope BeginControls(Ui ui)
        => ui.Node().ExpandWidth().ExpandHeight().FlowDir(Axis.Y).Padding(14, 12).Gap(18).ScrollY().Enter();

    /// <summary>
    /// The previewed file's icon and name pinned above the controls with an accent underline, for previews that have
    /// no tab showing the name.
    /// </summary>
    public static void FileHeader(Ui ui, in AtlasImage icon, string name)
    {
        using (ui.Node().ExpandWidth().Height(30).PaddingRight(8).AlignContentY(0.5f).Enter())
        {
            ui.Node(28, 28).Image(icon);
            ui.Text(name).ExpandWidth();
        }

        ui.Node(Size.Expand(), 2).Background(Theme.Accent);
    }

    /// <summary>The line between the sidebar and the view.</summary>
    public static void Divider(Ui ui) => ui.Node(Size.Pixels(1), Size.Expand()).Background(Theme.Border);

    /// <summary>Starts a section under a title; build rows inside the returned scope.</summary>
    public static NodeScope Section(Ui ui, string title)
    {
        var section = ui.Node().ExpandWidth().FlowDir(Axis.Y).Gap(8);
        var scope = section.Enter();
        ui.SetFont(SmallFont);
        ui.Text(title).TextColor(Theme.ContrastSoft);
        ui.SetFont(BodyFont);
        return scope;
    }

    /// <summary>A label and a value on one row.</summary>
    public static void Info(Ui ui, string label, string value)
    {
        using var row = ui.Node().ExpandWidth().Enter();
        ui.Text(label).ExpandWidth().TextColor(Theme.ContrastSoft);
        ui.Text(value).TextColor(Theme.Contrast);
    }

    /// <summary>A label above a row of choices in one pill, the selected one filled; returns true when the selection changed.</summary>
    public static bool Segmented(Ui ui, string label, ReadOnlySpan<string> options, ref int selected)
    {
        Label(ui, label);
        var changed = false;

        using var pill = ui.Node().ExpandWidth().Height(ControlHeight).Padding(2).Gap(2).Background(Theme.AppSoft, 6).Enter();
        ui.SetFont(SmallFont);

        for (var i = 0; i < options.Length; i++)
        {
            var active = i == selected;
            var segment = ui.Node().ExpandWidth().ExpandHeight().AlignContent(0.5f);

            if (active)
            {
                segment.Background(Theme.HoverAccent, 4);
            }
            else if (segment.OnHover())
            {
                segment.Background(Theme.Border, 4);
            }

            if (segment.OnClick() && !active)
            {
                selected = i;
                changed = true;
            }

            using var scope = segment.Enter();
            ui.Text(options[i]).TextColor(active ? Theme.Contrast : Theme.ContrastSoft);
        }

        return changed;
    }

    /// <summary>
    /// A label with the current value's text, above a slider snapping to <paramref name="count"/> ticks; returns true
    /// when the value changed.
    /// </summary>
    public static bool Slider(Ui ui, string label, string valueText, ref int value, int count)
    {
        using (ui.Node().ExpandWidth().Enter())
        {
            ui.SetFont(SmallFont);
            ui.Text(label).ExpandWidth().TextColor(Theme.ContrastSoft);
            ui.Text(valueText).TextColor(Theme.Contrast);
        }

        var slider = ui.Node().ExpandWidth().Height(22);
        var steps = Math.Max(1, count - 1);
        var changed = false;

        if (slider.OnDrag(out _) && slider.Rect.Width > 0)
        {
            var inset = ui.Px(SliderInset);
            var t = Math.Clamp((ui.Input.MouseX - slider.Rect.X - inset) / (slider.Rect.Width - (2 * inset)), 0, 1);
            var index = (int)MathF.Round(t * steps);

            if (index != value)
            {
                value = index;
                changed = true;
            }
        }

        var width = slider.Rect.Width > 0 ? slider.Rect.Width / ui.Scale : Width;
        var track = width - (2 * SliderInset);
        slider.FillRect(SliderInset, 9, track, 3, Theme.Border, 1.5f);
        slider.FillRect(SliderInset, 9, track * value / steps, 3, Theme.HoverAccent, 1.5f);

        for (var i = 0; i <= steps; i++)
        {
            slider.FillRect(SliderInset + (track * i / steps), 16, 1, 3, Theme.ContrastSoft);
        }

        var thumbX = SliderInset + (track * value / steps);
        slider.FillRect(thumbX - 4, 3, 8, 15, Theme.Accent, 3);
        return changed;
    }

    private static void Label(Ui ui, string text)
    {
        ui.SetFont(SmallFont);
        ui.Text(text).TextColor(Theme.ContrastSoft);
    }
}
