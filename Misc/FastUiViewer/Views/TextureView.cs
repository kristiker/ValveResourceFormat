using System.Diagnostics;
using System.Globalization;
using OpenTK.Graphics.OpenGL;
using SkiaSharp;
using ValveResourceFormat;
using ValveResourceFormat.CompiledShader;
using ValveResourceFormat.Renderer;
using ValveResourceFormat.Renderer.Materials;
using ValveResourceFormat.Renderer.Shaders;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.TextureDecoders;
using ValveResourceFormat.Utils;

namespace FastUi;

/// <summary>Texture viewer decoding on the GPU with the renderer's texture_decode shader, with pan and cursor-anchored zoom.</summary>
internal sealed partial class TextureView : RenderView
{
    private const float MinScale = 1f / 64;
    private const float MaxScale = 64;

    /// <summary>Pixels a Shift or Ctrl wheel notch pans the image.</summary>
    private const float WheelPanStep = 50;

    /// <summary>Pixels per second the arrow keys pan the image.</summary>
    private const float ArrowPanSpeed = 300;
    private const float ZoomStep = 1.2f;

    /// <summary>Theme colour the transparency checkerboard is drawn with.</summary>
    private static uint CheckerboardColor => Theme.IsLight ? Theme.AppMiddle : Theme.Border;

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
    private static readonly string[] ProjectionNames = ["None", "Equirectangular", "Cubic"];
    private static readonly string[] CubeFaceNames = ["PositiveX", "NegativeX", "PositiveY", "NegativeY", "PositiveZ", "NegativeZ"];

    private enum CubemapProjection
    {
        None,
        Equirectangular,
        Cubic,
    }

    private readonly Resource? Resource;
    private readonly string Name = "TEXTURE";
    private readonly Vector2 ImageSize;
    private readonly int MipCount;
    private readonly string[] MipNames;
    private readonly (string Label, string Value)[] InfoRows;
    private readonly int Depth;
    private readonly string[] DepthNames = [];
    private readonly bool IsCube;

    // Sidebar state on the UI thread
    private int ChannelIndex;
    private bool ChannelsOpen;
    private int Mip;
    private int FilteringIndex;
    private int DepthIndex;
    private int Projection;
    private bool ProjectionOpen;
    private int CubeFace;
    private bool CubeFaceOpen;

    // UI thread state, in framebuffer pixels: the image pixel at view pixel p is (p + Position) / Scale
    private Vector2 Position;
    private float Scale = 1;

    // Footer text, made again only when the zoom changes
    private string? ZoomText;
    private float ZoomTextScale;

    // Timestamp of the last arrow key pan frame, 0 while no arrow is held
    private long ArrowPanTime;
    private bool Fitted = true;

    /// <summary>Whether an image smaller than the view was moved off centre, after which it stays where it was left.</summary>
    private bool MovedFromOrigin;

    private bool Dragging;
    private Vector2 LastMouse;
    private Vector2 ViewSize;

    /// <summary>Seconds a zoom eases from the view shown when it started to <see cref="Position"/> and <see cref="Scale"/>.</summary>
    private const float ZoomEaseSeconds = 0.4f;

    private float ZoomEaseElapsed = ZoomEaseSeconds;
    private Vector2 ZoomFromPosition;
    private float ZoomFromScale;

    /// <summary>Position and scale on screen, partway to the targets while a zoom eases.</summary>
    private Vector2 ShownPosition;
    private float ShownScale = 1;

    // Render thread copies
    private Vector2 RenderPosition;
    private float RenderScale;
    private ChannelMapping RenderChannels = ChannelMapping.RGB;
    private bool RenderSoftwareDecode;
    private bool RenderTiling;
    private TextureCodec RenderDecodeFlags;

