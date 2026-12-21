using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;

namespace FastUi;

/// <summary>Source 2 Viewer's About dialog: version, links, update options and the license notice.</summary>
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

    // Client size of Source 2 Viewer's About form
    public const float DialogWidth = 684;
    public const float DialogHeight = 361;
    private const float LabelWidth = 134;

    private static bool ChannelOpen;

    /// <summary>
    /// Builds the About dialog; returns true when Licenses was clicked. <paramref name="wake"/> is called when an
    /// update check finishes.
    /// </summary>
    public static bool Build(Ui ui, Action wake)
    {
        var licenses = false;

        using (ui.Node().ExpandWidth().Gap(6).Enter())
        {
            using (Sidebar.Section(ui, "Source 2 Viewer"))
            {
                ui.Text("This is open-source software under the MIT license.").TextColor(Theme.Contrast);
                ui.Text("This project is not affiliated with Valve Corporation.").TextColor(Theme.Contrast);
                ui.Text("Source is a trademark and/or registered trademark of Valve Corporation.").TextColor(Theme.Contrast);

                using var buttons = ui.Node().ExpandWidth().Height(30).MarginTop(8).Gap(6).Enter();

                foreach (var (label, url) in Links)
                {
                    if (Sidebar.Button(ui, label))
                    {
                        OpenWithShell(url);
                    }
                }

                licenses = Sidebar.Button(ui, "Licenses");
            }

            ui.Node(148, 148).Image(Sidebar.Icons.Get("Logo", (int)ui.Px(148)));
        }

        using (Sidebar.Section(ui, "Version"))
        {
            BuildVersionRow(ui, "Current version:", Version, copy: true);
            BuildVersionRow(ui, "New version:", UpdateCheck.Newer?.Text ?? UpdateCheck.Status, copy: false);

            using (ui.Node().ExpandWidth().Height(30).Gap(6).Enter())
            {
                if (Sidebar.Button(ui, "Download new version", enabled: UpdateCheck.Newer != null))
                {
                    OpenWithShell(UpdateCheck.Newer!.Url);
                }

                if (Sidebar.Button(ui, "View release notes", enabled: UpdateCheck.ReleaseNotesUrl != null))
                {
                    OpenWithShell(UpdateCheck.ReleaseNotesUrl!);
                }
            }

            using (ui.Node().ExpandWidth().Gap(16).AlignContentY(0.5f).Enter())
            {
                using (ui.Node().ExpandWidth().Enter())
                {
                    var check = AppSettings.CheckForUpdates;

                    if (Sidebar.Checkbox(ui, "Automatically check for updates daily", ref check))
                    {
                        AppSettings.CheckForUpdates = check;
                        UpdateCheck.Refresh();
                    }
                }

                using (ui.Node().Width(310).Enter())
                {
                    var channel = AppSettings.UpdateChannel;

                    if (Sidebar.Dropdown(ui, "Update channel:", SettingsView.UpdateChannelNames, ref channel, ref ChannelOpen))
                    {
                        AppSettings.UpdateChannel = channel;
                        UpdateCheck.Refresh();
                    }
                }
            }
        }

        // The form checks for a newer version each time it opens
        if (!UpdateCheck.CheckedThisSession && !UpdateCheck.Checking && !UpdateCheck.IsLocalBuild)
        {
            UpdateCheck.Start(wake);
        }

        return licenses;
    }

    /// <summary>A version line: its label, the version, and Copy version at the end of the current one.</summary>
    private static void BuildVersionRow(Ui ui, string label, string version, bool copy)
    {
        using var row = ui.Node().ExpandWidth().Height(30).AlignContentY(0.5f).Enter();
        ui.Text(label).Width(LabelWidth).TextColor(Theme.Contrast);

        using (ui.Node().ExpandWidth().Clip().Enter())
        {
            ui.SetFont(Sidebar.BodyFont);
            ui.Text(version).TextColor(Theme.Contrast);
        }

        if (!copy)
        {
            return;
        }

        using var button = ui.Node().Width(100).Enter();

        if (Sidebar.Button(ui, "Copy version"))
        {
            ui.Window.SetClipboard(Version);
        }
    }

    /// <summary>Opens a URL, file or folder with the app the system associates with it, logging when none can.</summary>
    public static void OpenWithShell(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
        }
        catch (Win32Exception e)
        {
            // Linux without xdg-open has no shell to open with
            Log.Error(nameof(AboutView), $"Failed to open {target}: {e.Message}");
        }
    }
}
