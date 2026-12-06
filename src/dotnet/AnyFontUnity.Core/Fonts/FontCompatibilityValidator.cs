using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using AnyFontUnity.Core.Extraction;

namespace AnyFontUnity.Core.Fonts;

public enum FontCompatibilityLevel
{
    Compatible = 0,
    Warning = 1,
    Incompatible = 2
}

public enum FontCompatibilityIssueCode
{
    FileMissing = 0,
    InvalidHeader = 1,
    UnsupportedContainer = 2,
    EmptyCodepoints = 3,
    MissingNameTable = 4,
    FamilyNameTooLongForGdi = 5,
    GdiLoadFailed = 6,
    GdiFallbackSubstituted = 7,
    GdiGlyphOutlineFailed = 8,
    MissingTargetLanguageGlyphs = 9,
    CffOpenTypeNotice = 10,
    MissingPreviewTextGlyphs = 11
}

public sealed record FontCompatibilityIssue(
    FontCompatibilityIssueCode Code,
    bool IsError,
    string Detail);

public sealed record FontSfntMetrics(
    int UnitsPerEm,
    int Ascender,
    int Descender,
    int LineGap,
    int CapHeight,
    string FamilyName,
    bool IsTrueTypeOutlines,
    bool IsCffOutlines)
{
    public double CapHeightRatio => UnitsPerEm > 0
        ? (CapHeight > 0 ? CapHeight : Math.Max(1.0, Ascender * 0.72)) / UnitsPerEm
        : 0.72;

    public double LineHeightRatio
    {
        get
        {
            if (UnitsPerEm <= 0)
            {
                return 1.20;
            }

            int span = Math.Abs(Ascender) + Math.Abs(Descender) + Math.Max(0, LineGap);
            if (span <= 0)
            {
                span = Math.Max(1, Ascender - Descender);
            }

            return (double)span / UnitsPerEm;
        }
    }
}

public sealed record FontCompatibilityReport(
    string FontFilePath,
    string TargetLanguageCode,
    FontCompatibilityLevel Level,
    bool IsContainerValid,
    bool GdiVerified,
    string FormatLabel,
    FontSfntMetrics? SfntMetrics,
    LanguageMissingGlyphsResult TargetLanguageCoverage,
    double? RecommendedScale,
    double? RecommendedLineHeightScale,
    IReadOnlyList<FontCompatibilityIssue> Issues);

/// <summary>
/// Offline pre-flight validator mirroring the native C++ GDI SDF baker (<c>afu_sdf_baker.cpp</c>)
/// so users can verify font container compatibility, true glyph coverage, and scale ratio
/// without having to launch the game repeatedly.
/// </summary>
public static class FontCompatibilityValidator
{
    private const uint TagHead = 0x68656164; // 'head'
    private const uint TagHhea = 0x68686561; // 'hhea'
    private const uint TagOs2  = 0x4F532F32; // 'OS/2'
    private const uint TagName = 0x6E616D65; // 'name'
    private const uint TagGlyf = 0x676C7966; // 'glyf'
    private const uint TagCff  = 0x43464620; // 'CFF '
    private const uint TagCff2 = 0x43464632; // 'CFF2'

    private const uint FrPrivate = 0x10;
    private const uint GgiMarkNonexistingGlyphs = 0x0001;
    private const uint GgoGray8Bitmap = 0x0006;
    private const uint GgoMetrics = 0x0000;
    private const uint GdiError = 0xFFFFFFFFu;
    private const int DefaultCharset = 1;
    private const int OutTtOnlyPrecis = 7;
    private const int ClipDefaultPrecis = 0;
    private const int AntialiasedQuality = 4;

