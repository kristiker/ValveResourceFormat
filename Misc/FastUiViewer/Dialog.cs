namespace FastUi;

/// <summary>A modal window drawn over the app, as Source 2 Viewer opens its forms: a dimmed backdrop and a titled panel.</summary>
internal static class Dialog
{
    private const float TitleHeight = 32;

    /// <summary>
    /// Builds the backdrop and the panel of <paramref name="width"/> logical pixels, and enters its body. Returns false
    /// when the close button or Escape asked to close it; the body is still built that frame.
    /// </summary>
    public static bool Begin(Ui ui, string title, float width, out DialogScope body)
    {
        var closed = ui.Input.Take(UiKey.Escape);

        // The backdrop takes the clicks meant for the app below
        var backdrop = ui.Overlay(Vector2.Zero).Width(ui.WindowWidth / ui.Scale).Height(ui.WindowHeight / ui.Scale)
            .AlignContent(0.5f).Background(0x80000000);
        backdrop.OnPress();
        backdrop.Enter();

        var panel = ui.Node().Width(width).FlowDir(Axis.Y).Background(Theme.AppMiddle, 6).Border(Theme.Border, 1, 6)
            .Shadow(0x80000000, 14, 6, 4).TrapFocus();
        panel.Enter();

        using (ui.Node().ExpandWidth().Height(TitleHeight).PaddingLeft(12).AlignContentY(0.5f).Enter())
        {
            ui.SetFont(Sidebar.BodyFont);
            ui.Text(title).ExpandWidth().TextColor(Theme.Contrast);

            var close = ui.Node(TitleHeight + 8, TitleHeight).Image(Sidebar.Icons.Get("CaptionClose", (int)ui.Px(10)), Theme.Contrast);

            if (close.OnHover())
            {
                close.Background(Theme.ControlBoxHighlight, 6);
            }

            closed |= close.OnClick();
        }

        ui.Node().ExpandWidth().FlowDir(Axis.Y).Padding(16).PaddingTop(8).Gap(12).Enter();
        body = new DialogScope(ui);
        return !closed;
    }
}

/// <summary>Leaves the body, panel and backdrop of a <see cref="Dialog"/>.</summary>
internal readonly struct DialogScope(Ui ui) : IDisposable
{
    public void Dispose()
    {
        ui.Exit();
        ui.Exit();
        ui.Exit();
    }
}
