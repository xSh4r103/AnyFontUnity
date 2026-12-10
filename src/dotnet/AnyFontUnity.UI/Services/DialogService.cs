using System.Windows;
using AnyFontUnity.Core.Management;
using AnyFontUnity.UI.Localization;
using AnyFontUnity.UI.ViewModels;
using AnyFontUnity.UI.Views;
using Microsoft.Win32;

namespace AnyFontUnity.UI.Services;

/// <summary>
/// Encapsulates Win32/WPF file pickers and themed confirmation dialogs.
/// </summary>
public sealed class DialogService
{
    public string? BrowseGameExecutableOrShortcut()
    {
        var dialog = new OpenFileDialog
        {
            Title = LocalizationService.Instance.Get("Dialog.BrowseExeTitle"),
            Filter = LocalizationService.Instance.Get("Dialog.BrowseExeFilter"),
            CheckFileExists = true,
            DereferenceLinks = false
        };

        return dialog.ShowDialog(Application.Current?.MainWindow) == true ? dialog.FileName : null;
    }

    public string? BrowseGameFolder()
    {
        var dialog = new OpenFolderDialog
        {
            Title = LocalizationService.Instance.Get("Dialog.BrowseFolderTitle"),
            Multiselect = false
        };

        return dialog.ShowDialog(Application.Current?.MainWindow) == true ? dialog.FolderName : null;
    }

    public string[] BrowseFontFiles()
    {
        var dialog = new OpenFileDialog
        {
            Title = LocalizationService.Instance.Get("Dialog.BrowseFontTitle"),
            Filter = LocalizationService.Instance.Get("Dialog.BrowseFontFilter"),
            Multiselect = true,
            CheckFileExists = true
        };

        return dialog.ShowDialog(Application.Current?.MainWindow) == true ? dialog.FileNames : [];
    }

    public string? BrowsePngFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = LocalizationService.Instance.Get("Dialog.BrowsePngTitle"),
            Filter = LocalizationService.Instance.Get("Dialog.BrowsePngFilter"),
            Multiselect = false,
            CheckFileExists = true
        };

        return dialog.ShowDialog(Application.Current?.MainWindow) == true ? dialog.FileName : null;
    }

    public string? SavePngFile(string defaultFileName)
    {
        var dialog = new SaveFileDialog
        {
            Title = LocalizationService.Instance.Get("Dialog.SavePngTitle"),
            Filter = LocalizationService.Instance.Get("Dialog.SavePngFilter"),
            DefaultExt = ".png",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = defaultFileName
        };

        return dialog.ShowDialog(Application.Current?.MainWindow) == true ? dialog.FileName : null;
    }

    public string? BrowseExportFolder()
    {
        var dialog = new OpenFolderDialog
        {
            Title = LocalizationService.Instance.Get("Dialog.BrowseExportFolderTitle"),
            Multiselect = false
        };

        return dialog.ShowDialog(Application.Current?.MainWindow) == true ? dialog.FolderName : null;
    }

    public string? SaveBugReportFile(string defaultFileName)
    {
        var dialog = new SaveFileDialog
        {
            Title = LocalizationService.Instance.Get("Dialog.SaveBugReportTitle"),
            Filter = LocalizationService.Instance.Get("Dialog.SaveBugReportFilter"),
            DefaultExt = ".txt",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = defaultFileName
        };

        return dialog.ShowDialog(Application.Current?.MainWindow) == true ? dialog.FileName : null;
    }

    public BugReportDraft? ShowBugReportDialog(IReadOnlyList<GameItemViewModel> availableGames, GameItemViewModel? preferredGame)
    {
        var win = new BugReportDialogWindow(availableGames, preferredGame);

        Window? owner = Application.Current?.MainWindow;
        if (owner is not null && owner.IsLoaded)
        {
            win.Owner = owner;
        }
        else
        {
            win.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        return win.ShowDialog() == true ? win.ResultDraft : null;
    }

    public (bool RestartRequested, bool SnoozeOneDayRequested) ShowUpdatesDialog(
        UpdateCheckResult? initialResult,
        bool checkImmediately,
        ToastService toastService,
        Action<UpdateCheckResult> onCheckCompleted)
    {
        var win = new UpdatesDialogWindow(initialResult, checkImmediately, this, toastService);
        win.UpdateCheckCompleted += onCheckCompleted;

        Window? owner = Application.Current?.MainWindow;
        if (owner is not null && owner.IsLoaded)
        {
            win.Owner = owner;
        }
        else
        {
            win.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        win.ShowDialog();
        return (win.RestartRequestedForUpdate, win.SnoozeOneDayRequested);
    }

    public bool ShowConfirm(
        string title,
        string message,
        string confirmText,
        bool isDanger = false,
        IReadOnlyList<string>? detailItems = null,
        string? noticeText = null)
    {
        var win = new ConfirmDialogWindow(
            title: title,
            message: message,
            confirmText: confirmText,
            cancelText: LocalizationService.Instance.Get("Dialog.Common.Cancel"),
            isDanger: isDanger,
            detailItems: detailItems,
            noticeText: noticeText);

        Window? owner = Application.Current?.MainWindow;
        if (owner is not null && owner.IsLoaded)
        {
            win.Owner = owner;
        }
        else
        {
            win.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        return win.ShowDialog() == true;
    }
}
