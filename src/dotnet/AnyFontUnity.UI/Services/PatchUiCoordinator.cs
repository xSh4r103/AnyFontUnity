using System.Diagnostics;
using System.IO;
using AnyFontUnity.Core.Contracts;
using AnyFontUnity.Core.Management;
using AnyFontUnity.Core.Probing;
using AnyFontUnity.UI.Localization;
using AnyFontUnity.UI.ViewModels;

namespace AnyFontUnity.UI.Services;

/// <summary>
/// Shared UI workflow coordinator for confirming/deploying patches and launching games
/// consistently across both Game Library and Font Matcher screens.
/// </summary>
public static class PatchUiCoordinator
{
    public static bool DeployWithConfirmation(
        GameItemViewModel gameVm,
        GameFontProfile profile,
        AppSettings settings,
        string coreBinariesRoot,
        DialogService dialogService,
        ToastService toastService)
    {
        ArgumentNullException.ThrowIfNull(gameVm);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(dialogService);
        ArgumentNullException.ThrowIfNull(toastService);

        LocalizationService loc = LocalizationService.Instance;

        gameVm.RefreshDetection();
        if (gameVm.GameInfo is null || gameVm.IsMissingOnDisk)
        {
            toastService.ShowWarning(loc.Format("Toast.MissingOnDisk", gameVm.DisplayName));
            return false;
        }

        if (RuntimeProbeSession.IsGameProcessRunning(gameVm.GameInfo))
        {
            toastService.ShowWarning(loc.Format("Toast.PatchBlockedRunning", gameVm.DisplayName));
            return false;
        }

        var options = new PatchDeploymentOptions(
            CoreBinariesRootDirectory: coreBinariesRoot,
            PreferredProxyStrategy: settings.PreferredProxyDll);

        PatchDeploymentPreview preview = PatchDeploymentService.PreviewDeployment(gameVm.GameInfo, profile, options);
        if (!preview.CanDeploy)
        {
            if (!preview.HasDefaultFont &&
                preview.ActiveMappingsCount == 0 &&
                preview.MissingSourceFonts.Count == 0 &&
                preview.ActiveTextureMappingsCount == 0 &&
                (preview.MissingSourceTextures?.Count ?? 0) == 0)
            {
                toastService.ShowWarning(loc.Get("Toast.PatchNoFontsAssigned"));
            }
            else
            {
                toastService.ShowError(loc.Format("Toast.PatchFailed", preview.BlockingReason ?? "Unknown error"));
            }

            return false;
        }

        string texCountPart = preview.ActiveTextureMappingsCount > 0
            ? $", {preview.ActiveTextureMappingsCount} image(s)"
            : string.Empty;

        var details = new List<string>
        {
            $"• Proxy ({preview.ArchitectureFolder}): {preview.SelectedProxyDllName}",
            $"• Core ({preview.BackendFolder}): {ContractConstants.GameSubdirName}/{preview.SelectedCoreDllName}",
            $"• Config: {ContractConstants.GameSubdirName}/{ContractConstants.ConfigFileName} ({preview.ActiveMappingsCount} font rule(s){texCountPart})"
        };

        foreach (PlannedFontCopy copy in preview.PlannedFontCopies.Take(5))
        {
            details.Add($"• Font: {copy.ConfigRelativePath}");
        }

        if (preview.PlannedFontCopies.Count > 5)
        {
            details.Add($"• ... (+{preview.PlannedFontCopies.Count - 5} more font(s))");
        }

        IReadOnlyList<PlannedTextureDeploy> plannedTextures = preview.PlannedTextureDeploys ?? [];
        foreach (PlannedTextureDeploy tex in plannedTextures.Take(5))
        {
            details.Add($"• Image: {tex.ConfigRelativePath}");
        }

        if (plannedTextures.Count > 5)
        {
            details.Add($"• ... (+{plannedTextures.Count - 5} more image(s))");
        }

        if (preview.PreservedExistingFontRulesCount > 0)
        {
            details.Add($"• Fonts: preserving {preview.PreservedExistingFontRulesCount} existing deployed font rule(s)");
        }

        string noticeText = preview.PreservedThirdPartyDlls.Count > 0
            ? loc.Format("Dialog.ApplyPatch.NoticePreserved", string.Join(", ", preview.PreservedThirdPartyDlls))
            : loc.Get("Dialog.ApplyPatch.NoticeSafe");

        string message = preview.IsUpdatingExistingPatch
            ? loc.Format("Dialog.ApplyPatch.UpdateMessage", gameVm.DisplayName)
            : loc.Format("Dialog.ApplyPatch.Message", gameVm.DisplayName);

        bool confirmed = dialogService.ShowConfirm(
            title: loc.Get("Dialog.ApplyPatch.Title"),
            message: message,
            confirmText: loc.Get("Dialog.ApplyPatch.Confirm"),
            isDanger: false,
            detailItems: details,
            noticeText: noticeText);

        if (!confirmed)
        {
            return false;
        }

        PatchDeploymentResult result = PatchDeploymentService.DeployPatch(gameVm.GameInfo, profile, options);
        gameVm.RefreshDetection();

        if (result.BlockedByRunningProcess)
        {
            toastService.ShowWarning(loc.Format("Toast.PatchBlockedRunning", gameVm.DisplayName));
            return false;
        }

        if (!result.Success)
        {
            toastService.ShowError(loc.Format("Toast.PatchFailed", result.ErrorMessage ?? "Unknown error"));
            return false;
        }

        if (result.CopiedFontCount == 0 && result.CopiedTextureCount > 0)
        {
            toastService.ShowSuccess(loc.Format(
                "Toast.PatchAppliedTexturesSuccess",
                gameVm.DisplayName,
                preview.SelectedProxyDllName,
                result.CopiedTextureCount));
        }
        else
        {
            toastService.ShowSuccess(loc.Format(
                "Toast.PatchAppliedSuccess",
                gameVm.DisplayName,
                preview.SelectedProxyDllName,
                result.CopiedFontCount));
        }
        return true;
    }

    public static void LaunchGame(GameItemViewModel gameVm, ToastService toastService)
    {
        ArgumentNullException.ThrowIfNull(gameVm);
        ArgumentNullException.ThrowIfNull(toastService);
        LocalizationService loc = LocalizationService.Instance;

        if (!File.Exists(gameVm.ExecutablePath))
        {
            toastService.ShowWarning(loc.Format("Toast.MissingOnDisk", gameVm.DisplayName));
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = gameVm.ExecutablePath,
                WorkingDirectory = gameVm.GameDirectory,
                UseShellExecute = true
            });
            toastService.ShowInfo(loc.Format("Toast.GameLaunched", gameVm.DisplayName));
        }
        catch (Exception ex)
        {
            toastService.ShowError(loc.Format("Toast.GameLaunchFailed", ex.Message));
        }
    }
}
