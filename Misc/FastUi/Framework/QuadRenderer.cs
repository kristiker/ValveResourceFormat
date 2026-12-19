using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace FastUi;

/// <summary>
/// One UI quad. Shapes sample the white texel of the atlas, glyphs sample their own coverage.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct QuadInstance
{
    /// <summary>Min and max corner in framebuffer pixels, top-left origin.</summary>
    public Vector4 Rect;

    /// <summary>Min and max atlas UV.</summary>
    public Vector4 Uv;

    /// <summary>
    /// Corner radius, border width (0 fills), edge softness in pixels, atlas layer. A negative radius marks a glyph
    /// whose texel holds the coverage of each subpixel.
    /// </summary>
    public Vector4 Shape;

    /// <summary>RGBA8 color at the top edge.</summary>
    public uint ColorTop;

    /// <summary>RGBA8 color at the bottom edge.</summary>
    public uint ColorBottom;
}

/// <summary>
/// Instances drawn with one scissor rect; <paramref name="Texture"/> is an external 2D texture, 0 for the atlas, and
/// <paramref name="Live"/> one whose handle is read when drawn.
/// </summary>
internal readonly record struct DrawBatch(RectI Clip, int First, int Count, uint Texture, LiveTexture? Live)
{
    public uint TextureHandle => Live?.Handle ?? Texture;
}

