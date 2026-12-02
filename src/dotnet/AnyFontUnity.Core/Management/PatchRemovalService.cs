using AnyFontUnity.Core.Contracts;
using AnyFontUnity.Core.Detection;
using AnyFontUnity.Core.Probing;

namespace AnyFontUnity.Core.Management;

/// <summary>
/// Lists exact files/folders owned by AnyFontUnity that will be deleted, and third-party DLLs that will stay untouched.
/// </summary>
public sealed record PatchRemovalPreview(
    IReadOnlyList<string> TargetProxyDlls,
    string? TargetAfuDirectory,
    IReadOnlyList<string> PreservedThirdPartyDlls)
{
    public bool HasAnyTargets => TargetProxyDlls.Count > 0 || !string.IsNullOrEmpty(TargetAfuDirectory);
}

/// <summary>
/// Detailed outcome of a safe patch removal operation.
/// </summary>
public sealed record PatchRemovalResult(
    bool Success,
    bool BlockedByRunningProcess,
    bool WasAlreadyClean,
    IReadOnlyList<string> RemovedFiles,
    IReadOnlyList<string> RemovedDirectories,
    IReadOnlyList<string> PreservedThirdPartyDlls,
    string? ErrorMessage);

/// <summary>
/// Safely removes AnyFontUnity proxies and its <c>AnyFontUnity/</c> runtime directory
/// without ever touching third-party DLLs such as <c>winmm.dll</c>.
/// </summary>
public static class PatchRemovalService
{
    private static readonly string[] ManagedProxyNames = ["winhttp.dll", "version.dll"];

    private static readonly string[] KnownThirdPartyProxyNames =
    [
        "winmm.dll",
        "dinput8.dll",
        "dxgi.dll",
        "bink2w64.dll",
        "steam_api64.dll",
        "steam_api.dll"
    ];

    public static PatchRemovalPreview PreviewRemoval(UnityGameInfo gameInfo)
    {
        ArgumentNullException.ThrowIfNull(gameInfo);

        string gameDir = gameInfo.GameDirectory;
        var targetProxies = new List<string>();
        var preservedThirdParty = new HashSet<string>(gameInfo.PatchStatus.ThirdPartyProxyDlls, StringComparer.OrdinalIgnoreCase);

        foreach (string proxyName in ManagedProxyNames)
        {
            string fullPath = Path.Combine(gameDir, proxyName);
            if (!File.Exists(fullPath))
            {
                continue;
            }

            if (UnityGameDetector.IsAnyFontUnityProxyDll(fullPath))
            {
                targetProxies.Add(fullPath);
            }
            else
            {
                preservedThirdParty.Add(proxyName);
            }
        }

        foreach (string thirdPartyName in KnownThirdPartyProxyNames)
        {
            string fullPath = Path.Combine(gameDir, thirdPartyName);
            if (File.Exists(fullPath))
            {
                preservedThirdParty.Add(thirdPartyName);
            }
        }

        string afuDir = Path.Combine(gameDir, ContractConstants.GameSubdirName);
        string? targetAfuDir = Directory.Exists(afuDir) ? afuDir : null;

        return new PatchRemovalPreview(
            TargetProxyDlls: targetProxies,
            TargetAfuDirectory: targetAfuDir,
            PreservedThirdPartyDlls: preservedThirdParty.OrderBy(static s => s, StringComparer.OrdinalIgnoreCase).ToList());
    }

