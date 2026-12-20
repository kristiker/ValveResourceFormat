using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using OpenTK.Graphics.OpenGL;
using SkiaSharp;
using ValveResourceFormat.CompiledShader;
using ValveResourceFormat.IO;
using ValveResourceFormat.Renderer;
using ValveResourceFormat.Renderer.Materials;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.TextureDecoders;

namespace FastUi;

/// <summary>Source 2 Viewer's Save to disk: the image as shown, at its full size, as PNG, JPG or for HDR textures EXR.</summary>
internal sealed partial class TextureView
{
    private const string ImageFilter = "PNG Image\0*.png\0JPG Image\0*.jpg\0\0";
    private const string HdrImageFilter = "EXR Image\0*.exr\0PNG Image\0*.png\0JPG Image\0*.jpg\0\0";

    private static readonly string[] SvgFormatNames = ["SVG (vector)", "PNG", "JPG"];
    private static readonly int[] PresetLongEdges = [64, 128, 256, 512, 1024, 2048, 4096];

    private sealed record SaveRequest(string Path, int Width, int Height);

    /// <summary>Source of a vector image, saved as is or rasterized at a chosen size.</summary>
    public byte[]? SvgData { get; init; }

    private int SvgFormat;
    private bool SvgFormatOpen;
    private int SvgResolution;
    private bool SvgResolutionOpen;
    private string[]? SvgResolutionNames;
    private float[] SvgLongEdges = [];

    private volatile SaveRequest? PendingSave;
    private volatile string? SaveStatus;
    private volatile bool Saving;

    protected override bool IsBusy => Saving;

    private bool IsHdr => Resource?.DataBlock is Texture { IsHighDynamicRange: true };

    private void BuildSave(Ui ui)
    {
        if (SvgData != null)
        {
            using var section = Sidebar.Section(ui, "Export");
            BuildSvgSave(ui, SvgData);
            return;
        }

        using (ui.Node().ExpandWidth().Gap(8).AlignContentY(0.5f).Enter())
        {
            if (Sidebar.Button(ui, "Save to disk\u2026"))
            {
                SaveToDisk(ui);
            }

            Sidebar.Label(ui, "or Ctrl-C to copy");
        }

        if (SaveStatus is { } status)
        {
            Sidebar.Label(ui, status);
        }
    }

    /// <summary>Asks where to save the image as the view shows it, and saves it on the render thread.</summary>
    private void SaveToDisk(Ui ui)
    {
        var name = Path.GetFileNameWithoutExtension(Resource?.FileName) ?? Name.ToLowerInvariant();
        var filter = ImageFilter;
        var extension = "png";

        if (IsHdr)
        {
            filter = HdrImageFilter;
            extension = "exr";
        }

        var path = FileDialog.Save(ui.Window.NativeHandle, name, filter, extension);

        if (path == null)
        {
            return;
        }

        var size = LayoutSize / (1 << Mip);
        Saving = true;
        PendingSave = new SaveRequest(path, Math.Max(1, (int)size.X), Math.Max(1, (int)size.Y));
        SaveStatus = "Saving\u2026";
        Invalidate();
    }

    /// <summary>Format and resolution choices for a vector image, as Source 2 Viewer's SVG export dialog offers them.</summary>
    private void BuildSvgSave(Ui ui, byte[] svg)
    {
        Sidebar.Dropdown(ui, "Format", SvgFormatNames, ref SvgFormat, ref SvgFormatOpen);

        if (SvgFormat > 0)
        {
            SvgResolutionNames ??= ListSvgResolutions(svg);
            Sidebar.Dropdown(ui, "Resolution", SvgResolutionNames, ref SvgResolution, ref SvgResolutionOpen);
        }

        if (Sidebar.Button(ui, "Save to disk"))
        {
            var name = Path.GetFileNameWithoutExtension(Resource?.FileName) ?? "image";
            var (filter, extension) = SvgFormat switch
            {
                0 => ("SVG (Scalable Vector Graphics)\0*.svg\0\0", "svg"),
                1 => ("PNG Image\0*.png\0\0", "png"),
                _ => ("JPG Image\0*.jpg\0\0", "jpg"),
            };

            if (FileDialog.Save(ui.Window.NativeHandle, name + "." + extension, filter, extension) is { } path)
            {
                float? longEdge = SvgFormat == 0 ? null : SvgLongEdges[SvgResolution];
                Saving = true;
                SaveStatus = "Saving\u2026";
                StartSaveSvg(svg, path, longEdge);
            }
        }

        if (SaveStatus is { } status)
        {
            Sidebar.Label(ui, status);
        }
    }