    public static FontCompatibilityReport Validate(
        string fontFilePath,
        string targetLanguageCode,
        ExtractedFontMetrics? originalMetrics = null,
        string? originalFontFilePath = null,
        string? customPreviewText = null)
    {
        var issues = new List<FontCompatibilityIssue>();
        string normalizedLang = string.IsNullOrWhiteSpace(targetLanguageCode) ? "en" : targetLanguageCode;
        var emptyCoverage = FontCoverageAnalyzer.FindMissingCharactersForLanguage(new HashSet<int>(), normalizedLang);

        if (string.IsNullOrWhiteSpace(fontFilePath) || !File.Exists(fontFilePath))
        {
            issues.Add(new FontCompatibilityIssue(
                FontCompatibilityIssueCode.FileMissing,
                IsError: true,
                Detail: fontFilePath ?? string.Empty));

            return new FontCompatibilityReport(
                fontFilePath ?? string.Empty,
                normalizedLang,
                FontCompatibilityLevel.Incompatible,
                IsContainerValid: false,
                GdiVerified: false,
                FormatLabel: "Missing",
                SfntMetrics: null,
                TargetLanguageCoverage: emptyCoverage,
                RecommendedScale: null,
                RecommendedLineHeightScale: null,
                Issues: issues);
        }

        byte[] data;
        try
        {
            data = File.ReadAllBytes(fontFilePath);
        }
        catch (Exception ex)
        {
            issues.Add(new FontCompatibilityIssue(FontCompatibilityIssueCode.InvalidHeader, IsError: true, ex.Message));
            return new FontCompatibilityReport(
                fontFilePath,
                normalizedLang,
                FontCompatibilityLevel.Incompatible,
                IsContainerValid: false,
                GdiVerified: false,
                FormatLabel: "Unreadable",
                SfntMetrics: null,
                TargetLanguageCoverage: emptyCoverage,
                RecommendedScale: null,
                RecommendedLineHeightScale: null,
                Issues: issues);
        }

        if (!TryParseSfntContainer(data, fontFilePath, out SfntParseResult? parsed, out FontCompatibilityIssueCode? headerError, out string headerDetail))
        {
            issues.Add(new FontCompatibilityIssue(headerError ?? FontCompatibilityIssueCode.InvalidHeader, IsError: true, headerDetail));
            return new FontCompatibilityReport(
                fontFilePath,
                normalizedLang,
                FontCompatibilityLevel.Incompatible,
                IsContainerValid: false,
                GdiVerified: false,
                FormatLabel: headerError == FontCompatibilityIssueCode.UnsupportedContainer ? "TTC" : "Invalid",
                SfntMetrics: null,
                TargetLanguageCoverage: emptyCoverage,
                RecommendedScale: null,
                RecommendedLineHeightScale: null,
                Issues: issues);
        }

        FontSfntMetrics metrics = parsed!.Metrics;
        string formatLabel = metrics.IsCffOutlines && !metrics.IsTrueTypeOutlines
            ? "OTF (CFF)"
            : "TTF";

        if (!parsed.HasNameTable || string.IsNullOrWhiteSpace(parsed.PrimaryFamilyForGdi))
        {
            issues.Add(new FontCompatibilityIssue(
                FontCompatibilityIssueCode.MissingNameTable,
                IsError: false,
                Detail: Path.GetFileName(fontFilePath)));
        }
        else if (parsed.PrimaryFamilyForGdi.Length >= 32)
        {
            issues.Add(new FontCompatibilityIssue(
                FontCompatibilityIssueCode.FamilyNameTooLongForGdi,
                IsError: false,
                Detail: $"{parsed.PrimaryFamilyForGdi} ({parsed.PrimaryFamilyForGdi.Length})"));
        }

        HashSet<int> codepoints = FontCoverageAnalyzer.ReadSupportedCodepointsFromFontFile(fontFilePath);
        if (codepoints.Count == 0)
        {
            issues.Add(new FontCompatibilityIssue(
                FontCompatibilityIssueCode.EmptyCodepoints,
                IsError: true,
                Detail: "cmap"));
        }

        LanguageMissingGlyphsResult coverage = FontCoverageAnalyzer.FindMissingCharactersForLanguage(codepoints, normalizedLang);
        if (codepoints.Count > 0 && coverage.MissingCharacters.Count > 0)
        {
            issues.Add(new FontCompatibilityIssue(
                FontCompatibilityIssueCode.MissingTargetLanguageGlyphs,
                IsError: false,
                Detail: $"{coverage.SupportedChars}/{coverage.TotalProbeChars}"));
        }

        if (codepoints.Count > 0 && !string.IsNullOrWhiteSpace(customPreviewText))
        {
            var missingPreview = new List<string>();
            var seenMissing = new HashSet<int>();
            foreach (Rune rune in customPreviewText.EnumerateRunes())
            {
                if (Rune.IsWhiteSpace(rune) || codepoints.Contains(rune.Value))
                {
                    continue;
                }

                if (missingPreview.Count < 12 && seenMissing.Add(rune.Value))
                {
                    missingPreview.Add(rune.ToString());
                }
            }

            if (missingPreview.Count > 0)
            {
                issues.Add(new FontCompatibilityIssue(
                    FontCompatibilityIssueCode.MissingPreviewTextGlyphs,
                    IsError: false,
                    Detail: string.Join(" ", missingPreview)));
            }
        }

        bool gdiVerified = false;
        if (OperatingSystem.IsWindows() && codepoints.Count > 0)
        {
            gdiVerified = VerifyGdiBakerCompatibility(fontFilePath, parsed, codepoints, normalizedLang, issues);
        }
        else if (!OperatingSystem.IsWindows())
        {
            gdiVerified = true;
        }

        var (recommendedScale, recommendedLineHeight) = ComputeScaleRecommendations(metrics, originalMetrics, originalFontFilePath);

        FontCompatibilityLevel level = issues.Any(i => i.IsError)
            ? FontCompatibilityLevel.Incompatible
            : issues.Count > 0
                ? FontCompatibilityLevel.Warning
                : FontCompatibilityLevel.Compatible;

        return new FontCompatibilityReport(
            fontFilePath,
            normalizedLang,
            level,
            IsContainerValid: true,
            GdiVerified: gdiVerified,
            FormatLabel: formatLabel,
            SfntMetrics: metrics,
            TargetLanguageCoverage: coverage,
            RecommendedScale: recommendedScale,
            RecommendedLineHeightScale: recommendedLineHeight,
            Issues: issues);
    }

