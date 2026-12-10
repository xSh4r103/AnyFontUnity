using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using AnyFontUnity.Core;
using AnyFontUnity.Core.Management;
using AnyFontUnity.UI.Localization;
using AnyFontUnity.UI.Services;
using AnyFontUnity.UI.ViewModels;

namespace AnyFontUnity.UI.Views;

public sealed class ReleaseHistoryItemViewModel
{
    private readonly LocalizationService _loc = LocalizationService.Instance;

    public ReleaseHistoryItemViewModel(GitHubReleaseEntry entry)
    {
        Entry = entry ?? throw new ArgumentNullException(nameof(entry));
    }

    public GitHubReleaseEntry Entry { get; }
    public string DisplayTitle => Entry.Name;
    public string TagLabel => Entry.TagName;
    public bool IsPreRelease => Entry.IsPreRelease;
    public bool IsNewer => Entry.Relation == ReleaseRelation.Newer;
    public bool IsCurrent => Entry.Relation == ReleaseRelation.Current;
    public string PublishedDateText => Entry.PublishedAtUtc.HasValue
        ? Entry.PublishedAtUtc.Value.ToLocalTime().ToString("yyyy-MM-dd")
        : string.Empty;

    public string ReleaseNotesText => string.IsNullOrWhiteSpace(Entry.Body)
        ? _loc.Get("Updates.NoReleaseNotes")
        : Entry.Body;

    public string RelationBadgeText => Entry.Relation switch
    {
        ReleaseRelation.Newer => _loc.Get("Updates.BadgeNewVersion"),
        ReleaseRelation.Current => _loc.Get("Updates.BadgeCurrentVersion"),
        _ => _loc.Get("Updates.BadgeOlderVersion")
    };
}

public partial class UpdatesDialogWindow : Window, INotifyPropertyChanged
{
    private readonly LocalizationService _loc = LocalizationService.Instance;
    private readonly DialogService _dialogService;
    private readonly ToastService _toastService;

    private UpdateCheckResult? _currentResult;
    private CancellationTokenSource? _downloadCts;
    private bool _isChecking;
    private bool _isDownloading;
    private double _downloadProgressPercent;
    private string _downloadStatusText = string.Empty;