    /// <summary>The image's own size, then the larger preset sizes keeping its aspect ratio.</summary>
    private string[] ListSvgResolutions(byte[] svg)
    {
        Vector2 size;

        using (var picture = SvgRasterizer.Record(new MemoryStream(svg)))
        {
            size = new Vector2(picture.CullRect.Width, picture.CullRect.Height);
        }

        var nativeLongEdge = MathF.Max(size.X, size.Y);
        var names = new List<string> { string.Create(CultureInfo.InvariantCulture, $"Original ({(int)size.X} x {(int)size.Y})") };
        var edges = new List<float> { nativeLongEdge };

        foreach (var preset in PresetLongEdges)
        {
            if (preset <= nativeLongEdge)
            {
                continue;
            }

            var scaled = size * (preset / nativeLongEdge);
            names.Add(string.Create(CultureInfo.InvariantCulture, $"{(int)scaled.X} x {(int)scaled.Y}"));
            edges.Add(preset);
        }

        SvgLongEdges = [.. edges];
        return [.. names];
    }

    private void SaveSvg(byte[] svg, string path, float? longEdge)
    {
        try
        {
            if (longEdge == null)
            {
                File.WriteAllBytes(path, svg);
            }
            else
            {
                using var bitmap = FileView.RasterizeSvg(svg, longEdge);
                using var stream = File.Create(path);
                using var pixmap = bitmap.PeekPixels();
                var format = Path.GetExtension(path).Equals(".jpg", StringComparison.OrdinalIgnoreCase) ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png;
                pixmap.Encode(stream, format, 100);
            }

            SaveStatus = "Saved " + Path.GetFileName(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            SaveStatus = "Save failed: " + e.Message;
        }

        Saving = false;
        Thread.WakeUi();
    }

    /// <summary>Draws a requested save offscreen and reads it back, on the render thread, encoding on the thread pool.</summary>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The encoding work item owns the bitmap and disposes it")]
    private void SavePending(RendererContext context)
    {
        if (PendingSave is not { } request)
        {
            return;
        }

        PendingSave = null;

        var extension = Path.GetExtension(request.Path).ToLowerInvariant();
        var hdr = extension == ".exr";
        var colorType = SKColorType.Bgra8888;
        var framebufferFormat = ImageFormat.RGBA8888;
        var decodeFlags = RenderDecodeFlags;

        if (hdr)
        {
            colorType = SKColorType.RgbaF32;
            framebufferFormat = ImageFormat.RGBA32323232F;

            // Linear values for EXR, so the colour space decode is left out
            decodeFlags &= ~(TextureCodec.ColorSpaceLinear | TextureCodec.ColorSpaceSrgb);
        }

        var bitmap = new SKBitmap(request.Width, request.Height, colorType, SKAlphaType.Unpremul);
        var framebuffer = Framebuffer.Prepare("TextureSave", request.Width, request.Height, 0, framebufferFormat, null);
        framebuffer.Initialize();

        try
        {

            framebuffer.BindAndClear(FramebufferTarget.DrawFramebuffer);
            DrawImage(context, framebuffer, Vector2.Zero, 1f / (1 << RenderMip), capture: true, decodeFlags);

            framebuffer.Bind(FramebufferTarget.ReadFramebuffer);
            GL.ReadBuffer(ReadBufferMode.ColorAttachment0);
            var format = MaterialLoader.GetImageExportFormat(hdr);
            GL.ReadPixels(0, 0, request.Width, request.Height, format.ToGLPixelFormat(), format.ToGLPixelType(), bitmap.GetPixels());
        }
        finally
        {
            framebuffer.Delete();
        }

        StartEncode(bitmap, request.Path, extension);
    }

    private void StartSaveSvg(byte[] svg, string path, float? longEdge) => ThreadPool.QueueUserWorkItem(_ => SaveSvg(svg, path, longEdge));

    private void StartEncode(SKBitmap bitmap, string path, string extension) => ThreadPool.QueueUserWorkItem(_ => Encode(bitmap, path, extension));

    private void Encode(SKBitmap bitmap, string path, string extension)
    {
        try
        {
            using (bitmap)
            using (var stream = File.Create(path))
            {
                if (extension == ".exr")
                {
                    stream.Write(TextureExtract.ToExrImage(bitmap));
                }
                else
                {
                    using var pixmap = bitmap.PeekPixels();
                    var format = extension == ".jpg" ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png;
                    pixmap.Encode(stream, format, 100);
                }
            }

            SaveStatus = "Saved " + Path.GetFileName(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            SaveStatus = "Save failed: " + e.Message;
        }

        Saving = false;

        Thread.WakeUi();
    }
}
