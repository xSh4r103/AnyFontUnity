using System.Diagnostics;
using AnyFontUnity.Core.Contracts;
using AnyFontUnity.Core.Detection;

namespace AnyFontUnity.Core.Probing;

/// <summary>
/// Options controlling temporary runtime inspect deployment and cache storage.
/// </summary>
public sealed record RuntimeProbeOptions(
    string CoreBinariesRootDirectory,
    string CacheRootDirectory,
    string? PreferredProxyDll = null);

/// <summary>
/// Final result of a completed Runtime Probe session including cleanup verification.
/// </summary>
public sealed record RuntimeProbeResult(
    bool Success,
    string? ErrorMessage,
    InspectReport? InspectReport,
    RuntimeMergeSummary? MergeSummary,
    bool CleanedUpCleanly,
    IReadOnlyList<string> Notes);

/// <summary>
/// Manages safe temporary deployment of AnyFontUnity <c>mode: "inspect"</c> into a Unity game folder,
/// watches for <c>inspect.json</c>, merges results into <c>cache/</c>, and restores/cleans up cleanly.
/// </summary>
public sealed class RuntimeProbeSession : IDisposable
{
    private readonly RuntimeProbeOptions _options;
    private readonly bool _existedAfuDir;
    private readonly bool _existedProxyDll;
    private readonly bool _existedCoreDll;
    private readonly byte[]? _originalConfigBytes;
    private bool _cleanedUp;
    private bool _disposed;

    private RuntimeProbeSession(
        UnityGameInfo gameInfo,
        RuntimeProbeOptions options,
        string proxyDllName,
        string proxyDllPath,
        string coreDllPath,
        string afuDirPath,
        string configJsonPath,
        string inspectJsonPath,
        bool existedAfuDir,
        bool existedProxyDll,
        bool existedCoreDll,
        byte[]? originalConfigBytes)
    {
        GameInfo = gameInfo;
        _options = options;
        ProxyDllName = proxyDllName;
        ProxyDllPath = proxyDllPath;
        CoreDllPath = coreDllPath;
        AfuDirectoryPath = afuDirPath;
        ConfigJsonPath = configJsonPath;
        InspectJsonPath = inspectJsonPath;
        _existedAfuDir = existedAfuDir;
        _existedProxyDll = existedProxyDll;
        _existedCoreDll = existedCoreDll;
        _originalConfigBytes = originalConfigBytes;
    }

    public UnityGameInfo GameInfo { get; }
    public string ProxyDllName { get; }
    public string ProxyDllPath { get; }
    public string CoreDllPath { get; }
    public string AfuDirectoryPath { get; }
    public string ConfigJsonPath { get; }
    public string InspectJsonPath { get; }
    public bool WasAlreadyPatched => _originalConfigBytes is not null || _existedProxyDll;

