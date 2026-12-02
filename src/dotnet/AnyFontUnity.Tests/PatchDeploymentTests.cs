using System.Text;
using AnyFontUnity.Core.Contracts;
using AnyFontUnity.Core.Detection;
using AnyFontUnity.Core.Management;
using Xunit;

namespace AnyFontUnity.Tests;

public sealed class PatchDeploymentTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"afu_deploy_tests_{Guid.NewGuid():N}");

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
                // Ignore transient cleanup locks.
            }
        }
    }

    [Fact]
    public void DeployPatch_Il2CppX64_CopiesProxyCoreDeduplicatedFonts_AndWritesValidConfig()
    {
        string coreRoot = CreateFakeCoreBinaries();
        string gameDir = CreateFakeUnityGame("Il2CppGame", is64Bit: true, isIl2Cpp: true, out string exePath);
        UnityGameInfo gameInfo = UnityGameDetector.Detect(exePath).GameInfo!;

        string fontsSrcDir = Path.Combine(_tempRoot, "source_fonts");
        Directory.CreateDirectory(fontsSrcDir);
        string fontNoto = Path.Combine(fontsSrcDir, "NotoSans.ttf");
        string fontTitle = Path.Combine(fontsSrcDir, "Cinzel.ttf");
        File.WriteAllBytes(fontNoto, [0x00, 0x01, 0x00, 0x00, 1, 2, 3, 4]);
        File.WriteAllBytes(fontTitle, [0x00, 0x01, 0x00, 0x00, 5, 6, 7, 8]);

        var profile = new GameFontProfile
        {
            GameId = gameInfo.GameId,
            DisplayName = gameInfo.DisplayName,
            DefaultFont = new DefaultFontProfileRule
            {
                Enabled = true,
                FontPath = fontNoto,
                FontDisplayName = "Noto Sans",
                Scale = 1.05f,
                LineHeightScale = 1.10f
            },
            Mappings =
            [
                new FontMatchRule
                {
                    OriginalName = "BodySDF",
                    NormalizedName = "bodysdf",
                    MatchMode = ContractConstants.MatchModes.Normalized,
                    FontPath = fontNoto,
                    FontDisplayName = "Noto Sans",
                    Scale = 1.15f,
                    LineHeightScale = 1.08f,
                    ReverseFallback = true,
                    CloneMaterialProperties = true,
                    Enabled = true
                },
                new FontMatchRule
                {
                    OriginalName = "SecondarySDF",
                    NormalizedName = "secondarysdf",
                    MatchMode = ContractConstants.MatchModes.Normalized,
                    FontPath = fontNoto,
                    FontDisplayName = "Noto Sans",
                    Scale = 0.95f,
                    LineHeightScale = 1.00f,
                    ReverseFallback = true,
                    CloneMaterialProperties = true,
                    Enabled = true
                },
                new FontMatchRule
                {
                    OriginalName = "TitleSDF",
                    NormalizedName = "titlesdf",
                    MatchMode = ContractConstants.MatchModes.Normalized,
                    FontPath = fontTitle,
                    FontDisplayName = "Cinzel",
                    Scale = 1.22f,
                    LineHeightScale = 1.02f,
                    ReverseFallback = false,
                    CloneMaterialProperties = true,
                    Enabled = true
                }
            ]
        };

        var options = new PatchDeploymentOptions(coreRoot, PreferredProxyStrategy: "auto");
        PatchDeploymentPreview preview = PatchDeploymentService.PreviewDeployment(gameInfo, profile, options);
        Assert.True(preview.CanDeploy);
        Assert.Equal("winhttp.dll", preview.SelectedProxyDllName);
        Assert.Equal("afu_core_il2cpp.dll", preview.SelectedCoreDllName);
        Assert.Equal(2, preview.PlannedFontCopies.Count); // NotoSans deduplicated cleanly!

        PatchDeploymentResult result = PatchDeploymentService.DeployPatch(gameInfo, profile, options, _ => false);
        Assert.True(result.Success);
        Assert.False(result.BlockedByRunningProcess);
        Assert.Equal(2, result.CopiedFontCount);
        Assert.True(File.Exists(Path.Combine(gameDir, "winhttp.dll")));
        Assert.True(File.Exists(Path.Combine(gameDir, ContractConstants.GameSubdirName, "afu_core_il2cpp.dll")));

        string afuFontsDir = Path.Combine(gameDir, ContractConstants.GameSubdirName, ContractConstants.FontsSubdirName);
        Assert.Equal(2, Directory.GetFiles(afuFontsDir).Length);

        RuntimeConfig cfg = ContractSerializer.ReadConfig(result.DeployedConfigPath!);
        Assert.Empty(ContractSerializer.ValidateConfig(cfg));
        Assert.Equal(ContractConstants.Modes.Patch, cfg.Mode);
        Assert.Equal("AnyFontUnity/fonts/NotoSans.ttf", cfg.DefaultFont.FontFile);
        Assert.Equal(1.05f, cfg.DefaultFont.Scale, 2);
        Assert.Equal(3, cfg.FontMappings.Count);
        Assert.Equal("AnyFontUnity/fonts/NotoSans.ttf", cfg.FontMappings[0].FontFile);
        Assert.Equal(1.15f, cfg.FontMappings[0].Scale, 2);
        Assert.Equal("AnyFontUnity/fonts/Cinzel.ttf", cfg.FontMappings[2].FontFile);
        Assert.False(cfg.FontMappings[2].ReverseFallback);
    }

    [Fact]
    public void DeployPatch_MonoX86_WithThirdPartyWinhttp_FallsBackToVersionDll_AndPreservesWinmm()
    {
        string coreRoot = CreateFakeCoreBinaries();
        string gameDir = CreateFakeUnityGame("MonoX86Game", is64Bit: false, isIl2Cpp: false, out string exePath);

        byte[] thirdPartyWinhttp = Encoding.ASCII.GetBytes("THIRD_PARTY_WINHTTP_MOD");
        byte[] thirdPartyWinmm = Encoding.ASCII.GetBytes("STEAM_EMU_WINMM_BYPASS");
        File.WriteAllBytes(Path.Combine(gameDir, "winhttp.dll"), thirdPartyWinhttp);
        File.WriteAllBytes(Path.Combine(gameDir, "winmm.dll"), thirdPartyWinmm);

        UnityGameInfo gameInfo = UnityGameDetector.Detect(exePath).GameInfo!;
        string fontPath = Path.Combine(_tempRoot, "fonts", "Clean.ttf");
        Directory.CreateDirectory(Path.GetDirectoryName(fontPath)!);
        File.WriteAllBytes(fontPath, [0x00, 0x01, 0x00, 0x00, 9, 9]);

        var profile = new GameFontProfile
        {
            GameId = gameInfo.GameId,
            DisplayName = gameInfo.DisplayName,
            DefaultFont = new DefaultFontProfileRule
            {
                Enabled = true,
                FontPath = fontPath,
                FontDisplayName = "Clean"
            }
        };

        PatchDeploymentResult result = PatchDeploymentService.DeployPatch(
            gameInfo,
            profile,
            new PatchDeploymentOptions(coreRoot, PreferredProxyStrategy: "winhttp.dll"),
            _ => false);

        Assert.True(result.Success);
        Assert.Equal("version.dll", Path.GetFileName(result.DeployedProxyPath));
        Assert.True(File.Exists(Path.Combine(gameDir, ContractConstants.GameSubdirName, "afu_core_mono.dll")));

        // Third-party DLLs stay 100% untouched.
        Assert.Equal(thirdPartyWinhttp, File.ReadAllBytes(Path.Combine(gameDir, "winhttp.dll")));
        Assert.Equal(thirdPartyWinmm, File.ReadAllBytes(Path.Combine(gameDir, "winmm.dll")));
        Assert.Contains("winhttp.dll", result.PreservedThirdPartyDlls, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("winmm.dll", result.PreservedThirdPartyDlls, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void DeployPatch_BlocksWhenGameIsRunning_AndReportsMissingFonts()
    {
        string coreRoot = CreateFakeCoreBinaries();
        string gameDir = CreateFakeUnityGame("BlockedGame", is64Bit: true, isIl2Cpp: true, out string exePath);
        UnityGameInfo gameInfo = UnityGameDetector.Detect(exePath).GameInfo!;

        string existingFont = Path.Combine(_tempRoot, "Existing.ttf");
        File.WriteAllBytes(existingFont, [0x00, 0x01, 0x00, 0x00, 1, 2]);

        var validProfile = new GameFontProfile
        {
            GameId = gameInfo.GameId,
            DisplayName = gameInfo.DisplayName,
            DefaultFont = new DefaultFontProfileRule { Enabled = true, FontPath = existingFont }
        };

        PatchDeploymentResult runningResult = PatchDeploymentService.DeployPatch(
            gameInfo,
            validProfile,
            new PatchDeploymentOptions(coreRoot),
            _ => true);

        Assert.False(runningResult.Success);
        Assert.True(runningResult.BlockedByRunningProcess);
        Assert.False(File.Exists(Path.Combine(gameDir, "winhttp.dll")));

        var missingProfile = new GameFontProfile
        {
            GameId = gameInfo.GameId,
            DisplayName = gameInfo.DisplayName,
            DefaultFont = new DefaultFontProfileRule
            {
                Enabled = true,
                FontPath = Path.Combine(_tempRoot, "DoesNotExist.ttf")
            }
        };

        PatchDeploymentPreview missingPreview = PatchDeploymentService.PreviewDeployment(
            gameInfo,
            missingProfile,
            new PatchDeploymentOptions(coreRoot));

        Assert.False(missingPreview.CanDeploy);
        Assert.Single(missingPreview.MissingSourceFonts);
    }

    [Fact]
    public void DeployPatch_SwitchingProxyStrategy_RemovesStaleAfuProxy_AndCleansUnusedFonts()
    {
        string coreRoot = CreateFakeCoreBinaries();
        string gameDir = CreateFakeUnityGame("SwitchProxyGame", is64Bit: true, isIl2Cpp: false, out string exePath);

        string fontsDir = Path.Combine(_tempRoot, "switch_fonts");
        Directory.CreateDirectory(fontsDir);
        string fontA = Path.Combine(fontsDir, "FontA.ttf");
        string fontB = Path.Combine(fontsDir, "FontB.ttf");
        File.WriteAllBytes(fontA, [0x00, 0x01, 0x00, 0x00, 1]);
        File.WriteAllBytes(fontB, [0x00, 0x01, 0x00, 0x00, 2]);

        UnityGameInfo initialDetect = UnityGameDetector.Detect(exePath).GameInfo!;
        var profileA = new GameFontProfile
        {
            GameId = initialDetect.GameId,
            DisplayName = initialDetect.DisplayName,
            DefaultFont = new DefaultFontProfileRule { Enabled = true, FontPath = fontA }
        };

        PatchDeploymentResult first = PatchDeploymentService.DeployPatch(
            initialDetect,
            profileA,
            new PatchDeploymentOptions(coreRoot, PreferredProxyStrategy: "version.dll"),
            _ => false);

        Assert.True(first.Success);
        Assert.True(File.Exists(Path.Combine(gameDir, "version.dll")));

        UnityGameInfo afterFirstDetect = UnityGameDetector.Detect(exePath).GameInfo!;
        var profileB = new GameFontProfile
        {
            GameId = afterFirstDetect.GameId,
            DisplayName = afterFirstDetect.DisplayName,
            DefaultFont = new DefaultFontProfileRule { Enabled = true, FontPath = fontB }
        };

        PatchDeploymentResult second = PatchDeploymentService.DeployPatch(
            afterFirstDetect,
            profileB,
            new PatchDeploymentOptions(coreRoot, PreferredProxyStrategy: "winhttp.dll"),
            _ => false);

        Assert.True(second.Success);
        Assert.False(File.Exists(Path.Combine(gameDir, "version.dll")));
        Assert.True(File.Exists(Path.Combine(gameDir, "winhttp.dll")));

        string deployedFontsDir = Path.Combine(gameDir, ContractConstants.GameSubdirName, ContractConstants.FontsSubdirName);
        Assert.False(File.Exists(Path.Combine(deployedFontsDir, "FontA.ttf")));
        Assert.True(File.Exists(Path.Combine(deployedFontsDir, "FontB.ttf")));
    }

    [Fact]
    public void EndToEndLifecycle_DeployThenDetectPatchedThenRemovePatch_RestoresCleanState()
    {
        string coreRoot = CreateFakeCoreBinaries();
        string gameDir = CreateFakeUnityGame("LifecycleGame", is64Bit: true, isIl2Cpp: true, out string exePath);
        byte[] thirdPartyWinmm = Encoding.ASCII.GetBytes("WINMM_BYPASS_GUARD");
        string winmmPath = Path.Combine(gameDir, "winmm.dll");
        File.WriteAllBytes(winmmPath, thirdPartyWinmm);

        string fontPath = Path.Combine(_tempRoot, "LifecycleFont.ttf");
        File.WriteAllBytes(fontPath, [0x00, 0x01, 0x00, 0x00, 7, 7]);

        UnityGameInfo initialGame = UnityGameDetector.Detect(exePath).GameInfo!;
        Assert.False(initialGame.PatchStatus.IsPatched);

        var profile = new GameFontProfile
        {
            GameId = initialGame.GameId,
            DisplayName = initialGame.DisplayName,
            DefaultFont = new DefaultFontProfileRule { Enabled = true, FontPath = fontPath, Scale = 1.1f }
        };

        PatchDeploymentResult deployed = PatchDeploymentService.DeployPatch(
            initialGame,
            profile,
            new PatchDeploymentOptions(coreRoot),
            _ => false);
        Assert.True(deployed.Success);

        UnityGameInfo patchedGame = UnityGameDetector.Detect(exePath).GameInfo!;
        Assert.True(patchedGame.PatchStatus.IsPatched);
        Assert.Equal("winhttp.dll", patchedGame.PatchStatus.ActiveProxyDll);
        Assert.True(patchedGame.PatchStatus.HasConfigJson);

        PatchRemovalResult removed = PatchRemovalService.RemovePatch(patchedGame, _ => false);
        Assert.True(removed.Success);
        Assert.False(removed.WasAlreadyClean);

        UnityGameInfo cleanGame = UnityGameDetector.Detect(exePath).GameInfo!;
        Assert.False(cleanGame.PatchStatus.IsPatched);
        Assert.False(Directory.Exists(Path.Combine(gameDir, ContractConstants.GameSubdirName)));
        Assert.True(File.Exists(winmmPath));
        Assert.Equal(thirdPartyWinmm, File.ReadAllBytes(winmmPath));
    }

    private string CreateFakeCoreBinaries()
    {
        string coreRoot = Path.Combine(_tempRoot, "core");
        foreach (string arch in new[] { "x64", "x86" })
        {
            string proxyDir = Path.Combine(coreRoot, "proxy", arch);
            string il2cppDir = Path.Combine(coreRoot, "il2cpp", arch);
            string monoDir = Path.Combine(coreRoot, "mono", arch);
            Directory.CreateDirectory(proxyDir);
            Directory.CreateDirectory(il2cppDir);
            Directory.CreateDirectory(monoDir);

            byte[] proxyMarker = BuildFakeAfuProxyBytes();
            File.WriteAllBytes(Path.Combine(proxyDir, "winhttp.dll"), proxyMarker);
            File.WriteAllBytes(Path.Combine(proxyDir, "version.dll"), proxyMarker);
            File.WriteAllBytes(Path.Combine(il2cppDir, "afu_core_il2cpp.dll"), [0x4D, 0x5A, 1, 2]);
            File.WriteAllBytes(Path.Combine(monoDir, "afu_core_mono.dll"), [0x4D, 0x5A, 3, 4]);
        }

        return coreRoot;
    }

    private string CreateFakeUnityGame(string name, bool is64Bit, bool isIl2Cpp, out string exePath)
    {
        string gameDir = Path.Combine(_tempRoot, name);
        string dataDir = Path.Combine(gameDir, $"{name}_Data");
        Directory.CreateDirectory(dataDir);

        exePath = Path.Combine(gameDir, $"{name}.exe");
        WriteMinimalPe(exePath, is64Bit);
        File.WriteAllBytes(Path.Combine(gameDir, "UnityPlayer.dll"), [0x4D, 0x5A]);
        File.WriteAllText(Path.Combine(dataDir, "app.info"), $"Studio\n{name}");

        if (isIl2Cpp)
        {
            string metaDir = Path.Combine(dataDir, "il2cpp_data", "Metadata");
            Directory.CreateDirectory(metaDir);
            File.WriteAllBytes(Path.Combine(gameDir, "GameAssembly.dll"), [0x4D, 0x5A]);
            File.WriteAllBytes(Path.Combine(metaDir, "global-metadata.dat"), [0xAF, 0x1B, 0xB1, 0xFA, 29, 0, 0, 0]);
        }
        else
        {
            string monoDir = Path.Combine(gameDir, "MonoBleedingEdge", "EmbedRuntime");
            string managedDir = Path.Combine(dataDir, "Managed");
            Directory.CreateDirectory(monoDir);
            Directory.CreateDirectory(managedDir);
            File.WriteAllBytes(Path.Combine(monoDir, "mono-2.0-bdwgc.dll"), [0x4D, 0x5A]);
            File.WriteAllBytes(Path.Combine(managedDir, "Unity.TextMeshPro.dll"), [0x4D, 0x5A]);
        }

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
}