/// <summary>Integer pixel rect, top-left origin.</summary>
internal readonly record struct RectI(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;

    public RectI Intersect(RectI other)
    {
        var x0 = Math.Max(X, other.X);
        var y0 = Math.Max(Y, other.Y);
        var x1 = Math.Min(Right, other.Right);
        var y1 = Math.Min(Bottom, other.Bottom);
        return new RectI(x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
    }

    public bool Contains(float x, float y) => x >= X && y >= Y && x < Right && y < Bottom;
}

/// <summary>
/// Per-frame list of quads, split into batches only where the clip rect changes.
/// </summary>
internal sealed class DrawList
{
    public QuadInstance[] Instances = new QuadInstance[4096];
    public int Count;
    public readonly List<DrawBatch> Batches = [];

    /// <summary>Live textures drawn, for the host to take their new images.</summary>
    public readonly List<LiveTexture> LiveTextures = [];

    private readonly Stack<RectI> ClipStack = new();
    private RectI CurrentClip;
    private uint CurrentTexture;
    private LiveTexture? CurrentLive;
    private int BatchStart;

    public GlyphAtlas Atlas { get; }

    public DrawList(GlyphAtlas atlas)
    {
        Atlas = atlas;
    }

    public void Begin(int width, int height)
    {
        Count = 0;
        BatchStart = 0;
        Batches.Clear();
        LiveTextures.Clear();
        ClipStack.Clear();
        CurrentClip = new RectI(0, 0, width, height);
        CurrentTexture = 0;
        CurrentLive = null;
    }

    public void End() => CloseBatch();

    public RectI Clip => CurrentClip;

    public void PushClip(RectI rect)
    {
        ClipStack.Push(CurrentClip);
        SetClip(CurrentClip.Intersect(rect));
    }

    public void PopClip() => SetClip(ClipStack.Pop());

    private void SetClip(RectI clip)
    {
        if (clip == CurrentClip)
        {
            return;
        }

        CloseBatch();
        CurrentClip = clip;
    }

    private void CloseBatch()
    {
        if (Count > BatchStart)
        {
            Batches.Add(new DrawBatch(CurrentClip, BatchStart, Count - BatchStart, CurrentTexture, CurrentLive));
        }

        BatchStart = Count;
    }

    /// <summary>Binds an external texture for the current batch; atlas quads keep any binding, so a batch only breaks between two different external textures.</summary>
    private void SetTexture(uint texture, LiveTexture? live)
    {
        if (texture == CurrentTexture && live == CurrentLive)
        {
            return;
        }

        if (CurrentTexture != 0 || CurrentLive != null)
        {
            CloseBatch();
        }

        CurrentTexture = texture;
        CurrentLive = live;
    }

    /// <summary>
    /// Draws a region of an external GL 2D texture holding premultiplied colour, with <paramref name="uv"/> as
    /// (left, top, right, bottom). <paramref name="opaque"/> ignores the texture's alpha. Batches break wherever the texture changes.
    /// </summary>
    public void Texture(float x, float y, float width, float height, uint texture, Vector4 uv, uint tint = 0xFFFFFFFF, bool opaque = false, float radius = 0)
    {
        SetTexture(texture, null);
        AddTextureQuad(x, y, width, height, uv, tint, opaque, radius);
    }

    /// <summary>Draws a region of a <see cref="LiveTexture"/>, as <see cref="Texture(float, float, float, float, uint, Vector4, uint, bool, float)"/> does.</summary>
    public void Texture(float x, float y, float width, float height, LiveTexture texture, Vector4 uv, uint tint = 0xFFFFFFFF, bool opaque = false, float radius = 0)
    {
        SetTexture(0, texture);

        if (!LiveTextures.Contains(texture))
        {
            LiveTextures.Add(texture);
        }

        AddTextureQuad(x, y, width, height, uv, tint, opaque, radius);
    }

    private void AddTextureQuad(float x, float y, float width, float height, Vector4 uv, uint tint, bool opaque, float radius)
    {
        ref var instance = ref Next();
        instance.Rect = new Vector4(x, y, x + width, y + height);
        instance.Uv = uv;

        // The opaque flag goes in the layer, as the third component pads the quad for soft edges
        instance.Shape = new Vector4(radius, 0, 0, opaque ? OpaqueExternalTextureLayer : ExternalTextureLayer);
        instance.ColorTop = tint;
        instance.ColorBottom = tint;
    }

    /// <summary>Layer value that makes the shader sample the batch's external texture instead of the atlas.</summary>
    public const float ExternalTextureLayer = -1;

    /// <summary>Layer value for an external texture whose alpha is ignored, such as a rendered view.</summary>
    private const float OpaqueExternalTextureLayer = -2;

    /// <summary>Radius value that makes the shader blend each colour channel by its own subpixel coverage.</summary>
    private const float SubpixelGlyph = -1;

    public void Rect(float x, float y, float width, float height, uint color, float radius = 0)
        => Add(x, y, width, height, color, color, radius, 0, 0);

    public void Gradient(float x, float y, float width, float height, uint top, uint bottom, float radius = 0)
        => Add(x, y, width, height, top, bottom, radius, 0, 0);

    public void Border(float x, float y, float width, float height, uint color, float thickness, float radius = 0)
        => Add(x, y, width, height, color, color, radius, thickness, 0);

    /// <summary>
    /// Fills <paramref name="square"/> outside the circle of <paramref name="radius"/> around (<paramref name="centerX"/>,
    /// <paramref name="centerY"/>), to mask a corner of content that cannot round itself or to flare a tab into the page.
    /// </summary>
    public void OutsideCircle(RectI square, float centerX, float centerY, uint color, float radius)
    {
        // A ring whose corner arcs all share one centre is an annulus from radius to twice that
        PushClip(square);
        Border(centerX - (2 * radius), centerY - (2 * radius), 4 * radius, 4 * radius, color, radius, 2 * radius);
        PopClip();
    }

    /// <summary>Rounds the corners of content already drawn in <paramref name="rect"/> by covering them in the colour behind it.</summary>
    public void MaskCorners(RectI rect, uint color, float radius)
    {
        var size = (int)MathF.Ceiling(radius);
        OutsideCircle(new RectI(rect.X, rect.Y, size, size), rect.X + radius, rect.Y + radius, color, radius);
        OutsideCircle(new RectI(rect.Right - size, rect.Y, size, size), rect.Right - radius, rect.Y + radius, color, radius);
        OutsideCircle(new RectI(rect.X, rect.Bottom - size, size, size), rect.X + radius, rect.Bottom - radius, color, radius);
        OutsideCircle(new RectI(rect.Right - size, rect.Bottom - size, size, size), rect.Right - radius, rect.Bottom - radius, color, radius);
    }

    /// <summary>Soft drop shadow; the quad grows by <paramref name="softness"/> on every side.</summary>
    public void Shadow(float x, float y, float width, float height, uint color, float softness, float radius = 0)
        => Add(x, y, width, height, color, color, radius, 0, softness);

    /// <summary>
    /// Antialiased line segment <paramref name="width"/> pixels wide, coloured from <paramref name="fromColor"/> to
    /// <paramref name="toColor"/> along its length. Round caps let consecutive segments draw a joined polyline.
    /// </summary>
    public void Line(float x0, float y0, float x1, float y1, uint fromColor, uint toColor, float width, bool roundCaps = true)
    {
        if (((fromColor | toColor) & 0xFF000000) == 0)
        {
            return;
        }

        // A negative border marks a line: the rect holds its end points
        ref var instance = ref Next();
        instance.Rect = new Vector4(x0, y0, x1, y1);
        instance.Uv = Atlas.WhiteUv;
        instance.Shape = new Vector4(roundCaps ? 1 : 0, -width, 0, 0);
        instance.ColorTop = fromColor;
        instance.ColorBottom = toColor;
    }

    private void Add(float x, float y, float width, float height, uint top, uint bottom, float radius, float border, float softness)
    {
        if (((top | bottom) & 0xFF000000) == 0)
        {
            return;
        }

        ref var instance = ref Next();
        instance.Rect = new Vector4(x, y, x + width, y + height);
        instance.Uv = Atlas.WhiteUv;
        instance.Shape = new Vector4(radius, border, softness, 0);
        instance.ColorTop = top;
        instance.ColorBottom = bottom;
    }

    public void Glyph(float x, float y, in Glyph glyph, uint color)
    {
        ref var instance = ref Next();
        instance.Rect = new Vector4(x, y, x + glyph.Width, y + glyph.Height);
        instance.Uv = GlyphAtlas.GetUv(glyph);
        instance.Shape = new Vector4(SubpixelGlyph, 0, 0, glyph.Layer);
        instance.ColorTop = color;
        instance.ColorBottom = color;
    }

    /// <summary>Draws an atlas image at its pixel size, multiplied by <paramref name="tint"/>.</summary>
    public void Image(float x, float y, in AtlasImage image, uint tint = 0xFFFFFFFF)
    {
        ref var instance = ref Next();
        instance.Rect = new Vector4(x, y, x + image.Width, y + image.Height);
        instance.Uv = image.Uv;
        instance.Shape = new Vector4(0, 0, 0, image.Layer);
        instance.ColorTop = tint;
        instance.ColorBottom = tint;
    }

    /// <summary>Draws one line of text with its top at <paramref name="y"/>, cut with an ellipsis past <paramref name="maxWidth"/>.</summary>
    public void Text(Font font, ReadOnlySpan<char> text, float x, float y, uint color, float maxWidth = float.MaxValue)
    {
        var penX = MathF.Round(x);
        var baseline = MathF.Round(y) + font.Ascender;
        var limit = x + maxWidth;
        var truncated = font.Measure(text) > maxWidth;
        var previous = default(Glyph);

        if (truncated)
        {
            limit -= font.GetGlyph('\u2026').Advance;
        }
        else
        {
            limit = float.MaxValue;
        }

        foreach (var rune in text.EnumerateRunes())
        {
            // A copy, since rasterizing another phase can grow the glyph cache
            var glyph = font.GetGlyph(rune.Value);
            var glyphX = penX + font.GetKerning(previous, glyph);

            if (glyphX + glyph.Advance > limit)
            {
                break;
            }

            GlyphAt(font, rune.Value, glyphX, baseline, color);
            penX = glyphX + glyph.Advance;
            previous = glyph;
        }

        if (truncated)
        {
            GlyphAt(font, '\u2026', penX + font.GetKerning(previous, font.GetGlyph('\u2026')), baseline, color);
        }
    }

    /// <summary>Draws a glyph with its pen at <paramref name="penX"/>, snapped to the nearest subpixel.</summary>
    private void GlyphAt(Font font, int codepoint, float penX, float baseline, uint color)
    {
        var subpixel = (int)MathF.Round(penX * Font.Phases);
        var pixel = (int)MathF.Floor((float)subpixel / Font.Phases);
        ref readonly var glyph = ref font.GetGlyph(codepoint, subpixel - (pixel * Font.Phases));

        if (glyph.Width > 0)
        {
            Glyph(pixel + glyph.BearingX, baseline - glyph.BearingY, glyph, color);
        }
    }

    private ref QuadInstance Next()
    {
        if (Count == Instances.Length)
        {
            Array.Resize(ref Instances, Instances.Length * 2);
        }

        return ref Instances[Count++];
    }

    /// <summary>True when this frame would draw exactly what <paramref name="other"/> drew.</summary>
    public bool ContentEquals(DrawList other)
    {
        if (Count != other.Count || Batches.Count != other.Batches.Count)
        {
            return false;
        }

        for (var i = 0; i < Batches.Count; i++)
        {
            if (Batches[i] != other.Batches[i])
            {
                return false;
            }
        }

        return MemoryMarshal.AsBytes(Instances.AsSpan(0, Count)).SequenceEqual(MemoryMarshal.AsBytes(other.Instances.AsSpan(0, Count)));
    }
}

/// <summary>
/// Draws a <see cref="DrawList"/> with one instanced triangle strip per batch from a persistently mapped ring buffer.
/// </summary>
internal sealed unsafe class QuadRenderer
{
    private const int RingSegments = 3;

    private const string VertexShader = """
        #version 460 core

        layout(location = 0) in vec4 inRect;
        layout(location = 1) in vec4 inUv;
        layout(location = 2) in vec4 inShape;
        layout(location = 3) in vec4 inColorTop;
        layout(location = 4) in vec4 inColorBottom;

        layout(location = 0) uniform vec2 uViewportSize;

        out vec2 vUv;
        out vec2 vLocalPos;
        out vec4 vColor;
        flat out vec2 vHalfSize;
        flat out vec4 vShape;

        void main()
        {
            // Strip order 0..3 = (0,0) (1,0) (0,1) (1,1)
            vec2 corner = vec2(gl_VertexID & 1, gl_VertexID >> 1);

            if (inShape.y < 0.0)
            {
                // Line segment: a box along the segment, padded a pixel for antialiasing
                vec2 delta = inRect.zw - inRect.xy;
                float segmentLength = length(delta);
                vec2 along = segmentLength > 0.0001 ? delta / segmentLength : vec2(1.0, 0.0);
                vec2 across = vec2(-along.y, along.x);
                float halfWidth = -inShape.y * 0.5;
                float cap = inShape.x > 0.0 ? halfWidth : 0.0;

                vHalfSize = vec2(segmentLength * 0.5 + cap, halfWidth);
                vLocalPos = (corner * 2.0 - 1.0) * (vHalfSize + 1.0);
                vUv = mix(inUv.xy, inUv.zw, corner);
                vShape = vec4(max(cap, 0.001), 0.0, 0.0, inShape.w);

                vec4 lineColor = mix(inColorTop, inColorBottom, corner.x);
                vColor = vec4(lineColor.rgb * lineColor.a, lineColor.a);

                vec2 linePosition = (inRect.xy + inRect.zw) * 0.5 + along * vLocalPos.x + across * vLocalPos.y;
                gl_Position = vec4(linePosition / uViewportSize * vec2(2.0, -2.0) + vec2(-1.0, 1.0), 0.0, 1.0);
                return;
            }

            vec2 pad = vec2(inShape.z);
            vec2 position = mix(inRect.xy - pad, inRect.zw + pad, corner);

            vec2 center = (inRect.xy + inRect.zw) * 0.5;
            vLocalPos = position - center;
            vHalfSize = (inRect.zw - inRect.xy) * 0.5;
            vUv = mix(inUv.xy, inUv.zw, corner);
            vShape = inShape;

            vec4 color = mix(inColorTop, inColorBottom, corner.y);
            vColor = vec4(color.rgb * color.a, color.a);

            gl_Position = vec4(position / uViewportSize * vec2(2.0, -2.0) + vec2(-1.0, 1.0), 0.0, 1.0);
        }
        """;

    private const string FragmentShader = """
        #version 460 core

        layout(binding = 0) uniform sampler2DArray uAtlas;
        layout(binding = 1) uniform sampler2D uExternal;

        in vec2 vUv;
        in vec2 vLocalPos;
        in vec4 vColor;
        flat in vec2 vHalfSize;
        flat in vec4 vShape;

        // Dual-source blending: the destination is kept by one minus the second output, per channel
        layout(location = 0, index = 0) out vec4 outColor;
        layout(location = 0, index = 1) out vec4 outBlend;

        float RoundedBoxDistance(vec2 position, vec2 halfSize, float radius)
        {
            vec2 q = abs(position) - halfSize + radius;
            return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - radius;
        }

        void main()
        {
            // Premultiplied texel: white for shapes, white coverage for glyphs, colour for images
            vec4 texel = vShape.w < 0.0 ? texture(uExternal, vUv) : texture(uAtlas, vec3(vUv, vShape.w));

            if (vShape.w < -1.5)
            {
                texel.a = 1.0;
            }
            float coverage = 1.0;

            float radius = vShape.x;
            float border = vShape.y;
            float softness = vShape.z;

            if (radius > 0.0 || border > 0.0 || softness > 0.0)
            {
                float distance = RoundedBoxDistance(vLocalPos, vHalfSize, min(radius, min(vHalfSize.x, vHalfSize.y)));

                float shape = softness > 0.0
                    ? 1.0 - smoothstep(-softness, softness, distance)
                    : clamp(0.5 - distance, 0.0, 1.0);

                if (border > 0.0)
                {
                    shape *= clamp(distance + border + 0.5, 0.0, 1.0);
                }

                coverage *= shape;
            }

            outColor = vColor * texel * coverage;

            // A subpixel glyph covers each channel by its own amount, everything else by its alpha
            outBlend = vShape.x < 0.0 ? vColor.a * texel : vec4(outColor.a);
        }
        """;

    private readonly uint Program;
    private readonly uint VertexArray;
    private uint Buffer;
    private QuadInstance* Mapped;
    private int SegmentCapacity;
    private int Segment;
    private readonly nint[] Fences = new nint[RingSegments];

    /// <param name="coldShaders">Adds a random comment to the sources so the driver shader cache misses.</param>
    public QuadRenderer(bool coldShaders)
    {
        var salt = coldShaders ? $"\n// {Guid.NewGuid():N}\n" : string.Empty;
        Program = LinkProgram(VertexShader + salt, FragmentShader + salt);

        uint vao;
        Gl.CreateVertexArrays(1, &vao);
        VertexArray = vao;

        SetupAttribute(0, nameof(QuadInstance.Rect), 4, Gl.FLOAT, normalized: false);
        SetupAttribute(1, nameof(QuadInstance.Uv), 4, Gl.FLOAT, normalized: false);
        SetupAttribute(2, nameof(QuadInstance.Shape), 4, Gl.FLOAT, normalized: false);
        SetupAttribute(3, nameof(QuadInstance.ColorTop), 4, Gl.UNSIGNED_BYTE, normalized: true);
        SetupAttribute(4, nameof(QuadInstance.ColorBottom), 4, Gl.UNSIGNED_BYTE, normalized: true);
        Gl.VertexArrayBindingDivisor(VertexArray, 0, 1);

        CreateRing(16384);
    }

    /// <summary>Deletes the GL objects; call with the context the renderer was created on current.</summary>
    public void Delete()
    {
        for (var i = 0; i < RingSegments; i++)
        {
            WaitFence(i);
        }

        var buffer = Buffer;
        var vertexArray = VertexArray;
        Gl.DeleteBuffers(1, &buffer);
        Gl.DeleteVertexArrays(1, &vertexArray);
        Gl.DeleteProgram(Program);
        Buffer = 0;
    }

    private void SetupAttribute(uint location, string field, int components, uint type, bool normalized)
    {
        var offset = (uint)Marshal.OffsetOf<QuadInstance>(field);
        Gl.EnableVertexArrayAttrib(VertexArray, location);
        Gl.VertexArrayAttribFormat(VertexArray, location, components, type, normalized ? (byte)1 : (byte)0, offset);
        Gl.VertexArrayAttribBinding(VertexArray, location, 0);
    }

    private void CreateRing(int segmentCapacity)
    {
        for (var i = 0; i < RingSegments; i++)
        {
            WaitFence(i);
        }

        if (Buffer != 0)
        {
            var old = Buffer;
            Gl.DeleteBuffers(1, &old);
        }

        SegmentCapacity = segmentCapacity;
        var size = (nint)segmentCapacity * RingSegments * sizeof(QuadInstance);
        const uint Flags = Gl.MAP_WRITE_BIT | Gl.MAP_PERSISTENT_BIT | Gl.MAP_COHERENT_BIT;

        uint buffer;
        Gl.CreateBuffers(1, &buffer);
        Gl.NamedBufferStorage(buffer, size, null, Flags);
        Mapped = (QuadInstance*)Gl.MapNamedBufferRange(buffer, 0, size, Flags);
        Buffer = buffer;

        Gl.VertexArrayVertexBuffer(VertexArray, 0, Buffer, 0, sizeof(QuadInstance));
    }

    private void WaitFence(int segment)
    {
        var fence = Fences[segment];
        if (fence == 0)
        {
            return;
        }

        while (Gl.ClientWaitSync(fence, Gl.SYNC_FLUSH_COMMANDS_BIT, 1_000_000_000) == Gl.TIMEOUT_EXPIRED)
        {
        }

        Gl.DeleteSync(fence);
        Fences[segment] = 0;
    }

    /// <summary>Restores the state this renderer assumes, which other GL code in the context (such as an embedded 3D renderer) may have changed.</summary>
    private static void ResetState()
    {
        Gl.BindFramebuffer(Gl.FRAMEBUFFER, 0);
        Gl.ClipControl(Gl.LOWER_LEFT, Gl.NEGATIVE_ONE_TO_ONE);
        Gl.Disable(Gl.DEPTH_TEST);
        Gl.Disable(Gl.STENCIL_TEST);
        Gl.Disable(Gl.CULL_FACE);
        Gl.Disable(Gl.DEPTH_CLAMP);
        Gl.Disable(Gl.POLYGON_OFFSET_FILL);
        Gl.Disable(Gl.SAMPLE_ALPHA_TO_COVERAGE);
        Gl.Disable(Gl.FRAMEBUFFER_SRGB);
        Gl.DepthMask(0);
        Gl.ColorMask(1, 1, 1, 1);
        Gl.PolygonMode(Gl.FRONT_AND_BACK, Gl.FILL);
        Gl.BlendEquation(Gl.FUNC_ADD);
        Gl.BindSampler(0, 0);
        Gl.BindSampler(1, 0);
    }

    public void Render(DrawList list, int width, int height, uint clearColor)
    {
        ResetState();
        Gl.Viewport(0, 0, width, height);
        Gl.Disable(Gl.SCISSOR_TEST);
        Gl.ClearColor((clearColor & 0xFF) / 255f, ((clearColor >> 8) & 0xFF) / 255f, ((clearColor >> 16) & 0xFF) / 255f, 1f);
        Gl.Clear(Gl.COLOR_BUFFER_BIT);

        if (list.Count == 0)
        {
            return;
        }

        if (list.Count > SegmentCapacity)
        {
            CreateRing((int)BitOperations.RoundUpToPowerOf2((uint)list.Count));
        }

        Segment = (Segment + 1) % RingSegments;
        WaitFence(Segment);

        var baseInstance = Segment * SegmentCapacity;
        list.Instances.AsSpan(0, list.Count).CopyTo(new Span<QuadInstance>(Mapped + baseInstance, list.Count));

        Gl.UseProgram(Program);
        Gl.ProgramUniform2f(Program, 0, width, height);
        Gl.BindVertexArray(VertexArray);
        list.Atlas.Bind(0);
        Gl.Enable(Gl.BLEND);
        Gl.BlendFunc(Gl.ONE, Gl.ONE_MINUS_SRC1_COLOR);
        Gl.Enable(Gl.SCISSOR_TEST);

        foreach (var batch in list.Batches)
        {
            if (batch.Clip.Width <= 0 || batch.Clip.Height <= 0)
            {
                continue;
            }

            var texture = batch.TextureHandle;

            if (texture != 0)
            {
                Gl.BindTextureUnit(1, texture);
            }

            Gl.Scissor(batch.Clip.X, height - batch.Clip.Bottom, batch.Clip.Width, batch.Clip.Height);
            Gl.DrawArraysInstancedBaseInstance(Gl.TRIANGLE_STRIP, 0, 4, batch.Count, (uint)(baseInstance + batch.First));
        }

        Fences[Segment] = Gl.FenceSync(Gl.SYNC_GPU_COMMANDS_COMPLETE, 0);
    }

    private static uint LinkProgram(string vertexSource, string fragmentSource)
    {
        var vertex = CompileShader(Gl.VERTEX_SHADER, vertexSource);
        var fragment = CompileShader(Gl.FRAGMENT_SHADER, fragmentSource);

        var program = Gl.CreateProgram();
        Gl.AttachShader(program, vertex);
        Gl.AttachShader(program, fragment);
        Gl.LinkProgram(program);
        Gl.DeleteShader(vertex);
        Gl.DeleteShader(fragment);

        int status;
        Gl.GetProgramiv(program, Gl.LINK_STATUS, &status);
        if (status == 0)
        {
            throw new InvalidOperationException($"Program link failed: {GetLog(program, isProgram: true)}");
        }

        return program;
    }

    private static uint CompileShader(uint type, string source)
    {
        var shader = Gl.CreateShader(type);
        var bytes = Encoding.UTF8.GetBytes(source);

        fixed (byte* pointer = bytes)
        {
            var length = bytes.Length;
            var sources = pointer;
            Gl.ShaderSource(shader, 1, &sources, &length);
        }

        Gl.CompileShader(shader);

        int status;
        Gl.GetShaderiv(shader, Gl.COMPILE_STATUS, &status);
        if (status == 0)
        {
            throw new InvalidOperationException($"Shader compile failed: {GetLog(shader, isProgram: false)}");
        }

        return shader;
    }

    private static string GetLog(uint handle, bool isProgram)
    {
        var buffer = stackalloc byte[4096];
        int length;

        if (isProgram)
        {
            Gl.GetProgramInfoLog(handle, 4096, &length, buffer);
        }
        else
        {
            Gl.GetShaderInfoLog(handle, 4096, &length, buffer);
        }

        return Encoding.UTF8.GetString(buffer, length);
    }
}

/// <summary>Packs colors as the RGBA8 the shader reads.</summary>
internal static class Rgba
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Hex(uint rgb, byte alpha = 255) => ((rgb >> 16) & 0xFF) | (rgb & 0xFF00) | ((rgb & 0xFF) << 16) | ((uint)alpha << 24);

    public static uint WithAlpha(uint color, float alpha) => (color & 0x00FFFFFF) | ((uint)(((color >> 24) & 0xFF) * alpha) << 24);

    /// <summary>Packs red, green and blue from 0 to 1.</summary>
    public static uint FromVector3(Vector3 color, byte alpha = 255)
    {
        var bytes = Vector3.Clamp(color, Vector3.Zero, Vector3.One) * 255f;
        return (uint)MathF.Round(bytes.X) | ((uint)MathF.Round(bytes.Y) << 8) | ((uint)MathF.Round(bytes.Z) << 16) | ((uint)alpha << 24);
    }

    /// <summary>Red, green and blue from 0 to 1.</summary>
    public static Vector3 ToVector3(uint color) => new Vector3(color & 0xFF, (color >> 8) & 0xFF, (color >> 16) & 0xFF) / 255f;
}
