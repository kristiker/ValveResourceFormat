using System.Globalization;

namespace FastUi;

internal static class Plural
{
    /// <summary>The count followed by the noun that fits it, such as "1 file" or "3 files".</summary>
    public static string Count(int count, string singular, string plural)
    {
        var noun = count == 1 ? singular : plural;
        return string.Create(CultureInfo.InvariantCulture, $"{count} {noun}");
    }
}
