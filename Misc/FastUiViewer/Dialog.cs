namespace FastUi;

/// <summary>A modal native window over the app, as Source 2 Viewer opens its forms.</summary>
internal sealed class Dialog
{
    private AppHost.ChildWindow? Window;

    public bool IsOpen => Window is { IsOpen: true };

    /// <summary>
    /// Opens the window with a client area of <paramref name="width"/> by <paramref name="height"/> logical pixels,
    /// built by <paramref name="build"/> each frame, or brings it to the front when it is open.
    /// </summary>
    public void Open(string title, float width, float height, Action<Ui> build)
    {
        if (IsOpen)
        {
            Window!.Activate();
            return;
        }

        Window = AppHost.OpenWindow(title, width, height, ui => Build(ui, build));
    }

    public void Close() => Window?.Close();

    private void Build(Ui ui, Action<Ui> build)
    {
        ui.SetFont(Sidebar.SmallFont);
        ui.SetTextColor(Theme.Contrast);
        ui.FocusRingColor = Theme.Accent;

        using (ui.Node().Expand().FlowDir(Axis.Y).Padding(13).Gap(10).Enter())
        {
            ui.DrawBackground(Theme.AppMiddle);
            build(ui);
        }

        // A focused text field takes the first Escape to leave the field
        if (ui.Input.Take(UiKey.Escape))
        {
            Close();
        }
    }
}
