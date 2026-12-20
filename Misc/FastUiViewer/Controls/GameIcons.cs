using System.Globalization;
using SkiaSharp;
using ValveKeyValue;
using ValveResourceFormat.IO;

namespace FastUi;

/// <summary>Icons of installed Steam games, read from the Steam client's library cache.</summary>
internal static class GameIcons
{
    private static readonly Lazy<string?> LibraryCache = new(static () => GameFolderLocator.SteamPath is { } steam ? Path.Join(steam, "appcache", "librarycache") : null);
    private static readonly Lazy<KVObject?> AssetCache = new(LoadAssetCache);
    private static readonly Lazy<GameFolderLocator.SteamLibraryGameInfo[]> InstalledGames = new(static () => [.. GameFolderLocator.FindAllSteamGames()]);

    private static KVObject? LoadAssetCache()
    {
        if (LibraryCache.Value is not { } folder)
        {
            return null;
        }

        try
        {
            using var stream = File.Open(Path.Join(folder, "assetcache.vdf"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return KVSerializer.Create(KVSerializationFormat.KeyValues1Binary).Deserialize(stream);
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>The Steam game installed in a folder that holds the file, or 0.</summary>
    public static int FindAppId(string path)
    {
        if (!Path.IsPathFullyQualified(path))
        {
            return 0;
        }

        return GameFolderLocator.FindSteamGameContainingPath(path, InstalledGames.Value)?.AppID ?? 0;
    }

    /// <summary>The icon of a game as premultiplied RGBA scaled to a square, or null when Steam has none cached.</summary>
    public static byte[]? Load(int appId, int size)
    {
        var id = appId.ToString(CultureInfo.InvariantCulture);

        // "4f" names the icon among the cached library assets of an app
        if (LibraryCache.Value is not { } folder || AssetCache.Value?["0"]?[id]?["4f"] is not { } fileName)
        {
            return null;
        }

        var path = Path.Join(folder, id, (string)fileName);

        if (!File.Exists(path))
        {
            return null;
        }

        using var source = SKBitmap.Decode(path);

        if (source == null)
        {
            return null;
        }

        using var scaled = source.Resize(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul), new SKSamplingOptions(SKCubicResampler.Mitchell));
        return scaled?.Bytes;
    }
}
