namespace FastUi;

/// <summary>Source 2 Viewer's welcome page, shown on the first start: where to find files and where to get help.</summary>
internal static class WelcomeView
{
    private const string IssuesUrl = "https://github.com/ValveResourceFormat/ValveResourceFormat/issues";

    public static void Build(Ui ui)
    {
        using var pane = ui.Node().Expand().FlowDir(Axis.Y).AlignContent(0.5f).Gap(10).Enter();
        ui.DrawBackground(Theme.AppSoft);

        ui.Node(96, 96).Image(Sidebar.Icons.Get("Logo", (int)ui.Px(96)));
        ui.Text("Source 2 Viewer").TextColor(Theme.Contrast);

        using var column = ui.Node().Width(400).FlowDir(Axis.Y).Gap(18).MarginTop(12).Enter();

        using (Sidebar.Section(ui, "Explorer", Theme.AppSoft))
        {
            ui.Text("Your installed Steam games, recent files and bookmarks").TextColor(Theme.ContrastSoft);
            ui.Text("are in the Explorer. Right-click a file to bookmark it.").TextColor(Theme.ContrastSoft);
        }

        using (Sidebar.Section(ui, "Having Issues?", Theme.AppSoft))
        {
            ui.Text("Ask the community or report a bug.").TextColor(Theme.ContrastSoft);

            using (Sidebar.ButtonRow(ui))
            {
                if (Sidebar.Button(ui, "Join Discord"))
                {
                    AboutView.OpenWithShell(AboutView.DiscordUrl);
                }

                if (Sidebar.Button(ui, "Report on GitHub"))
                {
                    AboutView.OpenWithShell(IssuesUrl);
                }
            }
        }
    }
}
