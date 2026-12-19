using System.Text;

namespace FastUi;

/// <summary>Decides whether bytes are text, as Source 2 Viewer's byte viewer does.</summary>
internal static class TextDecoding
{
    /// <summary>The bytes decoded by their byte order mark or as UTF-8, or null when they hold embedded nulls.</summary>
    public static string? GetTextFromBytes(ReadOnlySpan<byte> span)
    {
        if (span.Length >= 4 && span[0] == 0xFF && span[1] == 0xFE && span[2] == 0x00 && span[3] == 0x00)
        {
            return new UTF32Encoding(bigEndian: false, byteOrderMark: true).GetString(span[4..]);
        }

        if (span.Length >= 4 && span[0] == 0x00 && span[1] == 0x00 && span[2] == 0xFE && span[3] == 0xFF)
        {
            return new UTF32Encoding(bigEndian: true, byteOrderMark: true).GetString(span[4..]);
        }

        if (span.Length >= 2 && span[0] == 0xFF && span[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(span[2..]);
        }

        if (span.Length >= 2 && span[0] == 0xFE && span[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(span[2..]);
        }

        if (span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(span[3..]);
        }

        var firstNull = span.IndexOf((byte)0);

        if (firstNull < 0)
        {
            return Encoding.UTF8.GetString(span);
        }

        // Trailing nulls are padding, any other null means binary
        if (firstNull == 0 || span[(firstNull + 1)..].ContainsAnyExcept((byte)0))
        {
            return null;
        }

        return Encoding.UTF8.GetString(span[..firstNull]);
    }
}
