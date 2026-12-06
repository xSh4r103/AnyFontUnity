using System.Text;
using AnyFontUnity.Core.Extraction;
using AnyFontUnity.Core.Fonts;
using Xunit;

namespace AnyFontUnity.Tests;

public sealed class FontCompatibilityTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"afu_compat_tests_{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
            catch
            {
                // Ignore transient file locks during test cleanup.
            }
        }
    }

    [Fact]
    public void FindMissingCharactersForLanguage_DetectsRussianYoAndExactMissingSet()
    {
        // All Russian letters except Ё and ё
        var setWithoutYo = new HashSet<int>();
        foreach (Rune r in "АБВГДЕЖЗИЙКЛМНОПРСТУФХЦЧШЩЪЫЬЭЮЯабвгдежзийклмнопрстуфхцчшщъыьэюя".EnumerateRunes())
        {
            setWithoutYo.Add(r.Value);
        }

        LanguageMissingGlyphsResult result = FontCoverageAnalyzer.FindMissingCharactersForLanguage(setWithoutYo, "ru");
        Assert.Equal("ru", result.Code);
        Assert.Equal(64, result.SupportedChars);
        Assert.Equal(66, result.TotalProbeChars);
        Assert.Equal(["Ё", "ё"], result.MissingCharacters);
    }

    [Fact]
    public void Validate_RejectsMissingCorruptAndCollectionFonts()
    {
        Directory.CreateDirectory(_tempRoot);

        FontCompatibilityReport missing = FontCompatibilityValidator.Validate(
            Path.Combine(_tempRoot, "does_not_exist.ttf"),
            "ru");
        Assert.Equal(FontCompatibilityLevel.Incompatible, missing.Level);
        Assert.False(missing.IsContainerValid);
        Assert.Contains(missing.Issues, i => i.Code == FontCompatibilityIssueCode.FileMissing && i.IsError);

        string corruptPath = Path.Combine(_tempRoot, "broken.ttf");
        File.WriteAllBytes(corruptPath, "NOT_A_FONT_HEADER_BYTES"u8.ToArray());
        FontCompatibilityReport corrupt = FontCompatibilityValidator.Validate(corruptPath, "en");
        Assert.Equal(FontCompatibilityLevel.Incompatible, corrupt.Level);
        Assert.False(corrupt.IsContainerValid);
        Assert.Contains(corrupt.Issues, i => i.Code == FontCompatibilityIssueCode.InvalidHeader && i.IsError);

        string ttcPath = Path.Combine(_tempRoot, "collection.ttc");
        File.WriteAllBytes(ttcPath, "ttcf\x00\x01\x00\x00\x00\x00\x00\x02"u8.ToArray());
        FontCompatibilityReport ttc = FontCompatibilityValidator.Validate(ttcPath, "en");
        Assert.Equal(FontCompatibilityLevel.Incompatible, ttc.Level);
        Assert.False(ttc.IsContainerValid);
        Assert.Contains(ttc.Issues, i => i.Code == FontCompatibilityIssueCode.UnsupportedContainer && i.IsError);
    }

    [Fact]
    public void Validate_RealWindowsFont_PassesGdiAndDetectsTargetCoverageAndScale()
    {
        string arialPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf");
        if (!File.Exists(arialPath))
        {
            return;
        }

        var origMetrics = new ExtractedFontMetrics(
            OriginalName: "GameBodyFont",
            NormalizedName: "gamebodyfont",
            FontKind: ExtractedFontKind.TextMeshPro,
            Version: "1.1.0",
            FaceInfo: new FontFaceMetrics("GameBody", "Regular", 40f, 1f, 44f, 34f, 24f, 18f, 0f, -8f, 0f, 0f, -4f, 2f, 20f),
            AtlasInfo: new FontAtlasInfo(512, 512, 5, 4169, "Alpha8", FontAtlasChannelMode.Alpha, "Static"),
            Glyphs: [],
            Characters: []);

        FontCompatibilityReport ruReport = FontCompatibilityValidator.Validate(arialPath, "ru", origMetrics);
        Assert.True(ruReport.IsContainerValid);
        Assert.True(ruReport.GdiVerified);
        Assert.Equal("TTF", ruReport.FormatLabel);
        Assert.Equal(FontCompatibilityLevel.Compatible, ruReport.Level);
        Assert.NotNull(ruReport.SfntMetrics);
        Assert.NotNull(ruReport.RecommendedScale);
        Assert.InRange(ruReport.RecommendedScale!.Value, 0.50, 2.00);
        Assert.Empty(ruReport.TargetLanguageCoverage.MissingCharacters);

        FontCompatibilityReport jaReport = FontCompatibilityValidator.Validate(arialPath, "ja", origMetrics);
        Assert.Equal(FontCompatibilityLevel.Warning, jaReport.Level);
        Assert.Contains(jaReport.Issues, i => i.Code == FontCompatibilityIssueCode.MissingTargetLanguageGlyphs && !i.IsError);
        Assert.NotEmpty(jaReport.TargetLanguageCoverage.MissingCharacters);
    }

    [Fact]
    public void Validate_WithCustomPreviewText_FlagsMissingPreviewCharactersEvenWhenTargetLangIsEn()
    {
        string arialPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf");
        if (!File.Exists(arialPath))
        {
            return;
        }

        FontCompatibilityReport previewWarn = FontCompatibilityValidator.Validate(
            arialPath,
            targetLanguageCode: "en",
            customPreviewText: "Hello 日本語");
        Assert.Equal(FontCompatibilityLevel.Warning, previewWarn.Level);
        Assert.Contains(previewWarn.Issues, i => i.Code == FontCompatibilityIssueCode.MissingPreviewTextGlyphs && i.Detail.Contains('日'));
    }
}
