using System.Diagnostics;
using System.Reflection;

namespace FastUi;

/// <summary>Source 2 Viewer's About page: version, links and the license notice.</summary>
internal static class AboutView
{
    public const string DiscordUrl = "https://discord.gg/s9QQ7Wg7r4";
    public const string WebsiteUrl = "https://s2v.app/";

    private static readonly (string Label, string Url)[] Links =
    [
        ("Website", "https://s2v.app/"),
        ("GitHub", "https://github.com/ValveResourceFormat/ValveResourceFormat"),
        ("Discord", DiscordUrl),
    ];

    public static readonly string Version = typeof(ValveResourceFormat.Resource).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    /// <summary>The version with the commit hash cut to seven characters, for the status bar.</summary>
    public static readonly string ShortVersion = CreateShortVersion();

    private static string CreateShortVersion()
    {
        var plus = Version.IndexOf('+', StringComparison.Ordinal);

        if (plus < 0 || Version.Length - plus <= 8)
        {
            return "v" + Version;
        }

        return "v" + Version[..(plus + 8)];
    }

    /// <summary>The third-party license notices shipped with the app.</summary>
    public static string ReadLicenses()
    {
        using var stream = typeof(AboutView).Assembly.GetManifestResourceStream("THIRD_PARTY_NOTICES.txt")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>Builds the page; returns true when Licenses was clicked. <paramref name="wake"/> is called when an update check finishes.</summary>
    public static bool Build(Ui ui, Action wake)
    {
        var licenses = false;

        using var pane = ui.Node().Expand().FlowDir(Axis.Y).AlignContent(0.5f).Gap(10).Enter();
        ui.DrawBackground(Theme.AppSoft);

        ui.Node(96, 96).Image(Sidebar.Icons.Get("Logo", (int)ui.Px(96)));
        ui.Text("Source 2 Viewer").TextColor(Theme.Contrast);
        ui.SetFont(Sidebar.SmallFont);
        ui.Text("Version " + Version).TextColor(Theme.ContrastSoft);

        using (ui.Node().Width(360).Gap(6).MarginTop(8).Enter())
        {
            foreach (var (label, url) in Links)
            {
                if (Sidebar.Button(ui, label))
                {
                    OpenUrl(url);
                }
            }
        }

        using (ui.Node().Width(360).Gap(6).Enter())
        {
            if (Sidebar.Button(ui, "Copy version"))
            {
                ui.Window.SetClipboard(Version);
            }

            licenses = Sidebar.Button(ui, "Licenses");
        }

        using (ui.Node().Width(360).FlowDir(Axis.Y).Gap(6).AlignContentX(0.5f).Enter())
        {
            if (UpdateCheck.Checking)
            {
                ui.Text("Checking for updates\u2026").TextColor(Theme.ContrastSoft);
            }
            else if (Sidebar.Button(ui, "Check for updates"))
            {
                UpdateCheck.Start(wake);
            }

            if (UpdateCheck.Status.Length > 0)
            {
                ui.Text(UpdateCheck.Status).TextColor(Theme.ContrastSoft);
            }

            if (UpdateCheck.Newer is { } build)
            {
                if (Sidebar.Button(ui, "Download from s2v.app"))
                {
                    OpenUrl(build.Url);
                }
            }
            else if (UpdateCheck.ReleaseNotesUrl is { } notes && Sidebar.Button(ui, "View release notes"))
            {
                OpenUrl(notes);
            }
        }

        ui.SetFont(Sidebar.SmallFont);
        ui.Text("This is open-source software under the MIT license.").MarginTop(12).TextColor(Theme.ContrastSoft);
        ui.Text("This project is not affiliated with Valve Corporation.").TextColor(Theme.ContrastSoft);
        ui.Text("Source is a trademark and/or registered trademark of Valve Corporation.").TextColor(Theme.ContrastSoft);

        return licenses;
    }

    public static void OpenUrl(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
}
