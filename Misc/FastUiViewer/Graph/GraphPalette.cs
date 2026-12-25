using ValveResourceFormat.Graphs;

namespace FastUi;

/// <summary>Colours of the node graph views, Source 2 Viewer's graph palette for the current <see cref="Theme"/>.</summary>
internal static class GraphPalette
{
    public static uint Canvas => Theme.AppMiddle;
    public static uint NodeBody => Theme.AppSoft;
    public static uint Text => Theme.Contrast;
    public static uint TextDim => Theme.ContrastSoft;
    public static uint GridDot => Theme.Border;
    public static uint Selection => Theme.Accent;
    public static uint SelectionSoft { get; } = Rgba.Hex(0x63A1FF, 150);
    public static uint SelectedShadow { get; } = Rgba.Hex(0x63A1FF, 140);
    public static uint ConnectedShadow { get; } = Rgba.Hex(0x63A1FF, 80);
    public static uint NodeOutline { get; private set; }
    public static uint HeaderText { get; private set; }
    public static uint HeaderTextDim { get; private set; }
    public static uint Hover { get; private set; }
    public static uint Shadow { get; private set; }
    public static uint MessageText { get; private set; }
    public static uint WireUnderlay { get; private set; }
    public static uint SocketOutline { get; private set; }

    // One entry per GraphHue in enum order; light header bands are pale so black header text stays readable
    private static readonly uint[] SignalDark =
    [
        Rgba.Hex(0x9EA2AB), Rgba.Hex(0x7395AC), Rgba.Hex(0xD46C83), Rgba.Hex(0xE95050),
        Rgba.Hex(0xEB732D), Rgba.Hex(0xE7BA4A), Rgba.Hex(0xCACA3C), Rgba.Hex(0x6CDE8A),
        Rgba.Hex(0x26D19D), Rgba.Hex(0x46C7C7), Rgba.Hex(0x4CBCEB), Rgba.Hex(0x63A1FF),
        Rgba.Hex(0x8787EE), Rgba.Hex(0xAC73E6), Rgba.Hex(0xD456BC), Rgba.Hex(0xE992C4),
    ];

    private static readonly uint[] CategoryDark =
    [
        Rgba.Hex(0x61646C), Rgba.Hex(0x4A6273), Rgba.Hex(0x963A4F), Rgba.Hex(0xA32828),
        Rgba.Hex(0x984C1E), Rgba.Hex(0x7E6004), Rgba.Hex(0x676819), Rgba.Hex(0x00752B),
        Rgba.Hex(0x167256), Rgba.Hex(0x206F6F), Rgba.Hex(0x006D90), Rgba.Hex(0x185AC0),
        Rgba.Hex(0x2C2CAC), Rgba.Hex(0x6C32A8), Rgba.Hex(0x90347E), Rgba.Hex(0xA63476),
    ];

    private static readonly uint[] SignalLight =
    [
        Rgba.Hex(0x5F646E), Rgba.Hex(0x346686), Rgba.Hex(0xC02048), Rgba.Hex(0xDC1818),
        Rgba.Hex(0xDE5800), Rgba.Hex(0xC48600), Rgba.Hex(0x929200), Rgba.Hex(0x00A43A),
        Rgba.Hex(0x00A670), Rgba.Hex(0x009A9A), Rgba.Hex(0x0086C2), Rgba.Hex(0x1264EB),
        Rgba.Hex(0x4E4EE0), Rgba.Hex(0x8430DC), Rgba.Hex(0xBE1498), Rgba.Hex(0xDE3488),
    ];

    private static readonly uint[] CategoryLight =
    [
        Rgba.Hex(0xC0C4CC), Rgba.Hex(0x9CBACF), Rgba.Hex(0xF094A8), Rgba.Hex(0xF88E8E),
        Rgba.Hex(0xFAA874), Rgba.Hex(0xF6CE76), Rgba.Hex(0xE0E078), Rgba.Hex(0x84E6A0),
        Rgba.Hex(0x76E8C4), Rgba.Hex(0x80E0E0), Rgba.Hex(0x7ECEF2), Rgba.Hex(0x8CBCFC),
        Rgba.Hex(0xA8A8F6), Rgba.Hex(0xC89EF6), Rgba.Hex(0xF092D8), Rgba.Hex(0xF8A2CE),
    ];

    private static uint[] SignalColors = SignalDark;
    private static uint[] CategoryColors = CategoryDark;
    private static readonly uint[] BodyTintColors = new uint[CategoryDark.Length];

    /// <summary>Bright variant used for sockets and wires.</summary>
    public static uint Signal(GraphHue hue) => SignalColors[(int)hue];

    /// <summary>Muted variant used for node header bands.</summary>
    public static uint Category(GraphHue hue) => CategoryColors[(int)hue];

    /// <summary>The card body colour a tinted node is filled with.</summary>
    public static uint BodyTint(GraphHue hue) => BodyTintColors[(int)hue];

    /// <summary>Picks the colours for the palette <see cref="Theme.Apply"/> just set.</summary>
    public static void Apply(bool light)
    {
        NodeOutline = light ? Rgba.Hex(0x000000, 38) : Rgba.Hex(0xFFFFFF, 38);
        HeaderText = light ? Rgba.Hex(0x000000) : Rgba.Hex(0xE9EBEF);
        HeaderTextDim = light ? Rgba.Hex(0x191B1F) : Rgba.Hex(0xE9EBEF, 200);
        Hover = light ? Rgba.Hex(0x000000, 110) : Rgba.Hex(0xFFFFFF, 110);
        Shadow = light ? Rgba.Hex(0x000000, 60) : Rgba.Hex(0x000000, 110);
        MessageText = light ? Rgba.Hex(0x2060BE) : Theme.Accent;
        WireUnderlay = light ? Rgba.Hex(0x000000, 36) : Rgba.Hex(0x000000, 90);
        SocketOutline = light ? Rgba.Hex(0x3C3C3C, 180) : Rgba.Hex(0x0F1116, 220);
        SignalColors = light ? SignalLight : SignalDark;
        CategoryColors = light ? CategoryLight : CategoryDark;

        for (var i = 0; i < BodyTintColors.Length; i++)
        {
            BodyTintColors[i] = Blend(NodeBody, CategoryColors[i], 0.55f);
        }
    }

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
}
