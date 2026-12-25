#if DEBUG
using FastUi.Automation;
#endif

namespace FastUi;

/// <summary>Controls for the sidebar of a viewer: titled sections of small labels, pill segmented choices and tick sliders.</summary>
internal static class Sidebar
{
    public const float Width = 240;
    public const float ControlHeight = 24;
    private const float SliderInset = 6;

    /// <summary>Parts of a continuous slider's range that an arrow key or wheel notch, and Page Up or Page Down, move it.</summary>
    private const float SliderLineStep = 0.05f;
    private const float SliderPageStep = 0.25f;

    /// <summary>Wheel notches over a focused control not yet taken as a step, as touchpads scroll by fractions.</summary>
    private static float WheelRemainder;

    /// <summary>Selection of the open dropdown list when it opened, which Escape puts back.</summary>
    private static int SelectionAtOpen;

    /// <summary>Fonts for captions and labels, and for values, set once at startup.</summary>
    public static Font SmallFont { get; set; } = null!;
    public static Font BodyFont { get; set; } = null!;

    public static IconSet Icons { get; set; } = null!;

    /// <summary>Starts the sidebar column; build an optional <see cref="FileHeader"/> and then <see cref="BeginControls"/> inside it.</summary>
    public static NodeScope Begin(Ui ui, float width = Width)
        => ui.Node().Width(width).ExpandHeight().FlowDir(Axis.Y).Background(Theme.AppMiddle).Enter();

    /// <summary>Starts the scrolling list of sections under the header.</summary>
    public static NodeScope BeginControls(Ui ui)
        => ui.Node().ExpandWidth().ExpandHeight().FlowDir(Axis.Y).Padding(10, 8).Gap(12).ScrollY().Enter();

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
    /// <param name="background">Colour behind the section, which the title cuts the border with; the sidebar's when null.</param>
    public static NodeScope Section(Ui ui, string title, uint? background = null)
    {
        // A rounded box with the title set into its top border, as group boxes are drawn in Source 2 Viewer
        // The border colour is close to the lighter page background, so boxes on pages get a stronger one
        var border = background == null ? Theme.Border : Rgba.WithAlpha(Theme.ContrastSoft, 0.4f);
        var section = ui.Node().ExpandWidth().FlowDir(Axis.Y).Gap(4).Padding(8, 6).PaddingTop(14).Border(border, 1, 6);
        var scope = section.Enter();
#if DEBUG
        ControlProbe.EnterSection(title);
#endif
        ui.SetFont(SmallFont);
        ui.Text(title).Absolute(left: 8, top: -9).PaddingX(4).Background(background ?? Theme.AppMiddle).TextColor(Theme.Contrast);
        return scope;
    }

    /// <summary>A label and a read-only value on one row, the value where a control would be.</summary>
    public static void Info(Ui ui, string label, string value)
    {
        using var row = LabeledRow(ui, label);

        using var box = ui.Node().ExpandWidth().AlignContentY(0.5f).Clip().Enter();
        ui.Text(value).TextColor(Theme.Contrast);
#if DEBUG
        // A read-only row names no control
        ControlProbe.LabelRow(null);
#endif
    }

    /// <summary>
    /// Starts a line with <paramref name="label"/> on the left at its own width; the control built in the returned
    /// scope fills the rest of the line.
    /// </summary>
    /// <remarks>
    /// With <paramref name="labelColumn"/> the label is right aligned in a column of that width and cut with an
    /// ellipsis, so the controls of consecutive rows line up.
    /// </remarks>
    public static NodeScope LabeledRow(Ui ui, string label, bool enabled = true, Size? labelColumn = null)
    {
        var row = ui.Node().ExpandWidth().Height(ControlHeight).Gap(8).AlignContentY(0.5f).Enter();
        ui.SetFont(SmallFont);
#if DEBUG
        ControlProbe.LabelRow(label);
#endif

        var text = ui.Text(label).TextColor(enabled ? Theme.ContrastSoft : Theme.Disabled);

        if (labelColumn is { } width)
        {
            text.Width(width).TextAlign(1);
        }

        return row;
    }

    /// <summary>Label column of rows whose controls line up, such as material parameters.</summary>
    public static readonly Size AlignedLabelColumn = Size.Percent(42);

