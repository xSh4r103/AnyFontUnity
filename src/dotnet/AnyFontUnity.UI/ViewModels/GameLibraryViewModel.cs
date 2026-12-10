using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using AnyFontUnity.Core.Contracts;
using AnyFontUnity.Core.Detection;
using AnyFontUnity.Core.Extraction;
using AnyFontUnity.Core.Management;
using AnyFontUnity.UI.Localization;
using AnyFontUnity.UI.Services;

namespace AnyFontUnity.UI.ViewModels;

public sealed class GameLibraryViewModel : ObservableObject
{
    private readonly GameLibraryStore _libraryStore;
    private readonly AppSettings _settings;
    private readonly GameFontProfileStore _profileStore;
    private readonly FontCacheStore _cacheStore;
    private readonly TextureCacheStore _textureCacheStore;
    private readonly DialogService _dialogService;
    private readonly ToastService _toastService;
    private readonly LocalizationService _loc = LocalizationService.Instance;
    private readonly Action<GameItemViewModel?> _onSelectedGameChanged;
    private readonly Action<GameItemViewModel>? _onScanGameRequested;
    private readonly Action<GameItemViewModel>? _onOpenMatcherRequested;
    private readonly Action<GameItemViewModel>? _onOpenTexturesRequested;
    private readonly Action? _onLibraryCollectionChanged;
    private readonly Action<string>? _onGameToolDataCleared;

    private readonly List<GameItemViewModel> _allGames = [];
    private GameItemViewModel? _selectedGame;
    private string _searchText = string.Empty;

