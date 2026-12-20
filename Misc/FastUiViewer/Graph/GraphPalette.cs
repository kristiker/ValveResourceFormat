using ValveResourceFormat.Graphs;

namespace FastUi;

/// <summary>Colours of the node graph views, the dark theme of Source 2 Viewer's graph palette.</summary>
internal static class GraphPalette
{
    public static readonly uint Canvas = Theme.AppMiddle;
    public static readonly uint NodeBody = Theme.AppSoft;
    public static readonly uint Text = Theme.Contrast;
    public static readonly uint TextDim = Theme.ContrastSoft;
    public static readonly uint GridDot = Theme.Border;
    public static readonly uint Selection = Theme.Accent;
    public static readonly uint SelectionSoft = Rgba.Hex(0x63A1FF, 150);
    public static readonly uint NodeOutline = Rgba.Hex(0xFFFFFF, 38);
    public static readonly uint HeaderText = Rgba.Hex(0xE9EBEF);
    public static readonly uint HeaderTextDim = Rgba.Hex(0xE9EBEF, 200);
    public static readonly uint Hover = Rgba.Hex(0xFFFFFF, 110);
    public static readonly uint Shadow = Rgba.Hex(0x000000, 110);
    public static readonly uint SelectedShadow = Rgba.Hex(0x63A1FF, 140);
    public static readonly uint ConnectedShadow = Rgba.Hex(0x63A1FF, 80);
    public static readonly uint MessageText = Theme.Accent;
    public static readonly uint WireUnderlay = Rgba.Hex(0x000000, 90);
    public static readonly uint SocketOutline = Rgba.Hex(0x0F1116, 220);

    // One row per GraphHue in enum order: socket and wire colour, then header band colour
    private static readonly uint[] SignalColors =
    [
        Rgba.Hex(0x9EA2AB), Rgba.Hex(0x7395AC), Rgba.Hex(0xD46C83), Rgba.Hex(0xE95050),
        Rgba.Hex(0xEB732D), Rgba.Hex(0xE7BA4A), Rgba.Hex(0xCACA3C), Rgba.Hex(0x6CDE8A),
        Rgba.Hex(0x26D19D), Rgba.Hex(0x46C7C7), Rgba.Hex(0x4CBCEB), Rgba.Hex(0x63A1FF),
        Rgba.Hex(0x8787EE), Rgba.Hex(0xAC73E6), Rgba.Hex(0xD456BC), Rgba.Hex(0xE992C4),
    ];

    private static readonly uint[] CategoryColors =
    [
        Rgba.Hex(0x61646C), Rgba.Hex(0x4A6273), Rgba.Hex(0x963A4F), Rgba.Hex(0xA32828),
        Rgba.Hex(0x984C1E), Rgba.Hex(0x7E6004), Rgba.Hex(0x676819), Rgba.Hex(0x00752B),
        Rgba.Hex(0x167256), Rgba.Hex(0x206F6F), Rgba.Hex(0x006D90), Rgba.Hex(0x185AC0),
        Rgba.Hex(0x2C2CAC), Rgba.Hex(0x6C32A8), Rgba.Hex(0x90347E), Rgba.Hex(0xA63476),
    ];

    private static readonly uint[] BodyTintColors = CreateBodyTints();

    /// <summary>Bright variant used for sockets and wires.</summary>
    public static uint Signal(GraphHue hue) => SignalColors[(int)hue];

    /// <summary>Muted variant used for node header bands.</summary>
    public static uint Category(GraphHue hue) => CategoryColors[(int)hue];

    /// <summary>The card body colour a tinted node is filled with.</summary>
    public static uint BodyTint(GraphHue hue) => BodyTintColors[(int)hue];

    /// <summary>Mixes two colours channel by channel, keeping the alpha of <paramref name="from"/>.</summary>
    public static uint Blend(uint from, uint to, float t)
    {
        var result = from & 0xFF000000;

        for (var shift = 0; shift < 24; shift += 8)
        {
            var a = (from >> shift) & 0xFF;
            var b = (to >> shift) & 0xFF;
            result |= (uint)(a + ((b - (float)a) * t)) << shift;
        }

        return result;
    }

    private static uint[] CreateBodyTints()
    {
        var tints = new uint[CategoryColors.Length];

        for (var i = 0; i < tints.Length; i++)
        {
            tints[i] = Blend(NodeBody, CategoryColors[i], 0.55f);
        }

        return tints;
    }
}
