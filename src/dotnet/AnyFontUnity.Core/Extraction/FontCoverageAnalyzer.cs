using System.Buffers.Binary;
using System.Text;

namespace AnyFontUnity.Core.Extraction;

public enum LanguageSupportStatus
{
    Unsupported = 0,
    Partial = 1,
    Supported = 2
}

public sealed record LanguageCoverageItem(
    string Code,
    string DisplayName,
    string SampleText,
    LanguageSupportStatus Status,
    int SupportedChars,
    int TotalProbeChars);

public sealed record FontCoverageReport(
    IReadOnlyList<LanguageCoverageItem> Languages,
    bool HasRealCodepointData);

public sealed record MaskedTextSegment(string Text, bool IsMissing);

public sealed record LanguageMissingGlyphsResult(
    string Code,
    string DisplayName,
    int SupportedChars,
    int TotalProbeChars,
    IReadOnlyList<string> MissingCharacters);

/// <summary>
/// Reads true OpenType/TrueType <c>cmap</c> codepoint coverage (or cached <c>metrics.json</c> characters),
/// evaluates support across major game localization languages, and masks missing glyphs with <c>?</c>
/// instead of letting OS font fallback disguise unsupported characters.
/// </summary>
public static class FontCoverageAnalyzer
{
    private sealed record LanguageProbeSpec(
        string Code,
        string DisplayName,
        string SampleText,
        string ProbeCharacters,
        double FullSupportThresholdRatio);

    private static readonly IReadOnlyList<LanguageProbeSpec> ProbeSpecs =
    [
        new("en", "English", "New Game", "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789", 1.0),
        new("vi", "Tiếng Việt", "Trò chơi mới", "ăâđêôơưáàảãạấầẩẫậắằẳẵặéèẻẽẹếềểễệíìỉĩịóòỏõọốồổỗộớờởỡợúùủũụứừửữựýỳỷỹỵ", 1.0),
        new("zh-CN", "简体中文", "新游戏", "新游戏继续设置开始确认取消菜单声音画面语言保存读取", 0.9),
        new("ru", "Русский", "Новая игра", "АБВГДЕЁЖЗИЙКЛМНОПРСТУФХЦЧШЩЪЫЬЭЮЯабвгдеёжзийклмнопрстуфхцчшщъыьэюя", 0.95),
        new("ja", "日本語", "ニューゲーム", "あいうえおかきくけこアイウエオカキクケコニューゲーム設定開始", 0.9),
        new("ko", "한국어", "새 게임", "새게임계속설정시작확인취소메뉴소리화면언어저장불러오기", 0.9)
    ];

    public static HashSet<int> ExtractSupportedCodepointsFromMetrics(ExtractedFontMetrics? metrics)
    {
        var set = new HashSet<int>();
        if (metrics?.Characters is null)
        {
            return set;
        }

        foreach (FontCharacterEntry ch in metrics.Characters)
        {
            if (ch.Unicode > 0 && ch.Unicode <= 0x10FFFF)
            {
                set.Add((int)ch.Unicode);
            }
        }

        return set;
    }

    public static HashSet<int> ReadSupportedCodepointsFromFontFile(string? fontFilePath)
    {
        var codepoints = new HashSet<int>();
        if (string.IsNullOrWhiteSpace(fontFilePath) || !File.Exists(fontFilePath))
        {
            return codepoints;
        }

        try
        {
            byte[] data = File.ReadAllBytes(fontFilePath);
            ReadOnlySpan<byte> span = data;
            if (span.Length < 12)
            {
                return codepoints;
            }

            uint sfntVersion = BinaryPrimitives.ReadUInt32BigEndian(span[..4]);
            bool isSfnt = sfntVersion is 0x00010000 or 0x4F54544F or 0x74727565 or 0x74797031; // 1.0, OTTO, true, typ1
            if (!isSfnt)
            {
                return codepoints;
            }

            ushort numTables = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(4, 2));
            if (12 + numTables * 16 > span.Length)
            {
                return codepoints;
            }

            int cmapOffset = -1;
            int cmapLength = 0;
            for (int i = 0; i < numTables; i++)
            {
                int recOffset = 12 + i * 16;
                uint tag = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(recOffset, 4));
                if (tag == 0x636D6170) // 'cmap'
                {
                    uint off = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(recOffset + 8, 4));
                    uint len = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(recOffset + 12, 4));
                    if (off < (uint)span.Length && len >= 4 && off + len <= (uint)span.Length)
                    {
                        cmapOffset = (int)off;
                        cmapLength = (int)len;
                    }

