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

    /// <summary>Small folder glyph drawn into a 16 by 14 node.</summary>
    public static Node FolderIcon(Node icon) => icon.FillRect(0, 0, 7, 3, Folder, 1).FillGradient(0, 2, 16, 12, Folder, FolderShade, 2);

    /// <summary>Small page outline drawn into a 16 by 14 node.</summary>
    public static Node FileIcon(Node icon) => icon.StrokeRect(2, 0, 11, 14, File, 1.25f, 2);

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