    /// <summary>A heading inside a section, over the rows and groups under it.</summary>
    public static void Heading(Ui ui, string text)
    {
        ui.SetFont(SmallFont);

        using var heading = ui.Node().ExpandWidth().FlowDir(Axis.Y).PaddingTop(8).Gap(2).Enter();
        ui.Text(text).TextColor(Theme.Contrast);
        ui.Node().ExpandWidth().Height(1).Background(Theme.Border);
    }

    /// <summary>A label grouping the rows under it, nested below a <see cref="Heading"/>.</summary>
    public static void Subheading(Ui ui, string text)
    {
        ui.SetFont(SmallFont);
        ui.Text(text).PaddingTop(4).PaddingLeft(8).TextColor(Theme.Contrast);
    }

    /// <summary>
    /// A label beside a row of choices in one pill, the selected one filled, which the arrow keys step through while
    /// focused; returns true when the selection changed.
    /// </summary>
    public static bool Segmented(Ui ui, string label, ReadOnlySpan<string> options, ref int selected)
    {
        using var row = LabeledRow(ui, label);
        var pill = ui.Node().ExpandWidth().Height(ControlHeight).Padding(2).Gap(2).Background(Theme.AppSoft, 6);
        var focused = pill.Focusable(FocusKind.Keys);
        var changed = focused && StepByKeys(ui, options.Length, ref selected);
        changed |= StepByWheel(ui, pill, focused, options.Length, ref selected);
#if DEBUG
        if (ControlProbe.IsActive)
        {
            ControlProbe.Choice(label, options, ref selected, ref changed);
        }
#endif

        using var scope = pill.Enter();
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

            using var content = segment.Enter();
            ui.Text(options[i]).TextColor(active ? Theme.Contrast : Theme.ContrastSoft);
        }

