using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FastUi;

/// <summary>
/// Source 2 Viewer's update check, on request from the About page: the latest stable release and dev build from the
/// update manifest. It does not download them, since they are Source 2 Viewer builds.
/// </summary>
internal static partial class UpdateCheck
{
    private const string ManifestUrl = "https://update.s2v.app/v1/latest.json";

    /// <summary>What the last check found, or null before the first one finished.</summary>
    public static volatile Result? Last;

    public static volatile bool Checking;

    /// <summary>The latest builds, or the error that stopped the check.</summary>
    public sealed record Result(string Text, string? ReleaseNotesUrl);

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
            Last = Fetch();
            Checking = false;
            wake();
        })
        {
            IsBackground = true,
            Name = "UpdateCheck",
        };
        thread.Start();
    }

    private static Result Fetch()
    {
        try
        {
            using var client = new HttpClient();
            client.DefaultRequestHeaders.Add("User-Agent", "FastUiViewer (+https://s2v.app/)");
            using var stream = client.GetStreamAsync(new Uri(ManifestUrl)).GetAwaiter().GetResult();
            var manifest = JsonSerializer.Deserialize(stream, ManifestContext.Default.Manifest);

            var stable = manifest?.Stable?.Version ?? "unknown";
            var dev = manifest?.Dev?.BuildNumber ?? 0;
            var text = string.Create(CultureInfo.InvariantCulture, $"Latest release: {stable}, latest dev build: {dev}");
            return new Result(text, manifest?.Stable?.ReleaseNotesUrl);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException)
        {
            return new Result("Update check failed: " + e.Message, null);
        }
    }
}
