using System.Diagnostics;
using System.Text;
using AnyFontUnity.Core.Contracts;
using Xunit;

namespace AnyFontUnity.Tests;

public class ProxyTests
{
    [Theory]
    [InlineData("x64")]
    [InlineData("x86")]
    public void Proxy_ForwardsOsApis_AndLoadsExplicitIl2CppCore(string arch)
    {
        RunProxyScenario(
            arch,
            backend: ContractConstants.Backends.Il2Cpp,
            mode: ContractConstants.Modes.Patch,
            createDummyGameAssembly: false,
            expectedCoreDll: "afu_core_il2cpp.dll",
            expectedCoreLogTag: "[CORE_IL2CPP]");
    }

    [Theory]
    [InlineData("x64")]
    [InlineData("x86")]
    public void Proxy_LoadsExplicitMonoCore(string arch)
    {
        RunProxyScenario(
            arch,
            backend: ContractConstants.Backends.Mono,
            mode: ContractConstants.Modes.Patch,
            createDummyGameAssembly: false,
            expectedCoreDll: "afu_core_mono.dll",
            expectedCoreLogTag: "[CORE_MONO]");
    }

    [Theory]
    [InlineData("x64")]
    [InlineData("x86")]
    public void Proxy_AutoDetectsIl2Cpp_WhenGameAssemblyExists(string arch)
    {
        RunProxyScenario(
            arch,
            backend: ContractConstants.Backends.Auto,
            mode: ContractConstants.Modes.Patch,
            createDummyGameAssembly: true,
            expectedCoreDll: "afu_core_il2cpp.dll",
            expectedCoreLogTag: "[CORE_IL2CPP]");
    }

    [Theory]
    [InlineData("x64")]
    [InlineData("x86")]
    public void Proxy_RespectsDisabledMode_WithoutLoadingCore(string arch)
    {
        RunProxyScenario(
            arch,
            proxyFileName: "version.dll",
            backend: ContractConstants.Backends.Il2Cpp,
            mode: ContractConstants.Modes.Disabled,
            createDummyGameAssembly: false,
            expectedCoreDll: "NONE",
            expectedCoreLogTag: null);
    }

    [Theory]
    [InlineData("x64")]
    [InlineData("x86")]
    public void WinHttpProxy_ForwardsOsApis_AndLoadsIl2CppCore(string arch)
    {
        RunProxyScenario(
            arch,
            proxyFileName: "winhttp.dll",
            backend: ContractConstants.Backends.Il2Cpp,
            mode: ContractConstants.Modes.Patch,
            createDummyGameAssembly: false,
            expectedCoreDll: "afu_core_il2cpp.dll",
            expectedCoreLogTag: "[CORE_IL2CPP]");
    }

    private static void RunProxyScenario(
        string arch,
        string backend,
        string mode,
        bool createDummyGameAssembly,
        string expectedCoreDll,
        string? expectedCoreLogTag)
        => RunProxyScenario(arch, "version.dll", backend, mode, createDummyGameAssembly, expectedCoreDll, expectedCoreLogTag);

    private static void RunProxyScenario(
        string arch,
        string proxyFileName,
        string backend,
        string mode,
        bool createDummyGameAssembly,
        string expectedCoreDll,
        string? expectedCoreLogTag)
    {
        string repoRoot = FindRepoRoot();
        string nativeBinDir = FindNativeBinDir(repoRoot, arch);
        string proxyTestExe = Path.Combine(nativeBinDir, "afu_proxy_test.exe");
        string srcProxyDll = Path.Combine(nativeBinDir, proxyFileName);
        string srcIl2CppDll = Path.Combine(nativeBinDir, "afu_core_il2cpp.dll");
        string srcMonoDll = Path.Combine(nativeBinDir, "afu_core_mono.dll");

        string mockGameDir = Path.Combine(Path.GetTempPath(), $"AFU_ProxyTest_Game_{arch}_{Guid.NewGuid():N}");
        string afuDir = Path.Combine(mockGameDir, ContractConstants.GameSubdirName);
        Directory.CreateDirectory(afuDir);

        try
        {
            string dstProxyDll = Path.Combine(mockGameDir, proxyFileName);
            File.Copy(srcProxyDll, dstProxyDll, overwrite: true);
            File.Copy(srcIl2CppDll, Path.Combine(afuDir, "afu_core_il2cpp.dll"), overwrite: true);
            File.Copy(srcMonoDll, Path.Combine(afuDir, "afu_core_mono.dll"), overwrite: true);

            if (createDummyGameAssembly)
            {
                File.WriteAllBytes(Path.Combine(mockGameDir, "GameAssembly.dll"), [0x4D, 0x5A]);
            }

            string configPath = Path.Combine(afuDir, ContractConstants.ConfigFileName);
            var cfg = new RuntimeConfig
            {
                Mode = mode,
                GameInfo = new GameInfoConfig
                {
                    Name = "MockGame",
                    Backend = backend,
                    Arch = arch
                },
                Logging = new LoggingConfig
                {
                    Enabled = true,
                    Level = ContractConstants.LogLevels.Debug
                }
            };
            ContractSerializer.WriteConfigAtomic(configPath, cfg);

            string loaderLogPath = Path.Combine(afuDir, ContractConstants.LogsSubdirName, "loader.log");
            string coreLogPath = Path.Combine(afuDir, ContractConstants.LogsSubdirName, "core.log");
            string probeTarget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "kernel32.dll");

            var psi = new ProcessStartInfo
            {
                FileName = proxyTestExe,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add(dstProxyDll);
            psi.ArgumentList.Add(probeTarget);
            psi.ArgumentList.Add(expectedCoreDll);
            psi.ArgumentList.Add(loaderLogPath);

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start afu_proxy_test.exe");
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            bool exited = proc.WaitForExit(15000);
            if (!exited)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                throw new TimeoutException($"afu_proxy_test ({arch}) timed out after 15s.");
            }
            string stdout = stdoutTask.GetAwaiter().GetResult();
            string stderr = stderrTask.GetAwaiter().GetResult();

            Assert.True(proc.ExitCode == 0, $"afu_proxy_test ({arch}) exited with {proc.ExitCode}. stderr: {stderr}\nstdout: {stdout}");
            Assert.Contains("\"os_forward_ok\":true", stdout);

            string loaderLog = File.ReadAllText(loaderLogPath, Encoding.UTF8);
            Assert.Contains("AnyFontUnity Proxy Loader", loaderLog);

            if (expectedCoreLogTag is not null)
            {
                Assert.True(File.Exists(coreLogPath), $"Expected core.log at {coreLogPath}");
                string coreLog = File.ReadAllText(coreLogPath, Encoding.UTF8);
                Assert.Contains(expectedCoreLogTag, coreLog);
                Assert.Contains("Handshake OK", coreLog);
            }
            else
            {
                Assert.Contains("Mode is disabled", loaderLog);
                Assert.False(File.Exists(coreLogPath));
            }
        }
        finally
        {
            if (Directory.Exists(mockGameDir))
            {
                Directory.Delete(mockGameDir, recursive: true);
            }
        }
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

    private static string FindNativeBinDir(string repoRoot, string arch)
    {
        string release = Path.Combine(repoRoot, "build", $"native-{arch}", "Release");
        if (File.Exists(Path.Combine(release, "afu_proxy_test.exe"))) return release;

        string debug = Path.Combine(repoRoot, "build", $"native-{arch}", "Debug");
        if (File.Exists(Path.Combine(debug, "afu_proxy_test.exe"))) return debug;

        throw new FileNotFoundException($"Native binaries not found for {arch} in {release} or {debug}.");
    }
}
