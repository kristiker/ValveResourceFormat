namespace FastUi;

/// <summary>Dark palette of the Source 2 Viewer GUI.</summary>
internal static class Theme
{
    public static readonly uint App = Rgba.Hex(0x161920);
    public static readonly uint AppMiddle = Rgba.Hex(0x222733);
    public static readonly uint AppSoft = Rgba.Hex(0x2C313D);

    /// <summary>Checkerboard behind transparent texels: two close tones above both pane colours, so image edges stay visible.</summary>
    public static readonly uint CheckerDark = Rgba.Hex(0x353B4A);
    public static readonly uint CheckerLight = Rgba.Hex(0x3F4657);
    public static readonly uint Border = Rgba.Hex(0x33394A);
    public static readonly uint Contrast = Rgba.Hex(0xFFFFFF);
    public static readonly uint ContrastSoft = Rgba.Hex(0x9E9FA4);
    public static readonly uint HoverAccent = Rgba.Hex(0x004297);
    public static readonly uint Accent = Rgba.Hex(0x63A1FF);
    public static readonly uint Disabled = Rgba.Hex(0xFFFFFF, 130);
    public static readonly uint ControlBoxHighlight = Rgba.Hex(0x434343);
    public static readonly uint ControlBoxHighlightClose = Rgba.Hex(0xF01414);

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
