using System.Collections.ObjectModel;
using System.Windows.Input;
using AnyFontUnity.Core.Fonts;
using AnyFontUnity.UI.Localization;
using AnyFontUnity.UI.Services;

namespace AnyFontUnity.UI.ViewModels;

public sealed class FontPackCardViewModel : ObservableObject
{
    private readonly LocalizationService _loc = LocalizationService.Instance;
    private FontPackStatus _status;

    public FontPackCardViewModel(FontPackStatus status)
    {
        _status = status ?? throw new ArgumentNullException(nameof(status));
    }

    public string PackId => _status.Definition.PackId;
    public string Title => _loc.Get(_status.Definition.TitleKey);
    public string Description => _loc.Get(_status.Definition.DescriptionKey);
    public string LanguagesBadge => string.Join(" · ", _status.Definition.LanguageCodes.Select(c => c.ToUpperInvariant()));
    public bool IsInstalled => _status.IsInstalled;
    public bool IsPartiallyInstalled => _status.IsPartiallyInstalled;
    public bool CanDelete => _status.InstalledCount > 0;

    public string StatusBadgeText => _status.IsInstalled
        ? _loc.Get("FontPacks.InstalledBadge")
        : _status.IsPartiallyInstalled
            ? _loc.Get("FontPacks.PartialBadge")
            : _loc.Get("FontPacks.NotInstalledBadge");

    public string ActionButtonText => _status.IsInstalled || _status.IsPartiallyInstalled
        ? _loc.Get("FontPacks.Redownload")
        : _loc.Get("FontPacks.Download");

    public string SizeSummaryText
    {
        get
        {
            double approxMb = _status.TotalApproxSizeKb / 1024.0;
            return $"{_status.InstalledCount}/{_status.TotalCount} fonts · ~{approxMb:0.1} MB";
        }
    }

    public void UpdateStatus(FontPackStatus status)
    {
        _status = status ?? throw new ArgumentNullException(nameof(status));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(IsInstalled));
        OnPropertyChanged(nameof(IsPartiallyInstalled));
        OnPropertyChanged(nameof(CanDelete));
        OnPropertyChanged(nameof(StatusBadgeText));
        OnPropertyChanged(nameof(ActionButtonText));
        OnPropertyChanged(nameof(SizeSummaryText));
    }
}

public sealed class FontPackDialogViewModel : ObservableObject
{
    private readonly FontPackService _packService;
    private readonly string _portableFontsRoot;
    private readonly ToastService _toastService;
    private readonly LocalizationService _loc = LocalizationService.Instance;

    private readonly AsyncRelayCommand<FontPackCardViewModel> _downloadPackCommand;
    private readonly RelayCommand<FontPackCardViewModel> _deletePackCommand;
    private readonly RelayCommand _cancelDownloadCommand;

    private CancellationTokenSource? _downloadCts;
    private bool _isBusy;
    private double _downloadProgressPercent;
    private string _downloadStatusText = string.Empty;

    public FontPackDialogViewModel(
        FontPackService packService,
        string portableFontsRoot,
        ToastService toastService)
    {
        _packService = packService ?? throw new ArgumentNullException(nameof(packService));
        _portableFontsRoot = portableFontsRoot ?? throw new ArgumentNullException(nameof(portableFontsRoot));
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));

        _downloadPackCommand = new AsyncRelayCommand<FontPackCardViewModel>(
            DownloadPackAsync,
            card => card is not null && IsNotBusy,
            ex => _toastService.ShowError(_loc.Format("Toast.FontPackFailed", ex.Message)));
        _deletePackCommand = new RelayCommand<FontPackCardViewModel>(DeletePack, card => card is not null && card.CanDelete && IsNotBusy);
        _cancelDownloadCommand = new RelayCommand(CancelDownload, () => IsBusy);

        RefreshStatuses();
    }

    public ObservableCollection<FontPackCardViewModel> Packs { get; } = [];
    public bool DidLibraryChange { get; private set; }

    public ICommand DownloadPackCommand => _downloadPackCommand;
    public ICommand DeletePackCommand => _deletePackCommand;
    public ICommand CancelDownloadCommand => _cancelDownloadCommand;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsNotBusy));
                RaiseCommandStates();
            }
        }
    }

    public bool IsNotBusy => !IsBusy;

    public double DownloadProgressPercent
    {
        get => _downloadProgressPercent;
        private set => SetProperty(ref _downloadProgressPercent, value);
    }

    public string DownloadStatusText
    {
        get => _downloadStatusText;
        private set => SetProperty(ref _downloadStatusText, value);
    }

    public void RefreshStatuses()
    {
        IReadOnlyList<FontPackStatus> statuses = _packService.GetPackStatuses(_portableFontsRoot);
        if (Packs.Count == statuses.Count)
        {
            for (int i = 0; i < statuses.Count; i++)
            {
                Packs[i].UpdateStatus(statuses[i]);
            }
        }
        else
        {
            Packs.Clear();
            foreach (FontPackStatus s in statuses)
            {
                Packs.Add(new FontPackCardViewModel(s));
            }
        }

        RaiseCommandStates();
    }

    private void RaiseCommandStates()
    {
        _downloadPackCommand.RaiseCanExecuteChanged();
        _deletePackCommand.RaiseCanExecuteChanged();
        _cancelDownloadCommand.RaiseCanExecuteChanged();
    }

    private async Task DownloadPackAsync(FontPackCardViewModel? card)
    {
        if (card is null || IsBusy)
        {
            return;
        }

        _downloadCts?.Dispose();
        _downloadCts = new CancellationTokenSource();
        CancellationToken ct = _downloadCts.Token;

        IsBusy = true;
        DownloadProgressPercent = 0;
        DownloadStatusText = _loc.Format("FontPacks.DownloadingFormat", card.Title, 0, card.SizeSummaryText);

        var progress = new Progress<FontPackDownloadProgress>(p =>
        {
            DownloadProgressPercent = Math.Clamp(p.Fraction * 100.0, 0, 100);
            DownloadStatusText = _loc.Format("FontPacks.DownloadingFormat", p.CurrentFontName, p.CompletedFiles, p.TotalFiles);
        });

        try
        {
            await _packService.DownloadPackAsync(card.PackId, _portableFontsRoot, progress, ct);
            DidLibraryChange = true;
            RefreshStatuses();
            _toastService.ShowSuccess(_loc.Format("Toast.FontPackDownloaded", card.Title));
        }
        catch (OperationCanceledException)
        {
            RefreshStatuses();
        }
        catch (Exception ex)
        {
            RefreshStatuses();
            _toastService.ShowError(_loc.Format("Toast.FontPackFailed", ex.Message));
        }
        finally
        {
            IsBusy = false;
            DownloadProgressPercent = 0;
            DownloadStatusText = string.Empty;
            _downloadCts?.Dispose();
            _downloadCts = null;
        }
    }

    private void DeletePack(FontPackCardViewModel? card)
    {
        if (card is null || IsBusy || !card.CanDelete)
        {
            return;
        }

        try
        {
            _packService.DeletePack(card.PackId, _portableFontsRoot);
            DidLibraryChange = true;
            RefreshStatuses();
            _toastService.ShowInfo(_loc.Format("Toast.FontPackDeleted", card.Title));
        }
        catch (Exception ex)
        {
            _toastService.ShowError(_loc.Format("Toast.FontPackFailed", ex.Message));
        }
    }

    private void CancelDownload()
    {
        _downloadCts?.Cancel();
    }
}
