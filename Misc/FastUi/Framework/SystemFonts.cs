using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace FastUi;

/// <summary>A font file and the face in it, numbered as FreeType does.</summary>
internal readonly record struct FontFile(string Path, int Face = 0);

/// <summary>Styles of the system's fonts that the app draws with.</summary>
internal enum FontStyle
{
    Regular,
    Semibold,
    Italic,
    Monospace,
}

/// <summary>Finds the fonts installed on this system: Segoe UI and Consolas on Windows, and the user's fontconfig choice elsewhere.</summary>
internal static unsafe partial class SystemFonts
{
    private const string FontConfig = "libfontconfig.so.1";
    private const int MatchPattern = 0;

    /// <summary>Common places of fonts, for a system without fontconfig.</summary>
    private static readonly string[] SansFiles =
    [
        "/usr/share/fonts/truetype/noto/NotoSans-Regular.ttf",
        "/usr/share/fonts/noto/NotoSans-Regular.ttf",
        "/usr/share/fonts/google-noto/NotoSans-Regular.ttf",
        "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
        "/usr/share/fonts/TTF/DejaVuSans.ttf",
        "/usr/share/fonts/dejavu-sans-fonts/DejaVuSans.ttf",
        "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf",
    ];

    private static readonly string[] MonospaceFiles =
    [
        "/usr/share/fonts/truetype/dejavu/DejaVuSansMono.ttf",
        "/usr/share/fonts/TTF/DejaVuSansMono.ttf",
        "/usr/share/fonts/dejavu-sans-mono-fonts/DejaVuSansMono.ttf",
        "/usr/share/fonts/truetype/liberation/LiberationMono-Regular.ttf",
        "/usr/share/fonts/truetype/noto/NotoSansMono-Regular.ttf",
    ];

    /// <summary>Finds the font for a style, or the nearest one installed.</summary>
    public static FontFile Find(FontStyle style)
    {
        if (OperatingSystem.IsWindows())
        {
            return FindOnWindows(style);
        }

        if (Match(style) is { } match)
        {
            return match;
        }

        var file = style == FontStyle.Monospace ? Array.Find(MonospaceFiles, File.Exists) : null;
        file ??= Array.Find(SansFiles, File.Exists);
        return new FontFile(file ?? throw new FileNotFoundException("No font found. Install fontconfig and a font such as Noto Sans or DejaVu Sans."));
    }

    private static FontFile FindOnWindows(FontStyle style)
    {
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        var file = Path.Combine(folder, style switch
        {
            FontStyle.Semibold => "seguisb.ttf",
            FontStyle.Italic => "segoeuii.ttf",
            FontStyle.Monospace => "consola.ttf",
            _ => "segoeui.ttf",
        });

        return new FontFile(File.Exists(file) ? file : Path.Combine(folder, "segoeui.ttf"));
    }

    /// <summary>Asks fontconfig for the user's preferred font of a style; null when it is not installed or knows no fonts.</summary>
    private static FontFile? Match(FontStyle style)
    {
        var name = style switch
        {
            FontStyle.Semibold => "system-ui,sans-serif:semibold:scalable=true",
            FontStyle.Italic => "system-ui,sans-serif:italic:scalable=true",
            FontStyle.Monospace => "monospace:scalable=true",
            _ => "system-ui,sans-serif:scalable=true",
        };

        try
        {
            var pattern = FcNameParse(name);
            _ = FcConfigSubstitute(0, pattern, MatchPattern);
            FcDefaultSubstitute(pattern);
            var match = FcFontMatch(0, pattern, out _);
            FcPatternDestroy(pattern);

            if (match == 0)
            {
                return null;
            }

            // The path belongs to the match, so copy it before that goes
            var found = FcPatternGetString(match, "file", 0, out var file) == 0;
            var path = found ? Utf8StringMarshaller.ConvertToManaged(file) : null;
            _ = FcPatternGetInteger(match, "index", 0, out var face);
            FcPatternDestroy(match);

            return path != null ? new FontFile(path, face) : null;
        }
        catch (DllNotFoundException)
        {
            return null;
        }
    }

    [LibraryImport(FontConfig, StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint FcNameParse(string name);

    [LibraryImport(FontConfig)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int FcConfigSubstitute(nint config, nint pattern, int kind);

    [LibraryImport(FontConfig)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void FcDefaultSubstitute(nint pattern);

    [LibraryImport(FontConfig)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint FcFontMatch(nint config, nint pattern, out int result);

    [LibraryImport(FontConfig, StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int FcPatternGetString(nint pattern, string name, int index, out byte* value);

    [LibraryImport(FontConfig, StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int FcPatternGetInteger(nint pattern, string name, int index, out int value);

    [LibraryImport(FontConfig)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void FcPatternDestroy(nint pattern);
}
