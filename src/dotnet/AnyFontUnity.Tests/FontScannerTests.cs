using AnyFontUnity.Core.Contracts;
using AnyFontUnity.Core.Detection;
using AnyFontUnity.Core.Extraction;
using AnyFontUnity.Core.Probing;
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

    [Fact]
    public void StaticFontExtractor_EnumerateFontCandidateBundles_FindsExternalAssetBundlesAndSkipsHugeNonFontMedia()
    {
        string gameDir = Path.Combine(_tempCacheRoot, "fake_pow");
        string dataDir = Path.Combine(gameDir, "FakeGame_Data");
        string streamingDir = Path.Combine(dataDir, "StreamingAssets");
        string extBundlesDir = Path.Combine(gameDir, "AssetBundles");
        Directory.CreateDirectory(streamingDir);
        Directory.CreateDirectory(extBundlesDir);

        byte[] unityFsHeader = [.. "UnityFS"u8, 0, 0, 0, 0, 6];
        string uiFont = Path.Combine(extBundlesDir, "ui_font");
        string ui0 = Path.Combine(extBundlesDir, "ui_0");
        string audio = Path.Combine(extBundlesDir, "audio");
        string imageUi0 = Path.Combine(extBundlesDir, "image_ui_0");
        string sheet = Path.Combine(extBundlesDir, "AssetBundleSheet.sheet");

        File.WriteAllBytes(uiFont, unityFsHeader);
        File.WriteAllBytes(ui0, unityFsHeader);
        File.WriteAllBytes(audio, unityFsHeader);
        File.WriteAllBytes(imageUi0, unityFsHeader);
        File.WriteAllBytes(sheet, [1, 2, 3, 4, 5, 6, 7, 8]);

        List<string> found = StaticFontExtractor.EnumerateFontCandidateBundles(gameDir, dataDir);

        Assert.Equal(2, found.Count);
        Assert.Equal(Path.GetFullPath(uiFont), found[0]);
        Assert.Equal(Path.GetFullPath(ui0), found[1]);
        Assert.DoesNotContain(found, p => p.EndsWith("audio", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(found, p => p.EndsWith("image_ui_0", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(found, p => p.EndsWith(".sheet", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void RuntimeInspectMerger_ParseDetectedFontsFromCoreLog_ExtractsLegacyAndTmpAndIgnoresAfuPrefix()
    {
        string logPath = Path.Combine(_tempCacheRoot, "core.log");
        Directory.CreateDirectory(_tempCacheRoot);
        File.WriteAllLines(logPath,
        [
            "[2026-12-22 13:43:25.763 UTC][INFO][INSPECT] [FONT DETECTED] name=\"Arial\" norm=\"Arial\" engine=legacy_ui atlas=dynamic (pt=16.0 scale=1.00 lh=18.0 glyphs=0) shader=\"GUI/Text Shader\"",
            "[2026-12-22 13:43:26.000 UTC][INFO][INSPECT] [FONT DETECTED] name=\"Arial\" norm=\"Arial\" engine=legacy_ui atlas=dynamic (pt=20.0 scale=1.00 lh=22.0 glyphs=0) shader=\"GUI/Text Shader\"",
            "[2026-12-22 13:43:27.000 UTC][INFO][INSPECT] [FONT DETECTED] name=\"[AFU] Neucha\" norm=\"Neucha\" engine=legacy_ui atlas=dynamic (pt=16.0 scale=1.00 lh=18.0 glyphs=0) shader=\"GUI/Text Shader\"",
            "[2026-12-22 13:43:28.000 UTC][INFO][INSPECT] [FONT DETECTED] name=\"NotoSans SDF\" norm=\"NotoSans\" engine=tmp atlas=dynamic (pt=42.0 scale=1.00 lh=48.5 glyphs=128) shader=\"TextMeshPro/Distance Field\""
        ]);

        IReadOnlyList<DetectedRuntimeFont> parsed = RuntimeInspectMerger.ParseDetectedFontsFromCoreLog(logPath);

        Assert.Equal(2, parsed.Count);
        Assert.Equal("Arial", parsed[0].Name);
        Assert.Equal("legacy_ui", parsed[0].Engine);
        Assert.Equal(16.0f, parsed[0].PointSize);
        Assert.Equal(18.0f, parsed[0].LineHeight);
        Assert.Equal("GUI/Text Shader", parsed[0].MaterialShader);

        Assert.Equal("NotoSans SDF", parsed[1].Name);
        Assert.Equal("tmp", parsed[1].Engine);
        Assert.Equal(128, parsed[1].GlyphCount);
    }

    [Fact]
    public void RuntimeInspectMerger_TryMergeFromGameRuntimeArtifacts_MergesCoreLogAndRespectsOnlyIfNewer()
    {
        string gameDir = Path.Combine(_tempCacheRoot, "game_runtime");
        string dataDir = Path.Combine(gameDir, "TestGame_Data");
        string logsDir = Path.Combine(gameDir, "AnyFontUnity", "logs");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(logsDir);

        string coreLog = Path.Combine(logsDir, "core.log");
        File.WriteAllText(
            coreLog,
            "[2026-12-22 13:43:25.763 UTC][INFO][INSPECT] [FONT DETECTED] name=\"Arial\" norm=\"Arial\" engine=legacy_ui atlas=dynamic (pt=16.0 scale=1.00 lh=18.0 glyphs=0) shader=\"GUI/Text Shader\"\n");

        const string gameId = "pow_merge_test";
        var staticEntry = new ExtractedFontEntry(
            Id: "001_arial_effecttool",
            OriginalName: "arial effecttool",
            NormalizedName: "arial effecttool",
            FontKind: ExtractedFontKind.UnityFont,
            SourceAssetFile: "resources.assets",
            PathId: 42,
            TtfRelativePath: null,
            AtlasRelativePath: null,
            MetricsRelativePath: null,
            AtlasWidth: 0,
            AtlasHeight: 0,
            GlyphCount: 0,
            CharacterCount: 0,
            AtlasPopulationMode: "Dynamic",
            IsDynamicEmpty: false,
            ShaderHint: null,
            SourceFontName: null);

        var staticManifest = new FontCacheManifest(
            SchemaVersion: ContractConstants.SchemaVersion,
            GameId: gameId,
            DisplayName: "TestGame",
            UnityVersion: "2018.4.32f1",
            Backend: "MonoBleedingEdge",
            ScannedAtUtc: DateTimeOffset.UtcNow.AddMinutes(-5),
            ScannedAssetFiles: 1,
            ScannedBundleFiles: 0,
            ElapsedMilliseconds: 100,
            IncludeAddressables: true,
            Fonts: [staticEntry],
            Warnings: []);
        StaticFontExtractor.SaveManifest(_tempCacheRoot, staticManifest);

        var gameInfo = new UnityGameInfo(
            GameId: gameId,
            DisplayName: "TestGame",
            CompanyName: null,
            GameDirectory: gameDir,
            ExecutablePath: Path.Combine(gameDir, "TestGame.exe"),
            ExecutableName: "TestGame.exe",
            DataDirectory: dataDir,
            Architecture: GameArchitecture.X64,
            UnityVersion: UnityVersionInfo.Unknown,
            Backend: new ScriptingBackendInfo(ScriptingBackendKind.Mono, "MonoBleedingEdge", null, false, null, null),
            TextEngine: new TextEngineInfo(TextEngineKind.LegacyUi, "Legacy", false, false, false, true, false, []),
            AssetLayout: new AssetLayoutInfo(AssetLayoutKind.LooseAssets, false, false, false, 1),
            PatchStatus: new PatchStatusInfo(true, "version.dll", true, false, false, true, "version.dll", [], []));

        RuntimeMergeSummary? first = RuntimeInspectMerger.TryMergeFromGameRuntimeArtifacts(
            gameInfo,
            _tempCacheRoot,
            onlyIfNewerThanManifest: false);
        Assert.NotNull(first);
        Assert.Equal(1, first!.AddedRuntimeOnlyCount);
        Assert.Equal(2, first.Manifest.Fonts.Count);

        ExtractedFontEntry arial = first.Manifest.Fonts.Single(f => f.OriginalName == "Arial");
        Assert.True(arial.SeenAtRuntime);
        Assert.Equal("runtime:core.log", arial.SourceAssetFile);

        RuntimeMergeSummary? second = RuntimeInspectMerger.TryMergeFromGameRuntimeArtifacts(
            gameInfo,
            _tempCacheRoot,
            onlyIfNewerThanManifest: true);
        Assert.Null(second);
    }

    [Fact]
    public void StaticFontExtractor_ExtractToCache_IncludesBuiltInArialForLegacyUiGamesWithoutRuntimeLogs()
    {
        string gameDir = Path.Combine(_tempCacheRoot, "fresh_legacy_game");
        string dataDir = Path.Combine(gameDir, "FreshLegacy_Data");
        Directory.CreateDirectory(dataDir);

        var gameInfo = new UnityGameInfo(
            GameId: "fresh_legacy_01",
            DisplayName: "FreshLegacy",
            CompanyName: null,
            GameDirectory: gameDir,
            ExecutablePath: Path.Combine(gameDir, "FreshLegacy.exe"),
            ExecutableName: "FreshLegacy.exe",
            DataDirectory: dataDir,
            Architecture: GameArchitecture.X64,
            UnityVersion: UnityVersionInfo.Unknown,
            Backend: new ScriptingBackendInfo(ScriptingBackendKind.Mono, "MonoBleedingEdge", null, false, null, null),
            TextEngine: new TextEngineInfo(TextEngineKind.LegacyUi, "Legacy", false, false, false, true, false, []),
            AssetLayout: new AssetLayoutInfo(AssetLayoutKind.LooseAssets, false, false, false, 0),
            PatchStatus: new PatchStatusInfo(false, null, false, false, false, false, "version.dll", [], []));

        var options = new FontScanOptions(CacheRootDirectory: _tempCacheRoot, IncludeAddressables: false);
        FontCacheManifest manifest = StaticFontExtractor.ExtractToCache(gameInfo, options);

        ExtractedFontEntry arial = Assert.Single(manifest.Fonts);
        Assert.Equal("Arial", arial.OriginalName);
        Assert.Equal(ExtractedFontKind.UnityFont, arial.FontKind);
        Assert.Equal("unity builtin resources", arial.SourceAssetFile);
        Assert.Equal("Built-in", arial.AtlasPopulationMode);
        Assert.False(arial.IsDynamicEmpty);
    }
}
