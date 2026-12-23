using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using AnyFontUnity.Core.Extraction;
using AnyFontUnity.Core.Management;
using AnyFontUnity.Core.Probing;
using AnyFontUnity.UI.Localization;
using AnyFontUnity.UI.Services;
using AnyFontUnity.UI.Views;

namespace AnyFontUnity.UI.ViewModels;

public enum FontListFilter
{
    All = 0,
    Tmp = 1,
    TextCore = 2,
    Legacy = 3,
    WithPreview = 4,
    Ngui = 5
}

public sealed class FontScannerViewModel : ObservableObject
{
    private readonly FontCacheStore _cacheStore;
    private readonly AppSettings _settings;
    private readonly DialogService _dialogService;
    private readonly ToastService _toastService;
    private readonly LocalizationService _loc = LocalizationService.Instance;
    private readonly Func<IReadOnlyList<GameItemViewModel>> _getLibraryGames;
    private readonly Action<GameItemViewModel?> _selectGameCallback;
    private readonly Action _navigateLibraryCallback;
    private readonly Action<FontEntryViewModel> _openMatcherCallback;
    private readonly Action? _onManifestUpdatedCallback;

    private readonly List<FontEntryViewModel> _allEntries = [];
    private readonly Stopwatch _scanStopwatch = new();
    private DispatcherTimer? _elapsedTimer;
    private FontCacheManifest? _currentManifest;
    private GameItemViewModel? _activeGame;
    private CancellationTokenSource? _activeCts;

    private bool _isSyncingGames;
    private bool _includeAddressables = true;
    private bool _hideEmptyDynamic;
    private string _searchText = string.Empty;
    private FontListFilter _activeFilter = FontListFilter.All;
    private bool _isBusy;
    private bool _isProgressIndeterminate;
    private double _progressValue;
    private string _progressText = string.Empty;
    private string _elapsedTimeText = "00:00";

