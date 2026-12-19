using System.Diagnostics;
using System.Globalization;
using OpenTK.Graphics.OpenGL;
using ValveResourceFormat;
using ValveResourceFormat.CompiledShader;
using ValveResourceFormat.Renderer;
using ValveResourceFormat.Renderer.Shaders;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.TextureDecoders;

namespace FastUi;

/// <summary>Texture viewer decoding on the GPU with the renderer's texture_decode shader, with pan and cursor-anchored zoom.</summary>
internal sealed class TextureView : RenderView
{
    private const float MinScale = 1f / 64;
    private const float MaxScale = 64;
    private const float ZoomStep = 1.2f;

    /// <summary>Channel split modes of texture_decode: none, RGB beside alpha, and each channel apart.</summary>
    private enum ChannelSplitting
    {
        None,
        Alpha,
        FourChannels,
    }

    private static readonly (ChannelMapping Channels, ChannelSplitting Split)[] ChannelOptions =
    [
        (ChannelMapping.R, ChannelSplitting.None),
        (ChannelMapping.G, ChannelSplitting.None),
        (ChannelMapping.B, ChannelSplitting.None),
        (ChannelMapping.RGB, ChannelSplitting.None),
        (ChannelMapping.RGBA, ChannelSplitting.None),
        (ChannelMapping.A, ChannelSplitting.None),
        (ChannelMapping.RGBA, ChannelSplitting.Alpha),
        (ChannelMapping.RGBA, ChannelSplitting.FourChannels),
    ];

    private static readonly string[] ChannelNames =
    [
        "Red",
        "Green",
        "Blue",
        "RGB (Opaque)",
        "RGBA (Transparent)",
        "Alpha",
        "RGB | A (Separate channels)",
        "R | G | B | A (Separate channels)",
    ];
    private static readonly string[] FilteringNames = ["Point", "Linear"];

    private readonly Resource Resource;
    private readonly Vector2 ImageSize;
    private readonly int MipCount;
    private readonly string[] MipNames;
    private readonly (string Label, string Value)[] InfoRows;

    // Sidebar state on the UI thread
    private int ChannelIndex;
    private bool ChannelsOpen;
    private int Mip;
    private int FilteringIndex;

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
    private ChannelMapping RenderChannels = ChannelMapping.RGB;
    private ChannelSplitting RenderSplit;
    private int RenderMip;
    private bool RenderLinear;
    private bool? AppliedLinear;

    private RenderTexture? Texture;
    private Shader? Shader;
    private TextureCodec DecodeFlags;
    private Vector2 UvScale = Vector2.One;
    private bool LoggedFirstFrame;

    public TextureView(RenderThread thread, Resource resource) : base(thread)
    {
        Resource = resource;
        var data = (Texture)resource.DataBlock!;
        ImageSize = new Vector2(data.ActualWidth, data.ActualHeight);
        MipCount = data.NumMipLevels;
        MipNames = new string[MipCount];

        for (var i = 0; i < MipCount; i++)
        {
            var width = Math.Max(1, data.ActualWidth >> i);
            var height = Math.Max(1, data.ActualHeight >> i);
            MipNames[i] = string.Create(CultureInfo.InvariantCulture, $"{width} x {height}");
        }

        ChannelIndex = Array.IndexOf(ChannelOptions, (GetDefaultChannels(resource, data, preview: false), ChannelSplitting.None));
        var info = new List<(string, string)>
        {
            ("Size", MipNames[0]),
            ("Format", data.Format.ToString()),
            ("Mip levels", MipCount.ToString(CultureInfo.InvariantCulture)),
        };

        if (data.Depth > 1)
        {
            info.Add(("Depth", data.Depth.ToString(CultureInfo.InvariantCulture)));
        }

        if (data.Flags != 0)
        {
            info.Add(("Flags", data.Flags.ToString()));
        }

        InfoRows = [.. info];
    }

    public override string TabName => "TEXTURE";

    protected override void BuildSidebar(Ui ui)
    {
        using (ui.Node().ExpandWidth().FlowDir(Axis.Y).Gap(8).Enter())
        {
            foreach (var (label, value) in InfoRows)
            {
                Sidebar.Info(ui, label, value);
            }
        }

        using (Sidebar.Section(ui, "VIEW"))
        {
            var changed = Sidebar.Dropdown(ui, "Channels", ChannelNames, ref ChannelIndex, ref ChannelsOpen);

            if (changed)
            {
                // Split modes change the size of the laid out image
                Fit();
            }

            changed |= Sidebar.Segmented(ui, "Filtering", FilteringNames, ref FilteringIndex);

            if (MipCount > 1)
            {
                changed |= Sidebar.Slider(ui, "Mip level", MipNames[Mip], ref Mip, MipCount);
            }

            if (changed)
            {
                Invalidate();
            }
        }
    }

    /// <summary>Size of the image laid out for display, with split channels side by side along its shorter axis.</summary>
    private Vector2 LayoutSize
    {
        get
        {
            var count = 1 << (int)ChannelOptions[ChannelIndex].Split;

            if (ImageSize.X > ImageSize.Y)
            {
                return ImageSize * new Vector2(1, count);
            }

            return ImageSize * new Vector2(count, 1);
        }
    }

    /// <summary>Centres the image at no more than its size while the view is fitted.</summary>
    private void Fit()
    {
        if (!Fitted || ViewSize.X <= 0)
        {
            return;
        }

        var size = LayoutSize;
        var fit = MathF.Min(ViewSize.X / size.X, ViewSize.Y / size.Y);
        Scale = MathF.Min(1, fit);
        Position = Vector2.Round(((size * Scale) - ViewSize) / 2);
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

        Fit();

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

        // Sample only the actual rect of a block padded upload
        if (Texture.Width == data.Width && Texture.Height == data.Height)
        {
            UvScale = ImageSize / new Vector2(Texture.Width, Texture.Height);
        }

        DecodeFlags = data.RetrieveCodecFromResourceEditInfo();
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
        (RenderChannels, RenderSplit) = ChannelOptions[ChannelIndex];
        RenderMip = Mip;
        RenderLinear = FilteringIndex == 1;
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

        if (AppliedLinear != RenderLinear)
        {
            AppliedLinear = RenderLinear;

            if (RenderLinear)
            {
                texture.SetFiltering(TextureMinFilter.LinearMipmapNearest, TextureMagFilter.Linear);
            }
            else
            {
                texture.SetFiltering(TextureMinFilter.NearestMipmapNearest, TextureMagFilter.Nearest);
            }
        }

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
        shader.SetUniform("g_nSelectedMip", RenderMip);
        shader.SetUniform("g_nSelectedDepth", 0);
        shader.SetUniform("g_nSelectedCubeFace", 0);
        shader.SetUniform("g_nSelectedChannels", RenderChannels.PackedValue);
        shader.SetUniform("g_bVisualizeTiling", false);
        shader.SetUniform("g_nChannelSplitMode", (int)RenderSplit);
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
