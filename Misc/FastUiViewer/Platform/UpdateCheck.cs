using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FastUi;

/// <summary>
/// Source 2 Viewer's update check: the latest stable release and dev build from the update manifest, fetched once a
/// day on startup when enabled, or on request from the About page. The builds are Source 2 Viewer's, so a newer one
/// is offered as its release page rather than installed over this app.
/// </summary>
internal static partial class UpdateCheck
{
    private const string ManifestUrl = "https://update.s2v.app/v1/latest.json";
    private const string ReleasesUrl = "https://s2v.app/release/";
    private const string DevBuildsUrl = "https://s2v.app/";
    private static readonly TimeSpan CheckInterval = TimeSpan.FromDays(1);
    private static readonly TimeSpan FailedCheckRetryDelay = TimeSpan.FromMinutes(30);

    /// <summary>The running build, with the CI run number as the build number and 0 for local builds.</summary>
    private static readonly Version Running = typeof(ValveResourceFormat.Resource).Assembly.GetName().Version ?? new Version();

    /// <summary>Whether this build was not produced by the CI, so there is nothing to compare against.</summary>
    public static bool IsLocalBuild => Running.Build == 0;

    /// <summary>Error of the last check, or null when it succeeded or none ran.</summary>
    public static volatile string? Error;

    /// <summary>Whether a check succeeded since the app started.</summary>
    public static volatile bool CheckedThisSession;

    public static volatile bool Checking;

    /// <summary>Release notes of the latest stable release from the last check.</summary>
    public static volatile string? ReleaseNotesUrl;

    public sealed class Manifest
    {
        [JsonPropertyName("stable")]
        public StableBuild? Stable { get; set; }

        [JsonPropertyName("dev")]
        public DevBuild? Dev { get; set; }
    }

    public sealed class StableBuild
    {
        [JsonPropertyName("version")]
        public string? Version { get; set; }

        [JsonPropertyName("releaseNotesUrl")]
        public string? ReleaseNotesUrl { get; set; }
    }

    public sealed class DevBuild
    {
        [JsonPropertyName("buildNumber")]
        public int BuildNumber { get; set; }
    }

    [JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
    [JsonSerializable(typeof(Manifest))]
    private sealed partial class ManifestContext : JsonSerializerContext;

    /// <summary>A build newer than the running one, and where to get it.</summary>
    public sealed record NewerBuild(bool IsStable, string Text, string Url);

    /// <summary>
    /// The newest build newer than the running one according to the last successful check, preferring a stable
    /// release on the stable channel, or null. Never performs a request.
    /// </summary>
    private static NewerBuild? FindNewerBuild()
    {
        if (IsLocalBuild)
        {
            return null;
        }

        var stableIsNewer = Version.TryParse(AppSettings.LatestStableVersion, out var stable) && stable > new Version(Running.Major, Running.Minor);
        var stableBuild = stableIsNewer ? new NewerBuild(true, AppSettings.LatestStableVersion, ReleaseNotesUrl ?? ReleasesUrl) : null;

        if (AppSettings.UpdateChannel == 0 && stableBuild != null)
        {
            return stableBuild;
        }

        if (AppSettings.LatestDevBuild > Running.Build)
        {
            return new NewerBuild(false, string.Create(CultureInfo.InvariantCulture, $"dev build {AppSettings.LatestDevBuild}"), DevBuildsUrl);
        }

        return stableBuild;
    }

    /// <summary>Whether the selected channel has a newer build, which the status bar offers.</summary>
    public static bool IsUpdateAvailable { get; private set; }

    /// <summary>How the running build compares to the latest ones, for the About page.</summary>
    public static string Status { get; private set; } = string.Empty;

    /// <summary>The newer build found by <see cref="Refresh"/>, or null.</summary>
    public static NewerBuild? Newer { get; private set; }

    /// <summary>Updates <see cref="Status"/> and <see cref="IsUpdateAvailable"/> after a check or a settings change.</summary>
    public static void Refresh()
    {
        var build = FindNewerBuild();
        Newer = build;
        IsUpdateAvailable = AppSettings.CheckForUpdates && build != null && build.IsStable == (AppSettings.UpdateChannel == 0);
        Status = Describe(build);
    }

    /// <summary>Checks on startup when automatic checks are on and the last one is a day old.</summary>
    public static void StartIfDue(Action wake)
    {
        Refresh();

        if (!AppSettings.CheckForUpdates || IsUpdateAvailable)
        {
            return;
        }

        if (DateTime.TryParseExact(AppSettings.UpdateNextCheck, "s", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var nextCheck) && DateTime.UtcNow < nextCheck)
        {
            return;
        }

        Start(wake);
    }

    /// <summary>Fetches the manifest on a thread, calling <paramref name="wake"/> when done.</summary>
    public static void Start(Action wake)
    {
        if (Checking)
        {
            return;
        }

        Checking = true;
        var thread = new Thread(() =>
        {
            Fetch();
            Refresh();
            Checking = false;
            wake();
        })
        {
            IsBackground = true,
            Name = "UpdateCheck",
        };
        thread.Start();
    }

    private static void Fetch()
    {
        var now = DateTime.UtcNow;

        try
        {
            using var client = new HttpClient();
            client.DefaultRequestHeaders.Add("User-Agent", "FastUiViewer (+https://s2v.app/)");
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(ManifestUrl));
            using var response = client.Send(request);
            response.EnsureSuccessStatusCode();
            using var stream = response.Content.ReadAsStream();
            var manifest = JsonSerializer.Deserialize(stream, ManifestContext.Default.Manifest);

            AppSettings.LatestStableVersion = manifest?.Stable?.Version ?? string.Empty;
            AppSettings.LatestDevBuild = manifest?.Dev?.BuildNumber ?? 0;
            ReleaseNotesUrl = manifest?.Stable?.ReleaseNotesUrl;
            AppSettings.UpdateNextCheck = (now + CheckInterval).ToString("s", CultureInfo.InvariantCulture);
            Error = null;
            CheckedThisSession = true;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException)
        {
            // Being offline retries soon, without interrupting anything
            AppSettings.UpdateNextCheck = (now + FailedCheckRetryDelay).ToString("s", CultureInfo.InvariantCulture);
            Error = "Update check failed: " + e.Message;
        }
    }

    private static string Describe(NewerBuild? build)
    {
        if (Error != null)
        {
            return Error;
        }

        if (IsLocalBuild)
        {
            return "This is a local build, there is nothing to compare it to.";
        }

        if (build != null)
        {
            return "A newer version is available: " + build.Text;
        }

        // A release may have come out since the recorded check
        return CheckedThisSession ? "You are using the latest version." : string.Empty;
    }
}
