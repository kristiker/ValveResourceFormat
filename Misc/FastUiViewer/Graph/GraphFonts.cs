namespace FastUi;

/// <summary>
/// The faces graph cards are drawn with, rasterized at every pixel size the zoom asks for and kept once loaded.
/// Text below <see cref="MinPixelSize"/> is not drawn.
/// </summary>
internal sealed class GraphFonts(GlyphAtlas atlas)
{
    public const int MinPixelSize = 4;

    private readonly Face Regular = new(atlas, "segoeui.ttf");
    private readonly Face Semibold = new(atlas, "seguisb.ttf");
    private readonly Face Italic = new(atlas, "segoeuii.ttf");

    /// <summary>Font of a node's title, 13.5 units tall.</summary>
    public Font? Title(float zoom) => Semibold.Get(13.5f * zoom);

    /// <summary>Font of a node's subtitle and of wire labels, 10.5 units tall.</summary>
    public Font? Small(float zoom) => Regular.Get(10.5f * zoom);

    /// <summary>Font of a node's rows, 12 units tall.</summary>
    public Font? Row(float zoom) => Regular.Get(12f * zoom);

    /// <summary>Font of a row carrying a message rather than data.</summary>
    public Font? Message(float zoom) => Italic.Get(12f * zoom);

    private sealed class Face(GlyphAtlas atlas, string windowsFile)
    {
        private readonly Dictionary<int, Font> Sizes = [];
        private string? Path;

        public Font? Get(float pixelSize)
        {
            // Round down so text never outgrows the cards, which were measured at the exact size
            var size = (int)(pixelSize + 0.01f);

            if (size < MinPixelSize)
            {
                return null;
            }

            if (!Sizes.TryGetValue(size, out var font))
            {
                Path ??= FindPath(windowsFile);
                font = new Font(Path, size, atlas);
                Sizes.Add(size, font);
            }

            return font;
        }

        private static string FindPath(string windowsFile)
        {
            if (OperatingSystem.IsWindows())
            {
                var path = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), windowsFile);

                if (File.Exists(path))
                {
                    return path;
                }
            }

            return Font.FindSystemFont();
        }
    }
}