    /// <summary>Software decoded mip, depth slice and cube face of the uploaded texture, or null for the GPU upload.</summary>
    private (int Mip, int Depth, int Face, TextureCodec Flags)? UploadedSoftware;
    private ChannelSplitting RenderSplit;
    private int RenderMip;
    private int RenderDepth;
    private int RenderCubeFace;
    private CubemapProjection RenderProjection;
    private bool RenderLinear;
    private bool? AppliedLinear;
    private bool? AppliedTiling;

    // Decoded image uploaded in place of a texture resource, owned until the render thread uploads it
    private SKBitmap? Bitmap;

    private RenderTexture? Texture;
    private Shader? Shader;
    private Vector2 UvScale = Vector2.One;

    /// <summary>Codec flags that can be toggled, as single bits.</summary>
    private static readonly TextureCodec[] CodecFlags = [.. Enum.GetValues<TextureCodec>().Where(static flag => flag is not (TextureCodec.None or TextureCodec.Auto) && (flag & (flag - 1)) == 0)];
    private static readonly string[] CodecFlagNames = [.. CodecFlags.Select(static flag => Enum.GetName(flag)!)];

    // Decoded on the CPU like images, with codec flags only the CPU decoder applies
    private const TextureCodec SoftwareDecodeOnlyFlags = TextureCodec.ForceLDR;

    private TextureCodec DecodeFlags;
    private bool SoftwareDecode;
    private readonly bool ForceSoftwareDecode;
    private int ProjectionBeforeSoftwareDecode = (int)CubemapProjection.Equirectangular;
    private bool ShowTiling;
    private bool LoggedFirstFrame;

    public TextureView(RenderThread thread, Resource resource) : base(thread)
    {
        Resource = resource;

        // A color correction lookup table shows as a 3D texture of its slices
        if (resource.DataBlock is PostProcessing postProcessing)
        {
            Name = "LUT";
            var resolution = postProcessing.GetColorCorrectionLUTDimension();
            ImageSize = new Vector2(resolution);
            MipCount = 1;
            MipNames = [];
            Depth = resolution;
            DepthNames = CreateDepthNames(resolution);
            ChannelIndex = Array.IndexOf(ChannelOptions, (ChannelMapping.RGB, ChannelSplitting.None));
            InfoRows =
            [
                ("Color correction", postProcessing.HasColorCorrection() ? "Yes" : "No"),
                ("Resolution", resolution.ToString(CultureInfo.InvariantCulture)),
            ];
            return;
        }

        var data = (Texture)resource.DataBlock!;
        ImageSize = new Vector2(data.ActualWidth, data.ActualHeight);
        MipCount = data.NumMipLevels;
        MipNames = new string[MipCount];

        for (var i = 0; i < MipCount; i++)
        {
            var width = MathUtils.MipLevelSize(data.Width, i);
            var height = MathUtils.MipLevelSize(data.Height, i);
            MipNames[i] = string.Create(CultureInfo.InvariantCulture, $"{width}x{height}");
        }

        ChannelIndex = Array.IndexOf(ChannelOptions, (GetDefaultChannels(resource, data, preview: false), ChannelSplitting.None));
        DecodeFlags = data.RetrieveCodecFromResourceEditInfo();
        ForceSoftwareDecode = data.IsRawAnyImage;
        SoftwareDecode = ForceSoftwareDecode;
        InfoRows = [("Size", MipNames[0]), ("Format", data.Format.ToString())];

        if (data.Depth > 1)
        {
            Depth = data.Depth;
            DepthNames = CreateDepthNames(data.Depth);
        }

        // Cubemaps start unwrapped and filtered, as in Source 2 Viewer
        if ((data.Flags & VTexFlags.CUBE_TEXTURE) != 0)
        {
            IsCube = true;
            Projection = (int)CubemapProjection.Equirectangular;
            FilteringIndex = 1;
        }

        LoadSpriteSheet(data);
    }

