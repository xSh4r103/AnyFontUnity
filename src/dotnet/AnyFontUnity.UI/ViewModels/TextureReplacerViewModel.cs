using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using AnyFontUnity.Core.Contracts;
using AnyFontUnity.Core.Extraction;
using AnyFontUnity.Core.Management;
using AnyFontUnity.UI.Localization;
using AnyFontUnity.UI.Services;

namespace AnyFontUnity.UI.ViewModels;

public enum TextureCategoryFilter
{
    All = 0,
    UiAndSprites = 1,
    Atlases = 2,
    Standalone = 3,
    Assigned = 4,
    TextButtons = 5
}

public sealed class TextureTargetItemViewModel : ObservableObject
{
    private readonly LocalizationService _loc = LocalizationService.Instance;

    private string _replacementImagePath = string.Empty;
    private int _replacementWidth;
    private int _replacementHeight;
    private bool _isReplacementMissing;
    private bool _isReplacementInvalid;
    private bool _hasSizeMismatch;
    private bool _enabled = true;

    public TextureTargetItemViewModel(ExtractedTextureEntry entry)
    {
        Entry = entry ?? throw new ArgumentNullException(nameof(entry));
    }

    public ExtractedTextureEntry Entry { get; }

    public string DisplayName => Entry.Name;
    public string DimensionsText => $"{Entry.Width}×{Entry.Height}";

    public string KindBadgeText => Entry.Kind switch
    {
        ExtractedTextureKind.UnitySprite => _loc.Get("Textures.Kind.UnitySprite"),
        ExtractedTextureKind.NguiSprite => _loc.Get("Textures.Kind.NguiSprite"),
        _ => _loc.Get("Textures.Kind.Texture2D")
    };

    public string MetaSubtitle => Entry.Kind == ExtractedTextureKind.Texture2D
        ? (Entry.ChildSpriteCount >= 2
            ? $"{DimensionsText} · Atlas ({Entry.ChildSpriteCount}) · {Entry.TextureFormat}"
            : $"{DimensionsText} · {Entry.TextureFormat} · {Entry.SourceAssetFile}")
        : $"{DimensionsText} · {Entry.ParentTextureName} · {Entry.SourceAssetFile}";

    public string ReplacementImagePath
    {
        get => _replacementImagePath;
        set
        {
            if (SetProperty(ref _replacementImagePath, value ?? string.Empty))
            {
                ValidateReplacementFile();
                NotifyAssignmentChanged();
            }
        }
    }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (SetProperty(ref _enabled, value))
            {
                NotifyAssignmentChanged();
            }
        }
    }

    public int ReplacementWidth => _replacementWidth;
    public int ReplacementHeight => _replacementHeight;
    public bool IsReplacementMissing => _isReplacementMissing;
    public bool IsReplacementInvalid => _isReplacementInvalid;
    public bool HasSizeMismatch => _hasSizeMismatch;
    public bool IsReplacementValid => HasAssignment && !_isReplacementMissing && !_isReplacementInvalid;
    public bool HasAssignment => !string.IsNullOrWhiteSpace(ReplacementImagePath);
    public bool HasWarning => Enabled && IsReplacementValid && HasSizeMismatch;
    public bool HasError => Enabled && HasAssignment && (IsReplacementMissing || IsReplacementInvalid);

    public string AssignedSummaryText
    {
        get
        {
            if (!HasAssignment)
            {
                return _loc.Get("Textures.Status.Unassigned");
            }

            string fileName = Path.GetFileName(ReplacementImagePath);
            return IsReplacementValid
                ? $"→ {fileName} ({ReplacementWidth}×{ReplacementHeight})"
                : $"→ {fileName} (!)";
        }
    }

    public void ValidateReplacementFile()
    {
        _replacementWidth = 0;
        _replacementHeight = 0;
        _isReplacementMissing = false;
        _isReplacementInvalid = false;
        _hasSizeMismatch = false;

        if (!string.IsNullOrWhiteSpace(_replacementImagePath))
        {
            if (!File.Exists(_replacementImagePath))
            {
                _isReplacementMissing = true;
            }
            else if (!TextureAtlasCompositor.TryReadPngDimensions(_replacementImagePath, out int w, out int h))
            {
                _isReplacementInvalid = true;
            }
            else
            {
                _replacementWidth = w;
                _replacementHeight = h;
                _hasSizeMismatch = w != Entry.Width || h != Entry.Height;
            }
        }

        OnPropertyChanged(nameof(ReplacementWidth));
        OnPropertyChanged(nameof(ReplacementHeight));
        OnPropertyChanged(nameof(IsReplacementMissing));
        OnPropertyChanged(nameof(IsReplacementInvalid));
        OnPropertyChanged(nameof(HasSizeMismatch));
        OnPropertyChanged(nameof(IsReplacementValid));
        NotifyAssignmentChanged();
    }

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(KindBadgeText));
        OnPropertyChanged(nameof(MetaSubtitle));
        OnPropertyChanged(nameof(AssignedSummaryText));
    }

    private void NotifyAssignmentChanged()
    {
        OnPropertyChanged(nameof(HasAssignment));
        OnPropertyChanged(nameof(HasWarning));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(AssignedSummaryText));
    }
}

public sealed class TextureReplacerViewModel : ObservableObject
{
    private readonly TextureCacheStore _textureCacheStore;
    private readonly GameFontProfileStore _profileStore;
    private readonly AppSettings _settings;
    private readonly string _coreBinariesRoot;
    private readonly DialogService _dialogService;
    private readonly ToastService _toastService;
    private readonly LocalizationService _loc = LocalizationService.Instance;
    private readonly Func<IReadOnlyList<GameItemViewModel>> _getLibraryGames;
    private readonly Action<GameItemViewModel?> _selectGameCallback;
    private readonly Action _navigateLibraryCallback;
    private readonly Action<GameItemViewModel>? _onGamePatchStateChanged;
    private readonly Func<string, (DefaultFontProfileRule DefaultFont, List<FontMatchRule> Mappings)?>? _getUnsavedFontRules;

    private readonly List<TextureTargetItemViewModel> _allEntries = [];

