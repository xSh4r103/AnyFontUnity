using System.Buffers.Binary;
using System.Text;
using AnyFontUnity.Core.Contracts;
using AnyFontUnity.Core.Detection;
using AnyFontUnity.Core.Extraction;
using AnyFontUnity.Core.Probing;
using Xunit;

namespace AnyFontUnity.Tests;

public sealed class RuntimeProbeTests
{
    [Fact]
    public void RuntimeInspectMerger_EnrichesStaticEntries_AddsRuntimeOnly_LinksTtf_AndSortsActiveFirst()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            string cacheRoot = Path.Combine(tempRoot, "cache");
            UnityGameInfo game = CreateSyntheticGame(tempRoot, GameArchitecture.X64, ScriptingBackendKind.Mono, []);

            // Pre-seed a static manifest missing ShaderHint on SampleGame_2023_2px and having Caveat-Regular TTF.
            var staticManifest = new FontCacheManifest(
                SchemaVersion: ContractConstants.SchemaVersion,
                GameId: game.GameId,
                DisplayName: game.DisplayName,
                UnityVersion: game.UnityVersion.Raw,
                Backend: game.Backend.VariantLabel,
                ScannedAtUtc: DateTimeOffset.UtcNow,
                ScannedAssetFiles: 2,
                ScannedBundleFiles: 1,
                ElapsedMilliseconds: 100,
                IncludeAddressables: true,
                Fonts:
                [
                    new ExtractedFontEntry(
                        Id: "001_Caveat-Regular",
                        OriginalName: "Caveat-Regular",
                        NormalizedName: "Caveat-Regular",
                        FontKind: ExtractedFontKind.UnityFont,
                        SourceAssetFile: "resources.assets",
                        PathId: 10,
                        TtfRelativePath: "fonts/001_Caveat-Regular/font.ttf",
                        AtlasRelativePath: null,
                        MetricsRelativePath: "fonts/001_Caveat-Regular/metrics.json",
                        AtlasWidth: 0,
                        AtlasHeight: 0,
                        GlyphCount: 0,
                        CharacterCount: 0,
                        AtlasPopulationMode: "DynamicTTF",
                        IsDynamicEmpty: false,
                        ShaderHint: null,
                        SourceFontName: "Caveat-Regular"),
                    new ExtractedFontEntry(
                        Id: "002_SampleGame_2023_2px",
                        OriginalName: "SampleGame_2023_2px",
                        NormalizedName: "SampleGame_2023_2px",
                        FontKind: ExtractedFontKind.TextMeshPro,
                        SourceAssetFile: "data.unity3d!/resources.assets",
                        PathId: 20,
                        TtfRelativePath: null,
                        AtlasRelativePath: "fonts/002_SampleGame_2023_2px/atlas.png",
                        MetricsRelativePath: "fonts/002_SampleGame_2023_2px/metrics.json",
                        AtlasWidth: 1024,
                        AtlasHeight: 1024,
                        GlyphCount: 95,
                        CharacterCount: 95,
                        AtlasPopulationMode: "Static",
                        IsDynamicEmpty: false,
                        ShaderHint: null,
                        SourceFontName: null)
                ],
                Warnings: []);

            StaticFontExtractor.SaveManifest(cacheRoot, staticManifest);

            var inspect = new InspectReport
            {
                ProcessName = game.ExecutableName,
                Backend = "mono",
                Arch = "x64",
                DetectedFonts =
                [
                    new DetectedRuntimeFont
                    {
                        Name = "SampleGame_2023_2px",
                        NormalizedName = "SampleGame_2023_2px",
                        Engine = "tmp",
                        AtlasMode = "static",
                        PointSize = 90f,
                        LineHeight = 98.08f,
                        GlyphCount = 95,
                        MaterialShader = "TextMeshPro/Bitmap"
                    },
                    new DetectedRuntimeFont
                    {
                        Name = "Caveat-Regular SDF",
                        NormalizedName = "Caveat-Regular",
                        Engine = "tmp",
                        AtlasMode = "dynamic",
                        PointSize = 84f,
                        LineHeight = 92f,
                        GlyphCount = 45,
                        MaterialShader = "TextMeshPro/Distance Field"
                    },
                    new DetectedRuntimeFont
                    {
                        Name = "SampleGame_Plain_Font",
                        NormalizedName = "SampleGame_Plain_Font",
                        Engine = "tmp",
                        AtlasMode = "static",
                        PointSize = 90f,
                        LineHeight = 98.08f,
                        GlyphCount = 95,
                        MaterialShader = "TextMeshPro/Bitmap"
                    },
                    new DetectedRuntimeFont
                    {
                        Name = "   ",
                        NormalizedName = "",
                        Engine = "textcore"
                    }
                ]
            };

