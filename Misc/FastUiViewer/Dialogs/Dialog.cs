namespace FastUi;

/// <summary>A modal native window over the app, as Source 2 Viewer opens its forms.</summary>
internal sealed class Dialog
{
    /// <summary>Space around the content and between its parts, in logical pixels.</summary>
    public const float Padding = 13;
    public const float Gap = 10;

    private const float TitleBarHeight = 36;
    private const float CloseButtonWidth = 40;

    /// <summary>Not every Linux desktop gives windows a title bar, so dialogs draw their own there.</summary>
    private static bool HasOwnTitleBar => !OperatingSystem.IsWindows();

    private AppHost.ChildWindow? Window;

    public bool IsOpen => Window is { IsOpen: true };

    /// <summary>
    /// Opens the window with a client area of <paramref name="width"/> by <paramref name="height"/> logical pixels,
    /// built by <paramref name="build"/> each frame, or brings it to the front when it is open. <paramref name="closed"/>
    /// runs once it closes.
    /// </summary>
    public void Open(string title, float width, float height, Action<Ui> build, Action? closed = null)
    {
        if (IsOpen)
        {
            Window!.Activate();
            return;
        }

        if (HasOwnTitleBar)
        {
            height += TitleBarHeight;
        }

        Window = AppHost.OpenWindow(title, width, height, ui => Build(ui, title, build), closed, borderless: HasOwnTitleBar);
    }

    public void Close() => Window?.Close();

    private void Build(Ui ui, string title, Action<Ui> build)
    {
        ui.SetFont(Sidebar.SmallFont);
        ui.SetTextColor(Theme.Contrast);
        ui.FocusRingColor = Theme.Accent;
        ui.CurrentNode.FlowDir(Axis.Y);

        if (HasOwnTitleBar)
        {
            BuildTitleBar(ui, title);
        }

        using (ui.Node().Expand().FlowDir(Axis.Y).Padding(Padding).Gap(Gap).Enter())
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

    private void BuildTitleBar(Ui ui, string title)
    {
        var bar = ui.Node().ExpandWidth().Height(TitleBarHeight).AlignContentY(0.5f);
        ui.Window.CanDrag = bar.OnHover() && !ui.HasOverlay;

        using var scope = bar.Enter();
        ui.Text(title).ExpandWidth().MarginLeft(Padding);

        var close = ui.Node(CloseButtonWidth, TitleBarHeight).Image(Sidebar.Icons.Get("CaptionClose", (int)ui.Px(10)), Theme.Contrast);

        if (close.OnHover())
        {
            close.Background(Theme.ControlBoxHighlightClose);
        }

        if (close.OnClick())
        {
            Close();
        }
    }
}