    public GameLibraryViewModel(
        GameLibraryStore libraryStore,
        AppSettings settings,
        GameFontProfileStore profileStore,
        FontCacheStore cacheStore,
        string coreBinariesRoot,
        DialogService dialogService,
        ToastService toastService,
        string? initialSelectedGameId,
        Action<GameItemViewModel?> onSelectedGameChanged,
        Action<GameItemViewModel>? onScanGameRequested = null,
        Action<GameItemViewModel>? onOpenMatcherRequested = null,
        Action? onLibraryCollectionChanged = null,
        Action<string>? onGameToolDataCleared = null,
        Action<GameItemViewModel>? onOpenTexturesRequested = null)
    {
        _libraryStore = libraryStore ?? throw new ArgumentNullException(nameof(libraryStore));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _profileStore = profileStore ?? throw new ArgumentNullException(nameof(profileStore));
        _cacheStore = cacheStore ?? throw new ArgumentNullException(nameof(cacheStore));
        _textureCacheStore = new TextureCacheStore(_cacheStore.CacheRootDirectory);
        ArgumentNullException.ThrowIfNull(coreBinariesRoot);
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));
        _onSelectedGameChanged = onSelectedGameChanged ?? throw new ArgumentNullException(nameof(onSelectedGameChanged));
        _onScanGameRequested = onScanGameRequested;
        _onOpenMatcherRequested = onOpenMatcherRequested;
        _onOpenTexturesRequested = onOpenTexturesRequested;
        _onLibraryCollectionChanged = onLibraryCollectionChanged;
        _onGameToolDataCleared = onGameToolDataCleared;

        AddExecutableCommand = new RelayCommand(AddExecutable);
        AddFolderCommand = new RelayCommand(AddFolder);
        RefreshAllCommand = new RelayCommand(() => RefreshAll(showToast: true));
        ClearSearchCommand = new RelayCommand(() => SearchText = string.Empty);

        SelectGameCommand = new RelayCommand<GameItemViewModel>(item =>
        {
            if (item is not null)
            {
                SelectedGame = item;
            }
        });

        ScanGameCommand = new RelayCommand<GameItemViewModel>(item =>
        {
            if (item is not null)
            {
                SelectedGame = item;
                _onScanGameRequested?.Invoke(item);
            }
        });

        QuickPatchCommand = new RelayCommand<GameItemViewModel>(QuickPatchGame);
        OpenTexturesCommand = new RelayCommand<GameItemViewModel>(OpenTexturesForGame);
        LaunchGameCommand = new RelayCommand<GameItemViewModel>(LaunchGame);
        OpenFolderCommand = new RelayCommand<GameItemViewModel>(OpenGameFolder);
        RefreshGameCommand = new RelayCommand<GameItemViewModel>(RefreshSingleGame);
        RemovePatchCommand = new RelayCommand<GameItemViewModel>(RemovePatch);
        RemoveFromLibraryCommand = new RelayCommand<GameItemViewModel>(RemoveFromLibrary);

        LoadInitialGames(initialSelectedGameId);
    }

    public IReadOnlyList<GameItemViewModel> Games => _allGames;
    public ObservableCollection<GameItemViewModel> FilteredGames { get; } = [];

    public ICommand AddExecutableCommand { get; }
    public ICommand AddFolderCommand { get; }
    public ICommand RefreshAllCommand { get; }
    public ICommand ClearSearchCommand { get; }
    public ICommand SelectGameCommand { get; }
    public ICommand ScanGameCommand { get; }
    public ICommand QuickPatchCommand { get; }
    public ICommand OpenTexturesCommand { get; }
    public ICommand LaunchGameCommand { get; }
    public ICommand OpenFolderCommand { get; }
    public ICommand RefreshGameCommand { get; }
    public ICommand RemovePatchCommand { get; }
    public ICommand RemoveFromLibraryCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                ApplyFilter();
            }
        }
    }

    public GameItemViewModel? SelectedGame
    {
        get => _selectedGame;
        set
        {
            if (ReferenceEquals(_selectedGame, value))
            {
                return;
            }

            if (_selectedGame is not null)
            {
                _selectedGame.IsSelected = false;
            }

            _selectedGame = value;

            if (_selectedGame is not null)
            {
                _selectedGame.IsSelected = true;
            }

            OnPropertyChanged();
            _onSelectedGameChanged(_selectedGame);
        }
    }

    public bool HasAnyGames => _allGames.Count > 0;
    public bool ShowEmptyLibraryState => _allGames.Count == 0;
    public bool ShowNoSearchMatchState => _allGames.Count > 0 && FilteredGames.Count == 0;
    public string LibrarySummaryText => _loc.Format("Library.CountSummary", _allGames.Count, _allGames.Count(g => g.IsPatched));

    public void RefreshLibrarySummary()
    {
        OnPropertyChanged(nameof(LibrarySummaryText));
    }

    public void ReloadFromDisk()
    {
        LoadInitialGames(null);
    }

    public void RefreshScanStates()
    {
        foreach (GameItemViewModel item in _allGames)
        {
            item.RefreshScanState();
        }
    }

    public void RefreshLocalization()
    {
        foreach (GameItemViewModel item in _allGames)
        {
            item.RefreshLocalizedText();
        }

        OnPropertyChanged(nameof(LibrarySummaryText));
    }

    public void AddPaths(IEnumerable<string> paths)
    {
        foreach (string path in paths)
        {
            if (!string.IsNullOrWhiteSpace(path))
            {
                TryAddPath(path);
            }
        }
    }

    private void LoadInitialGames(string? initialSelectedGameId)
    {
        _allGames.Clear();
        foreach (GameLibraryEntry entry in _libraryStore.LoadAll())
        {
            _allGames.Add(new GameItemViewModel(entry, _cacheStore));
        }

        ApplyFilter();

        if (_allGames.Count > 0)
        {
            GameItemViewModel? match = !string.IsNullOrWhiteSpace(initialSelectedGameId)
                ? _allGames.FirstOrDefault(g => string.Equals(g.GameId, initialSelectedGameId, StringComparison.OrdinalIgnoreCase))
                : null;
            SelectedGame = match ?? _allGames[0];
        }
        else
        {
            SelectedGame = null;
        }

        NotifyLibraryStateChanged();
    }

    private void AddExecutable()
    {
        string? picked = _dialogService.BrowseGameExecutableOrShortcut();
        if (!string.IsNullOrWhiteSpace(picked))
        {
            TryAddPath(picked);
        }
    }

    private void AddFolder()
    {
        string? picked = _dialogService.BrowseGameFolder();
        if (!string.IsNullOrWhiteSpace(picked))
        {
            TryAddPath(picked);
        }
    }

    private void TryAddPath(string rawPath)
    {
        GameDetectionResult detected = UnityGameDetector.Detect(rawPath);

        if (!detected.IsSuccess &&
            detected.ErrorCode == DetectionErrorCode.UnsupportedAuxiliaryExecutable &&
            !string.IsNullOrWhiteSpace(detected.SuggestedExecutablePath))
        {
            string fileName = Path.GetFileName(rawPath);
            bool acceptSuggested = _dialogService.ShowConfirm(
                title: _loc.Get("Dialog.SuggestExe.Title"),
                message: _loc.Format("Dialog.SuggestExe.Message", fileName),
                confirmText: _loc.Get("Dialog.SuggestExe.Confirm"),
                isDanger: false,
                detailItems: [detected.SuggestedExecutablePath]);

            if (!acceptSuggested)
            {
                return;
            }

            detected = UnityGameDetector.Detect(detected.SuggestedExecutablePath);
        }

        if (!detected.IsSuccess || detected.GameInfo is null)
        {
            _toastService.ShowError(_loc.Format("Toast.DetectFailed", detected.ErrorMessage ?? rawPath));
            return;
        }

        UnityGameInfo info = detected.GameInfo;
        (GameLibraryEntry savedEntry, bool wasAdded) = _libraryStore.Upsert(info);

        GameItemViewModel? existing = _allGames.FirstOrDefault(g =>
            string.Equals(g.GameId, savedEntry.GameId, StringComparison.OrdinalIgnoreCase));

        if (existing is not null)
        {
            existing.UpdateEntry(savedEntry);
            existing.RefreshDetection();
            SelectedGame = existing;
            ApplyFilter();
            NotifyLibraryStateChanged();
            _toastService.ShowInfo(_loc.Format("Toast.GameUpdated", existing.DisplayName));
            return;
        }

        var vm = new GameItemViewModel(savedEntry, _cacheStore);
        _allGames.Insert(0, vm);
        SelectedGame = vm;
        ApplyFilter();
        NotifyLibraryStateChanged();

        string archLabel = vm.ArchBadge;
        _toastService.ShowSuccess(wasAdded
            ? _loc.Format("Toast.GameAdded", vm.DisplayName, vm.UnityVersionBadge, archLabel)
            : _loc.Format("Toast.GameUpdated", vm.DisplayName));
    }

    private void RefreshAll(bool showToast)
    {
        foreach (GameItemViewModel item in _allGames)
        {
            item.RefreshDetection();
        }

        ApplyFilter();
        NotifyLibraryStateChanged();

        if (showToast)
        {
            _toastService.ShowInfo(_loc.Format("Toast.GamesRefreshed", _allGames.Count));
        }
    }

    private void RefreshSingleGame(GameItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        item.RefreshDetection();
        if (item.GameInfo is not null)
        {
            (GameLibraryEntry updated, _) = _libraryStore.Upsert(item.GameInfo);
            item.UpdateEntry(updated);
            _toastService.ShowInfo(_loc.Format("Toast.GameUpdated", item.DisplayName));
        }
        else
        {
            _toastService.ShowWarning(_loc.Format("Toast.MissingOnDisk", item.DisplayName));
        }

        NotifyLibraryStateChanged();
    }

    private void OpenGameFolder(GameItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        if (!Directory.Exists(item.GameDirectory))
        {
            _toastService.ShowWarning(_loc.Format("Toast.MissingOnDisk", item.DisplayName));
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = item.GameDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _toastService.ShowError(_loc.Format("Toast.OpenFolderFailed", ex.Message));
        }
    }

    private void QuickPatchGame(GameItemViewModel? item)
    {
        if (item is null || !item.CanQuickPatch)
        {
            return;
        }

        SelectedGame = item;
        _onOpenMatcherRequested?.Invoke(item);
    }

    private void OpenTexturesForGame(GameItemViewModel? item)
    {
        if (item is null || !item.CanScanFonts)
        {
            return;
        }

        SelectedGame = item;
        _onOpenTexturesRequested?.Invoke(item);
    }

    private void LaunchGame(GameItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        PatchUiCoordinator.LaunchGame(item, _toastService);
    }

    private void RemovePatch(GameItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        item.RefreshDetection();
        if (item.GameInfo is null)
        {
            _toastService.ShowWarning(_loc.Format("Toast.MissingOnDisk", item.DisplayName));
            NotifyLibraryStateChanged();
            return;
        }

        PatchRemovalPreview preview = PatchRemovalService.PreviewRemoval(item.GameInfo);
        bool hasProfile = File.Exists(_profileStore.GetProfilePath(item.GameId));
        bool hasCache = _cacheStore.GetStats(item.GameId).Exists || _textureCacheStore.TryLoadManifest(item.GameId) is not null;

        if (!preview.HasAnyTargets && !hasProfile && !hasCache)
        {
            _toastService.ShowInfo(_loc.Format("Toast.PatchRemovedAlreadyClean", item.DisplayName));
            NotifyLibraryStateChanged();
            return;
        }

        var detailLines = new List<string>();
        foreach (string proxy in preview.TargetProxyDlls)
        {
            detailLines.Add($"• {Path.GetFileName(proxy)}");
        }

        if (!string.IsNullOrEmpty(preview.TargetAfuDirectory))
        {
            detailLines.Add($"• {ContractConstants.GameSubdirName}/");
        }

        if (hasProfile)
        {
            detailLines.Add($"• profiles/{item.GameId}.json");
        }

        if (hasCache)
        {
            detailLines.Add($"• cache/{item.GameId}/");
        }

        string noticeText = preview.PreservedThirdPartyDlls.Count > 0
            ? _loc.Format("Dialog.RemovePatch.NoticePreserved", string.Join(", ", preview.PreservedThirdPartyDlls))
            : _loc.Get("Dialog.RemovePatch.NoticeAllSafe");

        bool confirmed = _dialogService.ShowConfirm(
            title: _loc.Get("Dialog.RemovePatch.Title"),
            message: _loc.Format("Dialog.RemovePatch.Message", item.DisplayName),
            confirmText: _loc.Get("Dialog.RemovePatch.Confirm"),
            isDanger: true,
            detailItems: detailLines,
            noticeText: noticeText);

        if (!confirmed)
        {
            return;
        }

        int deletedCount = 0;
        if (preview.HasAnyTargets)
        {
            PatchRemovalResult result = PatchRemovalService.RemovePatch(item.GameInfo);
            item.RefreshDetection();

            if (result.BlockedByRunningProcess)
            {
                NotifyLibraryStateChanged();
                _toastService.ShowWarning(_loc.Format("Toast.PatchRemoveBlockedRunning", item.DisplayName));
                return;
            }

            if (!result.Success)
            {
                NotifyLibraryStateChanged();
                _toastService.ShowError(_loc.Format("Toast.PatchRemoveFailed", result.ErrorMessage ?? "Unknown error"));
                return;
            }

            deletedCount += result.RemovedFiles.Count + result.RemovedDirectories.Count;
        }
        else
        {
            item.RefreshDetection();
        }

        bool deletedProfile = _profileStore.Delete(item.GameId);
        bool deletedCache = _cacheStore.DeleteGameCache(item.GameId);
        item.RefreshScanState();
        if (deletedProfile) deletedCount++;
        if (deletedCache) deletedCount++;

        if (deletedProfile || deletedCache)
        {
            _onGameToolDataCleared?.Invoke(item.GameId);
        }

        NotifyLibraryStateChanged();

        if (deletedCount == 0)
        {
            _toastService.ShowInfo(_loc.Format("Toast.PatchRemovedAlreadyClean", item.DisplayName));
            return;
        }

        _toastService.ShowSuccess(_loc.Format("Toast.PatchRemovedSuccess", item.DisplayName, deletedCount));
    }

    private void RemoveFromLibrary(GameItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        var detailLines = new List<string>();
        if (File.Exists(_profileStore.GetProfilePath(item.GameId)))
        {
            detailLines.Add($"• profiles/{item.GameId}.json");
        }

        if (_cacheStore.GetStats(item.GameId).Exists)
        {
            detailLines.Add($"• cache/{item.GameId}/");
        }

        bool confirmed = _dialogService.ShowConfirm(
            title: _loc.Get("Dialog.RemoveLibrary.Title"),
            message: _loc.Format("Dialog.RemoveLibrary.Message", item.DisplayName),
            confirmText: _loc.Get("Dialog.RemoveLibrary.Confirm"),
            isDanger: false,
            detailItems: detailLines.Count > 0 ? detailLines : null);

        if (!confirmed)
        {
            return;
        }

        bool deletedProfile = _profileStore.Delete(item.GameId);
        bool deletedCache = _cacheStore.DeleteGameCache(item.GameId);
        _libraryStore.Remove(item.GameId);
        _allGames.Remove(item);

        if (ReferenceEquals(SelectedGame, item))
        {
            SelectedGame = _allGames.FirstOrDefault();
        }

        ApplyFilter();
        NotifyLibraryStateChanged();
        if (deletedProfile || deletedCache)
        {
            _onGameToolDataCleared?.Invoke(item.GameId);
        }

        _toastService.ShowInfo(_loc.Format("Toast.GameRemovedFromLibrary", item.DisplayName));
    }

    private void ApplyFilter()
    {
        FilteredGames.Clear();
        foreach (GameItemViewModel item in _allGames)
        {
            if (item.MatchesFilter(SearchText))
            {
                FilteredGames.Add(item);
            }
        }

        OnPropertyChanged(nameof(HasAnyGames));
        OnPropertyChanged(nameof(ShowEmptyLibraryState));
        OnPropertyChanged(nameof(ShowNoSearchMatchState));
    }

    private void NotifyLibraryStateChanged()
    {
        OnPropertyChanged(nameof(HasAnyGames));
        OnPropertyChanged(nameof(ShowEmptyLibraryState));
        OnPropertyChanged(nameof(ShowNoSearchMatchState));
        OnPropertyChanged(nameof(LibrarySummaryText));
        _onLibraryCollectionChanged?.Invoke();
    }
}
