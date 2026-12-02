using AnyFontUnity.Core.Contracts;
using AnyFontUnity.Core.Extraction;
using Xunit;

namespace AnyFontUnity.Tests;

public sealed class FontScannerTests : IDisposable
{
    private readonly string _tempCacheRoot = Path.Combine(Path.GetTempPath(), $"afu_scanner_tests_{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempCacheRoot))
        {
            try
            {
                Directory.Delete(_tempCacheRoot, recursive: true);
            }
            catch
            {
                // Ignore transient file locks during cleanup.
            }
        }
    }

    [Fact]
    public void FontCacheStore_TryLoadManifest_Stats_ResolveFile_AndDeleteCleanly()
    {
        var store = new FontCacheStore(_tempCacheRoot);
        const string gameId = "game_test_01";

        string gameCacheDir = store.GetGameCacheDirectory(gameId);
        string fontDir = Path.Combine(gameCacheDir, "fonts", "001_LiberationSans_SDF");
        Directory.CreateDirectory(fontDir);

        string metricsRel = "fonts/001_LiberationSans_SDF/metrics.json";
        string atlasRel = "fonts/001_LiberationSans_SDF/atlas.png";
        File.WriteAllBytes(Path.Combine(gameCacheDir, "fonts", "001_LiberationSans_SDF", "atlas.png"), [0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4]);

        var metrics = new ExtractedFontMetrics(
            OriginalName: "LiberationSans SDF",
            NormalizedName: "LiberationSans",
            FontKind: ExtractedFontKind.TextMeshPro,
            Version: "1.4.0",
            FaceInfo: new FontFaceMetrics("LiberationSans", "Regular", 86f, 1f, 97f, 77f, 60f, 45f, 0f, -20f, 60f, -15f, -8f, 5f, 22f),
            AtlasInfo: new FontAtlasInfo(1024, 1024, 9, 4169, "Alpha8", FontAtlasChannelMode.Alpha, "Dynamic"),
            Glyphs: [],
            Characters: []);

        StaticFontExtractor.WriteMetricsAtomic(Path.Combine(gameCacheDir, "fonts", "001_LiberationSans_SDF", "metrics.json"), metrics);

        var entry = new ExtractedFontEntry(
            Id: "001_LiberationSans_SDF",
            OriginalName: "LiberationSans SDF",
            NormalizedName: "LiberationSans",
            FontKind: ExtractedFontKind.TextMeshPro,
            SourceAssetFile: "resources.assets",
            PathId: 12345,
            TtfRelativePath: null,
            AtlasRelativePath: atlasRel,
            MetricsRelativePath: metricsRel,
            AtlasWidth: 1024,
            AtlasHeight: 1024,
            GlyphCount: 250,
            CharacterCount: 249,
            AtlasPopulationMode: "Dynamic",
            IsDynamicEmpty: false,
            ShaderHint: "TextMeshPro/Distance Field",
            SourceFontName: null,
            DiscoverySource: FontDiscoverySource.StaticAndRuntime,
            SeenAtRuntime: true,
            RuntimePointSize: 86f,
            RuntimeLineHeight: 97f,
            RuntimeGlyphCount: 250);

        DateTimeOffset scannedAt = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
        var manifest = new FontCacheManifest(
            SchemaVersion: ContractConstants.SchemaVersion,
            GameId: gameId,
            DisplayName: "Test Game",
            UnityVersion: "6000.3.20f1",
            Backend: "IL2CPP (Metadata v39)",
            ScannedAtUtc: scannedAt,
            ScannedAssetFiles: 5,
            ScannedBundleFiles: 1,
            ElapsedMilliseconds: 420,
            IncludeAddressables: true,
            Fonts: [entry],
            Warnings: [],
            RuntimeProbedAtUtc: scannedAt.AddMinutes(1));

        StaticFontExtractor.SaveManifest(_tempCacheRoot, manifest);

        FontCacheManifest? loadedManifest = store.TryLoadManifest(gameId);
        Assert.NotNull(loadedManifest);
        Assert.Single(loadedManifest!.Fonts);
        Assert.True(loadedManifest.Fonts[0].SeenAtRuntime);

        ExtractedFontMetrics? loadedMetrics = store.TryLoadMetrics(gameId, entry);
        Assert.NotNull(loadedMetrics);
        Assert.Equal("LiberationSans", loadedMetrics!.FaceInfo!.FamilyName);
        Assert.Equal(86f, loadedMetrics.FaceInfo.PointSize);

        string? resolvedAtlas = store.ResolveCachedFilePath(gameId, atlasRel);
        Assert.NotNull(resolvedAtlas);
        Assert.True(File.Exists(resolvedAtlas));

        // Directory traversal attempt must be rejected.
        Assert.Null(store.ResolveCachedFilePath(gameId, "../../Windows/System32/notepad.exe"));

        FontCacheStats stats = store.GetStats(gameId);
        Assert.True(stats.Exists);
        Assert.Equal(3, stats.FileCount);
        Assert.True(stats.TotalBytes > 0);
        Assert.Equal(scannedAt, stats.ScannedAtUtc);

        Assert.True(store.DeleteGameCache(gameId));
        Assert.False(Directory.Exists(gameCacheDir));
        Assert.False(store.DeleteGameCache(gameId));
    }