    public UpdatesDialogWindow(
        UpdateCheckResult? initialResult,
        bool checkImmediately,
        DialogService dialogService,
        ToastService toastService)
    {
        _currentResult = initialResult;
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));

        RefreshCommand = new RelayCommand(() => _ = CheckNowAsync(), () => IsNotBusy);
        UpdateNowCommand = new RelayCommand(() => _ = InstallLatestUpdateAsync(), () => IsNotBusy && HasUpdate);
        CancelDownloadCommand = new RelayCommand(CancelDownload, () => IsDownloading);
        OpenAllReleasesPageCommand = new RelayCommand(() => OpenBrowserUrl(AppUpdateService.ReleasesPageUrl));
        OpenReleaseUrlCommand = new RelayCommand<ReleaseHistoryItemViewModel>(item =>
        {
            if (item is not null)
            {
                OpenBrowserUrl(item.Entry.HtmlUrl);
            }
        });

        InitializeComponent();
        DataContext = this;
        ApplyResult(initialResult);

        if (checkImmediately || initialResult is null || !initialResult.Success)
        {
            Loaded += async (_, _) => await CheckNowAsync();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action<UpdateCheckResult>? UpdateCheckCompleted;

    public ObservableCollection<ReleaseHistoryItemViewModel> ReleaseItems { get; } = [];

    public ICommand RefreshCommand { get; }
    public ICommand UpdateNowCommand { get; }
    public ICommand CancelDownloadCommand { get; }
    public ICommand OpenAllReleasesPageCommand { get; }
    public ICommand OpenReleaseUrlCommand { get; }

    public bool RestartRequestedForUpdate { get; private set; }
    public bool SnoozeOneDayRequested { get; private set; }

    public bool IsChecking
    {
        get => _isChecking;
        private set
        {
            if (_isChecking != value)
            {
                _isChecking = value;
                OnPropertyChanged();
                NotifyStateProperties();
            }
        }
    }

    public bool IsDownloading
    {
        get => _isDownloading;
        private set
        {
            if (_isDownloading != value)
            {
                _isDownloading = value;
                OnPropertyChanged();
                NotifyStateProperties();
            }
        }
    }

    public bool IsNotBusy => !IsChecking && !IsDownloading;

    public double DownloadProgressPercent
    {
        get => _downloadProgressPercent;
        private set
        {
            _downloadProgressPercent = value;
            OnPropertyChanged();
        }
    }

    public string DownloadStatusText
    {
        get => _downloadStatusText;
        private set
        {
            _downloadStatusText = value;
            OnPropertyChanged();
        }
    }

    public bool HasUpdate => _currentResult is { HasUpdate: true };
    public bool CanInstallLatestUpdate => IsNotBusy && HasUpdate;
    public bool ShowReleasesList => !IsChecking && ReleaseItems.Count > 0;
    public bool ShowEmptyState => !IsChecking && ReleaseItems.Count == 0;

    public string CurrentVersionDisplay => _loc.Format("Updates.CurrentVersionFormat", $"v{BuildInfo.Version}");

    public string UpdateNowButtonText => _currentResult?.LatestUpdate is { } latest
        ? _loc.Format("Updates.UpdateNowFormat", $"v{latest.NormalizedVersion}")
        : _loc.Get("Updates.UpdateNowGeneric");

    public string StatusSummaryText
    {
        get
        {
            if (IsChecking)
            {
                return _loc.Get("Updates.StatusChecking");
            }

            if (_currentResult is null)
            {
                return _loc.Get("Updates.StatusChecking");
            }

            if (!_currentResult.Success)
            {
                return _loc.Format("Updates.StatusFailedFormat", _currentResult.ErrorMessage ?? "Unknown error");
            }

            if (_currentResult.LatestUpdate is { } latest)
            {
                return _loc.Format("Updates.StatusAvailableFormat", $"v{latest.NormalizedVersion}");
            }

            return _currentResult.Releases.Count == 0
                ? _loc.Get("Updates.StatusNoReleases")
                : _loc.Get("Updates.StatusUpToDate");
        }
    }

    public string EmptyStateTitle => _currentResult is { Success: false }
        ? _loc.Get("Updates.EmptyErrorTitle")
        : _loc.Get("Updates.EmptyNoReleasesTitle");

    public string EmptyStateDescription => _currentResult is { Success: false }
        ? (_currentResult.ErrorMessage ?? string.Empty)
        : _loc.Get("Updates.EmptyNoReleasesDescription");

    private async Task CheckNowAsync()
    {
        if (IsChecking || IsDownloading)
        {
            return;
        }

        IsChecking = true;
        try
        {
            UpdateCheckResult result = await AppUpdateService.CheckForUpdatesAsync(BuildInfo.Version);
            ApplyResult(result);
            UpdateCheckCompleted?.Invoke(result);
        }
        finally
        {
            IsChecking = false;
        }
    }

    private async Task InstallLatestUpdateAsync()
    {
        GitHubReleaseEntry? target = _currentResult?.LatestUpdate;
        if (target is null || !IsNotBusy)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(target.DownloadZipUrl))
        {
            OpenBrowserUrl(target.HtmlUrl);
            _toastService.ShowInfo(_loc.Format("Toast.UpdateOpenedReleasePage", target.TagName));
            return;
        }

        bool confirmed = _dialogService.ShowConfirm(
            title: _loc.Get("Updates.ConfirmInstall.Title"),
            message: _loc.Format("Updates.ConfirmInstall.Message", target.TagName),
            confirmText: _loc.Get("Updates.ConfirmInstall.Confirm"),
            isDanger: false,
            noticeText: _loc.Get("Updates.ConfirmInstall.Notice"));

        if (!confirmed)
        {
            return;
        }

        _downloadCts?.Dispose();
        _downloadCts = new CancellationTokenSource();
        CancellationToken ct = _downloadCts.Token;

        IsDownloading = true;
        DownloadProgressPercent = 0;
        DownloadStatusText = _loc.Format("Updates.DownloadingFormat", target.TagName, 0);

        try
        {
            var progress = new Progress<double>(pct =>
            {
                DownloadProgressPercent = pct;
                DownloadStatusText = _loc.Format("Updates.DownloadingFormat", target.TagName, (int)Math.Round(pct));
            });

            string stagedRoot = await AppUpdateService.DownloadAndExtractUpdateAsync(target, progress, ct);
            DownloadStatusText = _loc.Get("Updates.ApplyingAndRestarting");

            AppUpdateService.LaunchPortableUpdaterScript(
                stagedRoot,
                AppDomain.CurrentDomain.BaseDirectory,
                Environment.ProcessId);

            RestartRequestedForUpdate = true;
            DialogResult = true;
            Close();
        }
        catch (OperationCanceledException)
        {
            _toastService.ShowInfo(_loc.Get("Toast.UpdateCancelled"));
        }
        catch (Exception ex)
        {
            _toastService.ShowError(_loc.Format("Toast.UpdateDownloadFailed", ex.Message));
        }
        finally
        {
            IsDownloading = false;
            DownloadProgressPercent = 0;
            DownloadStatusText = string.Empty;
            _downloadCts?.Dispose();
            _downloadCts = null;
        }
    }

    private void CancelDownload()
    {
        _downloadCts?.Cancel();
    }

    private void ApplyResult(UpdateCheckResult? result)
    {
        _currentResult = result;
        ReleaseItems.Clear();

        if (result is { Success: true })
        {
            foreach (GitHubReleaseEntry entry in result.Releases)
            {
                ReleaseItems.Add(new ReleaseHistoryItemViewModel(entry));
            }
        }

        NotifyStateProperties();
    }

    private void NotifyStateProperties()
    {
        OnPropertyChanged(nameof(IsNotBusy));
        OnPropertyChanged(nameof(HasUpdate));
        OnPropertyChanged(nameof(CanInstallLatestUpdate));
        OnPropertyChanged(nameof(ShowReleasesList));
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(StatusSummaryText));
        OnPropertyChanged(nameof(UpdateNowButtonText));
        OnPropertyChanged(nameof(EmptyStateTitle));
        OnPropertyChanged(nameof(EmptyStateDescription));

        (RefreshCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (UpdateNowCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (CancelDownloadCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    private void OpenBrowserUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _toastService.ShowError(_loc.Format("Toast.OpenUrlFailed", ex.Message));
        }
    }

    private void OnSnoozeOneDayClick(object sender, RoutedEventArgs e)
    {
        if (!IsNotBusy)
        {
            return;
        }

        SnoozeOneDayRequested = true;
        DialogResult = false;
        Close();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        if (!IsNotBusy)
        {
            return;
        }

        DialogResult = false;
        Close();
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