    private readonly AsyncRelayCommand _scanTexturesCommand;
    private readonly RelayCommand _cancelScanCommand;
    private readonly RelayCommand _exportSelectedCommand;
    private readonly AsyncRelayCommand _exportFilteredBatchCommand;
    private readonly RelayCommand _importReplacementCommand;
    private readonly RelayCommand _reloadReplacementCommand;
    private readonly RelayCommand _clearReplacementCommand;
    private readonly RelayCommand _revealReplacementCommand;
    private readonly RelayCommand _resetTextureMappingsCommand;
    private readonly RelayCommand _saveProfileCommand;
    private readonly RelayCommand _applyPatchCommand;
    private readonly RelayCommand _launchGameCommand;
    private readonly RelayCommand _openGameLogsCommand;

    private bool _isSyncingGames;
    private bool _hasManifest;
    private bool _includeAddressables = true;
    private bool _isScanning;
    private string _scanProgressText = string.Empty;
    private GameItemViewModel? _activeGame;
    private TextureTargetItemViewModel? _selectedEntry;
    private string _searchText = string.Empty;
    private TextureCategoryFilter _categoryFilter = TextureCategoryFilter.UiAndSprites;
    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _previewCts;

    private BitmapSource? _originalPreviewBitmap;
    private bool _isLoadingOriginalPreview;
    private string _originalPreviewError = string.Empty;
    private BitmapSource? _replacementPreviewBitmap;