    public FontScannerViewModel(
        FontCacheStore cacheStore,
        AppSettings settings,
        DialogService dialogService,
        ToastService toastService,
        Func<IReadOnlyList<GameItemViewModel>> getLibraryGames,
        Action<GameItemViewModel?> selectGameCallback,
        Action navigateLibraryCallback,
        Action<FontEntryViewModel> openMatcherCallback,
        Action? onManifestUpdatedCallback = null)
    {
        _cacheStore = cacheStore ?? throw new ArgumentNullException(nameof(cacheStore));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));
        _getLibraryGames = getLibraryGames ?? throw new ArgumentNullException(nameof(getLibraryGames));
        _selectGameCallback = selectGameCallback ?? throw new ArgumentNullException(nameof(selectGameCallback));
        _navigateLibraryCallback = navigateLibraryCallback ?? throw new ArgumentNullException(nameof(navigateLibraryCallback));
        _openMatcherCallback = openMatcherCallback ?? throw new ArgumentNullException(nameof(openMatcherCallback));
        _onManifestUpdatedCallback = onManifestUpdatedCallback;

        StartStaticScanCommand = new AsyncRelayCommand(
            StartStaticScanAsync,
            () => CanScan,
            ex => _toastService.ShowError(_loc.Format("Toast.ScanFailed", ex.Message)));
        CancelOperationCommand = new RelayCommand(CancelOperation, () => IsBusy);
        OpenCacheFolderCommand = new RelayCommand(OpenCacheFolder, () => CanOpenCache);
        ClearCacheCommand = new RelayCommand(ClearCache, () => CanClearCache);
        ClearFiltersCommand = new RelayCommand(ResetFilters);
        GoToLibraryCommand = new RelayCommand(_navigateLibraryCallback);

        SetFilterCommand = new RelayCommand<string>(key =>
        {
            if (Enum.TryParse(key, ignoreCase: true, out FontListFilter parsed))
            {
                ActiveFilter = parsed;
            }
        });

        ViewAtlasCommand = new RelayCommand<FontEntryViewModel>(ViewFontDetails);
        OpenFontFolderCommand = new RelayCommand<FontEntryViewModel>(OpenFontFolder);
        MatchFontCommand = new RelayCommand<FontEntryViewModel>(entry =>
        {
            if (entry is not null)
            {
                _openMatcherCallback(entry);
            }
        });
    }

    public ObservableCollection<GameItemViewModel> AvailableGames { get; } = [];
    public ObservableCollection<FontEntryViewModel> FilteredFonts { get; } = [];
    public ObservableCollection<string> WarningsList { get; } = [];

    public ICommand StartStaticScanCommand { get; }
    public ICommand CancelOperationCommand { get; }
    public ICommand OpenCacheFolderCommand { get; }
    public ICommand ClearCacheCommand { get; }
    public ICommand ClearFiltersCommand { get; }
    public ICommand GoToLibraryCommand { get; }
    public ICommand SetFilterCommand { get; }
    public ICommand ViewAtlasCommand { get; }
    public ICommand OpenFontFolderCommand { get; }
    public ICommand MatchFontCommand { get; }

    public GameItemViewModel? ActiveGame
    {
        get => _activeGame;
        set
        {
            if (ReferenceEquals(_activeGame, value))
            {
                return;
            }

            _activeGame = value;
            OnPropertyChanged();

            if (!_isSyncingGames)
            {
                _selectGameCallback(value);
                LoadCachedManifestForActiveGame();
            }
        }
    }

    public bool IncludeAddressables
    {
        get => _includeAddressables;
        set => SetProperty(ref _includeAddressables, value);
    }

    public bool HideEmptyDynamic
    {
        get => _hideEmptyDynamic;
        set
        {
            if (SetProperty(ref _hideEmptyDynamic, value))
            {
                ApplyFilters();
            }
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                ApplyFilters();
            }
        }
    }

    public FontListFilter ActiveFilter
    {
        get => _activeFilter;
        set
        {
            if (SetProperty(ref _activeFilter, value))
            {
                ApplyFilters();
                NotifyFilterCheckedStates();
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsNotBusy));
                NotifyActionAvailability();
            }
        }
    }

    public bool IsNotBusy => !IsBusy;

    public bool IsProgressIndeterminate
    {
        get => _isProgressIndeterminate;
        private set => SetProperty(ref _isProgressIndeterminate, value);
    }

    public double ProgressValue
    {
        get => _progressValue;
        private set => SetProperty(ref _progressValue, value);
    }

    public string ProgressText
    {
        get => _progressText;
        private set => SetProperty(ref _progressText, value);
    }

    public string ElapsedTimeText
    {
        get => _elapsedTimeText;
        private set => SetProperty(ref _elapsedTimeText, value);
    }

    public bool HasActiveGame => ActiveGame is not null;
    public bool HasManifest => _currentManifest is not null;
    public bool HasWarnings => WarningsList.Count > 0;

    public bool CanScan => !IsBusy && ActiveGame?.GameInfo is not null && !ActiveGame.IsMissingOnDisk;
    public bool CanOpenCache => ActiveGame is not null && Directory.Exists(_cacheStore.GetGameCacheDirectory(ActiveGame.GameId));
    public bool CanClearCache => !IsBusy && CanOpenCache;

    public bool ShowNoGamesState => AvailableGames.Count == 0;
    public bool ShowEmptyCacheState => !ShowNoGamesState && HasActiveGame && _allEntries.Count == 0 && !IsBusy;
    public bool ShowNoFilterMatchState => !ShowNoGamesState && HasActiveGame && _allEntries.Count > 0 && FilteredFonts.Count == 0;

    public bool IsFilterAll => ActiveFilter == FontListFilter.All;
    public bool IsFilterTmp => ActiveFilter == FontListFilter.Tmp;
    public bool IsFilterTextCore => ActiveFilter == FontListFilter.TextCore;
    public bool IsFilterLegacy => ActiveFilter == FontListFilter.Legacy;
    public bool IsFilterNgui => ActiveFilter == FontListFilter.Ngui;
    public bool IsFilterWithPreview => ActiveFilter == FontListFilter.WithPreview;

    public string FilterAllLabel => _loc.Format("Scanner.Filter.All", _allEntries.Count);
    public string FilterTmpLabel => _loc.Format("Scanner.Filter.Tmp", _allEntries.Count(e => e.FontKind == ExtractedFontKind.TextMeshPro));
    public string FilterTextCoreLabel => _loc.Format("Scanner.Filter.TextCore", _allEntries.Count(e => e.FontKind == ExtractedFontKind.TextCore));
    public string FilterNguiLabel => _loc.Format("Scanner.Filter.Ngui", _allEntries.Count(e => e.FontKind == ExtractedFontKind.NguiFont));
    public string FilterLegacyLabel => _loc.Format("Scanner.Filter.Legacy", _allEntries.Count(e => e.FontKind == ExtractedFontKind.UnityFont));
    public string FilterPreviewLabel => _loc.Format("Scanner.Filter.WithPreview", _allEntries.Count(e => e.HasPreview));

    public string WarningsBannerText => _loc.Format("Scanner.WarningsBannerFormat", WarningsList.Count);

    public string CacheSummaryText
    {
        get
        {
            if (ActiveGame is null)
            {
                return string.Empty;
            }

            if (_currentManifest is null)
            {
                return _loc.Get("Scanner.NotScannedYet");
            }

            FontCacheStats stats = _cacheStore.GetStats(ActiveGame.GameId);
            string scannedTime = _currentManifest.ScannedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
            string sizeLabel = FormatBytes(stats.TotalBytes);

            return _loc.Format("Scanner.CacheSummaryFormat", _allEntries.Count, scannedTime, sizeLabel);
        }
    }

    public void SyncLibraryGames(GameItemViewModel? preferredSelected)
    {
        IReadOnlyList<GameItemViewModel> currentGames = _getLibraryGames();

        _isSyncingGames = true;
        try
        {
            AvailableGames.Clear();
            foreach (GameItemViewModel game in currentGames)
            {
                AvailableGames.Add(game);
            }

            GameItemViewModel? resolved = preferredSelected is not null && AvailableGames.Contains(preferredSelected)
                ? preferredSelected
                : (_activeGame is not null && AvailableGames.Contains(_activeGame)
                    ? _activeGame
                    : AvailableGames.FirstOrDefault());

            _activeGame = resolved;
            OnPropertyChanged(nameof(ActiveGame));
        }
        finally
        {
            _isSyncingGames = false;
        }

        LoadCachedManifestForActiveGame();
        NotifyActionAvailability();
    }

    public void RefreshLocalization()
    {
        foreach (FontEntryViewModel entry in _allEntries)
        {
            entry.RefreshLocalizedText();
        }

        NotifySummaryAndFilterLabels();
    }

    public void LoadCachedManifestForActiveGame()
    {
        _allEntries.Clear();
        WarningsList.Clear();
        _currentManifest = null;

        if (ActiveGame is not null)
        {
            if (ActiveGame.GameInfo is not null)
            {
                RuntimeInspectMerger.TryMergeFromGameRuntimeArtifacts(
                    ActiveGame.GameInfo,
                    _cacheStore.CacheRootDirectory,
                    onlyIfNewerThanManifest: true);
            }

            _currentManifest = _cacheStore.TryLoadManifest(ActiveGame.GameId);
            if (_currentManifest is not null)
            {
                foreach (ExtractedFontEntry entry in _currentManifest.Fonts)
                {
                    _allEntries.Add(new FontEntryViewModel(ActiveGame.GameId, entry, _cacheStore));
                }

                foreach (string w in _currentManifest.Warnings)
                {
                    if (!string.IsNullOrWhiteSpace(w))
                    {
                        WarningsList.Add(w);
                    }
                }
            }
        }

        ApplyFilters();
        NotifySummaryAndFilterLabels();
        NotifyActionAvailability();
    }

    private async Task StartStaticScanAsync()
    {
        GameItemViewModel? gameVm = ActiveGame;
        if (gameVm?.GameInfo is null || IsBusy)
        {
            return;
        }

        var gameInfo = gameVm.GameInfo;
        bool includeAa = IncludeAddressables;

        _activeCts?.Dispose();
        _activeCts = new CancellationTokenSource();
        CancellationToken ct = _activeCts.Token;

        IsBusy = true;
        IsProgressIndeterminate = true;
        ProgressValue = 0;
        ProgressText = _loc.Get("Scanner.Progress.Preparing");
        StartElapsedTimer();

        var progress = new Progress<FontScanProgress>(p =>
        {
            IsProgressIndeterminate = p.TotalCount <= 0;
            ProgressValue = p.TotalCount > 0 ? Math.Clamp((double)p.ProcessedCount / p.TotalCount * 100.0, 0, 100) : 0;
            ProgressText = _loc.Format("Scanner.Progress.ScanningFormat", p.Stage, p.CurrentFile, p.ProcessedCount, p.TotalCount, p.FontsFoundSoFar);
        });

        try
        {
            var scanOptions = new FontScanOptions(
                CacheRootDirectory: _cacheStore.CacheRootDirectory,
                IncludeAddressables: includeAa,
                MaxAddressablesBundles: 0);

            FontCacheManifest manifest = await Task.Run(
                () => StaticFontExtractor.ExtractToCache(gameInfo, scanOptions, progress, ct),
                ct);

            LoadCachedManifestForActiveGame();
            _onManifestUpdatedCallback?.Invoke();
            double seconds = manifest.ElapsedMilliseconds / 1000.0;
            _toastService.ShowSuccess(_loc.Format("Toast.ScanCompleted", gameInfo.DisplayName, manifest.Fonts.Count, seconds));
        }
        catch (OperationCanceledException)
        {
            LoadCachedManifestForActiveGame();
            _onManifestUpdatedCallback?.Invoke();
            _toastService.ShowInfo(_loc.Get("Toast.ScanCancelled"));
        }
        catch (Exception ex)
        {
            _toastService.ShowError(_loc.Format("Toast.ScanFailed", ex.Message));
        }
        finally
        {
            StopElapsedTimer();
            IsBusy = false;
            IsProgressIndeterminate = false;
            ProgressValue = 0;
            ProgressText = string.Empty;
            _activeCts?.Dispose();
            _activeCts = null;
        }
    }

    private void StartElapsedTimer()
    {
        _scanStopwatch.Restart();
        ElapsedTimeText = "00:00";

        _elapsedTimer?.Stop();
        _elapsedTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _elapsedTimer.Tick += (_, _) =>
        {
            TimeSpan t = _scanStopwatch.Elapsed;
            ElapsedTimeText = t.TotalHours >= 1
                ? t.ToString(@"hh\:mm\:ss")
                : t.ToString(@"mm\:ss");
        };
        _elapsedTimer.Start();
    }

    private void StopElapsedTimer()
    {
        _elapsedTimer?.Stop();
        _elapsedTimer = null;
        _scanStopwatch.Stop();
        ElapsedTimeText = "00:00";
    }

    private void CancelOperation()
    {
        if (_activeCts is null || _activeCts.IsCancellationRequested)
        {
            return;
        }

        ProgressText = _loc.Get("Scanner.Progress.Cancelling");
        _activeCts.Cancel();
    }

    private void OpenCacheFolder()
    {
        if (ActiveGame is null)
        {
            return;
        }

        string cacheDir = _cacheStore.GetGameCacheDirectory(ActiveGame.GameId);
        OpenDirectory(cacheDir);
    }

    private void ClearCache()
    {
        if (ActiveGame is null || IsBusy)
        {
            return;
        }

        bool confirmed = _dialogService.ShowConfirm(
            title: _loc.Get("Dialog.ClearCache.Title"),
            message: _loc.Format("Dialog.ClearCache.Message", ActiveGame.DisplayName),
            confirmText: _loc.Get("Dialog.ClearCache.Confirm"),
            isDanger: true);

        if (!confirmed)
        {
            return;
        }

        _cacheStore.DeleteGameCache(ActiveGame.GameId);
        LoadCachedManifestForActiveGame();
        _onManifestUpdatedCallback?.Invoke();
        _toastService.ShowInfo(_loc.Format("Toast.CacheCleared", ActiveGame.DisplayName));
    }

    private void ViewFontDetails(FontEntryViewModel? fontVm)
    {
        if (fontVm is null || ActiveGame is null)
        {
            return;
        }

        ExtractedFontMetrics? metrics = _cacheStore.TryLoadMetrics(ActiveGame.GameId, fontVm.Entry);
        var win = new AtlasPreviewWindow(fontVm, metrics);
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
    }

    private void OpenFontFolder(FontEntryViewModel? fontVm)
    {
        if (fontVm is null || string.IsNullOrEmpty(fontVm.FontFolderPath))
        {
            return;
        }

        OpenDirectory(fontVm.FontFolderPath);
    }

    private void ResetFilters()
    {
        _searchText = string.Empty;
        _hideEmptyDynamic = false;
        _activeFilter = FontListFilter.All;
        OnPropertyChanged(nameof(SearchText));
        OnPropertyChanged(nameof(HideEmptyDynamic));
        OnPropertyChanged(nameof(ActiveFilter));
        NotifyFilterCheckedStates();
        ApplyFilters();
    }

    private void ApplyFilters()
    {
        FilteredFonts.Clear();
        foreach (FontEntryViewModel item in _allEntries)
        {
            if (HideEmptyDynamic && item.IsDynamicEmpty && !item.HasTtf && !item.HasAtlas)
            {
                continue;
            }

            bool filterMatch = ActiveFilter switch
            {
                FontListFilter.Tmp => item.FontKind == ExtractedFontKind.TextMeshPro,
                FontListFilter.TextCore => item.FontKind == ExtractedFontKind.TextCore,
                FontListFilter.Ngui => item.FontKind == ExtractedFontKind.NguiFont,
                FontListFilter.Legacy => item.FontKind == ExtractedFontKind.UnityFont,
                FontListFilter.WithPreview => item.HasPreview,
                _ => true
            };

            if (!filterMatch || !item.MatchesSearch(SearchText))
            {
                continue;
            }

            FilteredFonts.Add(item);
        }

        OnPropertyChanged(nameof(ShowNoGamesState));
        OnPropertyChanged(nameof(ShowEmptyCacheState));
        OnPropertyChanged(nameof(ShowNoFilterMatchState));
    }

    private void NotifyFilterCheckedStates()
    {
        OnPropertyChanged(nameof(IsFilterAll));
        OnPropertyChanged(nameof(IsFilterTmp));
        OnPropertyChanged(nameof(IsFilterTextCore));
        OnPropertyChanged(nameof(IsFilterNgui));
        OnPropertyChanged(nameof(IsFilterLegacy));
        OnPropertyChanged(nameof(IsFilterWithPreview));
    }

    private void NotifySummaryAndFilterLabels()
    {
        OnPropertyChanged(nameof(HasManifest));
        OnPropertyChanged(nameof(HasWarnings));
        OnPropertyChanged(nameof(WarningsBannerText));
        OnPropertyChanged(nameof(CacheSummaryText));
        OnPropertyChanged(nameof(FilterAllLabel));
        OnPropertyChanged(nameof(FilterTmpLabel));
        OnPropertyChanged(nameof(FilterTextCoreLabel));
        OnPropertyChanged(nameof(FilterNguiLabel));
        OnPropertyChanged(nameof(FilterLegacyLabel));
        OnPropertyChanged(nameof(FilterPreviewLabel));
    }

    private void NotifyActionAvailability()
    {
        OnPropertyChanged(nameof(HasActiveGame));
        OnPropertyChanged(nameof(CanScan));
        OnPropertyChanged(nameof(CanOpenCache));
        OnPropertyChanged(nameof(CanClearCache));
        OnPropertyChanged(nameof(ShowNoGamesState));
        OnPropertyChanged(nameof(ShowEmptyCacheState));
        OnPropertyChanged(nameof(ShowNoFilterMatchState));

        (StartStaticScanCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (CancelOperationCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (OpenCacheFolderCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (ClearCacheCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    private void OpenDirectory(string path)
    {
        try
        {
            if (!Directory.Exists(path))
            {
                return;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _toastService.ShowError(_loc.Format("Toast.OpenFolderFailed", ex.Message));
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        double kb = bytes / 1024.0;
        if (kb < 1024)
        {
            return $"{kb:F1} KB";
        }

        double mb = kb / 1024.0;
        return $"{mb:F1} MB";
    }
}
