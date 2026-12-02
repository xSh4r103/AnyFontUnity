namespace AnyFontUnity.Core.Contracts;

public static class FontNameNormalizer
{
    private static readonly string[] UnconditionalSuffixes =
    [
        "(clone)",
        "(instance)",
        ".ttf",
        ".otf"
    ];

    private static readonly string[] BoundedSuffixes =
    [
        "material",
        "sdf"
    ];

    public static string Normalize(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return string.Empty;
        }

        string current = rawName.Trim();
        bool changed = true;

        while (changed && current.Length > 0)
        {
            changed = false;

            foreach (string suffix in UnconditionalSuffixes)
            {
                if (current.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    current = current[..^suffix.Length].Trim();
                    changed = true;
                    break;
                }
            }

            if (changed)
            {
                continue;
            }

            foreach (string suffix in BoundedSuffixes)
            {
                if (current.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    int prefixLen = current.Length - suffix.Length;
                    if (prefixLen == 0 || IsBoundaryChar(current[prefixLen - 1]))
                    {
                        current = current[..prefixLen].TrimEnd(' ', '\t', '-', '_').Trim();
                        changed = true;
                        break;
                    }
                }
            }
        }

        return current;
    }

    public static bool IsMatch(string originalName, string runtimeName, string matchMode)
    {
        if (string.IsNullOrEmpty(originalName) || string.IsNullOrEmpty(runtimeName))
        {
            return false;
        }

        if (string.Equals(matchMode, ContractConstants.MatchModes.ExactCi, StringComparison.OrdinalIgnoreCase))
        {
            return string.Equals(originalName, runtimeName, StringComparison.OrdinalIgnoreCase);
        }

        string normOriginal = Normalize(originalName);
        string normRuntime = Normalize(runtimeName);
        return !string.IsNullOrEmpty(normOriginal) &&
               string.Equals(normOriginal, normRuntime, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsBoundaryChar(char ch) =>
        ch is ' ' or '\t' or '_' or '-' or '.';
}
