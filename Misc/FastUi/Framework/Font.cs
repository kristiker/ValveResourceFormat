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
/// One FreeType face at one pixel size, with glyphs rasterized on first use into red, green and blue coverage for the
/// subpixels of an RGB-striped display. As GDI ClearType does, rows are not antialiased, so hinted horizontal strokes
/// stay one solid row.
/// </summary>
internal sealed unsafe class Font
{
    /// <summary>FT_LOAD_TARGET_LCD | FT_LOAD_NO_BITMAP: hinting for horizontal subpixel rendering, from the outline only.</summary>
    private const FT_LOAD LoadFlags = (FT_LOAD)((3 << 16) | (1 << 3));

    /// <summary>Bilevel samples per pixel across, two per subpixel.</summary>
    private const int Oversample = 6;

    /// <summary>Weights out of 256 that spread each subpixel over its neighbours to cut colour fringes, centred on index 2.</summary>
    private static readonly int[] SubpixelFilter = [8, 77, 86, 77, 8];

    /// <summary>Coverage raised to the power 1/1.2, so the antialiased edges of thin stems do not wash out.</summary>
    private static readonly byte[] CoverageBoost = CreateCoverageBoost(1 / 1.2f);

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
        Check(FT_Load_Glyph(Face, glyphIndex, LoadFlags));
        var slot = Face->glyph;

        // Stretch the hinted outline across and rasterize it bilevel, keeping rows on or off
        var stretch = new FT_Matrix_ { xx = Oversample << 16, yy = 1 << 16 };
        FT_Outline_Transform(&slot->outline, &stretch);
        Check(FT_Render_Glyph(slot, FT_Render_Mode_.FT_RENDER_MODE_MONO));

        var bitmap = slot->bitmap;
        var glyph = new Glyph
        {
            Advance = MathF.Round(slot->advance.x / 64f),
            BearingY = (short)slot->bitmap_top,
            Height = (ushort)bitmap.rows,
        };

        if (bitmap.width == 0 || bitmap.rows == 0)
        {
            return glyph;
        }

        // Subpixels the samples fall in, widened by the filter, then rounded out to whole pixels
        var firstSubpixel = (slot->bitmap_left >> 1) - 2;
        var lastSubpixel = ((slot->bitmap_left + (int)bitmap.width - 1) >> 1) + 2;
        var firstPixel = (int)Math.Floor(firstSubpixel / 3.0);
        var width = (int)Math.Floor(lastSubpixel / 3.0) - firstPixel + 1;
        glyph.BearingX = (short)firstPixel;
        glyph.Width = (ushort)width;

        // Lit samples per subpixel, 0 to 2
        var samples = new int[width * 3];
        var pixels = new byte[width * bitmap.rows * 4];

        for (var row = 0; row < bitmap.rows; row++)
        {
            Array.Clear(samples);
            var source = bitmap.buffer + (row * bitmap.pitch);

            for (var column = 0; column < bitmap.width; column++)
            {
                if ((source[column >> 3] & (0x80 >> (column & 7))) != 0)
                {
                    samples[((slot->bitmap_left + column) >> 1) - (firstPixel * 3)]++;
                }
            }

            var target = pixels.AsSpan(row * width * 4, width * 4);

            for (var pixel = 0; pixel < width; pixel++)
            {
                var alpha = (byte)0;

                for (var channel = 0; channel < 3; channel++)
                {
                    var subpixel = (pixel * 3) + channel;
                    var sum = 0;

                    for (var tap = 0; tap < SubpixelFilter.Length; tap++)
                    {
                        var neighbour = subpixel + tap - 2;

                        if (neighbour >= 0 && neighbour < samples.Length)
                        {
                            sum += SubpixelFilter[tap] * samples[neighbour];
                        }
                    }

                    var coverage = CoverageBoost[sum * 255 / 512];
                    target[(pixel * 4) + channel] = coverage;
                    alpha = Math.Max(alpha, coverage);
                }

                // Largest subpixel coverage, for code that reads one coverage per pixel
                target[(pixel * 4) + 3] = alpha;
            }
        }

        (glyph.AtlasX, glyph.AtlasY, glyph.Layer) = Atlas.Add(width, (int)bitmap.rows, pixels);
        return glyph;
    }

    private static byte[] CreateCoverageBoost(float exponent)
    {
        var table = new byte[256];

        for (var i = 0; i < table.Length; i++)
        {
            table[i] = (byte)MathF.Round(MathF.Pow(i / 255f, exponent) * 255);
        }

        return table;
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
