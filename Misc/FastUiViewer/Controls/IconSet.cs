using SkiaSharp;

namespace FastUi;

/// <summary>
/// The GUI's SVG icons, recorded on first use and rasterized into the atlas once per pixel size.
/// Asset type icons are looked up by extension like the GUI does, with the aliases file and a fallback to File.
/// </summary>
internal sealed class IconSet
{
    private const string Prefix = "Icons/";
    private const string AssetTypesPrefix = "Icons/AssetTypes/";

    /// <summary>Icon whose visual size every balanced icon is scaled to match.</summary>
    private const string BalanceReference = Prefix + "File";

    /// <summary>Weight of ink height against width in the visual size; short wide shapes read smaller than tall ones.</summary>
    private const float HeightBias = 0.6f;

    /// <summary>Raster size used to measure ink bounds, in pixels.</summary>
    private const int MeasureRasterSize = 64;

    private readonly GlyphAtlas Atlas;
    private readonly Dictionary<string, string> Resources = [];
    private readonly Dictionary<string, string> ExtensionAliases = [];
    private readonly Dictionary<string, SKPicture> Pictures = [];
    private readonly Dictionary<string, (float VisualSize, float MaxScale, float BottomInset)> InkMetrics = [];
    private readonly Dictionary<string, string> NamedResources = [];
    private readonly Dictionary<string, string> ExtensionResources = [];
    private readonly Dictionary<(string Resource, int Size, bool Balanced), AtlasImage> Images = [];
    private readonly Dictionary<(string Name, int Size), AtlasImage> GrayscaleImages = [];
    private readonly Dictionary<(int AppId, int Size), AtlasImage?> GameImages = [];

    /// <summary>Whether icons use their light theme variants where the GUI has one.</summary>
    public bool Light { get; private set; }

    /// <summary>Switches to the light or dark variants; icons already in the atlas stay there unused.</summary>
    public void SetLight(bool light)
    {
        if (light == Light)
        {
            return;
        }

        Light = light;
        Images.Clear();
        GrayscaleImages.Clear();
    }

    private string Themed(string resource)
    {
        if (!Light)
        {
            return resource;
        }

        var light = resource + "_light";
        return Resources.ContainsKey(light) ? light : resource;
    }

    public IconSet(GlyphAtlas atlas)
    {
        Atlas = atlas;

        foreach (var resource in typeof(IconSet).Assembly.GetManifestResourceNames())
        {
            var name = resource.Replace('\\', '/');
            if (!name.EndsWith(".svg", StringComparison.Ordinal))
            {
                continue;
            }

            Resources[name[..^".svg".Length]] = resource;
        }

        using var aliases = typeof(IconSet).Assembly.GetManifestResourceStream(AssetTypesPrefix + "aliases.txt")!;
        using var reader = new StreamReader(aliases);

        while (reader.ReadLine() is { } line)
        {
            var space = line.IndexOf(' ', StringComparison.Ordinal);
            ExtensionAliases[line[..space]] = line[(space + 1)..];
        }
    }

