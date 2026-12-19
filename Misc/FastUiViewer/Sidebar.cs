namespace FastUi;

/// <summary>Controls for the sidebar on the right of a viewer, laid out like Source 2 Viewer's: titled groups of labelled rows.</summary>
internal static class Sidebar
{
    private const float Width = 240;

    /// <summary>Starts the sidebar column; build groups inside the returned scope.</summary>
    public static NodeScope Begin(Ui ui)
        => ui.Node().Width(Width).ExpandHeight().FlowDir(Axis.Y).Padding(10).Gap(12).ScrollY().Background(Theme.AppMiddle).Enter();

    /// <summary>The line between the sidebar and the view.</summary>
    public static void Divider(Ui ui) => ui.Node(Size.Pixels(1), Size.Expand()).Background(Theme.Border);

    /// <summary>Starts a bordered group with a title above it; build rows inside the returned scope.</summary>
    public static NodeScope Group(Ui ui, string title)
    {
        ui.Text(title).TextColor(Theme.ContrastSoft).MarginBottom(-6);
        var group = ui.Node().ExpandWidth().FlowDir(Axis.Y).Padding(8).Gap(8).Border(Theme.Border, 1, 4);
        return group.Enter();
    }

    /// <summary>A label and a value on one row.</summary>
    public static void Info(Ui ui, string label, string value)
    {
        using var row = ui.Node().ExpandWidth().Enter();
        ui.Text(label).ExpandWidth().TextColor(Theme.ContrastSoft);
        ui.Text(value);
    }

    /// <summary>A label above a row of buttons, one of which is selected; returns true when the selection changed.</summary>
    public static bool Segmented(Ui ui, string label, ReadOnlySpan<string> options, ref int selected)
    {
        ui.Text(label).TextColor(Theme.ContrastSoft);
        var changed = false;

        using var row = ui.Node().ExpandWidth().Height(24).Gap(2).Enter();

        for (var i = 0; i < options.Length; i++)
        {
            var active = i == selected;
            var button = ui.Node().ExpandWidth().Height(24).AlignContent(0.5f);

            if (active)
            {
                button.Background(Theme.HoverAccent, 3);
            }
            else if (button.OnHover())
            {
                button.Background(Theme.AppSoft, 3);
            }
            else
            {
                button.Border(Theme.Border, 1, 3);
            }

            if (button.OnClick() && !active)
            {
                selected = i;
                changed = true;
            }

            using var scope = button.Enter();
            ui.Text(options[i]).TextColor(active ? Theme.Contrast : Theme.ContrastSoft);
        }

        return changed;
    }

    /// <summary>A label with a value between minus and plus buttons; returns true when the value changed.</summary>
    public static bool Stepper(Ui ui, string label, string valueText, ref int value, int min, int max)
    {
        using var row = ui.Node().ExpandWidth().Height(24).Gap(4).AlignContentY(0.5f).Enter();
        ui.Text(label).ExpandWidth().TextColor(Theme.ContrastSoft);

        var changed = StepButton(ui, "-", value > min);

        if (changed)
        {
            value--;
        }

        ui.Text(valueText).Width(28).TextAlign(0.5f);

        if (StepButton(ui, "+", value < max))
        {
            value++;
            changed = true;
        }

        return changed;
    }

    private static bool StepButton(Ui ui, string text, bool enabled)
    {
        var button = ui.Node(24, 24).AlignContent(0.5f).Border(Theme.Border, 1, 3);

        if (enabled && button.OnHover())
        {
            button.Background(Theme.HoverAccent, 3);
        }

        var clicked = enabled && button.OnClick();

        using var scope = button.Enter();
        ui.Text(text).TextColor(enabled ? Theme.Contrast : Theme.Disabled);
        return clicked;
    }
}