    /// <summary>Shows a decoded image file, uploaded as is.</summary>
    public TextureView(RenderThread thread, SKBitmap bitmap, string tabName) : base(thread)
    {
        Bitmap = bitmap;
        Name = tabName;
        ImageSize = new Vector2(bitmap.Width, bitmap.Height);
        MipCount = 1;
        MipNames = [string.Create(CultureInfo.InvariantCulture, $"{bitmap.Width}x{bitmap.Height}")];
        ChannelIndex = Array.IndexOf(ChannelOptions, (ChannelMapping.RGBA, ChannelSplitting.None));
        InfoRows = [("Size", MipNames[0]), ("Format", bitmap.ColorType.ToString())];
    }

    public override string TabName => Name;

    private static string[] CreateDepthNames(int depth)
    {
        var names = new string[depth];

        for (var i = 0; i < depth; i++)
        {
            names[i] = string.Create(CultureInfo.InvariantCulture, $"#{i}");
        }

        return names;
    }

    protected override void BuildSidebar(Ui ui)
    {
        BuildZoom(ui);
        BuildSave(ui);

        var changed = false;

        using (Sidebar.Section(ui, "Texture"))
        {
            foreach (var (label, value) in InfoRows)
            {
                Sidebar.Info(ui, label, value);
            }

            if (MipCount > 1)
            {
                changed |= Sidebar.Slider(ui, "Mip level", MipNames[Mip], ref Mip, MipCount);
            }

            if (Depth > 1)
            {
                changed |= Sidebar.Slider(ui, "Depth", DepthNames[DepthIndex], ref DepthIndex, Depth);
            }

            if (IsCube && Sidebar.Dropdown(ui, "Projection type", ProjectionNames, ref Projection, ref ProjectionOpen, enabled: !SoftwareDecode))
            {
                // Projections lay the faces out at a different size
                Fit();
                changed = true;
            }

            if (IsCube)
            {
                changed |= Sidebar.Dropdown(ui, "Cube face", CubeFaceNames, ref CubeFace, ref CubeFaceOpen, enabled: Projection == (int)CubemapProjection.None);
            }
        }

        if (Resource?.DataBlock is Texture)
        {
            BuildDecodeFlags(ui);
        }

        using (Sidebar.Section(ui, "View"))
        {
            if (Sidebar.Dropdown(ui, "Channels", ChannelNames, ref ChannelIndex, ref ChannelsOpen))
            {
                // Split modes change the size of the laid out image
                Fit();
                changed = true;
            }

            changed |= Sidebar.Segmented(ui, "Sampling", FilteringNames, ref FilteringIndex);

            if (Resource?.DataBlock is Texture && !ForceSoftwareDecode && Sidebar.Checkbox(ui, "Software decode", ref SoftwareDecode))
            {
                // Software decoding makes a single 2D image, so cubemaps show one face until it is turned off
                if (SoftwareDecode && IsCube)
                {
                    ProjectionBeforeSoftwareDecode = Projection;
                    Projection = (int)CubemapProjection.None;
                }
                else if (IsCube)
                {
                    Projection = ProjectionBeforeSoftwareDecode;
                }

                Fit();
                changed = true;
            }

            if (Sidebar.Checkbox(ui, "Show UV Tiling", ref ShowTiling))
            {
                Fit();
                changed = true;
            }
        }

        if (changed)
        {
            Invalidate();
        }

        BuildSpriteSheet(ui);
    }

    private void BuildZoom(Ui ui)
    {
        if (Sidebar.Button(ui, "Reset zoom"))
        {
            ResetZoom();
        }
    }

    private void ResetZoom()
    {
        StartZoomEase();
        Fitted = true;
        Fit();
        Invalidate();
    }

