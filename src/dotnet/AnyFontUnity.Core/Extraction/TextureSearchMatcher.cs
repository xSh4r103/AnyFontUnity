using System.Text;

namespace AnyFontUnity.Core.Extraction;

/// <summary>
/// Matches user search queries against scanned Unity texture/sprite metadata,
/// handling exported filename sanitization (spaces vs '_'), extensions, WxH formats,
/// separator differences, and multi-token searches.
/// </summary>
public static class TextureSearchMatcher
{
    public static bool Matches(ExtractedTextureEntry entry, string? rawQuery)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(rawQuery))
        {
            return true;
        }

        string q = rawQuery.Trim();
        string cleanQuery = StripImageExtension(q);
        if (string.IsNullOrEmpty(cleanQuery))
        {
            cleanQuery = q;
        }

        string name = entry.Name ?? string.Empty;
        string parent = entry.ParentTextureName ?? string.Empty;
        string source = entry.SourceAssetFile ?? string.Empty;
        string dimsAscii = $"{entry.Width}x{entry.Height}";
        string dimsUnicode = $"{entry.Width}×{entry.Height}";
        string sanitizedName = string.IsNullOrEmpty(name) ? string.Empty : FontFileHelper.SanitizeFolderSegment(name);
        string sanitizedParent = string.IsNullOrEmpty(parent) ? string.Empty : FontFileHelper.SanitizeFolderSegment(parent);

        // Pass 1: Direct case-insensitive substring against raw & exported-sanitized names and dimensions.
        if (ContainsQuery(name, q, cleanQuery) ||
            ContainsQuery(parent, q, cleanQuery) ||
            ContainsQuery(source, q, cleanQuery) ||
            ContainsQuery(dimsAscii, q, cleanQuery) ||
            ContainsQuery(dimsUnicode, q, cleanQuery) ||
            ContainsQuery(sanitizedName, q, cleanQuery) ||
            ContainsQuery(sanitizedParent, q, cleanQuery))
        {
            return true;
        }

        // Pass 2: Separator-normalized substring (e.g. '_' vs space vs '-').
        string normQuery = NormalizeSeparators(cleanQuery);
        if (!string.IsNullOrEmpty(normQuery))
        {
            string normName = NormalizeSeparators(name);
            string normParent = NormalizeSeparators(parent);
            if (normName.Contains(normQuery, StringComparison.OrdinalIgnoreCase) ||
                normParent.Contains(normQuery, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        // Pass 3: Multi-token AND match (e.g. "local build eng").
        string[] tokens = cleanQuery.Split([' ', '_', '-', '.', '/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length >= 2)
        {
            string haystack = $"{name} {parent} {source} {dimsAscii} {sanitizedName}";
            bool allMatch = true;
            foreach (string token in tokens)
            {
                if (!haystack.Contains(token, StringComparison.OrdinalIgnoreCase))
                {
                    allMatch = false;
                    break;
                }
            }

            if (allMatch)
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsQuery(string field, string rawQuery, string cleanQuery)
    {
        if (string.IsNullOrEmpty(field))
        {
            return false;
        }

        return field.Contains(rawQuery, StringComparison.OrdinalIgnoreCase) ||
               (!string.Equals(rawQuery, cleanQuery, StringComparison.Ordinal) &&
                field.Contains(cleanQuery, StringComparison.OrdinalIgnoreCase));
    }

    private static string StripImageExtension(string query)
    {
        foreach (string ext in (ReadOnlySpan<string>)[".png", ".jpg", ".jpeg", ".webp"])
        {
            if (query.Length > ext.Length && query.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            {
                return query[..^ext.Length].TrimEnd();
            }
        }

        return query;
    }

    private static string NormalizeSeparators(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(value.Length);
        bool prevSpace = true;
        foreach (char ch in value)
        {
            bool isSep = ch == '_' || ch == '-' || ch == '.' || ch == '/' || ch == '\\' || char.IsWhiteSpace(ch);
            if (isSep)
            {
                if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(ch);
                prevSpace = false;
            }
        }

        if (sb.Length > 0 && sb[^1] == ' ')
        {
            sb.Length--;
        }

        return sb.ToString();
    }
}
