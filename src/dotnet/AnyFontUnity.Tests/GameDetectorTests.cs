using System.Buffers.Binary;
using System.Text;
using AnyFontUnity.Core.Contracts;
using AnyFontUnity.Core.Detection;
using Xunit;

namespace AnyFontUnity.Tests;

public sealed class GameDetectorTests
{
    [Theory]
    [InlineData(0x8664, GameArchitecture.X64)]
    [InlineData(0x014C, GameArchitecture.X86)]
    [InlineData(0xAA64, GameArchitecture.Arm64)]
    [InlineData(0x0200, GameArchitecture.Unknown)]
    public void PeArchitectureReader_IdentifiesMachineTypes(ushort machine, GameArchitecture expected)
    {
        byte[] peBytes = BuildSyntheticPe(machine);
        using var ms = new MemoryStream(peBytes);
        Assert.Equal(expected, PeArchitectureReader.ReadArchitecture(ms));
    }

    [Fact]
    public void PeArchitectureReader_RejectsInvalidAndTruncatedStreams()
    {
        using var shortStream = new MemoryStream(new byte[12]);
        Assert.Equal(GameArchitecture.Unknown, PeArchitectureReader.ReadArchitecture(shortStream));

        byte[] badMagic = BuildSyntheticPe(0x8664);
        badMagic[0] = (byte)'X';
        using var badMagicStream = new MemoryStream(badMagic);
        Assert.Equal(GameArchitecture.Unknown, PeArchitectureReader.ReadArchitecture(badMagicStream));

        byte[] badPeSig = BuildSyntheticPe(0x8664);
        badPeSig[0x80] = (byte)'Z';
        using var badPeStream = new MemoryStream(badPeSig);
        Assert.Equal(GameArchitecture.Unknown, PeArchitectureReader.ReadArchitecture(badPeStream));
    }

    [Fact]
    public void UnityVersionReader_ReadsSerializedFileV22AndV17()
    {
        byte[] v22 = BuildSyntheticGlobalGameManagers(formatVersion: 22, "6000.3.28f1");
        using (var ms = new MemoryStream(v22))
        {
            Assert.True(UnityVersionReader.TryReadFromSerializedFile(ms, out string? version));
            Assert.Equal("6000.3.28f1", version);
        }

        byte[] v17 = BuildSyntheticGlobalGameManagers(formatVersion: 17, "2018.4.36f1");
        using (var ms = new MemoryStream(v17))
        {
            Assert.True(UnityVersionReader.TryReadFromSerializedFile(ms, out string? version));
            Assert.Equal("2018.4.36f1", version);
        }
    }

    [Fact]
    public void UnityVersionReader_ReadsPackedUnityFsBundle()
    {
        byte[] bundle = BuildSyntheticUnityFsHeader("6000.3.24f1");
        using var ms = new MemoryStream(bundle);
        Assert.True(UnityVersionReader.TryReadFromUnityBundle(ms, out string? version));
        Assert.Equal("6000.3.24f1", version);
    }

    [Theory]
    [InlineData("5.6.7f1", "Unity 5.6.7f1", 5, 6, 2017, false)]
    [InlineData("2020.3.49f1", "Unity 2020.3.49f1", 2020, 3, 2020, false)]
    [InlineData("2022.3.62f3", "Unity 2022.3.62f3", 2022, 3, 2022, false)]
    [InlineData("6000.0.23f1", "Unity 6.0 (6000.0.23f1)", 6000, 0, 2024, true)]
    [InlineData("6000.3.24f1", "Unity 6.3 (6000.3.24f1)", 6000, 3, 2025, true)]
    public void UnityVersionReader_MapsDisplayNameAndReleaseYear(
        string raw,
        string expectedDisplay,
        int expectedMajor,
        int expectedMinor,
        int expectedYear,
        bool expectedUnity6)
    {
        UnityVersionInfo parsed = UnityVersionReader.ParseVersion(raw, UnityVersionSource.GlobalGameManagers);
        Assert.Equal(expectedDisplay, parsed.DisplayName);
        Assert.Equal(expectedMajor, parsed.Major);
        Assert.Equal(expectedMinor, parsed.Minor);
        Assert.Equal(expectedYear, parsed.EstimatedReleaseYear);
        Assert.Equal(expectedUnity6, parsed.IsUnity6OrLater);
    }