    [Fact]
    public void FontCacheStore_MissingGame_ReturnsSafeEmptyStatsAndNullManifest()
    {
        var store = new FontCacheStore(_tempCacheRoot);
        Assert.Null(store.TryLoadManifest("nonexistent_game"));

        FontCacheStats stats = store.GetStats("nonexistent_game");
        Assert.False(stats.Exists);
        Assert.Equal(0, stats.FileCount);
        Assert.Equal(0, stats.TotalBytes);
    }

    [Fact]
    public void FontCoverageAnalyzer_AnalyzeAndMask_MasksMissingVietnameseAndCjkWithQuestionMarks()
    {
        var asciiOnly = new HashSet<int>();
        for (int cp = 0x20; cp <= 0x7E; cp++)
        {
            asciiOnly.Add(cp);
        }

        FontCoverageReport report = FontCoverageAnalyzer.Analyze(asciiOnly);
        Assert.True(report.HasRealCodepointData);

        LanguageCoverageItem en = report.Languages.First(l => l.Code == "en");
        LanguageCoverageItem vi = report.Languages.First(l => l.Code == "vi");
        LanguageCoverageItem zh = report.Languages.First(l => l.Code == "zh-CN");
        LanguageCoverageItem ja = report.Languages.First(l => l.Code == "ja");
        LanguageCoverageItem ko = report.Languages.First(l => l.Code == "ko");

        Assert.Equal(LanguageSupportStatus.Supported, en.Status);
        Assert.Equal(LanguageSupportStatus.Unsupported, vi.Status);
        Assert.Equal(LanguageSupportStatus.Unsupported, zh.Status);
        Assert.Equal(LanguageSupportStatus.Unsupported, ja.Status);
        Assert.Equal(LanguageSupportStatus.Unsupported, ko.Status);

        string maskedVi = string.Concat(FontCoverageAnalyzer.MaskUnsupportedText("Trò chơi mới", asciiOnly).Select(s => s.Text));
        Assert.Equal("Tr? ch?i m?i", maskedVi);

        string maskedZh = string.Concat(FontCoverageAnalyzer.MaskUnsupportedText("新游戏", asciiOnly).Select(s => s.Text));
        Assert.Equal("???", maskedZh);
    }

    [Fact]
    public void FontCoverageAnalyzer_RealWindowsFont_ParsesCmapFormat4AndDetectsLatin()
    {
        string arialPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf");
        if (!File.Exists(arialPath))
        {
            return;
        }

        HashSet<int> codepoints = FontCoverageAnalyzer.ReadSupportedCodepointsFromFontFile(arialPath);
        Assert.True(codepoints.Count > 500);

        FontCoverageReport report = FontCoverageAnalyzer.Analyze(codepoints);
        Assert.Equal(LanguageSupportStatus.Supported, report.Languages.First(l => l.Code == "en").Status);
        Assert.Equal(LanguageSupportStatus.Supported, report.Languages.First(l => l.Code == "vi").Status);
        Assert.Equal(LanguageSupportStatus.Supported, report.Languages.First(l => l.Code == "ru").Status);
        Assert.Equal(LanguageSupportStatus.Unsupported, report.Languages.First(l => l.Code == "zh-CN").Status);
    }
}
