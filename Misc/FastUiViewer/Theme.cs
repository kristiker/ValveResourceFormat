namespace FastUi;

/// <summary>Dark palette of the Source 2 Viewer GUI.</summary>
internal static class Theme
{
    public static readonly uint App = Rgba.Hex(0x161920);
    public static readonly uint AppMiddle = Rgba.Hex(0x222733);
    public static readonly uint AppSoft = Rgba.Hex(0x2C313D);
    public static readonly uint Border = Rgba.Hex(0x33394A);
    public static readonly uint Contrast = Rgba.Hex(0xFFFFFF);
    public static readonly uint ContrastSoft = Rgba.Hex(0x9E9FA4);
    public static readonly uint HoverAccent = Rgba.Hex(0x004297);
    public static readonly uint Accent = Rgba.Hex(0x63A1FF);
    public static readonly uint Hover = Rgba.Hex(0xFFFFFF, 16);
    public static readonly uint Folder = Rgba.Hex(0xE8B44C);
    public static readonly uint FolderShade = Rgba.Hex(0xC9932E);
    public static readonly uint File = Rgba.Hex(0x9AA0AC);

    /// <summary>Folder glyph drawn into a node of 16 by 14 times <paramref name="scale"/>.</summary>
    public static Node FolderIcon(Node icon, float scale = 1)
        => icon.FillRect(0, 0, 7 * scale, 3 * scale, Folder, scale).FillGradient(0, 2 * scale, 16 * scale, 12 * scale, Folder, FolderShade, 2 * scale);

    /// <summary>Page outline drawn into a node of 16 by 14 times <paramref name="scale"/>.</summary>
    public static Node FileIcon(Node icon, float scale = 1)
        => icon.StrokeRect(2 * scale, 0, 11 * scale, 14 * scale, File, 1.25f * MathF.Sqrt(scale), 2 * scale);

    /// <summary>Expander triangle in a 12 by 12 node, pointing right or down, built from one pixel scanlines.</summary>
    public static Node Expander(Node node, bool expanded)
    {
        for (var i = 0; i < 4; i++)
        {
            if (expanded)
            {
                node.FillRect(2 + i, 4 + i, 8 - (2 * i), 1, ContrastSoft);
            }
            else
            {
                node.FillRect(4 + i, 2 + i, 1, 8 - (2 * i), ContrastSoft);
            }
        }

        return node;
    }
}
