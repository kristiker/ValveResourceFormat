using System.Diagnostics.CodeAnalysis;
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

    private sealed record SaveRequest(string Path, int Width, int Height);

    private volatile SaveRequest? PendingSave;
    private volatile string? SaveStatus;
    private volatile bool Saving;

    protected override bool IsBusy => Saving;

    private bool IsHdr => Resource?.DataBlock is Texture { IsHighDynamicRange: true };

    private void BuildSave(Ui ui)
    {
        using var section = Sidebar.Section(ui, "EXPORT");

        if (Sidebar.Button(ui, "Save to disk"))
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

            if (path != null)
            {
                var size = LayoutSize / (1 << Mip);
                Saving = true;
                PendingSave = new SaveRequest(path, Math.Max(1, (int)size.X), Math.Max(1, (int)size.Y));
                SaveStatus = "Saving\u2026";
                Invalidate();
            }
        }

        if (SaveStatus is { } status)
        {
            Sidebar.Label(ui, status);
        }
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
        var decodeFlags = DecodeFlags;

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

        ThreadPool.QueueUserWorkItem(_ => Encode(bitmap, request.Path, extension));
    }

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
