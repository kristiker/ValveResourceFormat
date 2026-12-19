using System.Runtime.InteropServices;
using System.Text;
using FreeTypeSharp;
using static FreeTypeSharp.FT;

namespace FastUi;

/// <summary>A rasterized glyph placed in the <see cref="GlyphAtlas"/>.</summary>
internal struct Glyph
{
    public float Advance;
    public short BearingX;
    public short BearingY;
    public ushort Width;
    public ushort Height;
    public ushort AtlasX;
    public ushort AtlasY;
    public ushort Layer;
}

/// <summary>
/// One FreeType face at one pixel size, hinted for the light target, with glyphs rasterized on first use.
/// </summary>
internal sealed unsafe class Font
{
    /// <summary>FT_LOAD_TARGET_LIGHT: vertical-only hinting keeps glyph shapes while snapping to the pixel grid.</summary>
    private const FT_LOAD LoadTargetLight = (FT_LOAD)(1 << 16);

    private static FT_LibraryRec_* Library;

    private readonly FT_FaceRec_* Face;
    public GlyphAtlas Atlas { get; }
    private readonly Dictionary<int, Glyph> Glyphs = [];
    private Glyph Missing;

    public int PixelSize { get; }
    public float Ascender { get; }
    public float LineHeight { get; }

    public Font(string path, int pixelSize, GlyphAtlas atlas)
    {
        Atlas = atlas;
        PixelSize = pixelSize;

        if (Library == null)
        {
            FT_LibraryRec_* library;
            Check(FT_Init_FreeType(&library));
            Library = library;
        }

        var pathBytes = Encoding.UTF8.GetBytes(path + '\0');
        FT_FaceRec_* face;

        fixed (byte* pathPointer = pathBytes)
        {
            Check(FT_New_Face(Library, pathPointer, 0, &face));
        }

        Face = face;
        Check(FT_Set_Pixel_Sizes(Face, 0, (uint)pixelSize));

        var metrics = Face->size->metrics;
        Ascender = MathF.Round(metrics.ascender / 64f);
        LineHeight = MathF.Round((metrics.ascender - metrics.descender) / 64f);

        Missing = Rasterize(0);
    }

    /// <summary>Rasterizes printable ASCII up front so the first frame does no FreeType work.</summary>
    public void Prewarm()
    {
        for (var c = ' '; c <= '~'; c++)
        {
            GetGlyph(c);
        }

        GetGlyph('\u2026');
    }

    public ref readonly Glyph GetGlyph(int codepoint)
    {
        ref var glyph = ref CollectionsMarshal.GetValueRefOrAddDefault(Glyphs, codepoint, out var exists);

        if (!exists)
        {
            var index = FT_Get_Char_Index(Face, (nuint)codepoint);
            glyph = index == 0 ? Missing : Rasterize(index);
        }

        return ref glyph;
    }

    public float Measure(ReadOnlySpan<char> text)
    {
        var width = 0f;

        foreach (var rune in text.EnumerateRunes())
        {
            width += GetGlyph(rune.Value).Advance;
        }

        return width;
    }

    private Glyph Rasterize(uint glyphIndex)
    {
        Check(FT_Load_Glyph(Face, glyphIndex, LoadTargetLight));
        var slot = Face->glyph;
        Check(FT_Render_Glyph(slot, FT_Render_Mode_.FT_RENDER_MODE_NORMAL));

        var bitmap = slot->bitmap;
        var glyph = new Glyph
        {
            Advance = MathF.Round(slot->advance.x / 64f),
            BearingX = (short)slot->bitmap_left,
            BearingY = (short)slot->bitmap_top,
            Width = (ushort)bitmap.width,
            Height = (ushort)bitmap.rows,
        };

        if (bitmap.width == 0 || bitmap.rows == 0)
        {
            return glyph;
        }

        // Premultiplied white: coverage goes into every channel
        var pixels = new byte[bitmap.width * bitmap.rows * 4];
        for (var row = 0; row < bitmap.rows; row++)
        {
            var source = new ReadOnlySpan<byte>(bitmap.buffer + row * bitmap.pitch, (int)bitmap.width);
            var target = pixels.AsSpan(row * (int)bitmap.width * 4);

            for (var column = 0; column < source.Length; column++)
            {
                target.Slice(column * 4, 4).Fill(source[column]);
            }
        }

        (glyph.AtlasX, glyph.AtlasY, glyph.Layer) = Atlas.Add((int)bitmap.width, (int)bitmap.rows, pixels);
        return glyph;
    }

    private static void Check(FT_Error error)
    {
        if (error != FT_Error.FT_Err_Ok)
        {
            throw new InvalidOperationException($"FreeType error {error}");
        }
    }

    /// <summary>Finds a monospace font installed on this system, for code and hex.</summary>
    public static string FindMonospaceFont()
    {
        string[] candidates = OperatingSystem.IsWindows()
            ? [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "consola.ttf")]
            : [
                "/usr/share/fonts/truetype/dejavu/DejaVuSansMono.ttf",
                "/usr/share/fonts/TTF/DejaVuSansMono.ttf",
                "/usr/share/fonts/dejavu-sans-mono-fonts/DejaVuSansMono.ttf",
                "/usr/share/fonts/truetype/liberation/LiberationMono-Regular.ttf",
                "/usr/share/fonts/truetype/noto/NotoSansMono-Regular.ttf",
            ];

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return FindSystemFont();
    }

    /// <summary>Finds a UI font installed on this system.</summary>
    public static string FindSystemFont()
    {
        string[] candidates = OperatingSystem.IsWindows()
            ? [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "segoeui.ttf")]
            : [
                "/usr/share/fonts/truetype/noto/NotoSans-Regular.ttf",
                "/usr/share/fonts/noto/NotoSans-Regular.ttf",
                "/usr/share/fonts/google-noto/NotoSans-Regular.ttf",
                "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
                "/usr/share/fonts/TTF/DejaVuSans.ttf",
                "/usr/share/fonts/dejavu-sans-fonts/DejaVuSans.ttf",
                "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf",
            ];

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException("No UI font found, tried: " + string.Join(", ", candidates));
    }
}
