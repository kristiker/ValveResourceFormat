using System.Diagnostics;
using OpenTK.Graphics.OpenGL;
using ValveResourceFormat.Renderer.Shaders;
using ValveResourceFormat.Renderer;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.TextureDecoders;
using ValveResourceFormat;
using ValveResourceFormat.CompiledShader;

namespace FastUi;

/// <summary>Texture viewer decoding on the GPU with the renderer's texture_decode shader, with pan and cursor-anchored zoom.</summary>
internal sealed class TextureView : RenderView
{
    private const float MinScale = 1f / 64;
    private const float MaxScale = 64;
    private const float ZoomStep = 1.2f;

    private readonly Resource Resource;
    private readonly Vector2 ImageSize;

    // UI thread state, in framebuffer pixels: the image pixel at view pixel p is (p + Position) / Scale
    private Vector2 Position;
    private float Scale = 1;
    private bool Fitted = true;
    private bool Dragging;
    private Vector2 LastMouse;
    private Vector2 ViewSize;

    // Render thread copies
    private Vector2 RenderPosition;
    private float RenderScale;

    private RenderTexture? Texture;
    private Shader? Shader;
    private TextureCodec DecodeFlags;
    private ChannelMapping Channels = ChannelMapping.RGB;
    private Vector2 UvScale = Vector2.One;
    private bool LoggedFirstFrame;

    public TextureView(RenderThread thread, Resource resource) : base(thread)
    {
        Resource = resource;
        var data = (Texture)resource.DataBlock!;
        ImageSize = new Vector2(data.ActualWidth, data.ActualHeight);
    }

    protected override void HandleInput(Ui ui, Node node)
    {
        var rect = node.Rect;
        var size = new Vector2(rect.Width, rect.Height);
        var mouse = new Vector2(ui.Input.MouseX - rect.X, ui.Input.MouseY - rect.Y);
        var changed = false;

        if (size != ViewSize)
        {
            ViewSize = size;
            changed = Fitted;
        }

        if (node.OnDoubleClick())
        {
            Fitted = true;
            changed = true;
        }
        else if (node.OnPress())
        {
            Dragging = true;
            LastMouse = mouse;
        }

        if (!ui.Input.MouseDown)
        {
            Dragging = false;
        }

        if (Dragging && mouse != LastMouse)
        {
            Position -= mouse - LastMouse;
            LastMouse = mouse;
            Fitted = false;
            changed = true;
        }

        if (node.OnHover() && ui.Input.WheelY != 0)
        {
            var scale = Math.Clamp(Scale * MathF.Pow(ZoomStep, ui.Input.WheelY), MinScale, MaxScale);

            // Keep the image pixel under the cursor in place
            Position = ((mouse + Position) / Scale * scale) - mouse;
            Scale = scale;
            Fitted = false;
            changed = true;
        }

        if (Fitted && ViewSize.X > 0)
        {
            var fit = MathF.Min(ViewSize.X / ImageSize.X, ViewSize.Y / ImageSize.Y);
            Scale = MathF.Min(1, fit);
            Position = Vector2.Round(((ImageSize * Scale) - ViewSize) / 2);
        }

        if (changed)
        {
            Invalidate();
        }
    }

    protected override void Load(RendererContext context)
    {
        var start = Stopwatch.GetTimestamp();
        var data = (Texture)Resource.DataBlock!;
        Texture = context.MaterialLoader.LoadTexture(Resource);
        Texture.SetFiltering(TextureMinFilter.NearestMipmapNearest, TextureMagFilter.Nearest);

        // Sample only the actual rect of a block padded upload
        if (Texture.Width == data.Width && Texture.Height == data.Height)
        {
            UvScale = ImageSize / new Vector2(Texture.Width, Texture.Height);
        }

        DecodeFlags = data.RetrieveCodecFromResourceEditInfo();
        Channels = GetDefaultChannels(Resource, data, preview: false);
        Shader = context.ShaderLoader.LoadShader("texture_decode", (GetTextureTypeDefine(Texture.Target), 1));
        Thread.Log("texture uploaded and shader requested", start);
    }

    /// <summary>
    /// Channels shown by default: opaque colour as in Source 2 Viewer, colour with alpha for particle textures whose
    /// alpha is their shape, and for a <paramref name="preview"/> grey for single channel formats.
    /// </summary>
    public static ChannelMapping GetDefaultChannels(Resource resource, Texture data, bool preview)
    {
        if (preview && data.Format is VTexFormat.ATI1N or VTexFormat.I8 or VTexFormat.R16 or VTexFormat.R16F or VTexFormat.R32F)
        {
            return ChannelMapping.R;
        }

        var isParticle = resource.FileName?.Contains("materials/particle/", StringComparison.OrdinalIgnoreCase) == true;
        return isParticle ? ChannelMapping.RGBA : ChannelMapping.RGB;
    }

    public static string GetTextureTypeDefine(TextureTarget target) => target switch
    {
        TextureTarget.Texture2D => "S_TYPE_TEXTURE2D",
        TextureTarget.Texture3D => "S_TYPE_TEXTURE3D",
        TextureTarget.Texture2DArray => "S_TYPE_TEXTURE2DARRAY",
        TextureTarget.TextureCubeMap => "S_TYPE_TEXTURECUBEMAP",
        TextureTarget.TextureCubeMapArray => "S_TYPE_TEXTURECUBEMAPARRAY",
        _ => throw new NotSupportedException($"Unsupported texture type {target}"),
    };

    protected override void Snapshot()
    {
        RenderPosition = Position;
        RenderScale = Scale;
    }

    protected override void Render(RendererContext context, Framebuffer target)
    {
        var start = Stopwatch.GetTimestamp();

        GraphicsContext.RenderState.SetViewport(0, 0, target.Width, target.Height);
        target.BindAndClear();
        GL.DepthMask(false);
        GL.Disable(EnableCap.DepthTest);

        var shader = Shader!;
        var texture = Texture!;
        shader.Use();
        shader.SetUniform("g_bTextureViewer", true);
        shader.SetUniform("g_vViewportSize", new Vector2(target.Width, target.Height));
        shader.SetUniform("g_vCheckerboardTheme", Rgba.ToVector3(Theme.Border));
        shader.SetUniform("g_bCapturingScreenshot", false);
        shader.SetUniform("g_vViewportPosition", RenderPosition);
        shader.SetUniform("g_flScale", RenderScale);
        shader.SetTexture("g_tInputTexture", texture);
        shader.SetUniform("g_vInputTextureSize", new Vector4(ImageSize.X, ImageSize.Y, texture.Depth, texture.NumMipLevels));
        shader.SetUniform("g_vTextureUvScale", UvScale);
        shader.SetUniform("g_nSelectedMip", 0);
        shader.SetUniform("g_nSelectedDepth", 0);
        shader.SetUniform("g_nSelectedCubeFace", 0);
        shader.SetUniform("g_nSelectedChannels", Channels.PackedValue);
        shader.SetUniform("g_bVisualizeTiling", false);
        shader.SetUniform("g_nChannelSplitMode", 0);
        shader.SetUniform("g_nCubemapProjectionType", 0);
        shader.SetUniform("g_nDecodeFlags", (int)DecodeFlags);

        GL.BindVertexArray(context.MeshBufferCache.EmptyVAO);
        GL.DrawArrays(PrimitiveType.Triangles, 0, 3);

        if (!LoggedFirstFrame)
        {
            LoggedFirstFrame = true;
            Thread.Log("first texture frame submitted (includes shader link)", start);
        }
    }

    protected override void Unload()
    {
        Texture?.Delete();
    }
}