    public TextureReplacerViewModel(
        TextureCacheStore textureCacheStore,
        GameFontProfileStore profileStore,
        AppSettings settings,
        string coreBinariesRoot,
        DialogService dialogService,
        ToastService toastService,
        Func<IReadOnlyList<GameItemViewModel>> getLibraryGames,
        Action<GameItemViewModel?> selectGameCallback,
        Action navigateLibraryCallback,
        Action<GameItemViewModel>? onGamePatchStateChanged = null,
        Func<string, (DefaultFontProfileRule DefaultFont, List<FontMatchRule> Mappings)?>? getUnsavedFontRules = null)
    {
        _textureCacheStore = textureCacheStore ?? throw new ArgumentNullException(nameof(textureCacheStore));
        _profileStore = profileStore ?? throw new ArgumentNullException(nameof(profileStore));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _coreBinariesRoot = coreBinariesRoot ?? throw new ArgumentNullException(nameof(coreBinariesRoot));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));
        _getLibraryGames = getLibraryGames ?? throw new ArgumentNullException(nameof(getLibraryGames));
        _selectGameCallback = selectGameCallback ?? throw new ArgumentNullException(nameof(selectGameCallback));
        _navigateLibraryCallback = navigateLibraryCallback ?? throw new ArgumentNullException(nameof(navigateLibraryCallback));
        _onGamePatchStateChanged = onGamePatchStateChanged;
        _getUnsavedFontRules = getUnsavedFontRules;

        GoToLibraryCommand = new RelayCommand(_navigateLibraryCallback);
        _scanTexturesCommand = new AsyncRelayCommand(
            StartTextureScanAsync,
            () => ActiveGame is not null && !IsScanning,
            ex => _toastService.ShowError(_loc.Format("Toast.TextureScanFailed", ex.Message)));
        _cancelScanCommand = new RelayCommand(CancelTextureScan, () => IsScanning);
        _exportSelectedCommand = new RelayCommand(ExportSelectedPng, () => SelectedEntry is not null && ActiveGame?.GameInfo is not null && !IsScanning);
        _exportFilteredBatchCommand = new AsyncRelayCommand(
            ExportFilteredBatchAsync,
            () => FilteredEntries.Count > 0 && ActiveGame?.GameInfo is not null && !IsScanning,
            ex => _toastService.ShowError(_loc.Format("Toast.TextureExportFailed", ex.Message)));
        _importReplacementCommand = new RelayCommand(BrowseAndAssignPng, () => SelectedEntry is not null && !IsScanning);
        _reloadReplacementCommand = new RelayCommand(ReloadSelectedReplacementPng, () => SelectedEntry is { HasAssignment: true });
        _clearReplacementCommand = new RelayCommand(ClearSelectedAssignment, () => SelectedEntry is { HasAssignment: true });
        _revealReplacementCommand = new RelayCommand(OpenReplacementFolder, () => SelectedEntry is { HasAssignment: true });
        _resetTextureMappingsCommand = new RelayCommand(ResetAllTextureMappings, () => ShowWorkspace && _allEntries.Any(e => e.HasAssignment));
        _saveProfileCommand = new RelayCommand(SaveProfile, () => ShowWorkspace);
        _applyPatchCommand = new RelayCommand(ApplyPatch, () => ShowWorkspace && ActiveGame is { IsMissingOnDisk: false, GameInfo: not null } && !IsScanning);
        _launchGameCommand = new RelayCommand(LaunchActiveGame, () => CanLaunchActiveGame);
        _openGameLogsCommand = new RelayCommand(OpenGameLogs, () => CanOpenGameLogs);

        SetFilterCommand = new RelayCommand<string>(key =>
        {
            if (Enum.TryParse(key, ignoreCase: true, out TextureCategoryFilter parsed))
            {
                CategoryFilter = parsed;
            }
        });
    }

    public ObservableCollection<GameItemViewModel> AvailableGames { get; } = [];
    public ObservableCollection<TextureTargetItemViewModel> FilteredEntries { get; } = [];
    public event Action? FilterApplied;

    public ICommand GoToLibraryCommand { get; }
    public ICommand ScanTexturesCommand => _scanTexturesCommand;
    public ICommand CancelScanCommand => _cancelScanCommand;
    public ICommand ExportSelectedCommand => _exportSelectedCommand;
    public ICommand ExportFilteredBatchCommand => _exportFilteredBatchCommand;
    public ICommand ImportReplacementCommand => _importReplacementCommand;
    public ICommand ReloadReplacementCommand => _reloadReplacementCommand;
    public ICommand ClearReplacementCommand => _clearReplacementCommand;
    public ICommand RevealReplacementCommand => _revealReplacementCommand;
    public ICommand ResetTextureMappingsCommand => _resetTextureMappingsCommand;
    public ICommand SaveProfileCommand => _saveProfileCommand;
    public ICommand ApplyPatchCommand => _applyPatchCommand;
    public ICommand LaunchGameCommand => _launchGameCommand;
    public ICommand OpenGameLogsCommand => _openGameLogsCommand;
    public ICommand SetFilterCommand { get; }

    public GameItemViewModel? ActiveGame
    {
        get => _activeGame;
        set
        {
            if (SetProperty(ref _activeGame, value))
            {
                if (!_isSyncingGames)
                {
                    _selectGameCallback(value);
                }

                LoadManifestAndProfile();
                NotifyHeaderState();
            }
        }
    }

    public TextureTargetItemViewModel? SelectedEntry
    {
        get => _selectedEntry;
        set
        {
            if (SetProperty(ref _selectedEntry, value))
            {
                NotifySelectedEntryChanged();
                LoadOriginalPreview(value);
                RefreshReplacementPreview();
                RaiseCommandStates();
            }
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                ApplyFilter();
            }
        }
    }

    public TextureCategoryFilter CategoryFilter
    {
        get => _categoryFilter;
        set
        {
            if (SetProperty(ref _categoryFilter, value))
            {
                OnPropertyChanged(nameof(IsFilterAll));
                OnPropertyChanged(nameof(IsFilterUi));
                OnPropertyChanged(nameof(IsFilterTextButtons));
                OnPropertyChanged(nameof(IsFilterAtlases));
                OnPropertyChanged(nameof(IsFilterStandalone));
                OnPropertyChanged(nameof(IsFilterAssigned));
                ApplyFilter();
            }
        }
    }

    public bool IsFilterAll => CategoryFilter == TextureCategoryFilter.All;
    public bool IsFilterUi => CategoryFilter == TextureCategoryFilter.UiAndSprites;
    public bool IsFilterTextButtons => CategoryFilter == TextureCategoryFilter.TextButtons;
    public bool IsFilterAtlases => CategoryFilter == TextureCategoryFilter.Atlases;
    public bool IsFilterStandalone => CategoryFilter == TextureCategoryFilter.Standalone;
    public bool IsFilterAssigned => CategoryFilter == TextureCategoryFilter.Assigned;

    public bool IncludeAddressables
    {
        get => _includeAddressables;
        set => SetProperty(ref _includeAddressables, value);
    }

    public bool IsScanning
    {
        get => _isScanning;
        private set
        {
            if (SetProperty(ref _isScanning, value))
            {
                OnPropertyChanged(nameof(IsNotScanning));
                RaiseCommandStates();
            }
        }
    }

    public bool IsNotScanning => !IsScanning;

    public string ScanProgressText
    {
        get => _scanProgressText;
        private set => SetProperty(ref _scanProgressText, value);
    }

    public bool HasActiveGame => ActiveGame is not null;
    public bool ShowNoGamesState => AvailableGames.Count == 0;
    public bool ShowGameSelectorBar => AvailableGames.Count > 0;
    public bool ShowNotScannedState => HasActiveGame && !_hasManifest;
    public bool ShowWorkspace => HasActiveGame && _hasManifest;
    public bool CanLaunchActiveGame => ActiveGame is { CanLaunchGame: true };
    public bool CanOpenGameLogs => ActiveGame is not null &&
        (ActiveGame.IsPatched || Directory.Exists(Path.Combine(ActiveGame.GameDirectory, ContractConstants.GameSubdirName, ContractConstants.LogsSubdirName)));

    public string AssignedSummaryText
    {
        get
        {
            int total = _allEntries.Count;
            int assigned = _allEntries.Count(t => t.HasAssignment && t.Enabled);
            return _loc.Format("Textures.SummaryAssignedFormat", assigned, total);
        }
    }

    public string AllCountLabel => _loc.Format("Textures.Filter.AllFormat", _allEntries.Count);
    public string TextButtonsCountLabel => _loc.Format("Textures.Filter.TextButtonsFormat", _allEntries.Count(e => IsLikelyTextOrButton(e.Entry)));
    public string UiCountLabel => _loc.Format("Textures.Filter.UiFormat", _allEntries.Count(e => e.Entry.IsUiCandidate));
    public string AtlasesCountLabel => _loc.Format("Textures.Filter.AtlasesFormat", _allEntries.Count(e => e.Entry.Kind == ExtractedTextureKind.Texture2D && e.Entry.ChildSpriteCount >= 2));
    public string StandaloneCountLabel => _loc.Format("Textures.Filter.StandaloneFormat", _allEntries.Count(e => e.Entry.Kind == ExtractedTextureKind.Texture2D && e.Entry.ChildSpriteCount <= 1));
    public string AssignedCountLabel => _loc.Format("Textures.Filter.AssignedFormat", _allEntries.Count(e => e.HasAssignment));

    public BitmapSource? OriginalPreviewBitmap
    {
        get => _originalPreviewBitmap;
        private set
        {
            if (SetProperty(ref _originalPreviewBitmap, value))
            {
                OnPropertyChanged(nameof(ShowOriginalPreview));
                OnPropertyChanged(nameof(ShowOriginalEmpty));
            }
        }
    }

    public bool IsLoadingOriginalPreview
    {
        get => _isLoadingOriginalPreview;
        private set
        {
            if (SetProperty(ref _isLoadingOriginalPreview, value))
            {
                OnPropertyChanged(nameof(ShowOriginalPreview));
                OnPropertyChanged(nameof(ShowOriginalEmpty));
            }
        }
    }

    public string OriginalPreviewError
    {
        get => _originalPreviewError;
        private set
        {
            if (SetProperty(ref _originalPreviewError, value))
            {
                OnPropertyChanged(nameof(HasOriginalPreviewError));
                OnPropertyChanged(nameof(ShowOriginalEmpty));
            }
        }
    }

    public bool HasOriginalPreviewError => !string.IsNullOrEmpty(_originalPreviewError);
    public bool ShowOriginalPreview => !IsLoadingOriginalPreview && OriginalPreviewBitmap is not null;
    public bool ShowOriginalEmpty => !IsLoadingOriginalPreview && OriginalPreviewBitmap is null;

    public BitmapSource? ReplacementPreviewBitmap
    {
        get => _replacementPreviewBitmap;
        private set
        {
            if (SetProperty(ref _replacementPreviewBitmap, value))
            {
                OnPropertyChanged(nameof(ShowReplacementPreview));
                OnPropertyChanged(nameof(ShowReplacementEmpty));
            }
        }
    }

    public bool ShowReplacementPreview => ReplacementPreviewBitmap is not null;
    public bool ShowReplacementEmpty => ReplacementPreviewBitmap is null;

    public bool HasSelectedEntry => SelectedEntry is not null;
    public string SelectedEntryName => SelectedEntry?.DisplayName ?? string.Empty;
    public string SelectedEntryOrigBadge => SelectedEntry?.DimensionsText ?? string.Empty;
    public string SelectedEntryRepBadge => SelectedEntry is { IsReplacementValid: true }
        ? $"{SelectedEntry.ReplacementWidth}×{SelectedEntry.ReplacementHeight}"
        : (SelectedEntry is { HasAssignment: true } ? "!" : _loc.Get("Textures.Status.Unassigned"));

    public string SelectedEntryMetaText => SelectedEntry?.MetaSubtitle ?? string.Empty;

    public bool HasSelectedCropInfo => SelectedEntry is not null && SelectedEntry.Entry.Kind != ExtractedTextureKind.Texture2D;
    public string SelectedEntryCropText => SelectedEntry is not null && SelectedEntry.Entry.Kind != ExtractedTextureKind.Texture2D
        ? _loc.Format(
            "Textures.CropInfoFormat",
            SelectedEntry.Entry.ParentTextureName,
            SelectedEntry.Entry.CropX,
            SelectedEntry.Entry.CropY,
            SelectedEntry.Entry.CropWidth,
            SelectedEntry.Entry.CropHeight)
        : string.Empty;

    public bool SelectedRuleEnabled
    {
        get => SelectedEntry?.Enabled ?? true;
        set
        {
            if (SelectedEntry is not null && SelectedEntry.Enabled != value)
            {
                SelectedEntry.Enabled = value;
                OnPropertyChanged();
                NotifyStatusBanner();
                NotifyCounts();
            }
        }
    }

    public bool ShowStatusBanner => SelectedEntry is { HasAssignment: true };
    public bool IsStatusPass => SelectedEntry is { IsReplacementValid: true, HasSizeMismatch: false };
    public bool IsStatusWarning => SelectedEntry is { IsReplacementValid: true, HasSizeMismatch: true };
    public bool IsStatusError => SelectedEntry is { HasAssignment: true } s && !s.IsReplacementValid;

    public string StatusBadgeText => SelectedEntry is null || !SelectedEntry.HasAssignment
        ? string.Empty
        : IsStatusError
            ? _loc.Get("Textures.Status.ErrorBadge")
            : IsStatusWarning
                ? _loc.Get("Textures.Status.ResizeBadge")
                : _loc.Get("Textures.Status.MatchBadge");

    public string StatusTitleText => SelectedEntry is null || !SelectedEntry.HasAssignment
        ? string.Empty
        : IsStatusError
            ? _loc.Get("Textures.Status.ErrorTitle")
            : IsStatusWarning
                ? _loc.Get("Textures.Status.ResizeTitle")
                : _loc.Get("Textures.Status.MatchTitle");

    public string StatusDetailText
    {
        get
        {
            if (SelectedEntry is null || !SelectedEntry.HasAssignment)
            {
                return string.Empty;
            }

            if (SelectedEntry.IsReplacementMissing)
            {
                return _loc.Format("Textures.Status.MissingDetail", Path.GetFileName(SelectedEntry.ReplacementImagePath));
            }

            if (SelectedEntry.IsReplacementInvalid)
            {
                return _loc.Format("Textures.Status.InvalidDetail", Path.GetFileName(SelectedEntry.ReplacementImagePath));
            }

            if (SelectedEntry.HasSizeMismatch)
            {
                return _loc.Format(
                    "Textures.Status.ResizeDetailFormat",
                    SelectedEntry.ReplacementWidth,
                    SelectedEntry.ReplacementHeight,
                    SelectedEntry.Entry.Width,
                    SelectedEntry.Entry.Height);
            }

            return _loc.Format(
                "Textures.Status.MatchDetailFormat",
                SelectedEntry.ReplacementWidth,
                SelectedEntry.ReplacementHeight,
                Path.GetFileName(SelectedEntry.ReplacementImagePath));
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

        LoadManifestAndProfile();
        NotifyHeaderState();
    }

    public void ReloadCurrentGameTargets()
    {
        LoadManifestAndProfile();
        NotifyHeaderState();
    }

    public void ResetAfterFactoryCleanup()
    {
        _scanCts?.Cancel();
        _previewCts?.Cancel();
        _allEntries.Clear();
        FilteredEntries.Clear();
        _hasManifest = false;
        _selectedEntry = null;
        OriginalPreviewBitmap = null;
        ReplacementPreviewBitmap = null;
        SyncLibraryGames(null);
    }

    public void RefreshLocalization()
    {
        foreach (TextureTargetItemViewModel item in _allEntries)
        {
            item.RefreshLocalizedText();
        }

        NotifyCounts();
        NotifyHeaderState();
        NotifySelectedEntryChanged();
    }

    public void ImportDroppedImage(string pngPath)
    {
        if (string.IsNullOrWhiteSpace(pngPath) || !File.Exists(pngPath))
        {
            return;
        }

        if (SelectedEntry is null)
        {
            _toastService.ShowWarning(_loc.Get("Toast.TextureSelectFirst"));
            return;
        }

        AssignReplacementPng(SelectedEntry, pngPath);
    }

    private void LoadManifestAndProfile()
    {
        _previewCts?.Cancel();
        string? prevId = SelectedEntry?.Entry.Id;
        _allEntries.Clear();

        if (ActiveGame is null)
        {
            _hasManifest = false;
            _selectedEntry = null;
            ApplyFilter();
            NotifyCounts();
            NotifyHeaderState();
            NotifySelectedEntryChanged();
            OriginalPreviewBitmap = null;
            ReplacementPreviewBitmap = null;
            return;
        }

        TextureCacheManifest? manifest = _textureCacheStore.TryLoadManifest(ActiveGame.GameId);
        _hasManifest = manifest is not null;
        if (manifest is not null)
        {
            foreach (ExtractedTextureEntry entry in manifest.Textures)
            {
                _allEntries.Add(new TextureTargetItemViewModel(entry));
            }
        }

        GameFontProfile? profile = _profileStore.Load(ActiveGame.GameId);
        if (profile?.TextureMappings is { Count: > 0 })
        {
            foreach (TextureMatchRule rule in profile.TextureMappings)
            {
                TextureTargetItemViewModel? target = _allEntries.FirstOrDefault(e =>
                    (!string.IsNullOrEmpty(rule.EntryId) && string.Equals(e.Entry.Id, rule.EntryId, StringComparison.OrdinalIgnoreCase)) ||
                    (e.Entry.Kind == rule.Kind &&
                     string.Equals(e.Entry.Name, rule.Name, StringComparison.OrdinalIgnoreCase) &&
                     string.Equals(e.Entry.ParentTextureName, rule.ParentTextureName, StringComparison.OrdinalIgnoreCase) &&
                     e.Entry.CropX == rule.CropX && e.Entry.CropY == rule.CropY));

                if (target is not null)
                {
                    target.Enabled = rule.Enabled;
                    target.ReplacementImagePath = rule.ReplacementImagePath;
                }
            }
        }

        if (CategoryFilter == TextureCategoryFilter.UiAndSprites &&
            _allEntries.Count > 0 &&
            !_allEntries.Any(e => e.Entry.IsUiCandidate))
        {
            CategoryFilter = TextureCategoryFilter.All;
        }

        ApplyFilter();

        TextureTargetItemViewModel? restored = !string.IsNullOrEmpty(prevId)
            ? FilteredEntries.FirstOrDefault(e => string.Equals(e.Entry.Id, prevId, StringComparison.OrdinalIgnoreCase))
            : null;
        SelectedEntry = restored ?? FilteredEntries.FirstOrDefault();

        NotifyCounts();
        NotifyHeaderState();
        RaiseCommandStates();
    }

    private void ApplyFilter()
    {
        FilteredEntries.Clear();
        string q = SearchText.Trim();

        foreach (TextureTargetItemViewModel item in _allEntries)
        {
            bool catOk = CategoryFilter switch
            {
                TextureCategoryFilter.TextButtons => IsLikelyTextOrButton(item.Entry),
                TextureCategoryFilter.UiAndSprites => item.Entry.IsUiCandidate,
                TextureCategoryFilter.Atlases => item.Entry.Kind == ExtractedTextureKind.Texture2D && item.Entry.ChildSpriteCount >= 2,
                TextureCategoryFilter.Standalone => item.Entry.Kind == ExtractedTextureKind.Texture2D && item.Entry.ChildSpriteCount <= 1,
                TextureCategoryFilter.Assigned => item.HasAssignment,
                _ => true
            };

            if (!catOk)
            {
                continue;
            }

            if (!string.IsNullOrEmpty(q) && !TextureSearchMatcher.Matches(item.Entry, q))
            {
                continue;
            }

            FilteredEntries.Add(item);
        }

        OnPropertyChanged(nameof(SelectedEntry));
        RaiseCommandStates();
        FilterApplied?.Invoke();
    }

    private async Task StartTextureScanAsync()
    {
        if (ActiveGame?.GameInfo is null || IsScanning)
        {
            return;
        }

        GameItemViewModel targetGame = ActiveGame;
        var gameInfo = targetGame.GameInfo;
        var options = new TextureScanOptions(_textureCacheStore.CacheRootDirectory, IncludeAddressables);

        _scanCts?.Cancel();
        _scanCts = new CancellationTokenSource();
        CancellationToken ct = _scanCts.Token;

        IsScanning = true;
        ScanProgressText = _loc.Format("Textures.ScanningFormat", 0, 1);

        var progress = new Progress<TextureScanProgress>(p =>
        {
            ScanProgressText = _loc.Format("Textures.ScanningFormat", p.CompletedUnits, Math.Max(1, p.TotalUnits));
        });

        try
        {
            TextureCacheManifest manifest = await Task.Run(
                () => StaticTextureExtractor.ScanToCache(gameInfo, options, progress, ct),
                ct);

            if (ReferenceEquals(ActiveGame, targetGame))
            {
                LoadManifestAndProfile();
            }

            double secs = manifest.ElapsedMilliseconds / 1000.0;
            _toastService.ShowSuccess(_loc.Format(
                "Toast.TextureScanSuccess",
                targetGame.DisplayName,
                manifest.Textures.Count,
                secs));
        }
        catch (OperationCanceledException)
        {
            _toastService.ShowInfo(_loc.Get("Toast.ScanCancelled"));
        }
        catch (Exception ex)
        {
            _toastService.ShowError(_loc.Format("Toast.TextureScanFailed", ex.Message));
        }
        finally
        {
            IsScanning = false;
            ScanProgressText = string.Empty;
        }
    }

    private void CancelTextureScan()
    {
        _scanCts?.Cancel();
    }

    private void LoadOriginalPreview(TextureTargetItemViewModel? item)
    {
        AsyncTaskHelper.RunSafe(() => LoadOriginalPreviewTaskAsync(item));
    }

    private async Task LoadOriginalPreviewTaskAsync(TextureTargetItemViewModel? item)
    {
        _previewCts?.Cancel();
        OriginalPreviewBitmap = null;
        OriginalPreviewError = string.Empty;

        if (item is null || ActiveGame?.GameInfo is null)
        {
            IsLoadingOriginalPreview = false;
            return;
        }

        var gameInfo = ActiveGame.GameInfo;
        var entry = item.Entry;
        var cts = new CancellationTokenSource();
        _previewCts = cts;
        IsLoadingOriginalPreview = true;

        try
        {
            (BitmapSource? bmp, string? err) = await Task.Run(() =>
            {
                cts.Token.ThrowIfCancellationRequested();
                string? cachedPath = _textureCacheStore.GetOrExtractPreviewPngPath(gameInfo, entry, out string? extractErr);
                if (cachedPath is null)
                {
                    return ((BitmapSource?)null, extractErr ?? "Preview unavailable");
                }

                cts.Token.ThrowIfCancellationRequested();
                return (LoadBitmapUnlocked(cachedPath), (string?)null);
            }, cts.Token);

            if (!cts.IsCancellationRequested && ReferenceEquals(SelectedEntry, item))
            {
                OriginalPreviewBitmap = bmp;
                OriginalPreviewError = err ?? string.Empty;
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer selection.
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested && ReferenceEquals(SelectedEntry, item))
            {
                OriginalPreviewError = ex.Message;
            }
        }
        finally
        {
            if (ReferenceEquals(_previewCts, cts))
            {
                IsLoadingOriginalPreview = false;
            }
        }
    }

    private void RefreshReplacementPreview()
    {
        ReplacementPreviewBitmap = null;
        if (SelectedEntry is null || !SelectedEntry.IsReplacementValid)
        {
            return;
        }

        try
        {
            ReplacementPreviewBitmap = LoadBitmapUnlocked(SelectedEntry.ReplacementImagePath);
        }
        catch
        {
            ReplacementPreviewBitmap = null;
        }
    }

    private void ExportSelectedPng()
    {
        if (SelectedEntry is null || ActiveGame?.GameInfo is null)
        {
            return;
        }

        string safeName = FontFileHelper.SanitizeFolderSegment(SelectedEntry.Entry.Name) + ".png";
        string? outPath = _dialogService.SavePngFile(safeName);
        if (string.IsNullOrWhiteSpace(outPath))
        {
            return;
        }

        try
        {
            byte[]? pngBytes = StaticTextureExtractor.ExtractEntryPngBytes(ActiveGame.GameInfo, SelectedEntry.Entry, out string? err);
            if (pngBytes is null)
            {
                _toastService.ShowError(_loc.Format("Toast.TextureExportFailed", err ?? "Unknown error"));
                return;
            }

            File.WriteAllBytes(outPath, pngBytes);
            _toastService.ShowSuccess(_loc.Format("Toast.TextureExported", Path.GetFileName(outPath)));
        }
        catch (Exception ex)
        {
            _toastService.ShowError(_loc.Format("Toast.TextureExportFailed", ex.Message));
        }
    }

    private async Task ExportFilteredBatchAsync()
    {
        if (ActiveGame?.GameInfo is null || FilteredEntries.Count == 0 || IsScanning)
        {
            return;
        }

        List<ExtractedTextureEntry> targets = FilteredEntries.Select(f => f.Entry).ToList();
        if (targets.Count > 100)
        {
            bool confirmed = _dialogService.ShowConfirm(
                title: _loc.Get("Textures.ConfirmBatchExportTitle"),
                message: _loc.Format("Textures.ConfirmBatchExportMessage", targets.Count),
                confirmText: _loc.Get("Textures.ConfirmBatchExportButton"));
            if (!confirmed)
            {
                return;
            }
        }

        string? outFolder = _dialogService.BrowseExportFolder();
        if (string.IsNullOrWhiteSpace(outFolder))
        {
            return;
        }

        var gameInfo = ActiveGame.GameInfo;
        IsScanning = true;
        try
        {
            IReadOnlyList<string> written = await Task.Run(() =>
                StaticTextureExtractor.ExportEntriesToDirectory(gameInfo, targets, outFolder));
            _toastService.ShowSuccess(_loc.Format("Toast.TextureBatchExported", written.Count, outFolder));
        }
        catch (Exception ex)
        {
            _toastService.ShowError(_loc.Format("Toast.TextureExportFailed", ex.Message));
        }
        finally
        {
            IsScanning = false;
        }
    }

    private void BrowseAndAssignPng()
    {
        if (SelectedEntry is null)
        {
            return;
        }

        string? file = _dialogService.BrowsePngFile();
        if (!string.IsNullOrWhiteSpace(file))
        {
            AssignReplacementPng(SelectedEntry, file);
        }
    }

    private void AssignReplacementPng(TextureTargetItemViewModel target, string pngPath)
    {
        if (!TextureAtlasCompositor.TryReadPngDimensions(pngPath, out _, out _))
        {
            _toastService.ShowError(_loc.Format("Toast.TextureInvalidPng", Path.GetFileName(pngPath)));
            return;
        }

        target.ReplacementImagePath = Path.GetFullPath(pngPath);
        target.Enabled = true;
        RefreshReplacementPreview();
        NotifySelectedEntryChanged();
        NotifyCounts();
        RaiseCommandStates();
        _toastService.ShowSuccess(_loc.Format("Toast.TextureImported", Path.GetFileName(pngPath), target.DisplayName));
    }

    private void ReloadSelectedReplacementPng()
    {
        if (SelectedEntry is null || !SelectedEntry.HasAssignment)
        {
            return;
        }

        SelectedEntry.ValidateReplacementFile();
        RefreshReplacementPreview();
        NotifySelectedEntryChanged();
        NotifyCounts();
        RaiseCommandStates();
        _toastService.ShowInfo(_loc.Format("Toast.TextureReloaded", Path.GetFileName(SelectedEntry.ReplacementImagePath)));
    }

    private void ClearSelectedAssignment()
    {
        if (SelectedEntry is null)
        {
            return;
        }

        SelectedEntry.ReplacementImagePath = string.Empty;
        ReplacementPreviewBitmap = null;
        NotifySelectedEntryChanged();
        NotifyCounts();
        RaiseCommandStates();
    }

    private void OpenReplacementFolder()
    {
        if (SelectedEntry is null || !SelectedEntry.HasAssignment)
        {
            return;
        }

        try
        {
            string? dir = Path.GetDirectoryName(SelectedEntry.ReplacementImagePath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = File.Exists(SelectedEntry.ReplacementImagePath)
                        ? $"/select,\"{SelectedEntry.ReplacementImagePath}\""
                        : $"\"{dir}\"",
                    UseShellExecute = true
                });
            }
        }
        catch (Exception ex)
        {
            _toastService.ShowError(_loc.Format("Toast.OpenFolderFailed", ex.Message));
        }
    }

    private void ResetAllTextureMappings()
    {
        if (ActiveGame is null)
        {
            return;
        }

        bool confirmed = _dialogService.ShowConfirm(
            title: _loc.Get("Textures.ConfirmResetTitle"),
            message: _loc.Format("Textures.ConfirmResetMessage", ActiveGame.DisplayName),
            confirmText: _loc.Get("Textures.ConfirmResetButton"),
            isDanger: true);

        if (!confirmed)
        {
            return;
        }

        foreach (TextureTargetItemViewModel item in _allEntries)
        {
            item.ReplacementImagePath = string.Empty;
            item.Enabled = true;
        }

        GameFontProfile? existing = _profileStore.Load(ActiveGame.GameId);
        if (existing is not null)
        {
            bool hasFonts = (existing.DefaultFont.Enabled && !string.IsNullOrWhiteSpace(existing.DefaultFont.FontPath)) ||
                            existing.Mappings.Count > 0;
            if (hasFonts)
            {
                existing.TextureMappings.Clear();
                _profileStore.Save(existing);
            }
            else
            {
                _profileStore.Delete(ActiveGame.GameId);
            }
        }

        ReplacementPreviewBitmap = null;
        NotifySelectedEntryChanged();
        NotifyCounts();
        RaiseCommandStates();
        _toastService.ShowInfo(_loc.Format("Toast.TextureReset", ActiveGame.DisplayName));
    }

    public List<TextureMatchRule>? TryCaptureCurrentTextureRules(string gameId)
    {
        if (ActiveGame is null ||
            !string.Equals(ActiveGame.GameId, gameId, StringComparison.OrdinalIgnoreCase) ||
            !_hasManifest)
        {
            return null;
        }

        return CollectAssignedTextureRules();
    }

    private List<TextureMatchRule> CollectAssignedTextureRules() =>
        _allEntries
            .Where(e => e.HasAssignment)
            .Select(e => new TextureMatchRule
            {
                EntryId = e.Entry.Id,
                Kind = e.Entry.Kind,
                Name = e.Entry.Name,
                ParentTextureName = e.Entry.ParentTextureName,
                TextureSourceAssetFile = e.Entry.TextureSourceAssetFile,
                TexturePathId = e.Entry.TexturePathId,
                TextureWidth = e.Entry.TextureWidth,
                TextureHeight = e.Entry.TextureHeight,
                Width = e.Entry.Width,
                Height = e.Entry.Height,
                CropX = e.Entry.CropX,
                CropY = e.Entry.CropY,
                CropWidth = e.Entry.CropWidth,
                CropHeight = e.Entry.CropHeight,
                PadLeft = e.Entry.PadLeft,
                PadRight = e.Entry.PadRight,
                PadTop = e.Entry.PadTop,
                PadBottom = e.Entry.PadBottom,
                ReplacementImagePath = e.ReplacementImagePath,
                Enabled = e.Enabled
            })
            .ToList();

    private GameFontProfile BuildCurrentProfile(GameItemViewModel gameVm)
    {
        GameFontProfile? existing = _profileStore.Load(gameVm.GameId);
        (DefaultFontProfileRule DefaultFont, List<FontMatchRule> Mappings)? unsavedFonts = _getUnsavedFontRules?.Invoke(gameVm.GameId);
        bool hasUnsavedFonts = unsavedFonts is { } uf &&
            ((uf.DefaultFont.Enabled && !string.IsNullOrWhiteSpace(uf.DefaultFont.FontPath)) || uf.Mappings.Count > 0);

        DefaultFontProfileRule defaultFont = hasUnsavedFonts
            ? unsavedFonts!.Value.DefaultFont
            : (existing?.DefaultFont ?? new DefaultFontProfileRule { Enabled = false });
        List<FontMatchRule> fontMappings = hasUnsavedFonts
            ? unsavedFonts!.Value.Mappings
            : (existing?.Mappings ?? []);

        return new GameFontProfile
        {
            SchemaVersion = 1,
            GameId = gameVm.GameId,
            DisplayName = gameVm.DisplayName,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
            DefaultFont = defaultFont,
            Mappings = fontMappings,
            TextureMappings = CollectAssignedTextureRules()
        };
    }

    private void SaveProfile()
    {
        if (ActiveGame is null)
        {
            return;
        }

        GameFontProfile profile = BuildCurrentProfile(ActiveGame);
        _profileStore.Save(profile);
        _toastService.ShowSuccess(_loc.Format("Toast.ProfileSaved", ActiveGame.DisplayName));
    }

    private void ApplyPatch()
    {
        if (ActiveGame is null)
        {
            return;
        }

        GameFontProfile profile = BuildCurrentProfile(ActiveGame);
        _profileStore.Save(profile);

        bool deployed = PatchUiCoordinator.DeployWithConfirmation(
            ActiveGame,
            profile,
            _settings,
            _coreBinariesRoot,
            _dialogService,
            _toastService);

        if (deployed)
        {
            _onGamePatchStateChanged?.Invoke(ActiveGame);
        }

        NotifyHeaderState();
    }

    private void LaunchActiveGame()
    {
        if (ActiveGame is not null)
        {
            PatchUiCoordinator.LaunchGame(ActiveGame, _toastService);
        }
    }

    private void OpenGameLogs()
    {
        if (ActiveGame is null)
        {
            return;
        }

        string logsDir = Path.Combine(ActiveGame.GameDirectory, ContractConstants.GameSubdirName, ContractConstants.LogsSubdirName);
        string afuDir = Path.Combine(ActiveGame.GameDirectory, ContractConstants.GameSubdirName);
        string? targetDir = Directory.Exists(logsDir) ? logsDir : (Directory.Exists(afuDir) ? afuDir : null);

        if (string.IsNullOrEmpty(targetDir))
        {
            _toastService.ShowInfo(_loc.Get("Toast.LogsNotFound"));
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = targetDir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _toastService.ShowError(_loc.Format("Toast.OpenFolderFailed", ex.Message));
        }
    }

    private static BitmapSource LoadBitmapUnlocked(string filePath)
    {
        byte[] bytes = File.ReadAllBytes(filePath);
        using var ms = new MemoryStream(bytes, writable: false);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = ms;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private void NotifyHeaderState()
    {
        OnPropertyChanged(nameof(HasActiveGame));
        OnPropertyChanged(nameof(ShowNoGamesState));
        OnPropertyChanged(nameof(ShowGameSelectorBar));
        OnPropertyChanged(nameof(ShowNotScannedState));
        OnPropertyChanged(nameof(ShowWorkspace));
        OnPropertyChanged(nameof(CanLaunchActiveGame));
        OnPropertyChanged(nameof(CanOpenGameLogs));
        OnPropertyChanged(nameof(AssignedSummaryText));
        RaiseCommandStates();
    }

    private void NotifyCounts()
    {
        OnPropertyChanged(nameof(AssignedSummaryText));
        OnPropertyChanged(nameof(AllCountLabel));
        OnPropertyChanged(nameof(TextButtonsCountLabel));
        OnPropertyChanged(nameof(UiCountLabel));
        OnPropertyChanged(nameof(AtlasesCountLabel));
        OnPropertyChanged(nameof(StandaloneCountLabel));
        OnPropertyChanged(nameof(AssignedCountLabel));
    }

    private static readonly string[] s_textButtonSubstrings =
    [
        "button", "btn", "label", "title", "setting", "option", "gameplay", "graphic",
        "audio", "control", "selected", "unselected", "highlight", "hover", "pressed",
        "resume", "continue", "newgame", "new_game", "loadgame", "load_game", "savegame",
        "save_game", "quit", "exit", "credit", "tutorial", "chapter", "episode", "difficult",
        "language", "locale", "english", "japanese", "russian", "vietnamese", "chinese",
        "korean", "confirm", "cancel", "accept", "decline", "apply", "reset", "default",
        "gallery", "glossary", "encyclopedia", "journal", "inventory", "equipment", "status",
        "skill", "talent", "party", "quest", "system", "config", "sound", "music", "voice",
        "volume", "fullscreen", "windowed", "resolution", "vsync", "quality", "subtitle",
        "caption", "dialog", "dialogue", "popup", "header", "banner", "logo", "text",
        "word", "hint", "prompt", "press_any", "start", "retry", "replay", "gameover",
        "victory", "defeat", "pause", "paused", "complete", "locked", "unlocked", "upgrade",
        "shop", "store", "equip", "discard", "backlog", "history", "warning", "notice"
    ];

    private static readonly HashSet<string> s_textButtonTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "new", "load", "save", "ok", "yes", "no", "tab", "play", "exit", "back",
        "next", "prev", "skip", "auto", "hud", "bgm", "sfx", "eng", "rus", "jpn",
        "vie", "kor", "chs", "cht", "txt", "msg", "on", "off"
    };

    private static readonly string[] s_artExclusionTokens =
    [
        "background", "wallpaper", "cutscene", "portrait", "face", "bust", "hair",
        "body", "lightmap", "skybox", "reflection", "tileset", "particle", "vfx",
        "shadow", "gradient", "arrow", "slider", "scrollbar", "checkbox"
    ];

    private static readonly string[] s_uiParentHints =
    [
        "ui", "menu", "title", "setting", "option", "button", "btn", "hud",
        "dialog", "main", "screen", "lang", "text", "battleui", "worldmap"
    ];

    private static bool IsLikelyTextOrButton(ExtractedTextureEntry entry)
    {
        if (entry.Width < 16 || entry.Height < 12)
        {
            return false;
        }

        string name = entry.Name ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        string lowerName = name.ToLowerInvariant();
        bool excludedArt = false;
        foreach (string excl in s_artExclusionTokens)
        {
            if (lowerName.Contains(excl, StringComparison.Ordinal))
            {
                excludedArt = true;
                break;
            }
        }

        bool keywordMatch = false;
        foreach (string sub in s_textButtonSubstrings)
        {
            if (lowerName.Contains(sub, StringComparison.Ordinal))
            {
                keywordMatch = true;
                break;
            }
        }

        if (!keywordMatch)
        {
            string[] tokens = lowerName.Split(['_', '-', '.', ' ', '/', '\\', '(', ')'], StringSplitOptions.RemoveEmptyEntries);
            foreach (string tok in tokens)
            {
                if (s_textButtonTokens.Contains(tok))
                {
                    keywordMatch = true;
                    break;
                }
            }
        }

        if (keywordMatch)
        {
            if (excludedArt)
            {
                return false;
            }

            if (entry.Kind == ExtractedTextureKind.Texture2D && entry.ChildSpriteCount <= 1 && entry.Width >= 1024 && entry.Height >= 768)
            {
                return lowerName.Contains("logo", StringComparison.Ordinal) ||
                       lowerName.Contains("title", StringComparison.Ordinal) ||
                       lowerName.Contains("menu", StringComparison.Ordinal) ||
                       lowerName.Contains("text", StringComparison.Ordinal);
            }

            return true;
        }

        if (entry.Kind != ExtractedTextureKind.Texture2D && !excludedArt &&
            entry.Width is >= 32 and <= 1024 &&
            entry.Height is >= 14 and <= 420)
        {
            string lowerParent = (entry.ParentTextureName ?? string.Empty).ToLowerInvariant();
            foreach (string hint in s_uiParentHints)
            {
                if (lowerParent.Contains(hint, StringComparison.Ordinal))
                {
                    return !lowerName.Contains("icon", StringComparison.Ordinal) &&
                           !lowerName.Contains("bg", StringComparison.Ordinal) &&
                           !lowerName.Contains("frame", StringComparison.Ordinal) &&
                           !lowerName.Contains("border", StringComparison.Ordinal);
                }
            }
        }

        return false;
    }

    private void NotifySelectedEntryChanged()
    {
        OnPropertyChanged(nameof(HasSelectedEntry));
        OnPropertyChanged(nameof(SelectedEntryName));
        OnPropertyChanged(nameof(SelectedEntryOrigBadge));
        OnPropertyChanged(nameof(SelectedEntryRepBadge));
        OnPropertyChanged(nameof(SelectedEntryMetaText));
        OnPropertyChanged(nameof(HasSelectedCropInfo));
        OnPropertyChanged(nameof(SelectedEntryCropText));
        OnPropertyChanged(nameof(SelectedRuleEnabled));
        NotifyStatusBanner();
    }

    private void NotifyStatusBanner()
    {
        OnPropertyChanged(nameof(ShowStatusBanner));
        OnPropertyChanged(nameof(IsStatusPass));
        OnPropertyChanged(nameof(IsStatusWarning));
        OnPropertyChanged(nameof(IsStatusError));
        OnPropertyChanged(nameof(StatusBadgeText));
        OnPropertyChanged(nameof(StatusTitleText));
        OnPropertyChanged(nameof(StatusDetailText));
    }

    private void RaiseCommandStates()
    {
        _scanTexturesCommand.RaiseCanExecuteChanged();
        _cancelScanCommand.RaiseCanExecuteChanged();
        _exportSelectedCommand.RaiseCanExecuteChanged();
        _exportFilteredBatchCommand.RaiseCanExecuteChanged();
        _importReplacementCommand.RaiseCanExecuteChanged();
        _reloadReplacementCommand.RaiseCanExecuteChanged();
        _clearReplacementCommand.RaiseCanExecuteChanged();
        _revealReplacementCommand.RaiseCanExecuteChanged();
        _resetTextureMappingsCommand.RaiseCanExecuteChanged();
        _saveProfileCommand.RaiseCanExecuteChanged();
        _applyPatchCommand.RaiseCanExecuteChanged();
        _launchGameCommand.RaiseCanExecuteChanged();
        _openGameLogsCommand.RaiseCanExecuteChanged();
    }
}
