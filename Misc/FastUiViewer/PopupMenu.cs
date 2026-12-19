namespace FastUi;

/// <summary>An item of a <see cref="PopupMenu"/>; a null label draws a separator.</summary>
internal readonly record struct MenuItem(string? Label, string? Shortcut = null)
{
    public static MenuItem Separator => new(null);
}

/// <summary>
/// A menu over everything at a window position, as opened by a menu button or a right click. It closes when an
/// item is picked, on a press outside it, or on Escape.
/// </summary>
internal sealed class PopupMenu
{
    private const float ItemHeight = 26;
    private const float MinWidth = 200;

    private Vector2 Position;

    // The press that opened the menu must not also close it
    private bool JustOpened;

    public bool IsOpen { get; private set; }

    /// <summary>Opens the menu with its top left corner at a window position in framebuffer pixels.</summary>
    public void Open(Vector2 position)
    {
        Position = position;
        IsOpen = true;
        JustOpened = true;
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
            return -1;
        }

        var menu = ui.Overlay(Position).Width(MeasureWidth(ui, items)).FlowDir(Axis.Y).Padding(4)
            .Background(Theme.AppMiddle, 6).Border(Theme.Border, 1, 6).Shadow(0x80000000, 14, 6, 4);
        var picked = -1;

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

                if (row.OnHover())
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

        var input = ui.Input;

        if (JustOpened)
        {
            JustOpened = false;
            return picked;
        }

        var outside = input.MousePressed && !menu.Rect.Contains(input.MouseX, input.MouseY) && !ignore.Contains(input.MouseX, input.MouseY);

        if (picked >= 0 || outside || input.Keys.Contains(UiKey.Escape) || input.RightPressed && !menu.Rect.Contains(input.MouseX, input.MouseY))
        {
            IsOpen = false;
        }

        return picked;
    }
}