    /// <summary>Adds an icon from SVG markup, usable with <see cref="Get"/>.</summary>
    public void Register(string name, string svg)
    {
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(svg));
        Pictures[Prefix + name] = SvgRasterizer.Record(stream);
    }

    /// <summary>
    /// A general icon such as Folder or File. A <paramref name="balanced"/> icon is scaled to the visual size of the
    /// File icon, so icons of different shapes look the same size next to each other; it may spill out of the slot.
    /// </summary>
    public AtlasImage Get(string name, int size, bool balanced = false)
    {
        if (!NamedResources.TryGetValue(name, out var resource))
        {
            resource = Prefix + name;
            NamedResources.Add(name, resource);
        }

        return GetResource(resource, size, balanced);
    }

    /// <summary>The asset type icon for a file extension, with or without the compiled suffix, see <see cref="Get"/>.</summary>
    public AtlasImage ForExtension(string extension, int size, bool balanced = false)
    {
        if (!ExtensionResources.TryGetValue(extension, out var resource))
        {
            resource = ResolveExtension(extension);
            ExtensionResources.Add(extension, resource);
        }

        return GetResource(resource, size, balanced);
    }

    /// <summary>Fraction of the square left empty under the ink of balanced icons, to place labels below them.</summary>
    public float BalancedBottomInset => GetInkMetrics(BalanceReference).BottomInset;

    /// <summary>The icon of an installed Steam game, or null when Steam has none cached.</summary>
    public AtlasImage? GetGame(int appId, int size)
    {
        if (!GameImages.TryGetValue((appId, size), out var image))
        {
            var pixels = GameIcons.Load(appId, size);
            image = pixels != null ? Atlas.AddImage(size, size, pixels) : null;
            GameImages.Add((appId, size), image);
        }

        return image;
    }

    /// <summary>A general icon with its colours reduced to luminance, for disabled controls.</summary>
    public AtlasImage GetGrayscale(string name, int size)
    {
        if (!GrayscaleImages.TryGetValue((name, size), out var image))
        {
            var pixels = SvgRasterizer.Rasterize(GetPicture(Themed(Prefix + name)), size);
            ToGrayscale(pixels);
            image = Atlas.AddImage(size, size, pixels);
            GrayscaleImages.Add((name, size), image);
        }

        return image;
    }

    /// <summary>Replaces each premultiplied colour with its Rec. 709 luminance, which stays within alpha.</summary>
    private static void ToGrayscale(Span<byte> pixels)
    {
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var luminance = (byte)((pixels[i] * 0.2126f) + (pixels[i + 1] * 0.7152f) + (pixels[i + 2] * 0.0722f));
            pixels[i] = luminance;
            pixels[i + 1] = luminance;
            pixels[i + 2] = luminance;
        }
    }

    private string ResolveExtension(string extension)
    {
        if (extension.EndsWith("_c", StringComparison.Ordinal))
        {
            extension = extension[..^2];
        }

        if (FindAssetType(extension) is { } resource)
        {
            return resource;
        }

        if (extension.Length > 1 && extension[0] == 'v' && FindAssetType(extension[1..]) is { } unprefixed)
        {
            return unprefixed;
        }

        return Prefix + "File";
    }

    private string? FindAssetType(string extension)
    {
        var resource = AssetTypesPrefix + ExtensionAliases.GetValueOrDefault(extension, extension);
        return Resources.ContainsKey(resource) ? resource : null;
    }

    private AtlasImage GetResource(string resource, int size, bool balanced)
    {
        if (Images.TryGetValue((resource, size, balanced), out var image))
        {
            return image;
        }

        var themed = Themed(resource);

        var pixelSize = size;

        if (balanced)
        {
            // A thin shape has a small visual size, so cap the scale where its ink box reaches the edge of the square
            var (visualSize, maxScale, _) = GetInkMetrics(resource);
            var scale = MathF.Min(GetInkMetrics(BalanceReference).VisualSize / visualSize, maxScale);
            pixelSize = (int)MathF.Round(size * scale);
        }

        image = Atlas.AddImage(pixelSize, pixelSize, SvgRasterizer.Rasterize(GetPicture(themed), pixelSize));
        Images.Add((resource, size, balanced), image);
        return image;
    }

    /// <summary>
    /// Weighted geometric mean of the ink bounding box width and height in pixels of the measure raster, the
    /// scale at which the larger side of that box fills the square, and the fraction of the square under the box.
    /// </summary>
    private (float VisualSize, float MaxScale, float BottomInset) GetInkMetrics(string resource)
    {
        if (InkMetrics.TryGetValue(resource, out var metrics))
        {
            return metrics;
        }

        var pixels = SvgRasterizer.Rasterize(GetPicture(resource), MeasureRasterSize);
        var minX = MeasureRasterSize;
        var minY = MeasureRasterSize;
        var maxX = -1;
        var maxY = -1;

        for (var y = 0; y < MeasureRasterSize; y++)
        {
            for (var x = 0; x < MeasureRasterSize; x++)
            {
                // Skip faint antialiasing so soft edges do not widen the bounds
                if (pixels[((y * MeasureRasterSize) + x) * 4 + 3] < 16)
                {
                    continue;
                }

                minX = Math.Min(minX, x);
                maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y);
                maxY = Math.Max(maxY, y);
            }
        }

        var width = Math.Max(1, maxX - minX + 1);
        var height = Math.Max(1, maxY - minY + 1);
        var visualSize = MathF.Pow(width, 1 - HeightBias) * MathF.Pow(height, HeightBias);
        var bottomInset = (float)(MeasureRasterSize - 1 - maxY) / MeasureRasterSize;
        metrics = (visualSize, (float)MeasureRasterSize / Math.Max(width, height), bottomInset);
        InkMetrics.Add(resource, metrics);
        return metrics;
    }

    private SKPicture GetPicture(string resource)
    {
        if (!Pictures.TryGetValue(resource, out var picture))
        {
            using var stream = typeof(IconSet).Assembly.GetManifestResourceStream(Resources[resource])!;
            picture = SvgRasterizer.Record(stream);
            Pictures.Add(resource, picture);
        }

        return picture;
    }
}