    public static PatchRemovalResult RemovePatch(
        UnityGameInfo gameInfo,
        Func<UnityGameInfo, bool>? isProcessRunningOverride = null)
    {
        ArgumentNullException.ThrowIfNull(gameInfo);

        PatchRemovalPreview preview = PreviewRemoval(gameInfo);
        Func<UnityGameInfo, bool> runningCheck = isProcessRunningOverride ?? RuntimeProbeSession.IsGameProcessRunning;

        if (runningCheck(gameInfo))
        {
            return new PatchRemovalResult(
                Success: false,
                BlockedByRunningProcess: true,
                WasAlreadyClean: !preview.HasAnyTargets,
                RemovedFiles: [],
                RemovedDirectories: [],
                PreservedThirdPartyDlls: preview.PreservedThirdPartyDlls,
                ErrorMessage: $"Cannot remove patch while '{gameInfo.ExecutableName}' is running. Please close the game first.");
        }

        if (!preview.HasAnyTargets)
        {
            return new PatchRemovalResult(
                Success: true,
                BlockedByRunningProcess: false,
                WasAlreadyClean: true,
                RemovedFiles: [],
                RemovedDirectories: [],
                PreservedThirdPartyDlls: preview.PreservedThirdPartyDlls,
                ErrorMessage: null);
        }

        var removedFiles = new List<string>();
        var removedDirectories = new List<string>();

        foreach (string proxyPath in preview.TargetProxyDlls)
        {
            // Re-verify ownership immediately prior to deletion.
            if (!File.Exists(proxyPath) || !UnityGameDetector.IsAnyFontUnityProxyDll(proxyPath))
            {
                continue;
            }

            if (!TryDeleteFileWithRetries(proxyPath, out string? error))
            {
                return new PatchRemovalResult(
                    Success: false,
                    BlockedByRunningProcess: false,
                    WasAlreadyClean: false,
                    RemovedFiles: removedFiles,
                    RemovedDirectories: removedDirectories,
                    PreservedThirdPartyDlls: preview.PreservedThirdPartyDlls,
                    ErrorMessage: $"Failed to remove proxy '{Path.GetFileName(proxyPath)}': {error}");
            }

            removedFiles.Add(proxyPath);
        }

        if (!string.IsNullOrEmpty(preview.TargetAfuDirectory) && Directory.Exists(preview.TargetAfuDirectory))
        {
            if (!TryDeleteDirectoryWithRetries(preview.TargetAfuDirectory, out string? error))
            {
                return new PatchRemovalResult(
                    Success: false,
                    BlockedByRunningProcess: false,
                    WasAlreadyClean: false,
                    RemovedFiles: removedFiles,
                    RemovedDirectories: removedDirectories,
                    PreservedThirdPartyDlls: preview.PreservedThirdPartyDlls,
                    ErrorMessage: $"Failed to remove '{ContractConstants.GameSubdirName}/' directory: {error}");
            }

            removedDirectories.Add(preview.TargetAfuDirectory);
        }

        return new PatchRemovalResult(
            Success: true,
            BlockedByRunningProcess: false,
            WasAlreadyClean: false,
            RemovedFiles: removedFiles,
            RemovedDirectories: removedDirectories,
            PreservedThirdPartyDlls: preview.PreservedThirdPartyDlls,
            ErrorMessage: null);
    }

    private static bool TryDeleteFileWithRetries(string filePath, out string? errorMessage)
    {
        errorMessage = null;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                if (!File.Exists(filePath))
                {
                    return true;
                }

                FileAttributes attrs = File.GetAttributes(filePath);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(filePath, attrs & ~FileAttributes.ReadOnly);
                }

                File.Delete(filePath);
                return true;
            }
            catch (Exception ex) when (attempt < 3)
            {
                errorMessage = ex.Message;
                Thread.Sleep(150);
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                return false;
            }
        }

        return false;
    }

    private static bool TryDeleteDirectoryWithRetries(string dirPath, out string? errorMessage)
    {
        errorMessage = null;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                if (!Directory.Exists(dirPath))
                {
                    return true;
                }

                foreach (string file in Directory.EnumerateFiles(dirPath, "*", SearchOption.AllDirectories))
                {
                    FileAttributes attrs = File.GetAttributes(file);
                    if ((attrs & FileAttributes.ReadOnly) != 0)
                    {
                        File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
                    }
                }

                Directory.Delete(dirPath, recursive: true);
                return true;
            }
            catch (Exception ex) when (attempt < 3)
            {
                errorMessage = ex.Message;
                Thread.Sleep(150);
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                return false;
            }
        }

        return false;
    }
}