    public static bool TryReadSfntMetrics(string? fontFilePath, out FontSfntMetrics? metrics)
    {
        metrics = null;
        if (string.IsNullOrWhiteSpace(fontFilePath) || !File.Exists(fontFilePath))
        {
            return false;
        }

        try
        {
            byte[] data = File.ReadAllBytes(fontFilePath);
            if (TryParseSfntContainer(data, fontFilePath, out SfntParseResult? parsed, out _, out _))
            {
                metrics = parsed!.Metrics;
                return true;
            }
        }
        catch
        {
            // Malformed or locked original TTF yields graceful null.
        }

        return false;
    }

    private sealed record SfntParseResult(
        FontSfntMetrics Metrics,
        bool HasNameTable,
        string PrimaryFamilyForGdi,
        IReadOnlyList<string> AllCandidateNames);

    private static bool TryParseSfntContainer(
        ReadOnlySpan<byte> span,
        string fontFilePath,
        out SfntParseResult? result,
        out FontCompatibilityIssueCode? errorCode,
        out string errorDetail)
    {
        result = null;
        errorCode = null;
        errorDetail = string.Empty;

        if (span.Length < 12)
        {
            errorCode = FontCompatibilityIssueCode.InvalidHeader;
            errorDetail = "File too short (< 12 bytes)";
            return false;
        }

        uint sfntVersion = BinaryPrimitives.ReadUInt32BigEndian(span[..4]);
        if (sfntVersion == 0x74746366) // 'ttcf' TrueType Collection
        {
            errorCode = FontCompatibilityIssueCode.UnsupportedContainer;
            errorDetail = "TrueType Collection (.ttc)";
            return false;
        }

        bool isSfnt = sfntVersion is 0x00010000 or 0x4F54544F or 0x74727565 or 0x74797031;
        if (!isSfnt)
        {
            errorCode = FontCompatibilityIssueCode.InvalidHeader;
            errorDetail = $"0x{sfntVersion:X8}";
            return false;
        }

        ushort numTables = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(4, 2));
        if (numTables == 0 || 12 + numTables * 16 > span.Length)
        {
            errorCode = FontCompatibilityIssueCode.InvalidHeader;
            errorDetail = "Invalid SFNT table directory";
            return false;
        }

