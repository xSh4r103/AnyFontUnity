using System.Globalization;
using System.Text;
using AnyFontUnity.Core.Contracts;
using AnyFontUnity.Core.Detection;
using AnyFontUnity.Core.Extraction;
using AnyFontUnity.Core.Management;
using Xunit;

namespace AnyFontUnity.Tests;

public sealed class ManagementTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"afu_mgmt_tests_{Guid.NewGuid():N}");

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
    public void AppSettingsStore_SaveAndLoad_RoundTripsAndHandlesCorruptFile()
    {
        string configDir = Path.Combine(_tempRoot, "config");
        var store = new AppSettingsStore(configDir);

        var original = new AppSettings
        {
            ThemeMode = AppThemeMode.Dark,
            LanguageCode = "vi",
            PreferredProxyDll = "version.dll",
            LastSelectedGameId = "abc123def456",
            WindowWidth = 1440,
            WindowHeight = 900,
            IsMaximized = true
        };

        store.Save(original);
        Assert.True(File.Exists(store.SettingsPath));

        AppSettings loaded = store.Load();
        Assert.Equal(AppThemeMode.Dark, loaded.ThemeMode);
        Assert.Equal("vi", loaded.LanguageCode);
        Assert.Equal("version.dll", loaded.PreferredProxyDll);
        Assert.Equal("abc123def456", loaded.LastSelectedGameId);
        Assert.Equal(1440, loaded.WindowWidth);
        Assert.Equal(900, loaded.WindowHeight);
        Assert.True(loaded.IsMaximized);

        File.WriteAllText(store.SettingsPath, "{ invalid json !!!");
        AppSettings fallback = store.Load(new CultureInfo("de-DE"));
        Assert.Equal(AppThemeMode.System, fallback.ThemeMode);
        Assert.Equal("en", fallback.LanguageCode);
        Assert.Equal("auto", fallback.PreferredProxyDll);
    }

    [Fact]
    public void AppSettingsStore_DefaultsAndLegacySchemaV1Upgrade_UseWideStartupWindow()
    {
        AppSettings defaults = AppSettingsStore.CreateDefault(new CultureInfo("en-US"));
        Assert.Equal(AppSettings.CurrentSchemaVersion, defaults.SchemaVersion);
        Assert.Equal(1560, defaults.WindowWidth);
        Assert.Equal(860, defaults.WindowHeight);

        string configDir = Path.Combine(_tempRoot, "upgrade_config");
        Directory.CreateDirectory(configDir);
        var store = new AppSettingsStore(configDir);

        File.WriteAllText(store.SettingsPath, """
            {
              "schemaVersion": 1,
              "themeMode": "dark",
              "languageCode": "vi",
              "preferredProxyDll": "auto",
              "windowWidth": 1260,
              "windowHeight": 780,
              "isMaximized": false
            }
            """);

        AppSettings upgraded = store.Load();
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.SchemaVersion);
        Assert.Equal(1560, upgraded.WindowWidth);
        Assert.Equal(860, upgraded.WindowHeight);
        Assert.Equal("vi", upgraded.LanguageCode);

        File.WriteAllText(store.SettingsPath, """
            {
              "schemaVersion": 2,
              "themeMode": "dark",
              "languageCode": "en",
              "preferredProxyDll": "auto",
              "windowWidth": 1320,
              "windowHeight": 800,
              "isMaximized": false
            }
            """);

        AppSettings preserved = store.Load();
        Assert.Equal(2, preserved.SchemaVersion);
        Assert.Equal(1320, preserved.WindowWidth);
        Assert.Equal(800, preserved.WindowHeight);
    }

    [Fact]
    public void AppSettingsStore_ResolveDefaultLanguage_MapsMajorCultures()
    {
        Assert.Equal("vi", AppSettingsStore.ResolveDefaultLanguage(new CultureInfo("vi-VN")));
        Assert.Equal("zh-CN", AppSettingsStore.ResolveDefaultLanguage(new CultureInfo("zh-CN")));
        Assert.Equal("zh-CN", AppSettingsStore.ResolveDefaultLanguage(new CultureInfo("zh-Hans")));
        Assert.Equal("ru", AppSettingsStore.ResolveDefaultLanguage(new CultureInfo("ru-RU")));
        Assert.Equal("ja", AppSettingsStore.ResolveDefaultLanguage(new CultureInfo("ja-JP")));
        Assert.Equal("ko", AppSettingsStore.ResolveDefaultLanguage(new CultureInfo("ko-KR")));
        Assert.Equal("en", AppSettingsStore.ResolveDefaultLanguage(new CultureInfo("en-US")));
        Assert.Equal("en", AppSettingsStore.ResolveDefaultLanguage(new CultureInfo("fr-FR")));
    }

    [Fact]
    public void GameLibraryStore_UpsertDeduplicatesPreservesAddedAt_AndRemovesCleanly()
    {
        string configDir = Path.Combine(_tempRoot, "library_config");
        var store = new GameLibraryStore(configDir);

        string gameDir = CreateFakeUnityGameDirectory("GameOne", out string exePath);
        GameDetectionResult detected = UnityGameDetector.Detect(exePath);
        Assert.True(detected.IsSuccess);
        Assert.NotNull(detected.GameInfo);

        DateTimeOffset t1 = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);
        DateTimeOffset t2 = t1.AddHours(2);

        (GameLibraryEntry first, bool addedFirst) = store.Upsert(detected.GameInfo!, t1);
        Assert.True(addedFirst);
        Assert.Equal(gameDir, first.GameDirectory);

        (GameLibraryEntry second, bool addedSecond) = store.Upsert(detected.GameInfo!, t2);
        Assert.False(addedSecond);
        Assert.Equal(t1, second.AddedAtUtc);
        Assert.Equal(t2, second.LastScannedAtUtc);

        IReadOnlyList<GameLibraryEntry> all = store.LoadAll();
        Assert.Single(all);

        Assert.True(store.Remove(first.GameId));
        Assert.Empty(store.LoadAll());
        Assert.False(store.Remove(first.GameId));
    }

    [Fact]
    public void LocalizationCatalog_AllSixShippedLocales_LoadWith100PercentKeyParity()
    {
        string localesDir = LocateSourceLocalesDirectory();
        LocalizationCatalog catalog = LocalizationCatalog.LoadFromDirectory(localesDir);

        Assert.True(catalog.Locales.Count >= 6);
        string[] requiredCodes = ["en", "vi", "zh-CN", "ru", "ja", "ko"];
        foreach (string code in requiredCodes)
        {
            Assert.True(catalog.TryGetLocale(code, out LocalePack? pack), $"Missing shipped locale '{code}'.");
            Assert.NotNull(pack);
            Assert.False(string.IsNullOrWhiteSpace(pack!.Meta.NativeName));
        }

        bool parityOk = catalog.ValidateKeyParity(out IReadOnlyDictionary<string, IReadOnlyList<string>> missing);
        Assert.True(parityOk, $"Missing keys detected: {string.Join("; ", missing.Select(kv => $"{kv.Key}: [{string.Join(", ", kv.Value)}]"))}");
    }

    [Fact]
    public void LocalizationCatalog_MissingKeyInSecondaryLocale_FallsBackToEnglish()
    {
        string localesDir = Path.Combine(_tempRoot, "custom_locales");
        Directory.CreateDirectory(localesDir);

        File.WriteAllText(Path.Combine(localesDir, "en.json"), """
        {
          "_meta": { "code": "en", "nativeName": "English", "englishName": "English", "author": "Test" },
          "strings": { "Hello": "Hello", "FallbackOnly": "Only in English" }
        }
        """);

        File.WriteAllText(Path.Combine(localesDir, "ja.json"), """
        {
          "_meta": { "code": "ja", "nativeName": "日本語", "englishName": "Japanese", "author": "Community" },
          "strings": { "Hello": "こんにちは" }
        }
        """);

        LocalizationCatalog catalog = LocalizationCatalog.LoadFromDirectory(localesDir);
        Assert.Equal("こんにちは", catalog.GetString("ja", "Hello"));
        Assert.Equal("Only in English", catalog.GetString("ja", "FallbackOnly"));
        Assert.Equal("Unregistered.Key", catalog.GetString("ja", "Unregistered.Key"));
    }

    [Fact]
    public void PatchRemovalService_RemovesAnyFontUnityProxyAndFolder_PreservesWinmmAndThirdPartyDlls()
    {
        string gameDir = CreateFakeUnityGameDirectory("PatchedGame", out string exePath);
        string afuDir = Path.Combine(gameDir, ContractConstants.GameSubdirName);
        Directory.CreateDirectory(Path.Combine(afuDir, "fonts"));
        Directory.CreateDirectory(Path.Combine(afuDir, "logs"));

        string winhttpPath = Path.Combine(gameDir, "winhttp.dll");
        string thirdPartyVersionPath = Path.Combine(gameDir, "version.dll");
        string thirdPartyWinmmPath = Path.Combine(gameDir, "winmm.dll");

        File.WriteAllBytes(winhttpPath, BuildFakeAfuProxyBytes());
        byte[] thirdPartyVersionBytes = Encoding.ASCII.GetBytes("THIRD_PARTY_VERSION_PROXY_BYTES");
        byte[] thirdPartyWinmmBytes = Encoding.ASCII.GetBytes("LINKNEVERDIE_WINMM_BYPASS_BYTES");
        File.WriteAllBytes(thirdPartyVersionPath, thirdPartyVersionBytes);
        File.WriteAllBytes(thirdPartyWinmmPath, thirdPartyWinmmBytes);

        File.WriteAllText(Path.Combine(afuDir, ContractConstants.ConfigFileName), "{ \"mode\": \"patch\" }");
        File.WriteAllBytes(Path.Combine(afuDir, "afu_core_il2cpp.dll"), [1, 2, 3, 4]);

        GameDetectionResult detected = UnityGameDetector.Detect(exePath);
        Assert.True(detected.IsSuccess);
        Assert.NotNull(detected.GameInfo);
        Assert.True(detected.GameInfo!.PatchStatus.IsPatched);
        Assert.Equal("winhttp.dll", detected.GameInfo.PatchStatus.ActiveProxyDll);

        PatchRemovalResult result = PatchRemovalService.RemovePatch(detected.GameInfo, _ => false);

        Assert.True(result.Success);
        Assert.False(result.BlockedByRunningProcess);
        Assert.False(result.WasAlreadyClean);
        Assert.False(File.Exists(winhttpPath));
        Assert.False(Directory.Exists(afuDir));

        // Third-party DLLs must be 100% untouched.
        Assert.True(File.Exists(thirdPartyWinmmPath));
        Assert.Equal(thirdPartyWinmmBytes, File.ReadAllBytes(thirdPartyWinmmPath));
        Assert.True(File.Exists(thirdPartyVersionPath));
        Assert.Equal(thirdPartyVersionBytes, File.ReadAllBytes(thirdPartyVersionPath));
        Assert.Contains("winmm.dll", result.PreservedThirdPartyDlls, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("version.dll", result.PreservedThirdPartyDlls, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void PatchRemovalService_RemovesVersionProxy_WhenOwnedByAnyFontUnity()
    {
        string gameDir = CreateFakeUnityGameDirectory("VersionPatchedGame", out string exePath);
        string afuDir = Path.Combine(gameDir, ContractConstants.GameSubdirName);
        Directory.CreateDirectory(afuDir);

        string versionPath = Path.Combine(gameDir, "version.dll");
        File.WriteAllBytes(versionPath, BuildFakeAfuProxyBytes());
        File.WriteAllText(Path.Combine(afuDir, ContractConstants.ConfigFileName), "{ \"mode\": \"patch\" }");

        GameDetectionResult detected = UnityGameDetector.Detect(exePath);
        Assert.True(detected.IsSuccess);
        Assert.Equal("version.dll", detected.GameInfo!.PatchStatus.ActiveProxyDll);

        PatchRemovalResult result = PatchRemovalService.RemovePatch(detected.GameInfo, _ => false);

        Assert.True(result.Success);
        Assert.False(File.Exists(versionPath));
        Assert.False(Directory.Exists(afuDir));
    }

    [Fact]
    public void PatchRemovalService_BlocksRemoval_WhenGameProcessIsRunning()
    {
        string gameDir = CreateFakeUnityGameDirectory("RunningPatchedGame", out string exePath);
        string afuDir = Path.Combine(gameDir, ContractConstants.GameSubdirName);
        Directory.CreateDirectory(afuDir);

        string winhttpPath = Path.Combine(gameDir, "winhttp.dll");
        File.WriteAllBytes(winhttpPath, BuildFakeAfuProxyBytes());
        File.WriteAllText(Path.Combine(afuDir, ContractConstants.ConfigFileName), "{ \"mode\": \"patch\" }");

        GameDetectionResult detected = UnityGameDetector.Detect(exePath);
        Assert.True(detected.IsSuccess);

        PatchRemovalResult result = PatchRemovalService.RemovePatch(detected.GameInfo!, _ => true);

        Assert.False(result.Success);
        Assert.True(result.BlockedByRunningProcess);
        Assert.True(File.Exists(winhttpPath));
        Assert.True(Directory.Exists(afuDir));
    }

    [Fact]
    public void PatchRemovalService_CleanGame_ReportsAlreadyCleanAndPreservesWinmm()
    {
        string gameDir = CreateFakeUnityGameDirectory("CleanGame", out string exePath);
        string winmmPath = Path.Combine(gameDir, "winmm.dll");
        File.WriteAllBytes(winmmPath, Encoding.ASCII.GetBytes("STEAM_EMU_WINMM"));

        GameDetectionResult detected = UnityGameDetector.Detect(exePath);
        Assert.True(detected.IsSuccess);
        Assert.False(detected.GameInfo!.PatchStatus.IsPatched);

        PatchRemovalResult result = PatchRemovalService.RemovePatch(detected.GameInfo, _ => false);

        Assert.True(result.Success);
        Assert.True(result.WasAlreadyClean);
        Assert.Empty(result.RemovedFiles);
        Assert.True(File.Exists(winmmPath));
        Assert.Contains("winmm.dll", result.PreservedThirdPartyDlls, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void PatchRemovalService_PreviewRemoval_ListsExactTargetsAndPreservedDlls()
    {
        string gameDir = CreateFakeUnityGameDirectory("PreviewGame", out string exePath);
        string afuDir = Path.Combine(gameDir, ContractConstants.GameSubdirName);
        Directory.CreateDirectory(afuDir);

        string winhttpPath = Path.Combine(gameDir, "winhttp.dll");
        File.WriteAllBytes(winhttpPath, BuildFakeAfuProxyBytes());
        File.WriteAllBytes(Path.Combine(gameDir, "winmm.dll"), [9, 8, 7]);

        GameDetectionResult detected = UnityGameDetector.Detect(exePath);
        Assert.True(detected.IsSuccess);

        PatchRemovalPreview preview = PatchRemovalService.PreviewRemoval(detected.GameInfo!);
        Assert.True(preview.HasAnyTargets);
        Assert.Single(preview.TargetProxyDlls);
        Assert.Equal(winhttpPath, preview.TargetProxyDlls[0]);
        Assert.Equal(afuDir, preview.TargetAfuDirectory);
        Assert.Contains("winmm.dll", preview.PreservedThirdPartyDlls, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void FontCacheStore_HasManifest_ReflectsManifestLifecycle()
    {
        string cacheRoot = Path.Combine(_tempRoot, "cache");
        var store = new FontCacheStore(cacheRoot);
        const string gameId = "test-game-id";

        Assert.False(store.HasManifest(string.Empty));
        Assert.False(store.HasManifest(gameId));

        Directory.CreateDirectory(store.GetGameCacheDirectory(gameId));
        Assert.False(store.HasManifest(gameId));

        var manifest = new FontCacheManifest(
            SchemaVersion: 1,
            GameId: gameId,
            DisplayName: "Test Game",
            UnityVersion: "2022.3.10f1",
            Backend: "IL2CPP",
            ScannedAtUtc: DateTimeOffset.UtcNow,
            ScannedAssetFiles: 1,
            ScannedBundleFiles: 0,
            ElapsedMilliseconds: 25,
            IncludeAddressables: true,
            Fonts: [],
            Warnings: []);

        StaticFontExtractor.SaveManifest(cacheRoot, manifest);
        Assert.True(store.HasManifest(gameId));

        Assert.True(store.DeleteGameCache(gameId));
        Assert.False(store.HasManifest(gameId));
    }

    [Fact]
    public void CrashLogWriter_CreatesLogsDirectoryAndAppendsStructuredEntry()
    {
        string logsDir = Path.Combine(_tempRoot, "logs");

        var firstEx = new InvalidOperationException("Simulated UI layout error");
        string? firstPath = CrashLogWriter.WriteCrashEntry(logsDir, "UIThread", firstEx, "2.0.0-beta.1");

        Assert.NotNull(firstPath);
        Assert.True(File.Exists(firstPath));
        Assert.Equal(Path.Combine(logsDir, CrashLogWriter.CrashLogFileName), firstPath);

        string? secondPath = CrashLogWriter.WriteCrashEntry(
            logsDir,
            "UnobservedTask",
            new IOException("Simulated background failure"),
            "2.0.0-beta.1");
        Assert.Equal(firstPath, secondPath);

        string content = File.ReadAllText(firstPath!);
        Assert.Contains("App Version : v2.0.0-beta.1", content);
        Assert.Contains("Source      : UIThread", content);
        Assert.Contains("Simulated UI layout error", content);
        Assert.Contains("Source      : UnobservedTask", content);
        Assert.Contains("Simulated background failure", content);
    }

    [Fact]
    public void SemVersion_ComparesStableAndPrereleaseCorrectly()
    {
        Assert.True(SemVersion.TryParse("v2.0.0-beta.1", out SemVersion beta1));
        Assert.True(SemVersion.TryParse("2.0.0-beta.2", out SemVersion beta2));
        Assert.True(SemVersion.TryParse("v2.0.0-beta.10", out SemVersion beta10));
        Assert.True(SemVersion.TryParse("v2.0.0", out SemVersion stable2));
        Assert.True(SemVersion.TryParse("v2.0.1", out SemVersion patch201));

        Assert.True(beta1.CompareTo(beta2) < 0);
        Assert.True(beta2.CompareTo(beta10) < 0);
        Assert.True(beta10.CompareTo(stable2) < 0);
        Assert.True(stable2.CompareTo(patch201) < 0);
        Assert.Equal(0, beta1.CompareTo(SemVersion.TryParse("2.0.0-beta.1", out SemVersion beta1Dup) ? beta1Dup : default));
    }

    [Fact]
    public void AppUpdateService_ParseReleasesJson_TagsNewerCurrentOlderAndSkipsDrafts()
    {
        const string json = """
            [
              {
                "tag_name": "v2.0.1",
                "name": "Draft Future",
                "draft": true,
                "prerelease": false,
                "body": "Hidden draft",
                "html_url": "https://github.com/xSh4r103/AnyFontUnity/releases/tag/v2.0.1",
                "assets": []
              },
              {
                "tag_name": "v2.0.0-beta.1",
                "name": "AnyFontUnity v2.0.0-beta.1",
                "draft": false,
                "prerelease": true,
                "published_at": "2026-12-01T10:00:00Z",
                "body": "Initial beta",
                "html_url": "https://github.com/xSh4r103/AnyFontUnity/releases/tag/v2.0.0-beta.1",
                "assets": []
              },
              {
                "tag_name": "v2.0.0",
                "name": "AnyFontUnity v2.0.0",
                "draft": false,
                "prerelease": false,
                "published_at": "2026-12-10T10:00:00Z",
                "body": "Stable release notes",
                "html_url": "https://github.com/xSh4r103/AnyFontUnity/releases/tag/v2.0.0",
                "assets": [
                  {
                    "name": "AnyFontUnity-v2.0.0-win-x64-portable.zip",
                    "browser_download_url": "https://github.com/xSh4r103/AnyFontUnity/releases/download/v2.0.0/AnyFontUnity-v2.0.0-win-x64-portable.zip",
                    "size": 70000000
                  }
                ]
              },
              {
                "tag_name": "v1.0.1",
                "name": "Legacy v1.0.1",
                "draft": false,
                "prerelease": false,
                "published_at": "2026-11-01T10:00:00Z",
                "body": "Old version",
                "html_url": "https://github.com/xSh4r103/AnyFontUnity/releases/tag/v1.0.1",
                "assets": []
              }
            ]
            """;

        UpdateCheckResult parsed = AppUpdateService.ParseReleasesJson(json, "2.0.0-beta.1");

        Assert.True(parsed.Success);
        Assert.True(parsed.HasUpdate);
        Assert.Equal(3, parsed.Releases.Count);

        Assert.Equal("v2.0.0", parsed.Releases[0].TagName);
        Assert.Equal(ReleaseRelation.Newer, parsed.Releases[0].Relation);
        Assert.Equal("AnyFontUnity-v2.0.0-win-x64-portable.zip", parsed.Releases[0].DownloadZipName);

        Assert.Equal("v2.0.0-beta.1", parsed.Releases[1].TagName);
        Assert.Equal(ReleaseRelation.Current, parsed.Releases[1].Relation);

        Assert.Equal("v1.0.1", parsed.Releases[2].TagName);
        Assert.Equal(ReleaseRelation.Older, parsed.Releases[2].Relation);
        Assert.Equal("v2.0.0", parsed.LatestUpdate?.TagName);
    }

    [Fact]
    public void AppUpdateService_FindExtractedPayloadRoot_SupportsFlatAndNestedZip()
    {
        string flatDir = Path.Combine(_tempRoot, "flat");
        Directory.CreateDirectory(flatDir);
        File.WriteAllBytes(Path.Combine(flatDir, "AnyFontUnity.exe"), [0x4D, 0x5A]);
        Assert.Equal(Path.GetFullPath(flatDir), AppUpdateService.FindExtractedPayloadRoot(flatDir));

        string nestedOuter = Path.Combine(_tempRoot, "nested");
        string nestedInner = Path.Combine(nestedOuter, "AnyFontUnity");
        Directory.CreateDirectory(nestedInner);
        File.WriteAllBytes(Path.Combine(nestedInner, "AnyFontUnity.exe"), [0x4D, 0x5A]);
        Assert.Equal(Path.GetFullPath(nestedInner), AppUpdateService.FindExtractedPayloadRoot(nestedOuter));
    }

    [Fact]
    public void AppSettings_UpdateReminderSnooze_RoundTripsAndHonors24hWindow()
    {
        string cfgDir = Path.Combine(_tempRoot, "config_snooze");
        var store = new AppSettingsStore(cfgDir);
        DateTimeOffset now = new(2026, 12, 10, 8, 0, 0, TimeSpan.Zero);

        AppSettings initial = AppSettingsStore.CreateDefault();
        Assert.True(initial.ShouldShowAutoUpdateReminder(now));

        initial.UpdateReminderSnoozedUntilUtc = now.AddHours(24);
        store.Save(initial);

        AppSettings reloaded = store.Load();
        Assert.NotNull(reloaded.UpdateReminderSnoozedUntilUtc);
        Assert.False(reloaded.ShouldShowAutoUpdateReminder(now.AddHours(12)));
        Assert.True(reloaded.ShouldShowAutoUpdateReminder(now.AddHours(24)));
        Assert.True(reloaded.ShouldShowAutoUpdateReminder(now.AddHours(25)));
    }

    private string CreateFakeUnityGameDirectory(string name, out string exePath)
    {
        string gameDir = Path.Combine(_tempRoot, name);
        string dataDir = Path.Combine(gameDir, $"{name}_Data");
        string managedDir = Path.Combine(dataDir, "Managed");
        Directory.CreateDirectory(managedDir);

        exePath = Path.Combine(gameDir, $"{name}.exe");
        WriteMinimalPe(exePath, is64Bit: true);
        File.WriteAllBytes(Path.Combine(gameDir, "UnityPlayer.dll"), [0x4D, 0x5A]);
        File.WriteAllText(Path.Combine(dataDir, "app.info"), $"StudioTest\n{name}");
        File.WriteAllBytes(Path.Combine(managedDir, "Unity.TextMeshPro.dll"), [0x4D, 0x5A]);

        return gameDir;
    }

    private static byte[] BuildFakeAfuProxyBytes()
    {
        byte[] ascii = Encoding.ASCII.GetBytes("AFU_InitializeCore");
        byte[] utf16 = Encoding.Unicode.GetBytes("afu_core_il2cpp.dll");
        var buffer = new byte[ascii.Length + utf16.Length + 64];
        Buffer.BlockCopy(ascii, 0, buffer, 8, ascii.Length);
        Buffer.BlockCopy(utf16, 0, buffer, 16 + ascii.Length, utf16.Length);
        return buffer;
    }

    private static void WriteMinimalPe(string path, bool is64Bit)
    {
        byte[] bytes = new byte[256];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        int peOffset = 0x80;
        BitConverter.GetBytes(peOffset).CopyTo(bytes, 0x3C);
        bytes[peOffset] = (byte)'P';
        bytes[peOffset + 1] = (byte)'E';
        ushort machine = is64Bit ? (ushort)0x8664 : (ushort)0x014C;
        BitConverter.GetBytes(machine).CopyTo(bytes, peOffset + 4);
        File.WriteAllBytes(path, bytes);
    }

    private static string LocateSourceLocalesDirectory()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "src", "dotnet", "AnyFontUnity.UI", "locales");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Unable to locate src/dotnet/AnyFontUnity.UI/locales from test base directory.");
    }
}