    [Fact]
    public void UnityGameDetector_DetectsSyntheticIl2CppGame_AndRejectsCrashHandler()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            string exePath = Path.Combine(tempRoot, "StarTest.exe");
            string dataDir = Path.Combine(tempRoot, "StarTest_Data");
            Directory.CreateDirectory(Path.Combine(dataDir, "il2cpp_data", "Metadata"));

            File.WriteAllBytes(exePath, BuildSyntheticPe(0x8664));
            File.WriteAllBytes(Path.Combine(tempRoot, "UnityPlayer.dll"), BuildSyntheticPe(0x8664));
            File.WriteAllBytes(Path.Combine(tempRoot, "GameAssembly.dll"), BuildSyntheticPe(0x8664));
            File.WriteAllBytes(Path.Combine(tempRoot, "UnityCrashHandler64.exe"), BuildSyntheticPe(0x8664));

            File.WriteAllLines(Path.Combine(dataDir, "app.info"), ["TestStudio", "Star Test"], Encoding.UTF8);
            File.WriteAllBytes(
                Path.Combine(dataDir, "globalgamemanagers"),
                BuildSyntheticGlobalGameManagers(22, "2020.3.49f1"));
            File.WriteAllBytes(
                Path.Combine(dataDir, "il2cpp_data", "Metadata", "global-metadata.dat"),
                BuildSyntheticIl2CppMetadata(27));
            File.WriteAllText(
                Path.Combine(dataDir, "ScriptingAssemblies.json"),
                """{"names":["Unity.TextMeshPro.dll","UnityEngine.UI.dll","UnityEngine.UIElementsModule.dll"]}""",
                Encoding.UTF8);

            GameDetectionResult dirResult = UnityGameDetector.Detect(tempRoot);
            Assert.True(dirResult.IsSuccess);
            Assert.NotNull(dirResult.GameInfo);
            UnityGameInfo info = dirResult.GameInfo!;
            Assert.Equal("Star Test", info.DisplayName);
            Assert.Equal("TestStudio", info.CompanyName);
            Assert.Equal(GameArchitecture.X64, info.Architecture);
            Assert.Equal("2020.3.49f1", info.UnityVersion.Raw);
            Assert.Equal(2020, info.UnityVersion.EstimatedReleaseYear);
            Assert.Equal(ScriptingBackendKind.Il2Cpp, info.Backend.Kind);
            Assert.Equal(27, info.Backend.Il2CppMetadataVersion);
            Assert.False(info.Backend.IsIl2CppMetadataEncrypted);
            Assert.Equal(TextEngineKind.Hybrid, info.TextEngine.Kind);
            Assert.True(info.TextEngine.HasTextMeshPro);
            Assert.True(info.TextEngine.HasLegacyUi);
            Assert.False(info.TextEngine.HasTextCore);
            Assert.Equal(AssetLayoutKind.LooseAssets, info.AssetLayout.Kind);
            Assert.Equal("winhttp.dll", info.PatchStatus.RecommendedProxyDll);

