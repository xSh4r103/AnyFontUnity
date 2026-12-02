using System.Text;

namespace AnyFontUnity.Core.Extraction;

/// <summary>
/// Font binary signature detection and safe filesystem path sanitization helpers.
/// </summary>
public static class FontFileHelper
{
    /// <summary>
    /// Detects the font container extension (<c>.ttf</c>, <c>.otf</c>, or <c>.ttc</c>) from binary header bytes.
    /// </summary>
    public static string? DetectFontExtension(ReadOnlySpan<byte> data)
    {
        if (data.Length < 16)
        {
            return null;
        }

        // TrueType SFNT: 00 01 00 00
        if (data[0] == 0x00 && data[1] == 0x01 && data[2] == 0x00 && data[3] == 0x00)
        {
            return ".ttf";
        }

        // Apple/Unity TrueType: 'true'
        if (data[0] == (byte)'t' && data[1] == (byte)'r' && data[2] == (byte)'u' && data[3] == (byte)'e')
        {
            return ".ttf";
        }

        // OpenType CFF: 'OTTO'
        if (data[0] == (byte)'O' && data[1] == (byte)'T' && data[2] == (byte)'T' && data[3] == (byte)'O')
        {
            return ".otf";
        }

        // TrueType Collection: 'ttcf'
        if (data[0] == (byte)'t' && data[1] == (byte)'t' && data[2] == (byte)'c' && data[3] == (byte)'f')
        {
            return ".ttc";
        }

        return null;
    }

    /// <summary>
    /// Converts an arbitrary Unity asset name into a safe cross-platform directory segment.
    /// </summary>
    public static string SanitizeFolderSegment(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "unnamed_font";
        }

        char[] invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        bool prevUnderscore = false;

        foreach (char ch in name.Trim())
        {
            bool bad = char.IsWhiteSpace(ch) || char.IsControl(ch) || Array.IndexOf(invalid, ch) >= 0;
            if (bad)
            {
                if (!prevUnderscore && sb.Length > 0)
                {
                    sb.Append('_');
                    prevUnderscore = true;
                }
            }
            else
            {
                sb.Append(ch);
                prevUnderscore = false;
            }
        }

        string cleaned = sb.ToString().Trim('_', '.', ' ');
        if (cleaned.Length == 0)
        {
            return "unnamed_font";
        }

        return cleaned.Length <= 48 ? cleaned : cleaned[..48].TrimEnd('_', '.', ' ');
    }
}
