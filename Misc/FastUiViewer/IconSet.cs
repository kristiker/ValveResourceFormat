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

    private readonly GlyphAtlas Atlas;
    private readonly Dictionary<string, string> Resources = [];
    private readonly Dictionary<string, string> ExtensionAliases = [];
    private readonly Dictionary<string, SKPicture> Pictures = [];
    private readonly Dictionary<(string Name, int Size), AtlasImage> Images = [];
    private readonly Dictionary<(string Name, int Size), AtlasImage> NamedImages = [];
    private readonly Dictionary<(string Name, int Size), AtlasImage> GrayscaleImages = [];
    private readonly Dictionary<AtlasImage, int> EmptyRows = [];
    private readonly Dictionary<(string Extension, int Size), AtlasImage> ExtensionImages = [];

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

    /// <summary>A general icon such as Folder or File.</summary>
    public AtlasImage Get(string name, int size)
    {
        if (!NamedImages.TryGetValue((name, size), out var image))
        {
            image = GetResource(Prefix + name, size);
            NamedImages.Add((name, size), image);
        }

        return image;
    }

    /// <summary>A general icon with its colours reduced to luminance, for disabled controls.</summary>
    public AtlasImage GetGrayscale(string name, int size)
    {
        if (!GrayscaleImages.TryGetValue((name, size), out var image))
        {
            var pixels = SvgRasterizer.Rasterize(GetPicture(Prefix + name), size);
            ToGrayscale(pixels);
            image = Atlas.AddImage(size, size, pixels);
            GrayscaleImages.Add((name, size), image);
        }

        return image;
    }

    /// <summary>Transparent pixel rows under the drawn shape of an icon, to place a label right below it.</summary>
    public int EmptyRowsBelow(AtlasImage image) => EmptyRows.GetValueOrDefault(image);

    private static int CountEmptyRowsBelow(ReadOnlySpan<byte> pixels, int size)
    {
        var rowBytes = size * 4;

        for (var row = size - 1; row >= 0; row--)
        {
            var line = pixels.Slice(row * rowBytes, rowBytes);

            for (var x = 3; x < rowBytes; x += 4)
            {
                if (line[x] != 0)
                {
                    return size - 1 - row;
                }
            }
        }

        return size;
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

    /// <summary>The asset type icon for a file extension, with or without the compiled suffix.</summary>
    public AtlasImage ForExtension(string extension, int size)
    {
        if (!ExtensionImages.TryGetValue((extension, size), out var image))
        {
            image = ResolveExtensionImage(extension, size);
            ExtensionImages.Add((extension, size), image);
        }

        return image;
    }

    private AtlasImage ResolveExtensionImage(string extension, int size)
    {
        if (extension.EndsWith("_c", StringComparison.Ordinal))
        {
            extension = extension[..^2];
        }

        if (ResolveExtension(extension) is { } name)
        {
            return GetResource(AssetTypesPrefix + name, size);
        }

        if (extension.Length > 1 && extension[0] == 'v' && ResolveExtension(extension[1..]) is { } unprefixed)
        {
            return GetResource(AssetTypesPrefix + unprefixed, size);
        }

        return Get("File", size);
    }

    private string? ResolveExtension(string extension)
    {
        var name = ExtensionAliases.GetValueOrDefault(extension, extension);
        return Resources.ContainsKey(AssetTypesPrefix + name) ? name : null;
    }

    private AtlasImage GetResource(string name, int size)
    {
        if (Images.TryGetValue((name, size), out var image))
        {
            return image;
        }

        var pixels = SvgRasterizer.Rasterize(GetPicture(name), size);
        image = Atlas.AddImage(size, size, pixels);
        Images.Add((name, size), image);
        EmptyRows.Add(image, CountEmptyRowsBelow(pixels, size));
        return image;
    }

    private SKPicture GetPicture(string name)
    {
        if (!Pictures.TryGetValue(name, out var picture))
        {
            using var stream = typeof(IconSet).Assembly.GetManifestResourceStream(Resources[name])!;
            picture = SvgRasterizer.Record(stream);
            Pictures.Add(name, picture);
        }

        return picture;
    }
}