            RuntimeMergeSummary summary = RuntimeInspectMerger.MergeIntoCache(game, inspect, cacheRoot);

            Assert.Equal(4, summary.TotalRuntimeFonts);
            Assert.Equal(1, summary.EnrichedExistingCount);
            Assert.Equal(2, summary.AddedRuntimeOnlyCount);
            Assert.Equal(1, summary.LinkedTtfCount);
            Assert.NotNull(summary.Manifest.RuntimeProbedAtUtc);
            Assert.Equal(4, summary.Manifest.Fonts.Count);

            // Runtime-seen fonts should sort before unseen static UnityFont.
            Assert.True(summary.Manifest.Fonts[0].SeenAtRuntime);
            Assert.True(summary.Manifest.Fonts[1].SeenAtRuntime);
            Assert.True(summary.Manifest.Fonts[2].SeenAtRuntime);
            Assert.False(summary.Manifest.Fonts[3].SeenAtRuntime);

            ExtractedFontEntry? sample = summary.Manifest.Fonts.FirstOrDefault(f => f.OriginalName == "SampleGame_2023_2px");
            Assert.NotNull(sample);
            Assert.Equal(FontDiscoverySource.StaticAndRuntime, sample!.DiscoverySource);
            Assert.Equal("TextMeshPro/Bitmap", sample.ShaderHint);
            Assert.Equal(90f, sample.RuntimePointSize);