            string crashHandlerPath = Path.Combine(tempRoot, "UnityCrashHandler64.exe");
            GameDetectionResult auxResult = UnityGameDetector.Detect(crashHandlerPath);
            Assert.False(auxResult.IsSuccess);
            Assert.Equal(DetectionErrorCode.UnsupportedAuxiliaryExecutable, auxResult.ErrorCode);
            Assert.Equal(exePath, auxResult.SuggestedExecutablePath);
        }
        finally
        {
            CleanupDirectory(tempRoot);
        }
    }

    [Fact]
    public void UnityGameDetector_DetectsLegacyMonoX86GameWithoutScriptingAssemblies()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            string exePath = Path.Combine(tempRoot, "RetroGame.exe");
            string dataDir = Path.Combine(tempRoot, "RetroGame_Data");
            Directory.CreateDirectory(Path.Combine(dataDir, "Mono", "EmbedRuntime"));
            Directory.CreateDirectory(Path.Combine(dataDir, "Managed"));

            File.WriteAllBytes(exePath, BuildSyntheticPe(0x014C));
            File.WriteAllBytes(Path.Combine(dataDir, "Mono", "EmbedRuntime", "mono.dll"), BuildSyntheticPe(0x014C));
            File.WriteAllBytes(Path.Combine(dataDir, "Managed", "Assembly-CSharp.dll"), []);
            File.WriteAllBytes(Path.Combine(dataDir, "Managed", "UnityEngine.UI.dll"), []);
            File.WriteAllBytes(Path.Combine(dataDir, "mainData"), BuildSyntheticGlobalGameManagers(17, "5.6.7f1"));

            GameDetectionResult result = UnityGameDetector.Detect(exePath);
            Assert.True(result.IsSuccess);
            UnityGameInfo info = result.GameInfo!;
            Assert.Equal(GameArchitecture.X86, info.Architecture);
            Assert.Equal("5.6.7f1", info.UnityVersion.Raw);
            Assert.Equal(2017, info.UnityVersion.EstimatedReleaseYear);
            Assert.Equal(UnityVersionSource.MainData, info.UnityVersion.Source);
            Assert.Equal(ScriptingBackendKind.Mono, info.Backend.Kind);
            Assert.Equal("mono.dll", info.Backend.MonoRuntimeDll);
            Assert.Equal(TextEngineKind.LegacyUi, info.TextEngine.Kind);
        }
        finally
        {
            CleanupDirectory(tempRoot);
        }
    }

    [Fact]
    public void UnityGameDetector_DetectsPackedUnity3dMonoUnity6GameAndProxyConflicts()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            string exePath = Path.Combine(tempRoot, "Packed6.exe");
            string dataDir = Path.Combine(tempRoot, "Packed6_Data");
            Directory.CreateDirectory(Path.Combine(tempRoot, "MonoBleedingEdge", "EmbedRuntime"));
            Directory.CreateDirectory(dataDir);

            File.WriteAllBytes(exePath, BuildSyntheticPe(0x8664));
            File.WriteAllBytes(Path.Combine(tempRoot, "UnityPlayer.dll"), BuildSyntheticPe(0x8664));
            File.WriteAllBytes(Path.Combine(tempRoot, "MonoBleedingEdge", "EmbedRuntime", "mono-2.0-bdwgc.dll"), BuildSyntheticPe(0x8664));
            File.WriteAllBytes(Path.Combine(dataDir, "data.unity3d"), BuildSyntheticUnityFsHeader("6000.3.24f1"));
            File.WriteAllText(
                Path.Combine(dataDir, "ScriptingAssemblies.json"),
                """{"names":["Unity.TextMeshPro.dll","UnityEngine.TextCoreTextEngineModule.dll","UnityEngine.UIElementsModule.dll","Unity.Localization.dll"]}""",
                Encoding.UTF8);

            // Simulate third-party winhttp.dll + third-party winmm.dll.
            File.WriteAllBytes(Path.Combine(tempRoot, "winhttp.dll"), Encoding.ASCII.GetBytes("ThirdPartyModProxy"));
            File.WriteAllBytes(Path.Combine(tempRoot, "winmm.dll"), Encoding.ASCII.GetBytes("SteamEmuProxy"));

            GameDetectionResult conflictResult = UnityGameDetector.Detect(exePath);
            Assert.True(conflictResult.IsSuccess);
            UnityGameInfo conflictInfo = conflictResult.GameInfo!;
            Assert.Equal(UnityVersionSource.DataUnity3d, conflictInfo.UnityVersion.Source);
            Assert.Equal(2025, conflictInfo.UnityVersion.EstimatedReleaseYear);
            Assert.Equal(AssetLayoutKind.PackedUnity3D, conflictInfo.AssetLayout.Kind);
            Assert.Equal(TextEngineKind.Hybrid, conflictInfo.TextEngine.Kind);
            Assert.True(conflictInfo.TextEngine.HasTextCore);
            Assert.True(conflictInfo.TextEngine.HasUiToolkit);
            Assert.True(conflictInfo.TextEngine.HasUnityLocalization);
            Assert.False(conflictInfo.PatchStatus.IsPatched);
            Assert.Equal("version.dll", conflictInfo.PatchStatus.RecommendedProxyDll);
            Assert.Contains("winhttp.dll", conflictInfo.PatchStatus.ThirdPartyProxyDlls);
            Assert.Contains("winmm.dll", conflictInfo.PatchStatus.ThirdPartyProxyDlls);

            // Replace winhttp.dll with an AnyFontUnity-marked proxy binary and add config.json.
            byte[] afuProxy =
            [
                .. Encoding.ASCII.GetBytes("MZ...AFU_InitializeCore..."),
                .. Encoding.Unicode.GetBytes("afu_core_il2cpp.dll")
            ];
            File.WriteAllBytes(Path.Combine(tempRoot, "winhttp.dll"), afuProxy);
            Directory.CreateDirectory(Path.Combine(tempRoot, ContractConstants.GameSubdirName));
            File.WriteAllText(Path.Combine(tempRoot, ContractConstants.GameSubdirName, ContractConstants.ConfigFileName), "{}");

            GameDetectionResult patchedResult = UnityGameDetector.Detect(exePath);
            Assert.True(patchedResult.IsSuccess);
            PatchStatusInfo patch = patchedResult.GameInfo!.PatchStatus;
            Assert.True(patch.IsPatched);
            Assert.Equal("winhttp.dll", patch.ActiveProxyDll);
            Assert.Equal("winhttp.dll", patch.RecommendedProxyDll);
            Assert.True(patch.HasConfigJson);
            Assert.DoesNotContain("winhttp.dll", patch.ThirdPartyProxyDlls);
        }
        finally
        {
            CleanupDirectory(tempRoot);
        }
    }

    [Fact]
    public void UnityGameDetector_FlagsEncryptedIl2CppMetadata_AndResolvesUnicodeShortcut()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            string gameSubdir = Path.Combine(tempRoot, "Thư mục Tiếng Việt");
            Directory.CreateDirectory(gameSubdir);

            string exePath = Path.Combine(gameSubdir, "EncryptedGame.exe");
            string dataDir = Path.Combine(gameSubdir, "EncryptedGame_Data");
            Directory.CreateDirectory(Path.Combine(dataDir, "il2cpp_data", "Metadata"));

            // Create placeholder first so Windows Shell32 does not reject a truncated 256-byte PE stub during .lnk Save.
            File.WriteAllBytes(exePath, []);
            string lnkPath = Path.Combine(tempRoot, "Launch Game.lnk");
            ShortcutResolver.CreateShortcut(lnkPath, exePath);

            File.WriteAllBytes(exePath, BuildSyntheticPe(0x8664));
            File.WriteAllBytes(Path.Combine(gameSubdir, "GameAssembly.dll"), BuildSyntheticPe(0x8664));
            File.WriteAllBytes(Path.Combine(dataDir, "globalgamemanagers"), BuildSyntheticGlobalGameManagers(22, "2022.3.10f1"));
            File.WriteAllBytes(
                Path.Combine(dataDir, "il2cpp_data", "Metadata", "global-metadata.dat"),
                [0xDE, 0xAD, 0xBE, 0xEF, 0x00, 0x00, 0x00, 0x00]);

            GameDetectionResult result = UnityGameDetector.Detect(lnkPath);
            Assert.True(result.IsSuccess);
            Assert.Equal(exePath, result.ResolvedPath);
            Assert.True(result.GameInfo!.Backend.IsIl2CppMetadataEncrypted);
            Assert.Null(result.GameInfo.Backend.Il2CppMetadataVersion);
            Assert.NotEmpty(result.Warnings);
        }
        finally
        {
            CleanupDirectory(tempRoot);
        }
    }

    [Fact]
    public void UnityGameDetector_FindsNestedUnityGameInWrapperFolder_AndSuggestsFromOuterLauncher()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            string outerLauncherExe = Path.Combine(tempRoot, "__Start game + create shortcut.exe");
            File.WriteAllBytes(outerLauncherExe, BuildSyntheticPe(0x8664));
            File.WriteAllBytes(Path.Combine(tempRoot, "Settings GSE.exe"), BuildSyntheticPe(0x8664));

            string nestedDir = Path.Combine(tempRoot, "Nested Game");
            string nestedExe = Path.Combine(nestedDir, "NestedGame.exe");
            string dataDir = Path.Combine(nestedDir, "NestedGame_Data");
            Directory.CreateDirectory(Path.Combine(nestedDir, "MonoBleedingEdge", "EmbedRuntime"));
            Directory.CreateDirectory(dataDir);

            File.WriteAllBytes(nestedExe, BuildSyntheticPe(0x8664));
            File.WriteAllBytes(Path.Combine(nestedDir, "UnityPlayer.dll"), BuildSyntheticPe(0x8664));
            File.WriteAllBytes(Path.Combine(nestedDir, "MonoBleedingEdge", "EmbedRuntime", "mono-2.0-bdwgc.dll"), BuildSyntheticPe(0x8664));
            File.WriteAllBytes(Path.Combine(nestedDir, "winmm.dll"), Encoding.ASCII.GetBytes("ThirdPartyProxy"));
            File.WriteAllBytes(Path.Combine(dataDir, "globalgamemanagers"), BuildSyntheticGlobalGameManagers(22, "6000.3.12f1"));

            GameDetectionResult wrapperResult = UnityGameDetector.Detect(tempRoot);
            Assert.True(wrapperResult.IsSuccess);
            Assert.NotNull(wrapperResult.GameInfo);
            Assert.Equal(nestedDir, wrapperResult.GameInfo!.GameDirectory);
            Assert.Equal(nestedExe, wrapperResult.GameInfo.ExecutablePath);
            Assert.Equal("6000.3.12f1", wrapperResult.GameInfo.UnityVersion.Raw);
            Assert.Contains("winmm.dll", wrapperResult.GameInfo.PatchStatus.ThirdPartyProxyDlls);

            GameDetectionResult launcherResult = UnityGameDetector.Detect(outerLauncherExe);
            Assert.False(launcherResult.IsSuccess);
            Assert.Equal(DetectionErrorCode.UnsupportedAuxiliaryExecutable, launcherResult.ErrorCode);
            Assert.Equal(nestedExe, launcherResult.SuggestedExecutablePath);
        }
        finally
        {
            CleanupDirectory(tempRoot);
        }
    }

    private static byte[] BuildSyntheticPe(ushort machine)
    {
        byte[] bytes = new byte[0x100];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(0x3C, 4), 0x80);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0x80, 4), 0x00004550);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x84, 2), machine);
        return bytes;
    }

    private static byte[] BuildSyntheticGlobalGameManagers(uint formatVersion, string unityVersion)
    {
        byte[] bytes = new byte[128];
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8, 4), formatVersion);
        int stringOffset = formatVersion >= 22 ? 48 : 20;
        byte[] verBytes = Encoding.ASCII.GetBytes(unityVersion);
        Buffer.BlockCopy(verBytes, 0, bytes, stringOffset, verBytes.Length);
        bytes[stringOffset + verBytes.Length] = 0;
        return bytes;
    }

    private static byte[] BuildSyntheticUnityFsHeader(string unityVersion)
    {
        using var ms = new MemoryStream();
        ms.Write(Encoding.ASCII.GetBytes("UnityFS\0"));
        Span<byte> ver = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(ver, 8);
        ms.Write(ver);
        ms.Write(Encoding.ASCII.GetBytes("5.x.x\0"));
        ms.Write(Encoding.ASCII.GetBytes(unityVersion + "\0"));
        ms.Write(new byte[32]);
        return ms.ToArray();
    }

    private static byte[] BuildSyntheticIl2CppMetadata(int metadataVersion)
    {
        byte[] bytes = new byte[64];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0, 4), 0xFAB11BAF);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4, 4), metadataVersion);
        return bytes;
    }

    private static string CreateTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "AnyFontUnity_Test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void CleanupDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Ignore transient cleanup locks.
        }
    }
}
