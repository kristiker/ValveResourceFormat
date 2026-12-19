using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Xml;
using SkiaSharp;
using ValveKeyValue;
using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.CompiledShader;
using ValveResourceFormat.FlexSceneFile;
using ValveResourceFormat.MapFormats;
using ValveResourceFormat.NavMesh;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.Serialization.KeyValues;
using ValveResourceFormat.ToolsAssetInfo;
using Captions = ValveResourceFormat.ClosedCaptions.ClosedCaptions;

namespace FastUi;

/// <summary>Files that are not resources, told apart by their first bytes like Source 2 Viewer does, and shown with its tabs.</summary>
internal sealed partial class FileView
{
    private const uint PngMagic = 0x474E5089;
    private const uint JpgMagic = 0xFFD8FF00;
    private const uint GifMagic = 0x46494700;
    private const uint SpirvMagic = 0x07230203;
    private const uint CommentMagic = 0x2D2D213C; // "<!--"
    private const ushort Kv3Magic = 0x6B20; // " k" of " kv3"

    /// <summary>Long edge an SVG is rasterized to at least, in pixels.</summary>
    private const int MinSvgSize = 1024;

    /// <summary>File kinds in the order they are checked.</summary>
    private enum FileFormat
    {
        Unknown,
        CompiledShader,
        ClosedCaptions,
        ToolsAssetInfo,
        FlexSceneFile,
        NavMesh,
        NavSpace,
        BinaryKeyValues3,
        BinaryKeyValues2,
        BinaryKeyValues1,
        Resource,
        Image,
        ImageVector,
        GridNav,
        SpirvBinary,
        TextKeyValues3,
        Audio,
    }

    /// <summary>Loose sound file waiting for its <see cref="SoundView"/> on the UI thread.</summary>
    private byte[]? AudioFile;

    /// <summary>Decoded image waiting for <see cref="CreateImageViewer"/> on the UI thread.</summary>
    private SKBitmap? Bitmap;

    /// <summary>Package the file was read from, or null for a file on disk.</summary>
    private readonly Package? SourcePackage;

    /// <summary>Creates the viewer of a decoded image file, taking ownership of the bitmap.</summary>
    public Func<SKBitmap, IResourceViewer>? CreateImageViewer { get; init; }

    /// <summary>Creates the 3D view of a navigation file, a <see cref="NavMeshFile"/> or <see cref="NavSpaceFile"/>, on the UI thread.</summary>
    public Func<object, IResourceViewer>? CreateNavViewer { get; init; }

    /// <summary>Read navigation file waiting for <see cref="CreateNavViewer"/>.</summary>
    private object? PendingNav;