            ExtractedFontEntry? caveatSdf = summary.Manifest.Fonts.FirstOrDefault(f => f.OriginalName == "Caveat-Regular SDF");
            Assert.NotNull(caveatSdf);
            Assert.Equal(FontDiscoverySource.Runtime, caveatSdf!.DiscoverySource);
            Assert.Equal("fonts/001_Caveat-Regular/font.ttf", caveatSdf.TtfRelativePath);
            Assert.False(caveatSdf.IsDynamicEmpty);
            Assert.True(File.Exists(Path.Combine(cacheRoot, game.GameId, caveatSdf.MetricsRelativePath!)));
        }
        finally
        {
            CleanupDirectory(tempRoot);
        }
    }

    [Fact]
    public void RuntimeInspectMerger_CreatesManifestFromScratchForEncryptedGame()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            string cacheRoot = Path.Combine(tempRoot, "cache");
            UnityGameInfo game = CreateSyntheticGame(tempRoot, GameArchitecture.X64, ScriptingBackendKind.Il2Cpp, []);

            var inspect = new InspectReport
            {
                ProcessName = game.ExecutableName,
                Backend = "il2cpp",
                Arch = "x64",
                DetectedFonts =
                [
                    new DetectedRuntimeFont
                    {
                        Name = "SecretEncryptedFont SDF",
                        NormalizedName = "SecretEncryptedFont",
                        Engine = "tmp",
                        AtlasMode = "dynamic",
                        PointSize = 62f,
                        LineHeight = 72f,
                        GlyphCount = 1280,
                        MaterialShader = "TextMeshPro/Distance Field"
                    }
                ]
            };

            RuntimeMergeSummary summary = RuntimeInspectMerger.MergeIntoCache(game, inspect, cacheRoot);
            Assert.Equal(0, summary.EnrichedExistingCount);
            Assert.Equal(1, summary.AddedRuntimeOnlyCount);
            Assert.Single(summary.Manifest.Fonts);

            FontCacheManifest? reloaded = StaticFontExtractor.TryLoadManifest(cacheRoot, game.GameId);
            Assert.NotNull(reloaded);
            Assert.Single(reloaded!.Fonts);
            Assert.Equal(FontDiscoverySource.Runtime, reloaded.Fonts[0].DiscoverySource);
            Assert.Equal(1280, reloaded.Fonts[0].RuntimeGlyphCount);
        }
        finally
        {
            CleanupDirectory(tempRoot);
        }
    }

    [Fact]
    public void RuntimeProbeSession_UnpatchedGame_DeploysMergesAndCleansCompletely_PreservingWinmm()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            string coreRoot = CreateSyntheticCoreRoot(tempRoot);
            string cacheRoot = Path.Combine(tempRoot, "cache");
            UnityGameInfo game = CreateSyntheticGame(tempRoot, GameArchitecture.X64, ScriptingBackendKind.Mono, ["winmm.dll"]);

            RuntimeProbeResult result;
            using (RuntimeProbeSession session = RuntimeProbeSession.Prepare(game, new RuntimeProbeOptions(coreRoot, cacheRoot)))
            {
                Assert.False(session.WasAlreadyPatched);
                Assert.Equal("winhttp.dll", session.ProxyDllName);
                Assert.True(File.Exists(session.ProxyDllPath));
                Assert.True(File.Exists(session.CoreDllPath));

                RuntimeConfig writtenConfig = ContractSerializer.ReadConfig(session.ConfigJsonPath);
                Assert.Equal(ContractConstants.Modes.Inspect, writtenConfig.Mode);
                Assert.False(writtenConfig.DefaultFont.Enabled);

                // Simulate runtime core writing inspect.json.
                var report = new InspectReport
                {
                    ProcessName = game.ExecutableName,
                    Backend = "mono",
                    Arch = "x64",
                    DetectedFonts =
                    [
                        new DetectedRuntimeFont
                        {
                            Name = "RuntimeOnlyFont SDF",
                            NormalizedName = "RuntimeOnlyFont",
                            Engine = "tmp",
                            AtlasMode = "dynamic",
                            PointSize = 48f,
                            LineHeight = 56f,
                            GlyphCount = 95,
                            MaterialShader = "TextMeshPro/Distance Field"
                        }
                    ]
                };
                File.WriteAllText(session.InspectJsonPath, ContractSerializer.SerializeInspectReport(report), Encoding.UTF8);

                result = session.CompleteAndCleanup();
            }

            Assert.True(result.Success);
            Assert.True(result.CleanedUpCleanly);
            Assert.NotNull(result.MergeSummary);
            Assert.Single(result.MergeSummary!.Manifest.Fonts);

            // Clean unpatched game folder must have zero AnyFontUnity traces, while preserving winmm.dll.
            Assert.False(File.Exists(Path.Combine(game.GameDirectory, "winhttp.dll")));
            Assert.False(Directory.Exists(Path.Combine(game.GameDirectory, ContractConstants.GameSubdirName)));
            Assert.True(File.Exists(Path.Combine(game.GameDirectory, "winmm.dll")));
        }
        finally
        {
            CleanupDirectory(tempRoot);
        }
    }

    [Fact]
    public void RuntimeProbeSession_AlreadyPatchedGame_BacksUpAndRestoresOriginalConfigVerbatim()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            string coreRoot = CreateSyntheticCoreRoot(tempRoot);
            string cacheRoot = Path.Combine(tempRoot, "cache");
            UnityGameInfo unpatchedView = CreateSyntheticGame(tempRoot, GameArchitecture.X64, ScriptingBackendKind.Mono, ["winmm.dll"]);

            // Turn game into an already-patched game using version.dll and custom config.json.
            string existingProxy = Path.Combine(unpatchedView.GameDirectory, "version.dll");
            File.Copy(Path.Combine(coreRoot, "proxy", "x64", "version.dll"), existingProxy);
            string afuDir = Path.Combine(unpatchedView.GameDirectory, ContractConstants.GameSubdirName);
            Directory.CreateDirectory(afuDir);
            File.Copy(Path.Combine(coreRoot, "mono", "x64", "afu_core_mono.dll"), Path.Combine(afuDir, "afu_core_mono.dll"));

            string customConfigText = "{\n  \"schema_version\": 1,\n  \"mode\": \"patch\",\n  \"custom_marker\": \"keep-me-verbatim\"\n}\n";
            string configPath = Path.Combine(afuDir, ContractConstants.ConfigFileName);
            File.WriteAllText(configPath, customConfigText, Encoding.UTF8);

            UnityGameInfo patchedGame = UnityGameDetector.Detect(unpatchedView.ExecutablePath).GameInfo!;
            Assert.True(patchedGame.PatchStatus.IsPatched);
            Assert.Equal("version.dll", patchedGame.PatchStatus.ActiveProxyDll);

            using (RuntimeProbeSession session = RuntimeProbeSession.Prepare(patchedGame, new RuntimeProbeOptions(coreRoot, cacheRoot)))
            {
                Assert.True(session.WasAlreadyPatched);
                Assert.Equal("version.dll", session.ProxyDllName);
                Assert.False(File.Exists(Path.Combine(patchedGame.GameDirectory, "winhttp.dll")));
                Assert.Equal(ContractConstants.Modes.Inspect, ContractSerializer.ReadConfig(session.ConfigJsonPath).Mode);

                File.WriteAllText(
                    session.InspectJsonPath,
                    ContractSerializer.SerializeInspectReport(new InspectReport
                    {
                        ProcessName = patchedGame.ExecutableName,
                        Backend = "mono",
                        Arch = "x64"
                    }),
                    Encoding.UTF8);

                RuntimeProbeResult res = session.CompleteAndCleanup();
                Assert.True(res.Success);
                Assert.True(res.CleanedUpCleanly);
            }

            // Original config.json must be restored byte-for-byte and version.dll kept.
            Assert.Equal(customConfigText, File.ReadAllText(configPath, Encoding.UTF8));
            Assert.True(File.Exists(existingProxy));
        }
        finally
        {
            CleanupDirectory(tempRoot);
        }
    }

    [Fact]
    public void RuntimeProbeSession_RespectsThirdPartyWinhttpConflict_AndUsesVersionDllFallback()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            string coreRoot = CreateSyntheticCoreRoot(tempRoot);
            string cacheRoot = Path.Combine(tempRoot, "cache");
            UnityGameInfo game = CreateSyntheticGame(tempRoot, GameArchitecture.X86, ScriptingBackendKind.Il2Cpp, ["winhttp.dll"]);

            using (RuntimeProbeSession session = RuntimeProbeSession.Prepare(game, new RuntimeProbeOptions(coreRoot, cacheRoot)))
            {
                Assert.Equal("version.dll", session.ProxyDllName);
                Assert.True(File.Exists(Path.Combine(game.GameDirectory, "version.dll")));
                Assert.True(File.Exists(Path.Combine(game.GameDirectory, ContractConstants.GameSubdirName, "afu_core_il2cpp.dll")));

                File.WriteAllText(
                    session.InspectJsonPath,
                    ContractSerializer.SerializeInspectReport(new InspectReport
                    {
                        ProcessName = game.ExecutableName,
                        Backend = "il2cpp",
                        Arch = "x86"
                    }),
                    Encoding.UTF8);

                RuntimeProbeResult result = session.CompleteAndCleanup();
                Assert.True(result.Success);
                Assert.True(result.CleanedUpCleanly);
            }

            // Third-party winhttp.dll remains untouched; temporary version.dll is removed.
            Assert.True(File.Exists(Path.Combine(game.GameDirectory, "winhttp.dll")));
            Assert.False(File.Exists(Path.Combine(game.GameDirectory, "version.dll")));
        }
        finally
        {
            CleanupDirectory(tempRoot);
        }
    }

    private static string CreateSyntheticCoreRoot(string root)
    {
        string coreRoot = Path.Combine(root, "core");
        byte[] afuProxyMarker =
        [
            .. Encoding.ASCII.GetBytes("MZ...AFU_InitializeCore..."),
            .. Encoding.Unicode.GetBytes("afu_core_il2cpp.dll")
        ];

        foreach (string arch in new[] { "x64", "x86" })
        {
            Directory.CreateDirectory(Path.Combine(coreRoot, "proxy", arch));
            Directory.CreateDirectory(Path.Combine(coreRoot, "il2cpp", arch));
            Directory.CreateDirectory(Path.Combine(coreRoot, "mono", arch));

            File.WriteAllBytes(Path.Combine(coreRoot, "proxy", arch, "winhttp.dll"), afuProxyMarker);
            File.WriteAllBytes(Path.Combine(coreRoot, "proxy", arch, "version.dll"), afuProxyMarker);
            File.WriteAllBytes(Path.Combine(coreRoot, "il2cpp", arch, "afu_core_il2cpp.dll"), [0x4D, 0x5A]);
            File.WriteAllBytes(Path.Combine(coreRoot, "mono", arch, "afu_core_mono.dll"), [0x4D, 0x5A]);
        }

        return coreRoot;
    }

    private static UnityGameInfo CreateSyntheticGame(
        string root,
        GameArchitecture arch,
        ScriptingBackendKind backend,
        string[] thirdPartyRootDlls)
    {
        string gameDir = Path.Combine(root, "Game_" + Guid.NewGuid().ToString("N")[..6]);
        string exePath = Path.Combine(gameDir, "SampleGame.exe");
        string dataDir = Path.Combine(gameDir, "SampleGame_Data");
        Directory.CreateDirectory(dataDir);

        ushort machine = arch == GameArchitecture.X64 ? (ushort)0x8664 : (ushort)0x014C;
        byte[] pe = BuildSyntheticPe(machine);
        File.WriteAllBytes(exePath, pe);
        File.WriteAllBytes(Path.Combine(gameDir, "UnityPlayer.dll"), pe);
        File.WriteAllBytes(Path.Combine(dataDir, "globalgamemanagers"), BuildSyntheticGlobalGameManagers(22, "2022.3.62f3"));

        if (backend == ScriptingBackendKind.Il2Cpp)
        {
            File.WriteAllBytes(Path.Combine(gameDir, "GameAssembly.dll"), pe);
            Directory.CreateDirectory(Path.Combine(dataDir, "il2cpp_data", "Metadata"));
            byte[] meta = new byte[16];
            BinaryPrimitives.WriteUInt32LittleEndian(meta.AsSpan(0, 4), 0xFAB11BAF);
            BinaryPrimitives.WriteInt32LittleEndian(meta.AsSpan(4, 4), 29);
            File.WriteAllBytes(Path.Combine(dataDir, "il2cpp_data", "Metadata", "global-metadata.dat"), meta);
        }
        else
        {
            Directory.CreateDirectory(Path.Combine(gameDir, "MonoBleedingEdge", "EmbedRuntime"));
            File.WriteAllBytes(Path.Combine(gameDir, "MonoBleedingEdge", "EmbedRuntime", "mono-2.0-bdwgc.dll"), pe);
        }

        foreach (string dll in thirdPartyRootDlls)
        {
            File.WriteAllBytes(Path.Combine(gameDir, dll), Encoding.ASCII.GetBytes("ThirdPartyProxyStub"));
        }

        return UnityGameDetector.Detect(exePath).GameInfo!;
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
        byte[] verBytes = Encoding.ASCII.GetBytes(unityVersion);
        Buffer.BlockCopy(verBytes, 0, bytes, 48, verBytes.Length);
        bytes[48 + verBytes.Length] = 0;
        return bytes;
    }

    private static string CreateTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "AnyFontUnity_ProbeTest_" + Guid.NewGuid().ToString("N"));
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
            // Ignore transient locks.
        }
    }
}
