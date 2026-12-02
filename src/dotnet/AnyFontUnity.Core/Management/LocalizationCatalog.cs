using System.Text.Json;
using System.Text.Json.Serialization;

namespace AnyFontUnity.Core.Management;

/// <summary>
/// Metadata header inside each <c>locales/*.json</c> translation pack.
/// </summary>
public sealed record LocaleMetadata(
    string Code,
    string NativeName,
    string EnglishName,
    string Author);

/// <summary>
/// Parsed locale pack loaded from <c>locales/*.json</c>.
/// </summary>
public sealed record LocalePack(
    LocaleMetadata Meta,
    string FilePath,
    IReadOnlyDictionary<string, string> Strings);

/// <summary>
/// Discovers external <c>locales/*.json</c> dictionaries so the core 4 languages and
/// community-contributed translations work uniformly without recompiling the app.
/// </summary>
public sealed class LocalizationCatalog
{
    private static readonly string[] PreferredOrder = ["en", "vi", "zh-CN", "ru", "ja", "ko"];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private sealed class RawLocaleFile
    {
        [JsonPropertyName("_meta")]
        public RawLocaleMeta? Meta { get; set; }

        [JsonPropertyName("strings")]
        public Dictionary<string, string>? Strings { get; set; }
    }

    private sealed class RawLocaleMeta
    {
        public string? Code { get; set; }
        public string? NativeName { get; set; }
        public string? EnglishName { get; set; }
        public string? Author { get; set; }
    }

    private readonly Dictionary<string, LocalePack> _packsByCode;

    private LocalizationCatalog(string localesDirectory, IReadOnlyList<LocalePack> orderedPacks)
    {
        LocalesDirectory = localesDirectory;
        Locales = orderedPacks;
        _packsByCode = new Dictionary<string, LocalePack>(StringComparer.OrdinalIgnoreCase);
        foreach (LocalePack pack in orderedPacks)
        {
            _packsByCode[pack.Meta.Code] = pack;
        }
    }

    public string LocalesDirectory { get; }
    public IReadOnlyList<LocalePack> Locales { get; }

    public static LocalizationCatalog LoadFromDirectory(string localesDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localesDirectory);
        string fullDir = Path.GetFullPath(localesDirectory);
        if (!Directory.Exists(fullDir))
        {
            return new LocalizationCatalog(fullDir, []);
        }

        var loaded = new Dictionary<string, LocalePack>(StringComparer.OrdinalIgnoreCase);

        foreach (string filePath in Directory.EnumerateFiles(fullDir, "*.json", SearchOption.TopDirectoryOnly))
        {
            try
            {
                string json = File.ReadAllText(filePath);
                RawLocaleFile? raw = JsonSerializer.Deserialize<RawLocaleFile>(json, JsonOptions);
                if (raw?.Strings is null || raw.Strings.Count == 0)
                {
                    continue;
                }

                string fileStem = Path.GetFileNameWithoutExtension(filePath);
                string code = string.IsNullOrWhiteSpace(raw.Meta?.Code) ? fileStem : raw.Meta.Code.Trim();
                string nativeName = string.IsNullOrWhiteSpace(raw.Meta?.NativeName) ? code : raw.Meta.NativeName.Trim();
                string englishName = string.IsNullOrWhiteSpace(raw.Meta?.EnglishName) ? nativeName : raw.Meta.EnglishName.Trim();
                string author = string.IsNullOrWhiteSpace(raw.Meta?.Author) ? "Community" : raw.Meta.Author.Trim();

                var strings = new Dictionary<string, string>(raw.Strings, StringComparer.Ordinal);
                var meta = new LocaleMetadata(code, nativeName, englishName, author);
                loaded[code] = new LocalePack(meta, filePath, strings);
            }
            catch
            {
                // Skip malformed community locale JSON rather than crashing startup.
            }
        }

        List<LocalePack> ordered = loaded.Values
            .OrderBy(p =>
            {
                int idx = Array.FindIndex(PreferredOrder, c => string.Equals(c, p.Meta.Code, StringComparison.OrdinalIgnoreCase));
                return idx >= 0 ? idx : int.MaxValue;
            })
            .ThenBy(p => p.Meta.NativeName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new LocalizationCatalog(fullDir, ordered);
    }

    public bool TryGetLocale(string? languageCode, out LocalePack? pack)
    {
        if (!string.IsNullOrWhiteSpace(languageCode) && _packsByCode.TryGetValue(languageCode.Trim(), out pack))
        {
            return true;
        }

        pack = null;
        return false;
    }

    public string ResolveAvailableCode(string? requestedCode)
    {
        if (!string.IsNullOrWhiteSpace(requestedCode))
        {
            if (_packsByCode.TryGetValue(requestedCode.Trim(), out LocalePack? exact))
            {
                return exact.Meta.Code;
            }

            string prefix = requestedCode.Split('-', '_')[0];
            LocalePack? prefixMatch = Locales.FirstOrDefault(p =>
                string.Equals(p.Meta.Code.Split('-', '_')[0], prefix, StringComparison.OrdinalIgnoreCase));
            if (prefixMatch is not null)
            {
                return prefixMatch.Meta.Code;
            }
        }

        if (_packsByCode.TryGetValue("en", out LocalePack? enPack))
        {
            return enPack.Meta.Code;
        }

        return Locales.Count > 0 ? Locales[0].Meta.Code : "en";
    }

    public string GetString(string? languageCode, string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return string.Empty;
        }

        if (!string.IsNullOrWhiteSpace(languageCode) &&
            _packsByCode.TryGetValue(languageCode.Trim(), out LocalePack? pack) &&
            pack.Strings.TryGetValue(key, out string? value) &&
            !string.IsNullOrEmpty(value))
        {
            return value;
        }

        if (_packsByCode.TryGetValue("en", out LocalePack? enPack) &&
            enPack.Strings.TryGetValue(key, out string? fallback) &&
            !string.IsNullOrEmpty(fallback))
        {
            return fallback;
        }

        return key;
    }

    public string Format(string? languageCode, string key, params object[] args)
    {
        string template = GetString(languageCode, key);
        if (args.Length == 0)
        {
            return template;
        }

        try
        {
            return string.Format(template, args);
        }
        catch
        {
            return template;
        }
    }

    /// <summary>
    /// Verifies that every loaded locale contains all keys defined in the reference (<c>en</c>) pack.
    /// </summary>
    public bool ValidateKeyParity(out IReadOnlyDictionary<string, IReadOnlyList<string>> missingKeysByLocale)
    {
        var missing = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);

        if (!_packsByCode.TryGetValue("en", out LocalePack? referencePack))
        {
            missingKeysByLocale = missing;
            return Locales.Count == 0;
        }

        foreach (LocalePack pack in Locales)
        {
            if (string.Equals(pack.Meta.Code, referencePack.Meta.Code, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            List<string> absent = referencePack.Strings.Keys
                .Where(k => !pack.Strings.TryGetValue(k, out string? val) || string.IsNullOrWhiteSpace(val))
                .OrderBy(static k => k, StringComparer.Ordinal)
                .ToList();

            if (absent.Count > 0)
            {
                missing[pack.Meta.Code] = absent;
            }
        }

        missingKeysByLocale = missing;
        return missing.Count == 0;
    }
}
