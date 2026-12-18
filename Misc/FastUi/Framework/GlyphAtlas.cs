namespace FastUi;

/// <summary>A premultiplied RGBA bitmap placed in the atlas, drawn at its pixel size.</summary>
internal readonly record struct AtlasImage(Vector4 Uv, ushort Layer, int Width, int Height);

/// <summary>
/// Premultiplied RGBA8 texture array filled with shelf-packed glyphs and images. Packing is CPU only,
/// uploads wait for <see cref="Flush"/> on the GL thread.
/// </summary>
internal sealed unsafe class GlyphAtlas
{
    public const int Size = 1024;
    private const int Padding = 1;
    private const int WhiteSize = 4;

    private readonly List<(int X, int Y, int Layer, int Width, int Height, byte[] Pixels)> PendingUploads = [];

    private int ShelfX = WhiteSize + Padding;
    private int ShelfY;
    private int ShelfHeight = WhiteSize;
    private int CurrentLayer;
    private int LayerCapacity;
    private uint Texture;

    /// <summary>UV rect inside the white block at layer 0, used by every untextured shape.</summary>
    public Vector4 WhiteUv { get; } = new Vector4(1f / Size, 1f / Size, 3f / Size, 3f / Size);

    public GlyphAtlas()
    {
        var white = new byte[WhiteSize * WhiteSize * 4];
        Array.Fill(white, (byte)255);
        PendingUploads.Add((0, 0, 0, WhiteSize, WhiteSize, white));
    }

    public static Vector4 GetUv(in Glyph glyph)
    {
        const float InvSize = 1f / Size;
        return new Vector4(glyph.AtlasX * InvSize, glyph.AtlasY * InvSize, (glyph.AtlasX + glyph.Width) * InvSize, (glyph.AtlasY + glyph.Height) * InvSize);
    }

    /// <summary>Places a premultiplied RGBA bitmap, see <see cref="Add"/>.</summary>
    public AtlasImage AddImage(int width, int height, byte[] pixels)
    {
        const float InvSize = 1f / Size;
        var (x, y, layer) = Add(width, height, pixels);
        return new AtlasImage(new Vector4(x * InvSize, y * InvSize, (x + width) * InvSize, (y + height) * InvSize), layer, width, height);
    }

    /// <summary>Reserves space for a premultiplied RGBA bitmap and queues its upload.</summary>
    public (ushort X, ushort Y, ushort Layer) Add(int width, int height, byte[] pixels)
    {
        if (ShelfX + width + Padding > Size)
        {
            ShelfY += ShelfHeight + Padding;
            ShelfX = 0;
            ShelfHeight = 0;
        }

        if (ShelfY + height > Size)
        {
            CurrentLayer++;
            ShelfX = 0;
            ShelfY = 0;
            ShelfHeight = 0;
        }

        var x = ShelfX;
        var y = ShelfY;
        ShelfX += width + Padding;
        ShelfHeight = Math.Max(ShelfHeight, height);

        PendingUploads.Add((x, y, CurrentLayer, width, height, pixels));
        return ((ushort)x, (ushort)y, (ushort)CurrentLayer);
    }

    /// <summary>Uploads queued bitmaps, growing the texture array when packing moved past its layers.</summary>
    public void Flush()
    {
        if (PendingUploads.Count == 0)
        {
            return;
        }

        if (CurrentLayer >= LayerCapacity)
        {
            Grow(Math.Max(2, (int)BitOperations.RoundUpToPowerOf2((uint)CurrentLayer + 1)));
        }

        Gl.PixelStorei(Gl.UNPACK_ALIGNMENT, 1);

        foreach (var (x, y, layer, width, height, pixels) in PendingUploads)
        {
            fixed (byte* data = pixels)
            {
                Gl.TextureSubImage3D(Texture, 0, x, y, layer, width, height, 1, Gl.RGBA, Gl.UNSIGNED_BYTE, data);
            }
        }

        PendingUploads.Clear();
    }

    private void Grow(int layers)
    {
        uint texture;
        Gl.CreateTextures(Gl.TEXTURE_2D_ARRAY, 1, &texture);
        Gl.TextureStorage3D(texture, 1, Gl.RGBA8, Size, Size, layers);
        Gl.TextureParameteri(texture, Gl.TEXTURE_MIN_FILTER, Gl.NEAREST);
        Gl.TextureParameteri(texture, Gl.TEXTURE_MAG_FILTER, Gl.NEAREST);
        Gl.TextureParameteri(texture, Gl.TEXTURE_WRAP_S, Gl.CLAMP_TO_EDGE);
        Gl.TextureParameteri(texture, Gl.TEXTURE_WRAP_T, Gl.CLAMP_TO_EDGE);

        if (Texture != 0)
        {
            Gl.CopyImageSubData(Texture, Gl.TEXTURE_2D_ARRAY, 0, 0, 0, 0, texture, Gl.TEXTURE_2D_ARRAY, 0, 0, 0, 0, Size, Size, LayerCapacity);
            var old = Texture;
            Gl.DeleteTextures(1, &old);
        }

        Texture = texture;
        LayerCapacity = layers;
    }

    public void Bind(uint unit) => Gl.BindTextureUnit(unit, Texture);
}