    private FileFormat DetectFormat(ReadOnlySpan<byte> bytes)
    {
        var magic = 0u;
        ushort magicSecond = 0;

        if (bytes.Length >= 6)
        {
            magic = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
            magicSecond = BinaryPrimitives.ReadUInt16LittleEndian(bytes[4..]);
        }

        if (magic == VfxProgramData.MAGIC)
        {
            return FileFormat.CompiledShader;
        }

        if (SoundView.IsAudioFile(Path, bytes))
        {
            return FileFormat.Audio;
        }

        if (magic == Captions.MAGIC)
        {
            return FileFormat.ClosedCaptions;
        }

        if (magic is ToolsAssetInfo.MAGIC or ToolsAssetInfo.MAGIC2)
        {
            return FileFormat.ToolsAssetInfo;
        }

        if (magic == FlexSceneFile.MAGIC)
        {
            return FileFormat.FlexSceneFile;
        }

        if (magic == NavMeshFile.MAGIC)
        {
            return FileFormat.NavMesh;
        }

        if (magic == NavSpaceFile.MAGIC)
        {
            return FileFormat.NavSpace;
        }

        if (BinaryKV3.IsBinaryKV3(magic))
        {
            return FileFormat.BinaryKeyValues3;
        }

        if (magic == CommentMagic && (Path.EndsWith(".dmx", StringComparison.OrdinalIgnoreCase) || Path.EndsWith(".vmap", StringComparison.OrdinalIgnoreCase)))
        {
            return FileFormat.BinaryKeyValues2;
        }

        if (magic == BinaryKV1.MAGIC)
        {
            return FileFormat.BinaryKeyValues1;
        }

        if (magicSecond == Resource.KnownHeaderVersion || Path.EndsWith("_c", StringComparison.Ordinal))
        {
            return FileFormat.Resource;
        }

        if (magic == PngMagic || magic << 8 == JpgMagic || magic << 8 == GifMagic)
        {
            return FileFormat.Image;
        }

        if (Path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
        {
            return FileFormat.ImageVector;
        }

        if (magic == GridNavFile.MAGIC)
        {
            return FileFormat.GridNav;
        }

        if (magic == SpirvMagic)
        {
            return FileFormat.SpirvBinary;
        }

        if (magic == CommentMagic && magicSecond == Kv3Magic)
        {
            return FileFormat.TextKeyValues3;
        }

        return FileFormat.Unknown;
    }

    private void AddFormatTabs(FileFormat format, byte[] bytes)
    {
        switch (format)
        {
            case FileFormat.CompiledShader:
                Viewer = new ShaderView(Path, SourcePackage, Wake);
                Tabs.Add(new ContentTab(Viewer.TabName, null));
                break;
            case FileFormat.ClosedCaptions:
                AddClosedCaptionsTabs(bytes);
                break;
            case FileFormat.ToolsAssetInfo:
                Tabs.Add(new ContentTab("Text", () => new TextLines(ReadToolsAssetInfo(bytes))));
                break;
            case FileFormat.FlexSceneFile:
                Tabs.Add(new ContentTab("Text", () => new TextLines(ReadFlexSceneFile(bytes))));
                break;
            case FileFormat.NavMesh:
                AddNavMeshTabs(bytes);
                break;
            case FileFormat.NavSpace:
                var navSpace = new NavSpaceFile();
                navSpace.Read(new MemoryStream(bytes));
                PendingNav = navSpace;
                Tabs.Add(new ContentTab("NAV SPACE INFO", () => new TextLines(navSpace.ToString())));
                break;
            case FileFormat.BinaryKeyValues3:
                Tabs.Add(new ContentTab("Text", () => new TextLines(ReadBinaryKeyValues3(bytes))));
                break;
            case FileFormat.BinaryKeyValues2:
                Tabs.Add(new ContentTab("Text", () => new TextLines(ReadBinaryKeyValues2(bytes))));
                break;
            case FileFormat.BinaryKeyValues1:
                Tabs.Add(new ContentTab("Text", () => new TextLines(ReadBinaryKeyValues1(bytes))));
                break;
            case FileFormat.Image:
                Bitmap = DecodeImage(bytes);
                break;
            case FileFormat.Audio:
                AudioFile = bytes;
                Tabs.Add(new ContentTab("Hex", () => new HexLines(bytes)));
                break;
            case FileFormat.ImageVector:
                Bitmap = RasterizeSvg(bytes);
                break;
            case FileFormat.GridNav:
                Tabs.Add(new ContentTab("GRID NAV", () => new TextLines(ReadGridNav(bytes))));
                break;
            case FileFormat.SpirvBinary:
                Tabs.Add(new ContentTab("SPIR-V Cross", () => new TextLines(new VfxShaderFileVulkan(bytes).GetDecompiledFile())));
                break;
            case FileFormat.TextKeyValues3:
                Tabs.Add(new ContentTab("KV3", () => new TextLines(Encoding.UTF8.GetString(bytes))));
                Tabs.Add(new ContentTab("Hex", () => new HexLines(bytes)));
                break;
        }
    }

    private void AddClosedCaptionsTabs(byte[] bytes)
    {
        var captions = new Captions();
        captions.Read(Path, new MemoryStream(bytes));

        var rows = new string[captions.Captions.Count][];

        for (var i = 0; i < rows.Length; i++)
        {
            var caption = captions.Captions[i];
            rows[i] =
            [
                caption.Hash.ToString(CultureInfo.InvariantCulture),
                caption.HashText.ToString(CultureInfo.InvariantCulture),
                caption.Blocknum.ToString(CultureInfo.InvariantCulture),
                caption.Offset.ToString(CultureInfo.InvariantCulture),
                caption.Length.ToString(CultureInfo.InvariantCulture),
                caption.Text ?? string.Empty,
            ];
        }

        var grid = new GridView("Captions", ["Hash", "HashText", "Blocknum", "Offset", "Length", "Text"], [1, 1, 0.7f, 0.6f, 0.6f, 6], rows);
        Tabs.Add(new ContentTab(grid.TabName, null) { Viewer = grid });
        Tabs.Add(new ContentTab("Text", () => new TextLines(captions.ToString())));
    }

    private void AddNavMeshTabs(byte[] bytes)
    {
        var navMesh = new NavMeshFile();
        navMesh.Read(new MemoryStream(bytes));
        PendingNav = navMesh;

        Tabs.Add(new ContentTab("NAV INFO", () => new TextLines(navMesh.ToString())));
        AddKeyValuesTab("NAV CUSTOM DATA", navMesh.CustomData);
        AddKeyValuesTab("NAV MOVABLE MESH SETTINGS", navMesh.MovableMeshSettings);
        AddKeyValuesTab("NAV GAME DATA", navMesh.GameData);
        AddKeyValuesTab("NAV EXTRA GEN PARAMS", navMesh.ExtraGenerationParams);
    }

    private void AddKeyValuesTab(string name, KVDocument? document)
    {
        if (document != null)
        {
            Tabs.Add(new ContentTab(name, () => new TextLines(document.ToKV3String())));
        }
    }

    /// <summary>PANORAMA IMAGES tab of a panorama resource, listing the images it uses.</summary>
    private static ContentTab PanoramaImagesTab(Panorama panorama)
    {
        var rows = new string[panorama.Images.Count][];

        for (var i = 0; i < rows.Length; i++)
        {
            var image = panorama.Images[i];
            rows[i] =
            [
                image.Name,
                image.Width.ToString(CultureInfo.InvariantCulture),
                image.Height.ToString(CultureInfo.InvariantCulture),
                image.CRC32.ToString(CultureInfo.InvariantCulture),
            ];
        }

        var grid = new GridView("PANORAMA IMAGES", ["Name", "Width", "Height", "CRC32"], [4, 0.6f, 0.6f, 1], rows);
        return new ContentTab(grid.TabName, null) { Viewer = grid };
    }

    /// <summary>Shows the 3D view of a navigation file once, on the UI thread.</summary>
    private void CreateNavSceneViewer()
    {
        if (PendingNav == null || CreateNavViewer == null)
        {
            return;
        }

        Viewer = CreateNavViewer(PendingNav);
        PendingNav = null;
        Tabs.Insert(0, new ContentTab(Viewer.TabName, null));
        SelectedTab = 0;
    }

    /// <summary>Shows the decoded image of an image file once, on the UI thread.</summary>
    private void CreateAudioViewer()
    {
        if (TriedViewer || AudioFile == null)
        {
            return;
        }

        Viewer = new SoundView(Path, AudioFile, Wake);
        AudioFile = null;
        Tabs.Insert(0, new ContentTab(Viewer.TabName, null));
        SelectedTab = 0;
    }

    private void CreateBitmapViewer()
    {
        if (TriedViewer || Bitmap == null)
        {
            return;
        }

        Viewer = CreateImageViewer!(Bitmap);
        Bitmap = null;
        Tabs.Insert(0, new ContentTab(Viewer.TabName, null));
        SelectedTab = 0;
    }

    private static SKBitmap DecodeImage(byte[] bytes)
    {
        using var codec = SKCodec.Create(new MemoryStream(bytes)) ?? throw new InvalidDataException("Failed to decode image");
        var info = codec.Info.WithAlphaType(SKAlphaType.Unpremul);
        return SKBitmap.Decode(codec, info) ?? throw new InvalidDataException("Failed to decode image");
    }

    /// <summary>Draws an SVG for viewing, scaled up when small so it stays sharp when fitted to the view.</summary>
    internal static SKBitmap RasterizeSvg(byte[] bytes) => RasterizeSvg(bytes, longEdge: null);

    /// <summary>Draws an SVG with its long edge at <paramref name="longEdge"/> pixels, or for null at the viewing size.</summary>
    internal static SKBitmap RasterizeSvg(byte[] bytes, float? longEdge)
    {
        SKPicture picture;

        try
        {
            picture = SvgRasterizer.Record(new MemoryStream(bytes));
        }
        catch (XmlException e)
        {
            throw new InvalidDataException(e.Message, e);
        }

        using (picture)
        {
            var bounds = picture.CullRect;
            var sourceLongEdge = MathF.Max(bounds.Width, bounds.Height);

            if (sourceLongEdge <= 0)
            {
                throw new InvalidDataException("SVG has no size");
            }

            var scale = MathF.Max(1, MinSvgSize / sourceLongEdge);

            if (longEdge is { } edge)
            {
                scale = edge / sourceLongEdge;
            }

            var bitmap = new SKBitmap(new SKImageInfo((int)MathF.Ceiling(bounds.Width * scale), (int)MathF.Ceiling(bounds.Height * scale), SKColorType.Bgra8888, SKAlphaType.Premul));

            using var canvas = new SKCanvas(bitmap);
            canvas.Scale(scale);
            canvas.DrawPicture(picture);
            return bitmap;
        }
    }

    private static string ReadToolsAssetInfo(byte[] bytes)
    {
        var info = new ToolsAssetInfo();
        info.Read(new MemoryStream(bytes));
        return info.ToString();
    }

    private static string ReadFlexSceneFile(byte[] bytes)
    {
        var file = new FlexSceneFile();
        file.Read(new MemoryStream(bytes));
        return file.ToString();
    }

    private static string ReadGridNav(byte[] bytes)
    {
        var file = new GridNavFile();
        file.Read(new MemoryStream(bytes));
        return file.ToString();
    }

    private static string ReadBinaryKeyValues3(byte[] bytes)
    {
        var kv3 = new BinaryKV3(BlockType.Undefined) { Resource = null!, Size = (uint)bytes.Length };
        using var reader = new BinaryReader(new MemoryStream(bytes));
        kv3.Read(reader);
        var (text, _) = KVSerializer.Create(KVSerializationFormat.KeyValues3Text).SerializeWithSourceMap(kv3.Data);
        return text;
    }

    private static string ReadBinaryKeyValues2(byte[] bytes)
    {
        var datamodel = Datamodel.Datamodel.Load(new MemoryStream(bytes), Datamodel.Codecs.DeferredMode.Disabled);
        using var output = new MemoryStream();
        datamodel.Save(output, "keyvalues2", 4);
        output.Position = 0;
        using var reader = new StreamReader(output);
        return reader.ReadToEnd();
    }

    private static string ReadBinaryKeyValues1(byte[] bytes)
    {
        var document = KVSerializer.Create(KVSerializationFormat.KeyValues1Binary).Deserialize(new MemoryStream(bytes));
        var (text, _) = KVSerializer.Create(KVSerializationFormat.KeyValues1Text).SerializeWithSourceMap(document);
        return text;
    }
}