    /// <summary>
    /// Checks whether the target Unity game executable is currently running to avoid locked DLL writes.
    /// </summary>
    public static bool IsGameProcessRunning(UnityGameInfo gameInfo)
    {
        ArgumentNullException.ThrowIfNull(gameInfo);
        string procName = Path.GetFileNameWithoutExtension(gameInfo.ExecutablePath);
        string targetFullPath = Path.GetFullPath(gameInfo.ExecutablePath);
        Process[] procs = Process.GetProcessesByName(procName);

        try
        {
            foreach (Process proc in procs)
            {
                try
                {
                    string? mainModulePath = proc.MainModule?.FileName;
                    if (string.IsNullOrEmpty(mainModulePath) ||
                        string.Equals(Path.GetFullPath(mainModulePath), targetFullPath, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                catch
                {
                    // Protected/elevated process with matching exe name: err on the side of safety.
                    return true;
                }
            }

            return false;
        }
        finally
        {
            foreach (Process p in procs)
            {
                p.Dispose();
            }
        }
    }

    /// <summary>
    /// Prepares a safe temporary <c>mode: "inspect"</c> environment in the game directory while snapshotting
    /// pre-existing files so <see cref="CompleteAndCleanup"/> or <see cref="Dispose"/> restores exact prior state.
    /// </summary>
    public static RuntimeProbeSession Prepare(UnityGameInfo gameInfo, RuntimeProbeOptions options)
    {
        ArgumentNullException.ThrowIfNull(gameInfo);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.CoreBinariesRootDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.CacheRootDirectory);

        if (gameInfo.Architecture is not (GameArchitecture.X64 or GameArchitecture.X86))
        {
            throw new NotSupportedException($"Unsupported CPU architecture '{gameInfo.Architecture}' for Runtime Probe.");
        }

        if (gameInfo.Backend.Kind is not (ScriptingBackendKind.Il2Cpp or ScriptingBackendKind.Mono))
        {
            throw new NotSupportedException($"Unsupported scripting backend '{gameInfo.Backend.Kind}' for Runtime Probe.");
        }

        if (IsGameProcessRunning(gameInfo))
        {
            throw new InvalidOperationException($"Game '{gameInfo.ExecutableName}' is currently running. Please close it before starting Runtime Probe.");
        }

        string archFolder = gameInfo.Architecture == GameArchitecture.X64 ? "x64" : "x86";
        string backendFolder = gameInfo.Backend.Kind == ScriptingBackendKind.Il2Cpp ? "il2cpp" : "mono";
        string coreDllName = gameInfo.Backend.Kind == ScriptingBackendKind.Il2Cpp ? "afu_core_il2cpp.dll" : "afu_core_mono.dll";

        string proxyDllName = options.PreferredProxyDll
                              ?? gameInfo.PatchStatus.ActiveProxyDll
                              ?? gameInfo.PatchStatus.RecommendedProxyDll
                              ?? throw new InvalidOperationException("No safe proxy DLL slot (winhttp.dll / version.dll) is available.");

        if (gameInfo.PatchStatus.ThirdPartyProxyDlls.Contains(proxyDllName, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Cannot deploy '{proxyDllName}': a third-party DLL already occupies that slot.");
        }

        string srcProxyPath = Path.Combine(options.CoreBinariesRootDirectory, "proxy", archFolder, proxyDllName);
        string srcCorePath = Path.Combine(options.CoreBinariesRootDirectory, backendFolder, archFolder, coreDllName);

        if (!File.Exists(srcProxyPath))
        {
            throw new FileNotFoundException($"Missing AnyFontUnity proxy binary: {srcProxyPath}", srcProxyPath);
        }

        if (!File.Exists(srcCorePath))
        {
            throw new FileNotFoundException($"Missing AnyFontUnity core binary: {srcCorePath}", srcCorePath);
        }

        string dstProxyPath = Path.Combine(gameInfo.GameDirectory, proxyDllName);
        string afuDirPath = Path.Combine(gameInfo.GameDirectory, ContractConstants.GameSubdirName);
        string dstCorePath = Path.Combine(afuDirPath, coreDllName);
        string configJsonPath = Path.Combine(afuDirPath, ContractConstants.ConfigFileName);
        string inspectJsonPath = Path.Combine(afuDirPath, ContractConstants.InspectFileName);

        bool existedAfuDir = Directory.Exists(afuDirPath);
        bool existedProxyDll = File.Exists(dstProxyPath);
        bool existedCoreDll = File.Exists(dstCorePath);
        byte[]? originalConfigBytes = File.Exists(configJsonPath) ? File.ReadAllBytes(configJsonPath) : null;

        if (!existedProxyDll)
        {
            File.Copy(srcProxyPath, dstProxyPath, overwrite: false);
        }

        Directory.CreateDirectory(afuDirPath);

        if (!existedCoreDll)
        {
            File.Copy(srcCorePath, dstCorePath, overwrite: false);
        }

        if (File.Exists(inspectJsonPath))
        {
            File.Delete(inspectJsonPath);
        }

        var inspectConfig = new RuntimeConfig
        {
            SchemaVersion = ContractConstants.SchemaVersion,
            Mode = ContractConstants.Modes.Inspect,
            GameInfo = new GameInfoConfig
            {
                Name = gameInfo.DisplayName,
                UnityVersion = gameInfo.UnityVersion.Raw,
                Backend = backendFolder,
                Arch = archFolder,
                TextEngine = "auto"
            },
            Logging = new LoggingConfig
            {
                Enabled = true,
                Level = ContractConstants.LogLevels.Info
            },
            GlobalOptions = new GlobalOptionsConfig
            {
                EnableTmp = true,
                EnableTextCore = true,
                EnableLegacyUi = true
            },
            DefaultFont = new DefaultFontConfig
            {
                Enabled = false,
                FontFile = ContractConstants.DefaultFontRelativePath
            },
            FontMappings = []
        };

        ContractSerializer.WriteConfigAtomic(configJsonPath, inspectConfig);

        return new RuntimeProbeSession(
            gameInfo,
            options,
            proxyDllName,
            dstProxyPath,
            dstCorePath,
            afuDirPath,
            configJsonPath,
            inspectJsonPath,
            existedAfuDir,
            existedProxyDll,
            existedCoreDll,
            originalConfigBytes);
    }

    /// <summary>
    /// Optionally launches the game executable and polls <c>AnyFontUnity/inspect.json</c> until exit, detection, or timeout.
    /// </summary>
    public async Task<InspectReport?> WaitForInspectReportAsync(
        TimeSpan timeout,
        bool launchGame,
        bool waitForProcessExit,
        CancellationToken cancellationToken = default)
    {
        Process? launchedProcess = null;
        if (launchGame)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = GameInfo.ExecutablePath,
                WorkingDirectory = GameInfo.GameDirectory,
                UseShellExecute = true
            };
            launchedProcess = Process.Start(startInfo);
        }

        try
        {
            InspectReport? latest = null;
            DateTimeOffset deadline = DateTimeOffset.UtcNow + timeout;

            while (DateTimeOffset.UtcNow < deadline && !cancellationToken.IsCancellationRequested)
            {
                InspectReport? current = TryReadInspectSafely();
                if (current is not null && current.DetectedFonts.Count > 0)
                {
                    latest = current;
                    if (!waitForProcessExit)
                    {
                        await Task.Delay(1500, cancellationToken).ConfigureAwait(false);
                        latest = TryReadInspectSafely() ?? latest;
                        return latest;
                    }
                }

                if (launchedProcess is not null && launchedProcess.HasExited)
                {
                    await Task.Delay(300, cancellationToken).ConfigureAwait(false);
                    latest = TryReadInspectSafely() ?? latest;
                    return latest;
                }

                await Task.Delay(400, cancellationToken).ConfigureAwait(false);
            }

            return TryReadInspectSafely() ?? latest;
        }
        finally
        {
            launchedProcess?.Dispose();
        }
    }

    /// <summary>
    /// Reads <c>AnyFontUnity/inspect.json</c> if produced, merges it into <c>cache/&lt;GameId&gt;/</c>,
    /// and cleans up / restores temporary probe files.
    /// </summary>
    public RuntimeProbeResult CompleteAndCleanup(bool mergeIntoCache = true, bool keepDeployedFiles = false)
    {
        var notes = new List<string>();
        InspectReport? report = TryReadInspectSafely();
        string sourceAssetLabel = "runtime:inspect.json";
        RuntimeMergeSummary? mergeSummary = null;

        if (report is null || report.DetectedFonts.Count == 0)
        {
            string coreLogPath = Path.Combine(AfuDirectoryPath, ContractConstants.LogsSubdirName, "core.log");
            IReadOnlyList<DetectedRuntimeFont> logFonts = RuntimeInspectMerger.ParseDetectedFontsFromCoreLog(coreLogPath);
            if (logFonts.Count > 0)
            {
                report = new InspectReport
                {
                    SchemaVersion = ContractConstants.SchemaVersion,
                    ProcessName = GameInfo.ExecutableName,
                    Backend = GameInfo.Backend.VariantLabel,
                    Arch = GameInfo.Architecture.ToString().ToLowerInvariant(),
                    DetectedFonts = logFonts.ToList()
                };
                sourceAssetLabel = "runtime:core.log";
                notes.Add($"Recovered {logFonts.Count} runtime font(s) from core.log.");
            }
        }

        if (report is null)
        {
            bool cleanedOnEmpty = keepDeployedFiles || Cleanup(notes);
            return new RuntimeProbeResult(
                Success: false,
                ErrorMessage: $"Runtime probe finished without generating '{ContractConstants.InspectFileName}'.",
                InspectReport: null,
                MergeSummary: null,
                CleanedUpCleanly: cleanedOnEmpty,
                Notes: notes);
        }

        if (mergeIntoCache)
        {
            mergeSummary = RuntimeInspectMerger.MergeIntoCache(GameInfo, report, _options.CacheRootDirectory, sourceAssetLabel);
            notes.Add($"Merged {mergeSummary.TotalRuntimeFonts} runtime fonts into cache (enriched={mergeSummary.EnrichedExistingCount}, added={mergeSummary.AddedRuntimeOnlyCount}, linkedTtf={mergeSummary.LinkedTtfCount}).");
        }

        bool cleaned = keepDeployedFiles || Cleanup(notes);
        return new RuntimeProbeResult(
            Success: true,
            ErrorMessage: null,
            InspectReport: report,
            MergeSummary: mergeSummary,
            CleanedUpCleanly: cleaned,
            Notes: notes);
    }

    /// <summary>
    /// Removes temporary probe files (or restores the original <c>config.json</c>) without disturbing any pre-existing third-party DLLs.
    /// </summary>
    public bool Cleanup(List<string>? notes = null)
    {
        if (_cleanedUp)
        {
            return true;
        }

        bool allClean = true;

        if (_originalConfigBytes is not null)
        {
            if (!TryWithRetries(() => File.WriteAllBytes(ConfigJsonPath, _originalConfigBytes)))
            {
                allClean = false;
                notes?.Add($"Failed to restore original '{ConfigJsonPath}'.");
            }
            else
            {
                notes?.Add("Restored original pre-existing AnyFontUnity/config.json.");
            }
        }
        else if (!_existedAfuDir)
        {
            if (Directory.Exists(AfuDirectoryPath) && !TryWithRetries(() => Directory.Delete(AfuDirectoryPath, recursive: true)))
            {
                allClean = false;
                notes?.Add($"Failed to remove temporary folder '{AfuDirectoryPath}'.");
            }
        }
        else
        {
            if (File.Exists(ConfigJsonPath) && !TryWithRetries(() => File.Delete(ConfigJsonPath)))
            {
                allClean = false;
                notes?.Add($"Failed to remove temporary '{ConfigJsonPath}'.");
            }

            if (!_existedCoreDll && File.Exists(CoreDllPath) && !TryWithRetries(() => File.Delete(CoreDllPath)))
            {
                allClean = false;
                notes?.Add($"Failed to remove temporary '{CoreDllPath}'.");
            }
        }

        if (!_existedProxyDll && File.Exists(ProxyDllPath))
        {
            if (!TryWithRetries(() => File.Delete(ProxyDllPath)))
            {
                allClean = false;
                notes?.Add($"Failed to remove temporary proxy '{ProxyDllPath}'.");
            }
        }

        _cleanedUp = allClean;
        return allClean;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (!_cleanedUp)
        {
            Cleanup();
        }
    }

    private InspectReport? TryReadInspectSafely()
    {
        if (!File.Exists(InspectJsonPath))
        {
            return null;
        }

        try
        {
            return ContractSerializer.ReadInspectReport(InspectJsonPath);
        }
        catch
        {
            return null;
        }
    }

    private static bool TryWithRetries(Action action)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                action();
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 4)
                {
                    return false;
                }

                Thread.Sleep(200);
            }
        }

        return false;
    }
}
