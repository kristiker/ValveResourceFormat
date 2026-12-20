namespace FastUi;

/// <summary>An item of a <see cref="PopupMenu"/>; a null label draws a separator.</summary>
internal readonly record struct MenuItem(string? Label, string? Shortcut = null)
{
    public static MenuItem Separator => new(null);
}

/// <summary>
/// A menu over everything at a window position, as opened by a menu button or a right click. It takes the keyboard
/// focus while open: the arrows, Home and End move the highlight, Enter or Space picks the highlighted item, and
/// Escape or Tab closes it and gives the focus back. It also closes when an item is clicked or on a press outside it.
/// </summary>
internal sealed class PopupMenu
{
    private const float ItemHeight = 26;
    private const float MinWidth = 200;

    private Vector2 Position;

    // The press that opened the menu must not also close it
    private bool JustOpened;

    /// <summary>Index of the highlighted item, -1 for none.</summary>
    private int Highlighted;

    /// <summary>Whether the menu took the keyboard focus, and the node that had it before, which gets it back on close.</summary>
    private bool HasFocus;
    private ulong ReturnFocus;

    /// <summary>Cursor position on the last build, so only a moving cursor takes the highlight from the keys.</summary>
    private Vector2 LastMouse;

    public bool IsOpen { get; private set; }

    /// <summary>Opens the menu with its top left corner at a window position in framebuffer pixels.</summary>
    /// <param name="highlightFirst">Whether to highlight the first item, as when opened from the keyboard.</param>
    public void Open(Vector2 position, bool highlightFirst = false)
    {
        Position = position;
        IsOpen = true;
        JustOpened = true;
        HasFocus = false;
        Highlighted = highlightFirst ? 0 : -1;
        LastMouse = new Vector2(float.NaN);
    }

    public void Close() => IsOpen = false;

    private static float MeasureWidth(Ui ui, ReadOnlySpan<MenuItem> items)
    {
        // Row padding, label to shortcut gap and menu padding, in logical pixels
        const float Chrome = 20 + 24 + 8;

        var widest = 0f;

        foreach (var item in items)
        {
            if (item.Label == null)
            {
                continue;
            }

            var width = Sidebar.BodyFont.Measure(item.Label);

            if (item.Shortcut != null)
            {
                width += Sidebar.BodyFont.Measure(item.Shortcut);
            }

            widest = Math.Max(widest, width);
        }

        return Math.Max(MinWidth, (widest / ui.Scale) + Chrome);
    }

    /// <summary>Builds the open menu; returns the index of the picked item, or -1.</summary>
    /// <param name="ignore">A rect whose press does not close the menu, such as the button that toggles it.</param>
    public int Build(Ui ui, ReadOnlySpan<MenuItem> items, RectI ignore = default)
    {
        if (!IsOpen)
        {
            HasFocus = false;
            return -1;
        }

        var input = ui.Input;
        var mouse = new Vector2(input.MouseX, input.MouseY);
        var mouseMoved = mouse != LastMouse;
        LastMouse = mouse;

        // Opened from the keyboard, the cursor stays where it was and must not take the highlight
        if (JustOpened && Highlighted >= 0)
        {
            mouseMoved = false;
            Highlighted = NextItem(items, -1, 1);
        }

        var menu = ui.Overlay(Position).Width(MeasureWidth(ui, items)).FlowDir(Axis.Y).Padding(4)
            .Background(Theme.AppMiddle, 6).Border(Theme.Border, 1, 6).Shadow(0x80000000, 14, 6, 4);
        var focused = menu.Focusable(FocusKind.Keys);
        var picked = -1;
        var closed = false;

        // Take the focus a frame after opening, once the press that opened the menu has moved it
        if (!JustOpened && !HasFocus)
        {
            HasFocus = true;
            ReturnFocus = ui.FocusedKey;
            ui.FocusedKey = menu.Box.Key;
        }
        else if (focused)
        {
            picked = HandleKeys(input, items, ref closed);
        }

        using (menu.Enter())
        {
            ui.SetFont(Sidebar.BodyFont);

            for (var i = 0; i < items.Length; i++)
            {
                using var id = ui.PushId(i);
                var item = items[i];

                if (item.Label == null)
                {
                    ui.Node(Size.Expand(), 1).MarginTop(4).MarginBottom(4).Background(Theme.Border);
                    continue;
                }

                var row = ui.Node().ExpandWidth().Height(ItemHeight).PaddingX(10).Gap(24).AlignContentY(0.5f);

                if (row.OnHover() && mouseMoved)
                {
                    Highlighted = i;
                }

                if (i == Highlighted)
                {
                    row.Background(Theme.HoverAccent, 4);
                }

                if (row.OnClick())
                {
                    picked = i;
                }

                using var scope = row.Enter();
                ui.Text(item.Label).ExpandWidth().TextColor(Theme.Contrast);

                if (item.Shortcut != null)
                {
                    ui.Text(item.Shortcut).TextColor(Theme.ContrastSoft);
                }
            }
        }

        if (JustOpened)
        {
            JustOpened = false;
            return picked;
        }

        var outside = input.MousePressed && !menu.Rect.Contains(input.MouseX, input.MouseY) && !ignore.Contains(input.MouseX, input.MouseY);

        if (picked >= 0 || closed || outside || input.RightPressed && !menu.Rect.Contains(input.MouseX, input.MouseY))
        {
            IsOpen = false;

            // A press elsewhere moves the focus to what it pressed after this
            if (ui.FocusedKey == menu.Box.Key)
            {
                ui.FocusedKey = ReturnFocus;
            }
        }

        return picked;
    }

    /// <summary>Applies the keys of the focused menu; returns the item Enter or Space picked, or -1.</summary>
    private int HandleKeys(InputState input, ReadOnlySpan<MenuItem> items, ref bool closed)
    {
        var picked = -1;

        foreach (var key in input.Keys)
        {
            switch (key)
            {
                case UiKey.Up when Highlighted < 0:
                case UiKey.End:
                    Highlighted = NextItem(items, items.Length, -1);
                    break;
                case UiKey.Up:
                    Highlighted = NextItem(items, Highlighted, -1);
                    break;
                case UiKey.Down:
                    Highlighted = NextItem(items, Highlighted, 1);
                    break;
                case UiKey.Home:
                    Highlighted = NextItem(items, -1, 1);
                    break;
                case UiKey.Enter or UiKey.Space when Highlighted >= 0:
                    picked = Highlighted;
                    break;
                case UiKey.Escape or UiKey.Tab:
                    closed = true;
                    break;
            }
        }

        // Keys the menu used must not also reach the focus order or the views
        input.Take(UiKey.Escape);
        input.Take(UiKey.Tab);
        input.Take(UiKey.Enter);
        input.Take(UiKey.Space);
        return picked;
    }

    /// <summary>Next item from <paramref name="from"/> in the direction of <paramref name="step"/> that is not a separator, wrapping around.</summary>
    private static int NextItem(ReadOnlySpan<MenuItem> items, int from, int step)
    {
        for (var i = 1; i <= items.Length; i++)
        {
            var index = (((from + (step * i)) % items.Length) + items.Length) % items.Length;

            if (items[index].Label != null)
            {
                return index;
            }
        }

        return -1;
    }
}