                    break;
                }
            }

            if (cmapOffset < 0)
            {
                return codepoints;
            }

            ReadOnlySpan<byte> cmap = span.Slice(cmapOffset, cmapLength);
            ushort numSubtables = BinaryPrimitives.ReadUInt16BigEndian(cmap.Slice(2, 2));
            if (4 + numSubtables * 8 > cmap.Length)
            {
                return codepoints;
            }

            int bestFormat12Offset = -1;
            int bestFormat4Offset = -1;

            for (int i = 0; i < numSubtables; i++)
            {
                int recOffset = 4 + i * 8;
                ushort platformId = BinaryPrimitives.ReadUInt16BigEndian(cmap.Slice(recOffset, 2));
                ushort encodingId = BinaryPrimitives.ReadUInt16BigEndian(cmap.Slice(recOffset + 2, 2));
                uint subOffset = BinaryPrimitives.ReadUInt32BigEndian(cmap.Slice(recOffset + 4, 4));

                if (subOffset >= (uint)cmap.Length - 2)
                {
                    continue;
                }

                ushort format = BinaryPrimitives.ReadUInt16BigEndian(cmap.Slice((int)subOffset, 2));
                bool isUnicodeSubtable = (platformId == 3 && (encodingId == 1 || encodingId == 10)) ||
                                         (platformId == 0);
                if (!isUnicodeSubtable)
                {
                    continue;
                }

                if (format == 12)
                {
                    if (bestFormat12Offset < 0 || (platformId == 3 && encodingId == 10))
                    {
                        bestFormat12Offset = (int)subOffset;
                    }
                }
                else if (format == 4)
                {
                    if (bestFormat4Offset < 0 || (platformId == 3 && encodingId == 1))
                    {
                        bestFormat4Offset = (int)subOffset;
                    }
                }
            }

            if (bestFormat12Offset >= 0)
            {
                ParseCmapFormat12(cmap.Slice(bestFormat12Offset), codepoints);
            }

            if (bestFormat4Offset >= 0 && codepoints.Count == 0)
            {
                ParseCmapFormat4(cmap.Slice(bestFormat4Offset), codepoints);
            }
        }
        catch
        {
            // Malformed or locked font files yield partial/empty set safely.
        }

        return codepoints;
    }

    public static FontCoverageReport Analyze(IReadOnlySet<int> supportedCodepoints)
    {
        ArgumentNullException.ThrowIfNull(supportedCodepoints);

        if (supportedCodepoints.Count == 0)
        {
            return new FontCoverageReport(
                ProbeSpecs.Select(spec => new LanguageCoverageItem(
                    spec.Code,
                    spec.DisplayName,
                    spec.SampleText,
                    LanguageSupportStatus.Unsupported,
                    0,
                    spec.ProbeCharacters.EnumerateRunes().Count())).ToList(),
                HasRealCodepointData: false);
        }

        var items = new List<LanguageCoverageItem>(ProbeSpecs.Count);
        foreach (LanguageProbeSpec spec in ProbeSpecs)
        {
            int total = 0;
            int supported = 0;

            foreach (Rune rune in spec.ProbeCharacters.EnumerateRunes())
            {
                total++;
                if (supportedCodepoints.Contains(rune.Value))
                {
                    supported++;
                }
            }

            double ratio = total > 0 ? (double)supported / total : 0.0;
            LanguageSupportStatus status = supported == 0
                ? LanguageSupportStatus.Unsupported
                : ratio >= spec.FullSupportThresholdRatio
                    ? LanguageSupportStatus.Supported
                    : LanguageSupportStatus.Partial;

            items.Add(new LanguageCoverageItem(
                spec.Code,
                spec.DisplayName,
                spec.SampleText,
                status,
                supported,
                total));
        }

        return new FontCoverageReport(items, HasRealCodepointData: true);
    }

    /// <summary>
    /// Returns coverage counts and up to <paramref name="maxSamples"/> specific missing characters
    /// for <paramref name="languageCode"/> so compatibility checks can point out exact missing glyphs.
    /// </summary>
    public static LanguageMissingGlyphsResult FindMissingCharactersForLanguage(
        IReadOnlySet<int> supportedCodepoints,
        string? languageCode,
        int maxSamples = 12)
    {
        ArgumentNullException.ThrowIfNull(supportedCodepoints);

        LanguageProbeSpec spec = ProbeSpecs.FirstOrDefault(p => p.Code.Equals(languageCode, StringComparison.OrdinalIgnoreCase))
                                 ?? ProbeSpecs[0];

        int total = 0;
        int supported = 0;
        var missing = new List<string>();
        var seenMissing = new HashSet<int>();
        int sampleLimit = Math.Max(0, maxSamples);

        foreach (Rune rune in spec.ProbeCharacters.EnumerateRunes())
        {
            total++;
            if (supportedCodepoints.Contains(rune.Value))
            {
                supported++;
            }
            else if (missing.Count < sampleLimit && seenMissing.Add(rune.Value))
            {
                missing.Add(rune.ToString());
            }
        }

        return new LanguageMissingGlyphsResult(
            spec.Code,
            spec.DisplayName,
            supported,
            total,
            missing);
    }

    /// <summary>
    /// Splits <paramref name="text"/> into contiguous supported segments and explicit <c>?</c>
    /// markers for codepoints missing from <paramref name="supportedCodepoints"/>.
    /// </summary>
    public static IReadOnlyList<MaskedTextSegment> MaskUnsupportedText(string text, IReadOnlySet<int> supportedCodepoints)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        ArgumentNullException.ThrowIfNull(supportedCodepoints);

        var segments = new List<MaskedTextSegment>();
        var current = new StringBuilder();
        bool? currentIsMissing = null;

        foreach (Rune rune in text.EnumerateRunes())
        {
            bool isWhitespace = Rune.IsWhiteSpace(rune);
            bool isMissing = !isWhitespace && !supportedCodepoints.Contains(rune.Value);

            if (currentIsMissing.HasValue && currentIsMissing.Value != isMissing && current.Length > 0)
            {
                segments.Add(new MaskedTextSegment(current.ToString(), currentIsMissing.Value));
                current.Clear();
            }

            currentIsMissing = isMissing;
            current.Append(isMissing ? "?" : rune.ToString());
        }

        if (current.Length > 0 && currentIsMissing.HasValue)
        {
            segments.Add(new MaskedTextSegment(current.ToString(), currentIsMissing.Value));
        }

        return segments;
    }

    private static void ParseCmapFormat4(ReadOnlySpan<byte> sub, HashSet<int> codepoints)
    {
        if (sub.Length < 16)
        {
            return;
        }

        ushort segCountX2 = BinaryPrimitives.ReadUInt16BigEndian(sub.Slice(6, 2));
        int segCount = segCountX2 / 2;
        if (segCount <= 0)
        {
            return;
        }

        int endCodesOffset = 14;
        int startCodesOffset = endCodesOffset + segCount * 2 + 2; // +2 for reservedPad
        int idDeltaOffset = startCodesOffset + segCount * 2;
        int idRangeOffsetOffset = idDeltaOffset + segCount * 2;

        if (idRangeOffsetOffset + segCount * 2 > sub.Length)
        {
            return;
        }

        for (int i = 0; i < segCount; i++)
        {
            ushort endCode = BinaryPrimitives.ReadUInt16BigEndian(sub.Slice(endCodesOffset + i * 2, 2));
            ushort startCode = BinaryPrimitives.ReadUInt16BigEndian(sub.Slice(startCodesOffset + i * 2, 2));
            short idDelta = BinaryPrimitives.ReadInt16BigEndian(sub.Slice(idDeltaOffset + i * 2, 2));
            ushort idRangeOffset = BinaryPrimitives.ReadUInt16BigEndian(sub.Slice(idRangeOffsetOffset + i * 2, 2));

            if (startCode == 0xFFFF || endCode < startCode)
            {
                continue;
            }

            for (int cp = startCode; cp <= endCode; cp++)
            {
                ushort glyphId;
                if (idRangeOffset == 0)
                {
                    glyphId = unchecked((ushort)(cp + idDelta));
                }
                else
                {
                    int entryOffset = idRangeOffsetOffset + i * 2 + idRangeOffset + 2 * (cp - startCode);
                    if (entryOffset < 0 || entryOffset + 2 > sub.Length)
                    {
                        break;
                    }

                    ushort rawGlyph = BinaryPrimitives.ReadUInt16BigEndian(sub.Slice(entryOffset, 2));
                    glyphId = rawGlyph == 0 ? (ushort)0 : unchecked((ushort)(rawGlyph + idDelta));
                }

                if (glyphId != 0)
                {
                    codepoints.Add(cp);
                }
            }
        }
    }

    private static void ParseCmapFormat12(ReadOnlySpan<byte> sub, HashSet<int> codepoints)
    {
        if (sub.Length < 16)
        {
            return;
        }

        uint numGroups = BinaryPrimitives.ReadUInt32BigEndian(sub.Slice(12, 4));
        int groupsOffset = 16;

        for (uint g = 0; g < numGroups; g++)
        {
            int pos = groupsOffset + (int)g * 12;
            if (pos < 0 || pos + 12 > sub.Length)
            {
                break;
            }

            uint startChar = BinaryPrimitives.ReadUInt32BigEndian(sub.Slice(pos, 4));
            uint endChar = BinaryPrimitives.ReadUInt32BigEndian(sub.Slice(pos + 4, 4));
            uint startGlyph = BinaryPrimitives.ReadUInt32BigEndian(sub.Slice(pos + 8, 4));

            if (endChar < startChar || startChar > 0x10FFFF)
            {
                continue;
            }

            uint clampedEnd = Math.Min(endChar, 0x10FFFFu);
            for (uint cp = startChar; cp <= clampedEnd; cp++)
            {
                uint glyph = startGlyph + (cp - startChar);
                if (glyph != 0)
                {
                    codepoints.Add((int)cp);
                }
            }
        }
    }
}