        int headOff = -1, headLen = 0;
        int hheaOff = -1, hheaLen = 0;
        int os2Off = -1, os2Len = 0;
        int nameOff = -1, nameLen = 0;
        bool hasGlyf = false;
        bool hasCff = false;

        for (int i = 0; i < numTables; i++)
        {
            int rec = 12 + i * 16;
            uint tag = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(rec, 4));
            uint off = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(rec + 8, 4));
            uint len = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(rec + 12, 4));
            if (off >= (uint)span.Length || len > (uint)span.Length - off)
            {
                continue;
            }

            switch (tag)
            {
                case TagHead: headOff = (int)off; headLen = (int)len; break;
                case TagHhea: hheaOff = (int)off; hheaLen = (int)len; break;
                case TagOs2: os2Off = (int)off; os2Len = (int)len; break;
                case TagName: nameOff = (int)off; nameLen = (int)len; break;
                case TagGlyf: hasGlyf = len > 0; break;
                case TagCff:
                case TagCff2:
                    hasCff = len > 0;
                    break;
            }
        }

        if (!hasGlyf && !hasCff)
        {
            errorCode = FontCompatibilityIssueCode.InvalidHeader;
            errorDetail = "Missing outline tables (glyf / CFF)";
            return false;
        }

        int unitsPerEm = 1000;
        if (headOff >= 0 && headLen >= 20)
        {
            unitsPerEm = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(headOff + 18, 2));
            if (unitsPerEm <= 0)
            {
                unitsPerEm = 1000;
            }
        }

        int ascender = (int)Math.Round(unitsPerEm * 0.80);
        int descender = -(int)Math.Round(unitsPerEm * 0.20);
        int lineGap = 0;
        if (hheaOff >= 0 && hheaLen >= 10)
        {
            ascender = BinaryPrimitives.ReadInt16BigEndian(span.Slice(hheaOff + 4, 2));
            descender = BinaryPrimitives.ReadInt16BigEndian(span.Slice(hheaOff + 6, 2));
            lineGap = BinaryPrimitives.ReadInt16BigEndian(span.Slice(hheaOff + 8, 2));
        }

        int capHeight = 0;
        if (os2Off >= 0 && os2Len >= 90)
        {
            ushort os2Version = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(os2Off, 2));
            if (os2Version >= 2)
            {
                capHeight = BinaryPrimitives.ReadInt16BigEndian(span.Slice(os2Off + 88, 2));
            }
        }

        bool hasNameTable = false;
        var candidateNames = new List<string>();
        string primaryFamily = string.Empty;

        if (nameOff >= 0 && nameLen >= 6)
        {
            ReadOnlySpan<byte> nameTbl = span.Slice(nameOff, nameLen);
            ushort count = BinaryPrimitives.ReadUInt16BigEndian(nameTbl.Slice(2, 2));
            ushort stringOffset = BinaryPrimitives.ReadUInt16BigEndian(nameTbl.Slice(4, 2));
            if (6 + count * 12 <= nameTbl.Length)
            {
                string best1 = string.Empty;
                string best16 = string.Empty;
                string best4 = string.Empty;
                string mac1 = string.Empty;

                for (int i = 0; i < count; i++)
                {
                    int entry = 6 + i * 12;
                    ushort platformId = BinaryPrimitives.ReadUInt16BigEndian(nameTbl.Slice(entry, 2));
                    ushort nameId = BinaryPrimitives.ReadUInt16BigEndian(nameTbl.Slice(entry + 6, 2));
                    ushort len = BinaryPrimitives.ReadUInt16BigEndian(nameTbl.Slice(entry + 8, 2));
                    ushort strOff = BinaryPrimitives.ReadUInt16BigEndian(nameTbl.Slice(entry + 10, 2));
                    if (len == 0 || nameId is not (1 or 16 or 4))
                    {
                        continue;
                    }

                    int absStart = stringOffset + strOff;
                    if (absStart < 0 || absStart + len > nameTbl.Length)
                    {
                        continue;
                    }

                    ReadOnlySpan<byte> rawStr = nameTbl.Slice(absStart, len);
                    string decoded = string.Empty;
                    if (platformId is 3 or 0 && len >= 2)
                    {
                        decoded = Encoding.BigEndianUnicode.GetString(rawStr).Trim('\0', ' ');
                    }
                    else if (platformId == 1)
                    {
                        decoded = Encoding.Latin1.GetString(rawStr).Trim('\0', ' ');
                    }

                    if (string.IsNullOrWhiteSpace(decoded))
                    {
                        continue;
                    }

                    if (!candidateNames.Contains(decoded, StringComparer.OrdinalIgnoreCase))
                    {
                        candidateNames.Add(decoded);
                    }

                    if (platformId is 3 or 0)
                    {
                        if (nameId == 1 && string.IsNullOrEmpty(best1)) best1 = decoded;
                        else if (nameId == 16 && string.IsNullOrEmpty(best16)) best16 = decoded;
                        else if (nameId == 4 && string.IsNullOrEmpty(best4)) best4 = decoded;
                    }
                    else if (platformId == 1 && nameId == 1 && string.IsNullOrEmpty(mac1))
                    {
                        mac1 = decoded;
                    }
                }

                // Match the exact priority order used in afu_sdf_baker.cpp ExtractFontFamilyFromSfnt.
                primaryFamily = !string.IsNullOrEmpty(best1) ? best1
                    : !string.IsNullOrEmpty(best16) ? best16
                    : !string.IsNullOrEmpty(best4) ? best4
                    : mac1;
                hasNameTable = !string.IsNullOrEmpty(primaryFamily);
            }
        }

        if (string.IsNullOrWhiteSpace(primaryFamily))
        {
            primaryFamily = Path.GetFileNameWithoutExtension(fontFilePath);
        }

        var metrics = new FontSfntMetrics(
            UnitsPerEm: unitsPerEm,
            Ascender: ascender,
            Descender: descender,
            LineGap: lineGap,
            CapHeight: capHeight,
            FamilyName: primaryFamily,
            IsTrueTypeOutlines: hasGlyf,
            IsCffOutlines: hasCff && !hasGlyf);

        result = new SfntParseResult(metrics, hasNameTable, primaryFamily, candidateNames);
        return true;
    }

    private static bool VerifyGdiBakerCompatibility(
        string fontFilePath,
        SfntParseResult parsed,
        IReadOnlySet<int> codepoints,
        string targetLanguageCode,
        List<FontCompatibilityIssue> issues)
    {
        int added = AddFontResourceExW(fontFilePath, FrPrivate, IntPtr.Zero);
        if (added <= 0)
        {
            issues.Add(new FontCompatibilityIssue(FontCompatibilityIssueCode.GdiLoadFailed, IsError: true, Path.GetFileName(fontFilePath)));
            return false;
        }

        IntPtr hdc = IntPtr.Zero;
        IntPtr hFont = IntPtr.Zero;
        IntPtr prevObj = IntPtr.Zero;

        try
        {
            hdc = CreateCompatibleDC(IntPtr.Zero);
            if (hdc == IntPtr.Zero)
            {
                return true;
            }

            // Mirror afu_sdf_baker.cpp CreateFontW(-samplePx, ..., OUT_TT_ONLY_PRECIS, ..., familyW.c_str())
            hFont = CreateFontW(
                -36, 0, 0, 0,
                400, 0, 0, 0,
                DefaultCharset,
                OutTtOnlyPrecis,
                ClipDefaultPrecis,
                AntialiasedQuality,
                0,
                parsed.PrimaryFamilyForGdi);

            if (hFont == IntPtr.Zero)
            {
                issues.Add(new FontCompatibilityIssue(FontCompatibilityIssueCode.GdiLoadFailed, IsError: true, parsed.PrimaryFamilyForGdi));
                return false;
            }

            prevObj = SelectObject(hdc, hFont);
            var faceBuffer = new char[64];
            int copied = GetTextFaceW(hdc, faceBuffer.Length, faceBuffer);
            string resolvedFace = copied > 0
                ? new string(faceBuffer, 0, Math.Max(0, copied - 1)).Trim('\0', ' ')
                : string.Empty;

            if (!string.IsNullOrEmpty(resolvedFace) && parsed.AllCandidateNames.Count > 0)
            {
                bool matchesAnyParsedName = parsed.AllCandidateNames.Any(name =>
                {
                    string gdiTrunc = name.Length > 31 ? name[..31] : name;
                    return resolvedFace.Equals(gdiTrunc, StringComparison.OrdinalIgnoreCase) ||
                           resolvedFace.StartsWith(gdiTrunc, StringComparison.OrdinalIgnoreCase) ||
                           gdiTrunc.StartsWith(resolvedFace, StringComparison.OrdinalIgnoreCase);
                });

                if (!matchesAnyParsedName)
                {
                    issues.Add(new FontCompatibilityIssue(
                        FontCompatibilityIssueCode.GdiFallbackSubstituted,
                        IsError: false,
                        Detail: $"{parsed.PrimaryFamilyForGdi} -> {resolvedFace}"));
                }
            }

            int probeChar = SelectGdiProbeCodepoint(codepoints, targetLanguageCode);
            if (probeChar > 0)
            {
                ushort[] indices = new ushort[1];
                string probeStr = char.ConvertFromUtf32(probeChar);
                uint giRes = GetGlyphIndicesW(hdc, probeStr, 1, indices, GgiMarkNonexistingGlyphs);
                if (giRes == GdiError || indices[0] == 0xFFFF)
                {
                    issues.Add(new FontCompatibilityIssue(
                        FontCompatibilityIssueCode.GdiGlyphOutlineFailed,
                        IsError: true,
                        Detail: $"U+{probeChar:X4}"));
                    return false;
                }

                var gm = new GlyphMetricsNative();
                var mat = IdentityMat2;
                uint outlineBytes = GetGlyphOutlineW(hdc, (uint)probeChar, GgoGray8Bitmap, ref gm, 0, IntPtr.Zero, ref mat);
                if (outlineBytes == GdiError)
                {
                    uint metricsCheck = GetGlyphOutlineW(hdc, (uint)probeChar, GgoMetrics, ref gm, 0, IntPtr.Zero, ref mat);
                    if (metricsCheck == GdiError)
                    {
                        issues.Add(new FontCompatibilityIssue(
                            FontCompatibilityIssueCode.GdiGlyphOutlineFailed,
                            IsError: true,
                            Detail: $"U+{probeChar:X4}"));
                        return false;
                    }
                }
            }

            return true;
        }
        finally
        {
            if (hdc != IntPtr.Zero && prevObj != IntPtr.Zero)
            {
                SelectObject(hdc, prevObj);
            }

            if (hFont != IntPtr.Zero)
            {
                DeleteObject(hFont);
            }

            if (hdc != IntPtr.Zero)
            {
                DeleteDC(hdc);
            }

            RemoveFontResourceExW(fontFilePath, FrPrivate, IntPtr.Zero);
        }
    }

    private static int SelectGdiProbeCodepoint(IReadOnlySet<int> codepoints, string targetLanguageCode)
    {
        int[] candidates = targetLanguageCode.ToLowerInvariant() switch
        {
            "vi" => ['ă', 'đ', 'A', 'a'],
            "ru" => ['Д', 'б', 'A', 'a'],
            "zh-cn" => ['新', '游', 'A', 'a'],
            "ja" => ['あ', 'ア', 'A', 'a'],
            "ko" => ['가', '한', 'A', 'a'],
            _ => ['A', 'a', '0']
        };

        foreach (int cp in candidates)
        {
            if (codepoints.Contains(cp))
            {
                return cp;
            }
        }

        foreach (int cp in codepoints)
        {
            if (cp is > 0x20 and <= 0xFFFF)
            {
                return cp;
            }
        }

        return 0;
    }

    private static (double? Scale, double? LineHeightScale) ComputeScaleRecommendations(
        FontSfntMetrics replacement,
        ExtractedFontMetrics? originalMetrics,
        string? originalFontFilePath)
    {
        double origCapRatio = 0.0;
        double origLineRatio = 0.0;

        FontFaceMetrics? face = originalMetrics?.FaceInfo;
        if (face is not null && face.PointSize > 0.1f)
        {
            if (face.CapLine > 0.1f)
            {
                origCapRatio = face.CapLine / face.PointSize;
            }
            else if (face.AscentLine > 0.1f)
            {
                origCapRatio = (face.AscentLine * 0.72) / face.PointSize;
            }

            if (face.LineHeight > 0.1f)
            {
                origLineRatio = face.LineHeight / face.PointSize;
            }
        }

        if ((origCapRatio <= 0.1 || origLineRatio <= 0.2) &&
            !string.IsNullOrWhiteSpace(originalFontFilePath) &&
            TryReadSfntMetrics(originalFontFilePath, out FontSfntMetrics? origSfnt) &&
            origSfnt is not null)
        {
            if (origCapRatio <= 0.1)
            {
                origCapRatio = origSfnt.CapHeightRatio;
            }

            if (origLineRatio <= 0.2)
            {
                origLineRatio = origSfnt.LineHeightRatio;
            }
        }

        double repCapRatio = replacement.CapHeightRatio;
        if (origCapRatio <= 0.1 || repCapRatio <= 0.1)
        {
            return (null, null);
        }

        double scale = Math.Clamp(Math.Round(origCapRatio / repCapRatio, 2), 0.50, 2.00);
        double? lineScale = null;

        double repLineRatio = replacement.LineHeightRatio;
        if (origLineRatio > 0.2 && repLineRatio > 0.2 && scale > 0.01)
        {
            lineScale = Math.Clamp(Math.Round((origLineRatio / repLineRatio) / scale, 2), 0.70, 1.60);
        }

        return (scale, lineScale);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointNative
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GlyphMetricsNative
    {
        public uint BlackBoxX;
        public uint BlackBoxY;
        public PointNative GlyphOrigin;
        public short CellIncX;
        public short CellIncY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FixedNative
    {
        public ushort Fract;
        public short Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Mat2Native
    {
        public FixedNative eM11;
        public FixedNative eM12;
        public FixedNative eM21;
        public FixedNative eM22;
    }

    private static readonly Mat2Native IdentityMat2 = new()
    {
        eM11 = new FixedNative { Value = 1, Fract = 0 },
        eM12 = new FixedNative { Value = 0, Fract = 0 },
        eM21 = new FixedNative { Value = 0, Fract = 0 },
        eM22 = new FixedNative { Value = 1, Fract = 0 }
    };

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern int AddFontResourceExW(string name, uint fl, IntPtr res);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveFontResourceExW(string name, uint fl, IntPtr res);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFontW(
        int cHeight,
        int cWidth,
        int cEscapement,
        int cOrientation,
        int cWeight,
        uint bItalic,
        uint bUnderline,
        uint bStrikeOut,
        uint iCharSet,
        uint iOutPrecision,
        uint iClipPrecision,
        uint iQuality,
        uint iPitchAndFamily,
        string pszFaceName);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr ho);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetTextFaceW(IntPtr hdc, int c, [Out] char[] lpName);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetGlyphIndicesW(IntPtr hdc, string lpstr, int c, [Out] ushort[] pgi, uint fl);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetGlyphOutlineW(
        IntPtr hdc,
        uint uChar,
        uint fuFormat,
        ref GlyphMetricsNative lpgm,
        uint cjBuffer,
        IntPtr pvBuffer,
        ref Mat2Native lpmat2);
}
