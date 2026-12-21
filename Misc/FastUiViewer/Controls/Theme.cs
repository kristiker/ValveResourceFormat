namespace FastUi;

/// <summary>Dark and light palettes of the Source 2 Viewer GUI.</summary>
internal static class Theme
{
    public static uint App { get; private set; }
    public static uint AppMiddle { get; private set; }
    public static uint AppSoft { get; private set; }
    public static uint Border { get; private set; }
    public static uint Contrast { get; private set; }
    public static uint ContrastSoft { get; private set; }
    public static uint HoverAccent { get; private set; }
    public static uint Accent { get; } = Rgba.Hex(0x63A1FF);
    public static uint Disabled { get; private set; }
    public static uint ControlBoxHighlight { get; private set; }
    public static uint ControlBoxHighlightClose { get; } = Rgba.Hex(0xF01414);

    /// <summary>Outline of key caps, a step from <see cref="Border"/> away from the background.</summary>
    public static uint KeycapBorder { get; private set; }

    /// <summary>Corner radius of panes inside a tab, such as package contents and previews, in logical pixels.</summary>
    public const float PaneRadius = 6;

    /// <summary>Space between a rounded pane and the tab's edges, in logical pixels.</summary>
    public const float PaneGap = 4;

    public static bool IsLight { get; private set; }

    static Theme() => Apply(light: false);

    /// <summary>Whether the <see cref="AppSettings.Theme"/> setting picks the light palette, following Windows for 0.</summary>
    public static bool WantsLight(int setting) => setting switch
    {
        1 => true,
        2 => false,
        _ => SystemUsesLightTheme(),
    };

    private static bool SystemUsesLightTheme()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int light && light != 0;
    }

    public static void Apply(bool light)
    {
        IsLight = light;

        if (light)
        {
            App = Rgba.Hex(0xDADADA);
            AppMiddle = Rgba.Hex(0xECECEC);
            AppSoft = Rgba.Hex(0xFBFBFB);
            Border = Rgba.Hex(0xBCBCBC);
            Contrast = Rgba.Hex(0x000000);
            ContrastSoft = Rgba.Hex(0x505050);
            HoverAccent = Rgba.Hex(0x8CBFFF);
            Disabled = Rgba.Hex(0x000000, 130);
            ControlBoxHighlight = Rgba.Hex(0xAAAAAA);
            KeycapBorder = Rgba.Hex(0x646464);
        }
        else
        {
            App = Rgba.Hex(0x161920);
            AppMiddle = Rgba.Hex(0x222733);
            AppSoft = Rgba.Hex(0x2C313D);
            Border = Rgba.Hex(0x33394A);
            Contrast = Rgba.Hex(0xFFFFFF);
            ContrastSoft = Rgba.Hex(0xC0C2C8);
            HoverAccent = Rgba.Hex(0x004297);
            Disabled = Rgba.Hex(0xFFFFFF, 130);
            ControlBoxHighlight = Rgba.Hex(0x434343);
            KeycapBorder = Rgba.Hex(0x434A61);
        }

        GraphPalette.Apply(light);
    }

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