        return changed;
    }

    /// <summary>Steps <paramref name="selected"/> among <paramref name="count"/> choices with the arrow keys, Home and End; returns true when it changed.</summary>
    private static bool StepByKeys(Ui ui, int count, ref int selected)
    {
        var index = selected;

        foreach (var key in ui.Input.Keys)
        {
            index = key switch
            {
                UiKey.Left or UiKey.Up => index - 1,
                UiKey.Right or UiKey.Down => index + 1,
                UiKey.Home => 0,
                UiKey.End => count - 1,
                _ => index,
            };
        }

        index = Math.Clamp(index, 0, count - 1);

        if (index == selected)
        {
            return false;
        }

        selected = index;
        return true;
    }

    /// <summary>
    /// Steps <paramref name="selected"/> among <paramref name="count"/> choices by the wheel notches over a focused
    /// control; returns true when it changed.
    /// </summary>
    private static bool StepByWheel(Ui ui, Node control, bool focused, int count, ref int selected)
    {
        var index = Math.Clamp(selected + TakeWheelSteps(ui, control, focused), 0, count - 1);

        if (index == selected)
        {
            return false;
        }

        selected = index;
        return true;
    }

    /// <summary>
    /// Whole wheel notches over a focused control, positive downwards, taken from the scroll box under it. An
    /// unfocused control leaves the wheel to scroll, so scrolling a sidebar never changes a value by accident.
    /// </summary>
    private static int TakeWheelSteps(Ui ui, Node control, bool focused)
    {
        var input = ui.Input;

        if (!focused || input.WheelY == 0 || !control.Rect.Contains(input.MouseX, input.MouseY))
        {
            return 0;
        }

        WheelRemainder -= input.WheelY;
        input.WheelY = 0;
        var steps = (int)WheelRemainder;
        WheelRemainder -= steps;
        return steps;
    }

    /// <summary>
    /// A label beside a box showing the selected option, which opens the options in a list over the view; returns true
    /// when the selection changed. The caller keeps <paramref name="open"/> between frames.
    /// </summary>
    public static bool Dropdown(Ui ui, string label, ReadOnlySpan<string> options, ref int selected, ref bool open, bool enabled = true, Size? labelColumn = null)
    {
        using var row = LabeledRow(ui, label, labelColumn: labelColumn);

        if (enabled)
        {
            return DropdownField(ui, options, default, ref selected, ref open, Size.Expand());
        }

        open = false;
        ui.SetFont(SmallFont);

        using (ui.Node().ExpandWidth().Height(ControlHeight).PaddingX(8).AlignContentY(0.5f).Background(Theme.AppSoft, 4).Border(Theme.Border, 1, 4).Enter())
        {
            ui.Text(options[selected]).ExpandWidth().TextColor(Theme.ContrastSoft);
            ui.Node(10, 10).Image(Icons.Get("ChevronDown", (int)ui.Px(10)), Theme.Disabled);
        }

        return false;
    }

    /// <summary>
    /// A box showing the selected option that opens the options in a list over everything, scrolling when long;
    /// options flagged in <paramref name="headers"/> are captions that cannot be picked. While focused, the arrow keys,
    /// Home, End and typed characters change the selection, Enter, Space, F4 and Alt+Down open or close the list, and Escape
    /// cancels it.
    /// </summary>
    public static bool DropdownField(Ui ui, ReadOnlySpan<string> options, ReadOnlySpan<bool> headers, ref int selected, ref bool open, Size width, float height = ControlHeight)
    {
        const float MaxListHeight = 420;

        ui.SetFont(SmallFont);

        var field = ui.Node().Width(width).Height(height).PaddingX(8).AlignContentY(0.5f).Background(Theme.AppSoft, 4);
        field.Border(open ? Theme.Accent : Theme.Border, 1, 4);
        var focused = field.Focusable(FocusKind.Keys);
        var changed = focused && HandleDropdownKeys(ui, options, headers, ref selected, ref open);

        if (!open)
        {
            changed |= StepDropdownByWheel(ui, field, focused, options.Length, headers, ref selected);
        }
#if DEBUG
        if (ControlProbe.IsActive)
        {
            ControlProbe.Choice(null, options, ref selected, ref changed);
        }
#endif

        if (field.OnClick())
        {
            open = !open;
            SelectionAtOpen = selected;
        }

        using (field.Enter())
        {
            ui.Text(options.Length > 0 ? options[selected] : string.Empty).ExpandWidth().TextColor(Theme.Contrast);
            ui.Node(10, 10).Image(Icons.Get("ChevronDown", (int)ui.Px(10)), Theme.ContrastSoft);
        }

        if (!open || field.Rect.Width == 0)
        {
            return changed;
        }

        var rect = field.Rect;
        var listHeight = MathF.Min(MaxListHeight, (options.Length * ControlHeight) + 6);
        var top = rect.Bottom + ui.Px(2);

        // Open upwards when the list would run past the bottom of the window
        if (top + ui.Px(listHeight) > ui.WindowHeight)
        {
            top = Math.Max(0, rect.Y - ui.Px(2) - ui.Px(listHeight));
        }

        var list = ui.Overlay(new Vector2(rect.X, top)).Width(Math.Max(rect.Width / ui.Scale, 160)).Height(listHeight).FlowDir(Axis.Y).Padding(3)
            .ScrollY().Clip().Background(Theme.AppMiddle, 4).Border(Theme.Border, 1, 4).Shadow(0x80000000, 12, 4, 4);

        if (changed)
        {
            list.ScrollIntoView(ui.Px(3 + (selected * ControlHeight)), ui.Px(ControlHeight));
        }

        using (list.Enter())
        {
            for (var i = 0; i < options.Length; i++)
            {
                using var id = ui.PushId(i);
                var isHeader = i < headers.Length && headers[i];
                var option = ui.Node().ExpandWidth().Height(ControlHeight).PaddingX(6).AlignContentY(0.5f);

                if (isHeader)
                {
                    using var header = option.Enter();
                    ui.SetFont(SmallFont);
                    ui.Text(options[i]).TextColor(Theme.ContrastSoft);
                    continue;
                }

                if (i == selected)
                {
                    option.Background(Theme.HoverAccent, 3);
                }
                else if (option.OnHover())
                {
                    option.Background(Theme.Border, 3);
                }

                if (option.OnClick())
                {
                    changed |= i != selected;
                    selected = i;
                    open = false;

                    // The press on the list moved focus off the field, so give it back for the arrow keys
                    ui.Focus(field);
                }

                using var scope = option.Enter();
                ui.Text(options[i]).TextColor(Theme.Contrast);
            }
        }

        // A press anywhere else dismisses the list, as it does in a native combo box
        if (ui.Input.MousePressed && !list.Rect.Contains(ui.Input.MouseX, ui.Input.MouseY) && !rect.Contains(ui.Input.MouseX, ui.Input.MouseY))
        {
            open = false;
        }

        return changed;
    }

    /// <summary>
    /// Applies the keys of a focused dropdown; returns true when the selection changed. Escape on the open list puts
    /// back the selection it opened with, and a typed character picks the next option starting with it.
    /// </summary>
    private static bool HandleDropdownKeys(Ui ui, ReadOnlySpan<string> options, ReadOnlySpan<bool> headers, ref int selected, ref bool open)
    {
        ui.AcceptText();

        var input = ui.Input;
        var count = options.Length;
        var index = selected;
        var wasOpen = open;
        var cancelled = false;

        foreach (var key in input.Keys)
        {
            switch (key)
            {
                case UiKey.Down when input.Alt:
                case UiKey.Up when input.Alt:
                case UiKey.F4:
                case UiKey.Enter:
                case UiKey.Space:
                    open = !open;
                    break;
                case UiKey.Escape when open:
                    open = false;
                    cancelled = true;
                    break;
                case UiKey.Tab:
                    open = false;
                    break;
                case UiKey.Up:
                    index = PickableOption(headers, count, index, -1);
                    break;
                case UiKey.Down:
                    index = PickableOption(headers, count, index, 1);
                    break;
                case UiKey.Home:
                    index = PickableOption(headers, count, -1, 1);
                    break;
                case UiKey.End:
                    index = PickableOption(headers, count, count, -1);
                    break;
            }
        }

        foreach (var character in input.Typed)
        {
            if (!char.IsWhiteSpace(character))
            {
                index = OptionStartingWith(options, headers, index, character);
            }
        }

        if (cancelled)
        {
            // Escape closed the list, so nothing else should close with it
            input.Take(UiKey.Escape);
            index = SelectionAtOpen;
        }
        else if (open && !wasOpen)
        {
            SelectionAtOpen = index;
        }

        if (index == selected)
        {
            return false;
        }

        selected = index;
        return true;
    }

    /// <summary>First option after <paramref name="from"/> that starts with <paramref name="character"/>, wrapping around, or <paramref name="from"/> when none does.</summary>
    private static int OptionStartingWith(ReadOnlySpan<string> options, ReadOnlySpan<bool> headers, int from, char character)
    {
        for (var step = 1; step <= options.Length; step++)
        {
            var i = (from + step) % options.Length;
            var isHeader = i < headers.Length && headers[i];

            if (!isHeader && options[i].Length > 0 && char.ToUpperInvariant(options[i][0]) == char.ToUpperInvariant(character))
            {
                return i;
            }
        }

        return from;
    }

    /// <summary>Steps a closed dropdown's selection by the wheel notches over it while focused, skipping headers; returns true when it changed.</summary>
    private static bool StepDropdownByWheel(Ui ui, Node field, bool focused, int count, ReadOnlySpan<bool> headers, ref int selected)
    {
        var steps = TakeWheelSteps(ui, field, focused);
        var index = selected;

        for (; steps > 0; steps--)
        {
            index = PickableOption(headers, count, index, 1);
        }

        for (; steps < 0; steps++)
        {
            index = PickableOption(headers, count, index, -1);
        }

        if (index == selected)
        {
            return false;
        }

        selected = index;
        return true;
    }

    /// <summary>Next option from <paramref name="from"/> in the direction of <paramref name="step"/> that is not a header, or <paramref name="from"/> when there is none.</summary>
    private static int PickableOption(ReadOnlySpan<bool> headers, int count, int from, int step)
    {
        for (var i = from + step; i >= 0 && i < count; i += step)
        {
            if (i >= headers.Length || !headers[i])
            {
                return i;
            }
        }

        return from;
    }

    /// <summary>A checkbox with its label to the right, toggled by a click or by Enter or Space while focused; returns true when it was toggled.</summary>
    /// <param name="compact">Whether to draw a smaller row, for long lists such as layer trees.</param>
    public static bool Checkbox(Ui ui, string label, ref bool value, bool enabled = true, bool compact = false)
        => Checkbox(ui, label, ref value, out _, enabled, compact);

    /// <inheritdoc cref="Checkbox(Ui, string, ref bool, bool, bool)"/>
    /// <param name="row">The row node, which takes the focus.</param>
    public static bool Checkbox(Ui ui, string label, ref bool value, out Node row, bool enabled = true, bool compact = false)
    {
        var (rowHeight, boxSize, gap) = compact ? (18, 14, 6) : (20, 16, 8);
        row = ui.Node().ExpandWidth().Height(rowHeight).Gap(gap).AlignContentY(0.5f);
        var changed = enabled && row.OnActivate();

        if (changed)
        {
            value = !value;
        }

#if DEBUG
        if (ControlProbe.IsActive)
        {
            ControlProbe.Checkbox(label, ref value, enabled, ref changed);
        }
#endif

        using var scope = row.Enter();
        var box = ui.Node(boxSize, boxSize).AlignContent(0.5f);

        if (value)
        {
            box.Background(enabled ? Theme.Accent : Theme.Disabled, 3);
            using var check = box.Enter();
            var checkSize = boxSize - 4;
            ui.Node(checkSize, checkSize).Image(Icons.Get("Check", (int)ui.Px(checkSize)), enabled ? Theme.Contrast : Theme.AppMiddle);
        }
        else
        {
            box.Background(Theme.AppSoft, 3).Border(enabled && row.OnHover() ? Theme.ContrastSoft : Theme.Border, 1, 3);
        }

        ui.SetFont(SmallFont);
        ui.Text(label).TextColor(enabled ? Theme.Contrast : Theme.ContrastSoft);
        return changed;
    }

    /// <summary>
    /// A label, a slider snapping to <paramref name="count"/> ticks and the current value's text on one line, which the
    /// arrow keys step while focused; returns true when the value changed.
    /// </summary>
    public static bool Slider(Ui ui, string label, string valueText, ref int value, int count)
    {
        using var row = LabeledRow(ui, label);
        var slider = ui.Node().ExpandWidth().Height(22);
        ValueText(ui, valueText);
        var steps = Math.Max(1, count - 1);
        var focused = slider.Focusable(FocusKind.Keys);
        var changed = focused && StepByKeys(ui, count, ref value);
        changed |= StepByWheel(ui, slider, focused, count, ref value);
#if DEBUG
        if (ControlProbe.IsActive)
        {
            ControlProbe.Ticks(label, valueText, ref value, count, ref changed);
        }
#endif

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

        var width = slider.Rect.Width > 0 ? slider.Rect.Width / ui.Scale : Width / 2;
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

    /// <summary>
    /// A label, a slider over 0 to 1 without ticks and the current value's text on one line; returns true while
    /// dragged, with <paramref name="value"/> following the cursor, or when the keyboard or the wheel moved it.
    /// </summary>
    public static bool SliderContinuous(Ui ui, string label, string valueText, ref float value, bool enabled = true)
    {
        using var row = LabeledRow(ui, label);
        var slider = ui.Node().ExpandWidth().Height(18);
        var dragged = false;
#if DEBUG
        if (ControlProbe.IsActive)
        {
            ControlProbe.Slider(label, valueText, ref value, enabled, ref dragged);
        }
#endif

        dragged |= enabled ? SliderBar(ui, slider, ref value) : DisabledSliderBar(ui, slider);
        ValueText(ui, valueText);
        return dragged;
    }

    /// <summary>The track of a slider that cannot be moved, without a thumb.</summary>
    private static bool DisabledSliderBar(Ui ui, Node slider)
    {
        var width = slider.Rect.Width > 0 ? slider.Rect.Width / ui.Scale : Width / 2;
        slider.FillRect(SliderInset, 8, width - (2 * SliderInset), 3, Theme.Border, 1.5f);
        return false;
    }

    /// <summary>A slider's value at the end of its line, in a fixed width so the track does not move.</summary>
    private static void ValueText(Ui ui, string text)
    {
        ui.SetFont(SmallFont);

        using var box = ui.Node().Width(36).AlignContentX(1).Enter();
        ui.Text(text).TextColor(Theme.Contrast);
    }

    /// <summary>
    /// The track and thumb of a slider over 0 to 1 in <paramref name="slider"/>, which the arrows, Page Up, Page Down,
    /// Home and End step while focused; returns true while dragged or when a key or the wheel moved it.
    /// </summary>
    public static bool SliderBar(Ui ui, Node slider, ref float value)
    {
        var focused = slider.Focusable(FocusKind.Keys);
        var dragged = StepSlider(ui, slider, focused, ref value);
        dragged |= slider.OnDrag(out _) && slider.Rect.Width > 0;

        if (dragged)
        {
            var inset = ui.Px(SliderInset);
            value = Math.Clamp((ui.Input.MouseX - slider.Rect.X - inset) / (slider.Rect.Width - (2 * inset)), 0, 1);
        }

        var width = slider.Rect.Width > 0 ? slider.Rect.Width / ui.Scale : Width / 2;
        var track = width - (2 * SliderInset);
        slider.FillRect(SliderInset, 8, track, 3, Theme.Border, 1.5f);
        slider.FillRect(SliderInset, 8, track * value, 3, Theme.HoverAccent, 1.5f);
        slider.FillRect(SliderInset + (track * value) - 4, 2, 8, 15, Theme.Accent, 3);
        return dragged;
    }

    /// <summary>Moves a continuous slider by the keys and wheel notches it takes while focused; returns true when it moved.</summary>
    private static bool StepSlider(Ui ui, Node slider, bool focused, ref float value)
    {
        var target = value + (TakeWheelSteps(ui, slider, focused) * SliderLineStep);

        if (focused)
        {
            foreach (var key in ui.Input.Keys)
            {
                target = key switch
                {
                    UiKey.Left or UiKey.Up => target - SliderLineStep,
                    UiKey.Right or UiKey.Down => target + SliderLineStep,
                    UiKey.PageUp => target - SliderPageStep,
                    UiKey.PageDown => target + SliderPageStep,
                    UiKey.Home => 0,
                    UiKey.End => 1,
                    _ => target,
                };
            }
        }

        target = Math.Clamp(target, 0, 1);

        if (target == value)
        {
            return false;
        }

        value = target;
        return true;
    }

    /// <summary>
    /// A button filling its row; returns true when clicked, or on Enter or Space while focused. Build several inside
    /// <see cref="ButtonRow"/> to share the row. A disabled button is greyed out and never clicked.
    /// </summary>
    public static bool Button(Ui ui, string text, bool enabled = true)
    {
        // Longer labels get a larger share of the row
        var button = ui.Node().Width(Size.Expand(text.Length + 4)).Height(ControlHeight).PaddingX(4).AlignContent(0.5f).Background(Theme.AppSoft, 4);

        var clicked = false;
#if DEBUG
        if (ControlProbe.IsActive)
        {
            ControlProbe.Button(text, enabled, ref clicked);
        }
#endif

        if (!enabled)
        {
            button.Border(Theme.Border, 1, 4);
            using var disabledScope = button.Enter();
            ui.SetFont(SmallFont);
            ui.Text(text).TextColor(Theme.ContrastSoft);
            return false;
        }

        button.Border(button.OnHover() ? Theme.ContrastSoft : Theme.Border, 1, 4);
        clicked |= button.OnActivate();

        using var scope = button.Enter();
        ui.SetFont(SmallFont);
        ui.Text(text).TextColor(Theme.Contrast);
        return clicked;
    }

    /// <summary>Starts a row of buttons sharing its width, for two or three short labels.</summary>
    public static NodeScope ButtonRow(Ui ui) => ui.Node().ExpandWidth().Gap(6).Enter();

    /// <summary>A text field for a number; returns true when the text changed.</summary>
    /// <summary>A number shown in a field that cannot be edited.</summary>
    public static void ReadOnlyField(Ui ui, string text, Size width)
    {
        ui.SetFont(SmallFont);

        using var field = ui.Node().Width(width).Height(ControlHeight).PaddingX(6).AlignContentY(0.5f).Clip().Border(Theme.Border, 1, 4).Enter();
        ui.Text(text).TextColor(Theme.Disabled);
    }

    /// <summary>A slider track that cannot be dragged.</summary>
    public static void DisabledSlider(Ui ui) => DisabledSliderBar(ui, ui.Node().ExpandWidth().Height(18));

    public static bool NumberField(Ui ui, ref string text, Size width)
    {
        ui.SetFont(SmallFont);
        var field = ui.Node().Width(width).Height(ControlHeight).PaddingX(6).AlignContentY(0.5f).Clip().Background(Theme.AppSoft, 4).Border(Theme.Border, 1, 4);
        return ui.TextField(field, ref text, string.Empty, Theme.Contrast, Theme.ContrastSoft, Theme.Accent, out _);
    }

    public static void Label(Ui ui, string text)
    {
        ui.SetFont(SmallFont);
        ui.Text(text).TextColor(Theme.ContrastSoft);
    }
}