    /// <summary>Codec flags applied when decoding, read from the texture's edit info and changeable here.</summary>
    private void BuildDecodeFlags(Ui ui)
    {
        using var section = Sidebar.Section(ui, "Texture Conversion");
        using var list = ui.Node().ExpandWidth().FlowDir(Axis.Y).Enter();

        for (var i = 0; i < CodecFlags.Length; i++)
        {
            var flag = CodecFlags[i];
            var set = (DecodeFlags & flag) != 0;

            using var id = ui.PushId(i);

            if (Sidebar.Checkbox(ui, CodecFlagNames[i], ref set, compact: true))
            {
                DecodeFlags ^= flag;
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
            var size = ImageSize * SpriteCropScale;

            if (Projection == (int)CubemapProjection.Equirectangular)
            {
                size *= new Vector2(4, 2);
            }
            else if (Projection == (int)CubemapProjection.Cubic)
            {
                size *= new Vector2(4, 3);
            }

            // Tiling shows the image twice along each axis
            if (ShowTiling)
            {
                size *= 2;
                count = Math.Max(count, 2);
            }

            if (count == 1)
            {
                return size;
            }

            if (size.X > size.Y)
            {
                return size * new Vector2(1, count);
            }

            return size * new Vector2(count, 1);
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

    /// <summary>Eases the next change of the targets from the view shown now.</summary>
    private void StartZoomEase()
    {
        ZoomFromPosition = ShownPosition;
        ZoomFromScale = ShownScale;
        ZoomEaseElapsed = 0;
    }

    /// <summary>Stops a zoom where it is shown, for input that moves the image directly.</summary>
    private void StopZoomEase()
    {
        Position = ShownPosition;
        Scale = ShownScale;
        ZoomEaseElapsed = ZoomEaseSeconds;
    }

    /// <summary>Advances an easing zoom and updates the shown view; returns whether it still eases.</summary>
    private bool UpdateShownView(float deltaTime)
    {
        var easing = ZoomEaseElapsed < ZoomEaseSeconds;
        ZoomEaseElapsed = MathF.Min(ZoomEaseElapsed + deltaTime, ZoomEaseSeconds);

        // easeOutQuint
        var t = 1 - MathF.Pow(1 - (ZoomEaseElapsed / ZoomEaseSeconds), 5);
        ShownPosition = Vector2.Lerp(ZoomFromPosition, Position, t);
        ShownScale = float.Lerp(ZoomFromScale, Scale, t);
        return easing;
    }

    private bool IsZoomedIn => LayoutSize.X * Scale > ViewSize.X || LayoutSize.Y * Scale > ViewSize.Y;

    /// <summary>
    /// Keeps a zoomed in image covering the view and a smaller one inside it, centring a smaller one until it was moved.
    /// </summary>
    private void ClampPosition()
    {
        if (Fitted)
        {
            MovedFromOrigin = false;
            return;
        }

        var scaled = LayoutSize * Scale;

        if (IsZoomedIn)
        {
            MovedFromOrigin = false;
        }
        else if (!MovedFromOrigin)
        {
            Position = Vector2.Round((scaled - ViewSize) / 2);
            return;
        }

        // The far bound is negative on an axis where the image is smaller than the view
        var x = MathUtils.Clamp(Position.X, 0, scaled.X - ViewSize.X);
        var y = MathUtils.Clamp(Position.Y, 0, scaled.Y - ViewSize.Y);
        Position = Vector2.Round(new Vector2(x, y));
    }

    private void PanBy(Vector2 delta)
    {
        StartZoomEase();
        Position += delta;
        MovedFromOrigin |= !IsZoomedIn;
        Fitted = false;
    }

    /// <summary>Moves the image while arrow keys are held, faster with Shift or Ctrl; returns whether it moved.</summary>
    private bool PanWithArrowKeys(Ui ui)
    {
        var input = ui.Input;
        var direction = Vector2.Zero;

        if (!ui.TextFocused && !ui.KeysTaken)
        {
            if (input.IsHeld(UiKey.Up))
            {
                direction.Y -= 1;
            }

            if (input.IsHeld(UiKey.Down))
            {
                direction.Y += 1;
            }

            if (input.IsHeld(UiKey.Left))
            {
                direction.X -= 1;
            }

            if (input.IsHeld(UiKey.Right))
            {
                direction.X += 1;
            }
        }

        if (direction == Vector2.Zero)
        {
            ArrowPanTime = 0;
            return false;
        }

        var now = Stopwatch.GetTimestamp();

        // The first frame of a press has no previous frame to time against
        var frameTime = 1f / 60;

        if (ArrowPanTime != 0)
        {
            frameTime = MathF.Min((float)Stopwatch.GetElapsedTime(ArrowPanTime, now).TotalSeconds, 0.1f);
        }

        ArrowPanTime = now;

        var speed = ArrowPanSpeed;

        if (input.Shift)
        {
            speed *= 4;
        }
        else if (input.Ctrl)
        {
            speed *= 2;
        }

        PanBy(direction * speed * frameTime);
        ui.RequestFrame();
        return true;
    }

    protected override string? GetSidebarFooter()
    {
        if (Scale != ZoomTextScale)
        {
            ZoomTextScale = Scale;
            ZoomText = string.Create(CultureInfo.InvariantCulture, $"Zoom: {Scale * 100:0.0}% (scroll to change)");
        }

        return ZoomText;
    }

    protected override void HandleInput(Ui ui, Node node)
    {
        var rect = node.Rect;
        var size = new Vector2(rect.Width, rect.Height);
        var mouse = new Vector2(ui.Input.MouseX - rect.X, ui.Input.MouseY - rect.Y);
        var changed = false;

        // A tab shown again is not laid out for its first frame, which must not recentre the image
        if (size.X > 0 && size.Y > 0 && size != ViewSize)
        {
            ViewSize = size;
            changed = Fitted;
        }

        // The first finger of a pinch also arrives as the mouse
        var mouseInput = !ui.Input.GestureActive;

        if (mouseInput && node.OnDoubleClick())
        {
            Fitted = true;
            changed = true;
        }
        else if (mouseInput && node.OnPress())
        {
            Dragging = true;
            LastMouse = mouse;
        }

        if (!ui.Input.MouseDown || !mouseInput)
        {
            Dragging = false;
        }

        if (Dragging && mouse != LastMouse)
        {
            StopZoomEase();
            Position -= mouse - LastMouse;
            LastMouse = mouse;
            MovedFromOrigin |= !IsZoomedIn;
            Fitted = false;
            changed = true;
        }

        var wheel = node.OnHover() ? ui.Input.WheelY : 0;

        // Shift scrolls the image vertically and Ctrl horizontally
        if (wheel != 0 && (ui.Input.Shift || ui.Input.Ctrl))
        {
            var step = ui.Input.Alt ? 2 * WheelPanStep : WheelPanStep;
            step *= -MathF.Sign(wheel);

            if (ui.Input.Shift)
            {
                PanBy(new Vector2(0, step));
            }
            else
            {
                PanBy(new Vector2(step, 0));
            }

            wheel = 0;
            changed = true;
        }

        if (PanWithArrowKeys(ui))
        {
            changed = true;
        }

        if (!ui.TextFocused && node.OnHover())
        {
            // Keys zoom about the middle of the view
            if (ui.Input.CtrlPressed(UiKey.Plus))
            {
                wheel = 1;
                mouse = size / 2;
            }
            else if (ui.Input.CtrlPressed(UiKey.Minus))
            {
                wheel = -1;
                mouse = size / 2;
            }
            else if (ui.Input.CtrlPressed(UiKey.Zero))
            {
                StartZoomEase();
                Fitted = true;
                changed = true;
            }
            else if (ui.Input.CtrlPressed(UiKey.S) && Resource?.DataBlock is not PostProcessing)
            {
                SaveToDisk(ui);
            }
        }

        var input = ui.Input;

        if ((input.GestureZoom != 1 || input.GesturePan != Vector2.Zero) && rect.Contains(input.GestureCenter.X, input.GestureCenter.Y))
        {
            StopZoomEase();
            var center = input.GestureCenter - new Vector2(rect.X, rect.Y);
            var previous = center - input.GesturePan;
            var scale = Math.Clamp(Scale * input.GestureZoom, MinScale, MaxScale);

            // Keep the image pixel between the fingers under them as they move and spread
            Position = ((previous + Position) / Scale * scale) - center;
            Scale = scale;
            MovedFromOrigin |= input.GesturePan != Vector2.Zero && !IsZoomedIn;
            Dragging = false;
            Fitted = false;
            changed = true;
        }

        if (wheel != 0)
        {
            StartZoomEase();
            var scale = Math.Clamp(Scale * MathF.Pow(ZoomStep, wheel), MinScale, MaxScale);

            // Keep the image pixel under the cursor in place
            Position = ((mouse + Position) / Scale * scale) - mouse;
            Scale = scale;
            Fitted = false;
            changed = true;
        }

        Fit();

        var unclamped = Position;
        ClampPosition();
        changed |= Position != unclamped;

        if (UpdateShownView(ui.DeltaTime))
        {
            ui.RequestFrame();
            changed = true;
        }

        if (changed)
        {
            Invalidate();
        }
    }

    protected override void Load(RendererContext context)
    {
        var start = Stopwatch.GetTimestamp();

        if (Resource?.DataBlock is PostProcessing postProcessing)
        {
            var resolution = postProcessing.GetColorCorrectionLUTDimension();
            Texture = RenderTexture.Create3D(TextureTarget.Texture3D, resolution, resolution, resolution, ImageFormat.RGBA8888, 1, "ColorCorrectionLUT");
            GL.TextureSubImage3D(Texture.Handle, 0, 0, 0, 0, resolution, resolution, resolution, PixelFormat.Rgba, PixelType.UnsignedByte, postProcessing.GetColorCorrectionLUT());
            Shader = context.ShaderLoader.LoadShader("texture_decode", (GetTextureTypeDefine(Texture.Target), 1));
            return;
        }

        if (Bitmap != null)
        {
            Texture = MaterialLoader.LoadBitmapTexture(Bitmap);
            Bitmap.Dispose();
            Bitmap = null;
        }
        else
        {
            var data = (Texture)Resource!.DataBlock!;
            Texture = context.MaterialLoader.LoadTexture(Resource);

            // Sample only the actual rect of a block padded upload
            if (Texture.Width == data.Width && Texture.Height == data.Height)
            {
                UvScale = ImageSize / new Vector2(Texture.Width, Texture.Height);
            }
        }

        Shader = context.ShaderLoader.LoadShader("texture_decode", (GetTextureTypeDefine(Texture.Target), 1));
        RenderThread.Log("texture uploaded and shader requested", start);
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
        RenderPosition = ShownPosition;
        RenderScale = ShownScale;
        (RenderChannels, RenderSplit) = ChannelOptions[ChannelIndex];
        RenderMip = Mip;
        RenderDepth = DepthIndex;
        RenderCubeFace = CubeFace;
        RenderProjection = (CubemapProjection)Projection;
        RenderSoftwareDecode = SoftwareDecode;
        RenderTiling = ShowTiling;
        RenderDecodeFlags = DecodeFlags;
        SnapshotSprites();
        RenderLinear = FilteringIndex == 1;
    }

    protected override void Render(RendererContext context, Framebuffer target)
    {
        var start = Stopwatch.GetTimestamp();

        SavePending(context);
        UploadForDecodeMode(context);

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

        if (AppliedTiling != RenderTiling)
        {
            AppliedTiling = RenderTiling;
            texture.SetWrapMode(RenderTiling ? RsTextureAddressMode.Wrap : RsTextureAddressMode.Clamp);
        }

        target.BindAndClear();
        DrawImage(context, target, RenderPosition, RenderScale, capture: false, RenderDecodeFlags);

        if (!LoggedFirstFrame)
        {
            LoggedFirstFrame = true;
            RenderThread.Log("first texture frame submitted (includes shader link)", start);
        }
    }

    /// <summary>Uploads the texture again when software decoding was turned on or off, or decodes another part of it.</summary>
    private void UploadForDecodeMode(RendererContext context)
    {
        if (Resource?.DataBlock is not Texture data)
        {
            return;
        }

        (int, int, int, TextureCodec)? wanted = null;

        if (RenderSoftwareDecode)
        {
            wanted = (RenderMip, RenderDepth, RenderCubeFace, RenderDecodeFlags & SoftwareDecodeOnlyFlags);
        }

        if (wanted == UploadedSoftware)
        {
            return;
        }

        Texture?.Delete();
        AppliedLinear = null;
        AppliedTiling = null;
        UploadedSoftware = wanted;

        if (wanted is var (mip, depth, face, flags))
        {
            using var bitmap = data.GenerateBitmap((uint)depth, (Texture.CubemapFace)face, (uint)mip, flags);
            Texture = MaterialLoader.LoadBitmapTexture(bitmap);
            UvScale = Vector2.One;
        }
        else
        {
            Texture = context.MaterialLoader.LoadTexture(Resource);
            UvScale = Texture.Width == data.Width && Texture.Height == data.Height ? ImageSize / new Vector2(Texture.Width, Texture.Height) : Vector2.One;
        }

        Shader = context.ShaderLoader.LoadShader("texture_decode", (GetTextureTypeDefine(Texture.Target), 1));
    }

    /// <summary>Draws the image as the view shows it, or for <paramref name="capture"/> at its full size without the checkerboard.</summary>
    private void DrawImage(RendererContext context, Framebuffer target, Vector2 position, float scale, bool capture, TextureCodec decodeFlags)
    {
        GraphicsContext.RenderState.SetViewport(0, 0, target.Width, target.Height);
        GL.DepthMask(false);
        GL.Disable(EnableCap.DepthTest);

        var shader = Shader!;
        var texture = Texture!;
        var spriteDisplay = RenderSpriteDisplay;

        // A saved image holds the whole sheet rather than its outline
        if (capture && spriteDisplay == SpriteSheetDisplay.OutlineFrame)
        {
            spriteDisplay = SpriteSheetDisplay.FullSheet;
        }

        shader.Use();
        shader.SetUniform("g_bTextureViewer", true);
        shader.SetUniform("g_vViewportSize", new Vector2(target.Width, target.Height));
        shader.SetUniform("g_vCheckerboardTheme", Rgba.ToVector3(CheckerboardColor));
        shader.SetUniform("g_bCapturingScreenshot", capture);
        shader.SetUniform("g_vViewportPosition", position);
        shader.SetUniform("g_flScale", scale);
        shader.SetTexture("g_tInputTexture", texture);
        // A software decoded texture holds only the selected mip, slice and face
        var software = UploadedSoftware != null;
        shader.SetUniform("g_vInputTextureSize", new Vector4(ImageSize.X, ImageSize.Y, texture.Depth, texture.NumMipLevels));
        shader.SetUniform("g_vTextureUvScale", UvScale);
        shader.SetUniform("g_nSelectedMip", software ? 0 : RenderMip);
        shader.SetUniform("g_nSelectedDepth", software ? 0 : RenderDepth);
        shader.SetUniform("g_nSelectedCubeFace", software ? 0 : RenderCubeFace);
        shader.SetUniform("g_nSelectedChannels", RenderChannels.PackedValue);
        shader.SetUniform("g_bVisualizeTiling", RenderTiling);
        shader.SetUniform("g_nChannelSplitMode", (int)RenderSplit);
        shader.SetUniform("g_nCubemapProjectionType", (int)RenderProjection);
        shader.SetUniform("g_nSpriteSheetMode", (int)spriteDisplay);
        shader.SetUniform("g_vSpriteFrameMinMax", RenderFrameRect);
        shader.SetUniform("g_vSpriteCroppedMinMax", RenderCroppedRect);
        shader.SetUniform("g_nDecodeFlags", (int)decodeFlags);

        GL.BindVertexArray(context.MeshBufferCache.EmptyVAO);
        GL.DrawArrays(PrimitiveType.Triangles, 0, 3);
    }

    protected override void Unload()
    {
        Bitmap?.Dispose();
        Texture?.Delete();
    }
}
