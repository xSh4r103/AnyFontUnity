using System.Diagnostics;
using System.Text;
using AnyFontUnity.Core.Contracts;
using Xunit;

namespace AnyFontUnity.Tests;

public class ContractTests
{
    [Theory]
    [InlineData("Cinzel-Bold SDF", "Cinzel-Bold")]
    [InlineData("Cinzel-Bold SDF (Clone)", "Cinzel-Bold")]
    [InlineData("Arial (Instance)", "Arial")]
    [InlineData("Roboto.ttf", "Roboto")]
    [InlineData("TitleFont_Material", "TitleFont")]
    [InlineData("MSDF", "MSDF")]
    public void FontNameNormalizer_NormalizesExpectedVariants(string raw, string expected)
    {
        Assert.Equal(expected, FontNameNormalizer.Normalize(raw));
    }

    [Fact]
    public void RuntimeConfig_RoundTripAndValidation_Succeed()
    {
        var config = new RuntimeConfig
        {
            Mode = ContractConstants.Modes.Patch,
            GameInfo = new GameInfoConfig
            {
                Name = "TestGame",
                UnityVersion = "2022.3.18f1",
                Backend = ContractConstants.Backends.Il2Cpp,
                Arch = "x64",
                TextEngine = "hybrid"
            },
            FontMappings =
            [
                new FontMappingEntry
                {
                    OriginalName = "Cinzel-Bold SDF",
                    MatchMode = ContractConstants.MatchModes.Normalized,
                    FontFile = "AnyFontUnity/fonts/Phông Chữ Việt.ttf",
                    Scale = 0.92f
                }
            ]
        };

        Assert.Empty(ContractSerializer.ValidateConfig(config));

        string json = ContractSerializer.SerializeConfig(config);
        Assert.Contains("Phông Chữ Việt.ttf", json);
        Assert.Contains("\"schema_version\": 1", json);

        var restored = ContractSerializer.DeserializeConfig(json);
        Assert.Single(restored.FontMappings);
        Assert.Equal("Cinzel-Bold SDF", restored.FontMappings[0].OriginalName);
        Assert.Equal(0.92f, restored.FontMappings[0].Scale, precision: 3);
    }

    [Fact]
    public void ValidateConfig_RejectsInvalidValues()
    {
        var bad = new RuntimeConfig
        {
            SchemaVersion = 99,
            Mode = "invalid_mode",
            DefaultFont = new DefaultFontConfig { Enabled = true, FontFile = "", Scale = 0f },
            FontMappings =
            [
                new FontMappingEntry { Enabled = true, OriginalName = "", FontFile = "", MatchMode = "weird", Scale = 10f }
            ]
        };

        var errors = ContractSerializer.ValidateConfig(bad);
        Assert.True(errors.Count >= 6);
    }

    [Theory]
    [InlineData("x64")]
    [InlineData("x86")]
    public void CrossLanguage_NativeReadsConfigAndWritesInspect_WithUnicodePaths(string arch)
    {
        string repoRoot = FindRepoRoot();
        string exePath = FindNativeTestExe(repoRoot, arch);

        string tempRoot = Path.Combine(
            Path.GetTempPath(),
            $"AFU_Test_Tiếng_Việt_{arch}_{Guid.NewGuid():N}",
            ContractConstants.GameSubdirName);
        Directory.CreateDirectory(tempRoot);

        try
        {
            string configPath = Path.Combine(tempRoot, ContractConstants.ConfigFileName);
            string inspectPath = Path.Combine(tempRoot, ContractConstants.InspectFileName);
            string logPath = Path.Combine(tempRoot, ContractConstants.LogsSubdirName, "contract_test.log");

            var config = new RuntimeConfig
            {
                Mode = ContractConstants.Modes.Inspect,
                GameInfo = new GameInfoConfig
                {
                    Name = "TròChơiThửNghiệm",
                    UnityVersion = "2022.3.18f1",
                    Backend = ContractConstants.Backends.Il2Cpp,
                    Arch = arch,
                    TextEngine = "tmp"
                },
                Logging = new LoggingConfig { Enabled = true, Level = ContractConstants.LogLevels.Debug },
                FontMappings =
                [
                    new FontMappingEntry
                    {
                        OriginalName = "Cinzel-Bold SDF",
                        MatchMode = ContractConstants.MatchModes.Normalized,
                        FontFile = "AnyFontUnity/fonts/Phông Chữ Việt.ttf",
                        Scale = 0.92f
                    }
                ],
                TextureMappings =
                [
                    new TextureMappingEntry
                    {
                        TextureName = "BattleUI",
                        OrigWidth = 2048,
                        OrigHeight = 1024,
                        ImageFile = "AnyFontUnity/textures/BattleUI.png",
                        Enabled = true
                    }
                ]
            };

            ContractSerializer.WriteConfigAtomic(configPath, config);

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add(configPath);
            psi.ArgumentList.Add(inspectPath);
            psi.ArgumentList.Add(logPath);
            psi.ArgumentList.Add("Cinzel-Bold SDF (Clone)");

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start afu_contract_test.exe");
            string stdout = proc.StandardOutput.ReadToEnd();
            string stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit(10000);

            Assert.True(proc.ExitCode == 0, $"Native exited with {proc.ExitCode}. stderr: {stderr}");
            Assert.Contains("Phông Chữ Việt.ttf", stdout);
            Assert.Contains("\"texture_mappings_count\":1", stdout);
            Assert.True(File.Exists(logPath), "Expected native log file to be created.");
            Assert.False(string.IsNullOrWhiteSpace(File.ReadAllText(logPath, Encoding.UTF8)));

            var report = ContractSerializer.ReadInspectReport(inspectPath);
            Assert.Equal(ContractConstants.SchemaVersion, report.SchemaVersion);
            Assert.Equal("TròChơiThửNghiệm.exe", report.ProcessName);
            Assert.Equal("il2cpp", report.Backend);
            Assert.Equal(arch, report.Arch);
            Assert.Single(report.DetectedFonts);
            Assert.Equal("Cinzel-Bold SDF (Clone)", report.DetectedFonts[0].Name);
            Assert.Equal("Cinzel-Bold", report.DetectedFonts[0].NormalizedName);
            Assert.Equal(0.92f, report.DetectedFonts[0].Scale, precision: 3);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(Path.GetDirectoryName(tempRoot)!, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("x64")]
    [InlineData("x86")]
    public void CrossLanguage_NativePngDecoderAndTextureMapping_Succeed(string arch)
    {
        string repoRoot = FindRepoRoot();
        string exePath = FindNativeTestExe(repoRoot, arch);

        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.ArgumentList.Add("--test-png");

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start afu_contract_test.exe");
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(10000);

        Assert.True(proc.ExitCode == 0, $"Native PNG test exited with {proc.ExitCode}. stderr: {stderr}");
        Assert.Contains("[PNG DECODER TEST PASS]", stdout);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "build.ps1")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root containing build.ps1.");
    }

    private static string FindNativeTestExe(string repoRoot, string arch)
    {
        string release = Path.Combine(repoRoot, "build", $"native-{arch}", "Release", "afu_contract_test.exe");
        if (File.Exists(release)) return release;

        string debug = Path.Combine(repoRoot, "build", $"native-{arch}", "Debug", "afu_contract_test.exe");
        if (File.Exists(debug)) return debug;

        throw new FileNotFoundException($"afu_contract_test.exe not found for {arch} at {release} or {debug}.");
    }
}
