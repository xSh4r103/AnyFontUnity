using System.Text;
using AnyFontUnity.Core.Contracts;
using AnyFontUnity.Core.Detection;
using AnyFontUnity.Core.Management;
using Xunit;

namespace AnyFontUnity.Tests;

public sealed class CompatibilityStressTests : IDisposable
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
                // Ignore transient cleanup locks.
            }
        }
    }

    [Fact]
    public void UnicodePath_EndToEnd_DetectDeployAndRemovePatch_Succeeds()
    {
        string coreRoot = CreateFakeCoreBinaries();
        string gameParent = Path.Combine(_tempRoot, "Trò Chơi Việt Hóa & Test [2026]");
        string gameDir = CreateFakeUnityGameInFolder(
            gameParent,
            "Tựa Game (Thử Nghiệm)",
            is64Bit: false,
            isIl2Cpp: true,
            out string exePath);

        string thirdPartyWinmm = Path.Combine(gameDir, "winmm.dll");
        File.WriteAllBytes(thirdPartyWinmm, Encoding.ASCII.GetBytes("OTHER_MOD_WINMM"));

        string fontSrcDir = Path.Combine(_tempRoot, "Phông Chữ Nguồn");
        Directory.CreateDirectory(fontSrcDir);
        string fontPath = Path.Combine(fontSrcDir, "BeVietnamPro (Mẫu).ttf");
        File.WriteAllBytes(fontPath, [0x00, 0x01, 0x00, 0x00, 10, 20, 30, 40]);

        GameDetectionResult detected = UnityGameDetector.Detect(exePath);
        Assert.True(detected.IsSuccess, detected.ErrorMessage);
        Assert.NotNull(detected.GameInfo);
        Assert.Equal(GameArchitecture.X86, detected.GameInfo!.Architecture);
        Assert.Equal(ScriptingBackendKind.Il2Cpp, detected.GameInfo.Backend.Kind);

        var libStore = new GameLibraryStore(Path.Combine(_tempRoot, "Cấu Hình Tool"));
        (GameLibraryEntry libEntry, bool added) = libStore.Upsert(detected.GameInfo);
        Assert.True(added);
        Assert.Equal(gameDir, libEntry.GameDirectory);

        var profile = new GameFontProfile
        {
            GameId = detected.GameInfo.GameId,
            DisplayName = detected.GameInfo.DisplayName,
            DefaultFont = new DefaultFontProfileRule
            {
                Enabled = true,
                FontPath = fontPath,
                FontDisplayName = "BeVietnamPro",
                Scale = 1.12f,
                LineHeightScale = 1.05f
            },
            Mappings =
            [
                new FontMatchRule
                {
                    OriginalName = "@chinese-1 SourceHanSansCN",
                    NormalizedName = "@chinese-1 SourceHanSansCN",
                    MatchMode = ContractConstants.MatchModes.Normalized,
                    FontPath = fontPath,
                    FontDisplayName = "BeVietnamPro",
                    Scale = 1.15f,
                    LineHeightScale = 1.08f,
                    ReverseFallback = true,
                    CloneMaterialProperties = true,
                    Enabled = true
                }
            ]
        };

        PatchDeploymentResult deployResult = PatchDeploymentService.DeployPatch(
            detected.GameInfo,
            profile,
            new PatchDeploymentOptions(coreRoot, PreferredProxyStrategy: "auto"));
        Assert.True(deployResult.Success, deployResult.ErrorMessage);
        Assert.NotNull(deployResult.DeployedConfigPath);
        Assert.True(File.Exists(deployResult.DeployedConfigPath!));
        Assert.NotNull(deployResult.DeployedProxyPath);

        string proxyFileName = Path.GetFileName(deployResult.DeployedProxyPath!);
        string configRaw = File.ReadAllText(deployResult.DeployedConfigPath!, Encoding.UTF8);
        RuntimeConfig roundTripped = ContractSerializer.DeserializeConfig(configRaw);
        Assert.Equal(detected.GameInfo.DisplayName, roundTripped.GameInfo.Name);
        Assert.Single(roundTripped.FontMappings);
        Assert.Equal(1.15f, roundTripped.FontMappings[0].Scale, 2);

        GameDetectionResult patchedDetection = UnityGameDetector.Detect(exePath);
        Assert.True(patchedDetection.IsSuccess);
        Assert.True(patchedDetection.GameInfo!.PatchStatus.IsPatched);

        PatchRemovalResult removeResult = PatchRemovalService.RemovePatch(patchedDetection.GameInfo);
        Assert.True(removeResult.Success, removeResult.ErrorMessage);
        Assert.False(File.Exists(Path.Combine(gameDir, proxyFileName)));
        Assert.False(Directory.Exists(Path.Combine(gameDir, ContractConstants.GameSubdirName)));
        Assert.True(File.Exists(thirdPartyWinmm));
    }

    [Fact]
    public void ProxyConflictMatrix_SelectsSafeFallbackAndPreservesThirdPartyDlls()
    {
        string coreRoot = CreateFakeCoreBinaries();

        // Case 1: Third-party winhttp.dll + winmm.dll present -> selects version.dll
        string dir1 = CreateFakeUnityGameInFolder(_tempRoot, "ProxyConflictWinhttp", is64Bit: true, isIl2Cpp: false, out string exe1);
        string thirdPartyWinhttp = Path.Combine(dir1, "winhttp.dll");
        string thirdPartyWinmm = Path.Combine(dir1, "winmm.dll");
        File.WriteAllBytes(thirdPartyWinhttp, Encoding.ASCII.GetBytes("MOD_LOADER_WINHTTP"));
        File.WriteAllBytes(thirdPartyWinmm, Encoding.ASCII.GetBytes("MOD_LOADER_WINMM"));

        UnityGameInfo info1 = UnityGameDetector.Detect(exe1).GameInfo!;
        Assert.Equal("version.dll", info1.PatchStatus.RecommendedProxyDll);

        string fontPath = Path.Combine(_tempRoot, "Roboto.ttf");
        File.WriteAllBytes(fontPath, [0x00, 0x01, 0x00, 0x00, 1, 2, 3, 4]);
        var profile = new GameFontProfile
        {
            GameId = info1.GameId,
            DisplayName = info1.DisplayName,
            DefaultFont = new DefaultFontProfileRule { Enabled = true, FontPath = fontPath, FontDisplayName = "Roboto" }
        };

        PatchDeploymentResult deploy1 = PatchDeploymentService.DeployPatch(
            info1,
            profile,
            new PatchDeploymentOptions(coreRoot, PreferredProxyStrategy: "winhttp.dll"));
        Assert.True(deploy1.Success, deploy1.ErrorMessage);
        Assert.Equal("version.dll", Path.GetFileName(deploy1.DeployedProxyPath));
        Assert.True(File.Exists(thirdPartyWinhttp));
        Assert.True(File.Exists(thirdPartyWinmm));

        PatchRemovalResult rem1 = PatchRemovalService.RemovePatch(UnityGameDetector.Detect(exe1).GameInfo!);
        Assert.True(rem1.Success, rem1.ErrorMessage);
        Assert.False(File.Exists(Path.Combine(dir1, "version.dll")));
        Assert.True(File.Exists(thirdPartyWinhttp));
        Assert.True(File.Exists(thirdPartyWinmm));

        // Case 2: Third-party version.dll present -> selects winhttp.dll
        string dir2 = CreateFakeUnityGameInFolder(_tempRoot, "ProxyConflictVersion", is64Bit: true, isIl2Cpp: true, out string exe2);
        string thirdPartyVersion = Path.Combine(dir2, "version.dll");
        File.WriteAllBytes(thirdPartyVersion, Encoding.ASCII.GetBytes("MOD_VERSION_DLL"));

        UnityGameInfo info2 = UnityGameDetector.Detect(exe2).GameInfo!;
        Assert.Equal("winhttp.dll", info2.PatchStatus.RecommendedProxyDll);
        Assert.True(File.Exists(thirdPartyVersion));
    }

    [Fact]
    public void Detector_ThirdPartyTextPluginAndAntiCheat_SurfacesSoftWarnings()
    {
        string gameDir = CreateFakeUnityGameInFolder(_tempRoot, "SpecialMarkersGame", is64Bit: true, isIl2Cpp: false, out string exePath);
        string managedDir = Path.Combine(gameDir, "SpecialMarkersGame_Data", "Managed");
        File.WriteAllBytes(Path.Combine(managedDir, "SuperTextMesh.dll"), [0x4D, 0x5A]);
        Directory.CreateDirectory(Path.Combine(gameDir, "EasyAntiCheat"));

        GameDetectionResult result = UnityGameDetector.Detect(exePath);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Contains(result.Warnings, w => w.Contains("SuperTextMesh", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.Warnings, w => w.Contains("EasyAntiCheat", StringComparison.OrdinalIgnoreCase));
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

    private static string CreateFakeUnityGameInFolder(
        string parentDir,
        string name,
        bool is64Bit,
        bool isIl2Cpp,
        out string exePath)
    {
        string gameDir = Path.Combine(parentDir, name);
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
