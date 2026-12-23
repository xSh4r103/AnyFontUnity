using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AnyFontUnity.Core.Contracts;
using AnyFontUnity.Core.Extraction;
using AnyFontUnity.Core.Fonts;
using AnyFontUnity.Core.Management;
using AnyFontUnity.Core.Probing;
using AnyFontUnity.UI.Localization;
using AnyFontUnity.UI.Services;
using AnyFontUnity.UI.Views;

namespace AnyFontUnity.UI.ViewModels;

public enum LibrarySourceFilter
{
    All = 0,
    Portable = 1,
    Custom = 2,
    Windows = 3
}

public sealed class MatcherTargetFontItem : ObservableObject
{
    private readonly LocalizationService _loc = LocalizationService.Instance;

    private string _assignedFontPath = string.Empty;
    private string _assignedFontDisplayName = string.Empty;
    private double _scale = 1.0;
    private double _lineHeightScale = 1.0;
    private bool _reverseFallback = true;
    private bool _cloneMaterialProperties = true;
    private bool _enabled = true;
    private FontCompatibilityLevel? _compatibilityLevel;
    private string? _compatibilitySummary;

    public MatcherTargetFontItem(
        bool isDefaultFont,
        string originalName,
        string normalizedName,
        FontEntryViewModel? sourceEntry)
    {
        IsDefaultFont = isDefaultFont;
        OriginalName = originalName;
        NormalizedName = normalizedName;
        SourceEntry = sourceEntry;
    }

    public bool IsDefaultFont { get; }
    public string OriginalName { get; }
    public string NormalizedName { get; }
    public FontEntryViewModel? SourceEntry { get; }

    public string DisplayName => IsDefaultFont
        ? _loc.Get("Matcher.DefaultFontTitle")
        : (SourceEntry?.DisplayName ?? OriginalName);

    public string KindSubtitle => IsDefaultFont
        ? _loc.Get("Matcher.DefaultFontSubtitle")
        : $"{SourceEntry?.KindBadgeText ?? "Font"}  ·  {SourceEntry?.Entry.SourceAssetFile}";

    public string AssignedFontPath
    {
        get => _assignedFontPath;
        set
        {
            if (SetProperty(ref _assignedFontPath, value ?? string.Empty))
            {
                if (string.IsNullOrWhiteSpace(_assignedFontPath))
                {
                    CompatibilityLevel = null;
                    CompatibilitySummary = null;
                }

                OnPropertyChanged(nameof(HasAssignment));
                OnPropertyChanged(nameof(HasCompatibilityWarning));
                OnPropertyChanged(nameof(HasCompatibilityError));
                OnPropertyChanged(nameof(AssignedSummaryText));
                OnPropertyChanged(nameof(StatusBadgeText));
            }
        }
    }

    public string AssignedFontDisplayName
    {
        get => _assignedFontDisplayName;
        set
        {
            if (SetProperty(ref _assignedFontDisplayName, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(AssignedSummaryText));
            }
        }
    }

    public double Scale
    {
        get => _scale;
        set => SetProperty(ref _scale, Math.Clamp(Math.Round(value, 2), 0.50, 2.00));
    }

    public double LineHeightScale
    {
        get => _lineHeightScale;
        set => SetProperty(ref _lineHeightScale, Math.Clamp(Math.Round(value, 2), 0.70, 1.60));
    }

    public bool ReverseFallback
    {
        get => _reverseFallback;
        set => SetProperty(ref _reverseFallback, value);
    }

    public bool CloneMaterialProperties
    {
        get => _cloneMaterialProperties;
        set => SetProperty(ref _cloneMaterialProperties, value);
    }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (SetProperty(ref _enabled, value))
            {
                OnPropertyChanged(nameof(HasCompatibilityWarning));
                OnPropertyChanged(nameof(HasCompatibilityError));
                OnPropertyChanged(nameof(StatusBadgeText));
            }
        }
    }

    public bool HasAssignment => !string.IsNullOrWhiteSpace(AssignedFontPath);

    public FontCompatibilityLevel? CompatibilityLevel
    {
        get => _compatibilityLevel;
        set
        {
            if (SetProperty(ref _compatibilityLevel, value))
            {
                OnPropertyChanged(nameof(HasCompatibilityWarning));
                OnPropertyChanged(nameof(HasCompatibilityError));
            }
        }
    }

    public string? CompatibilitySummary
    {
        get => _compatibilitySummary;
        set => SetProperty(ref _compatibilitySummary, value);
    }

    public bool HasCompatibilityWarning => Enabled && HasAssignment && CompatibilityLevel == FontCompatibilityLevel.Warning;
    public bool HasCompatibilityError => Enabled && HasAssignment && CompatibilityLevel == FontCompatibilityLevel.Incompatible;

    public string AssignedSummaryText => HasAssignment
        ? $"→ {(string.IsNullOrWhiteSpace(AssignedFontDisplayName) ? Path.GetFileName(AssignedFontPath) : AssignedFontDisplayName)} ({Scale:0.00}x)"
        : _loc.Get("Matcher.Status.Unassigned");

    public string StatusBadgeText => !Enabled
        ? _loc.Get("Matcher.Status.Disabled")
        : HasAssignment
            ? _loc.Get("Matcher.Status.Assigned")
            : _loc.Get("Matcher.Status.Unassigned");

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(KindSubtitle));
        OnPropertyChanged(nameof(AssignedSummaryText));
        OnPropertyChanged(nameof(StatusBadgeText));
    }
}

public sealed class LibraryLanguageBadgeItem : ObservableObject
{
    private bool _isHighlighted;

    public LibraryLanguageBadgeItem(string code, string label)
    {
        Code = code;
        Label = label;
    }

    public string Code { get; }
    public string Label { get; }

    public bool IsHighlighted
    {
        get => _isHighlighted;
        set => SetProperty(ref _isHighlighted, value);
    }
}

public sealed class LibraryFontRowViewModel : ObservableObject
{
    private readonly LocalizationService _loc = LocalizationService.Instance;
    private bool _isCurrentlyAssigned;

    public LibraryFontRowViewModel(LibraryFontItem item)
    {
        Item = item ?? throw new ArgumentNullException(nameof(item));
        LanguageBadges = item.SupportedLanguageCodes
            .Select(code => new LibraryLanguageBadgeItem(code, FormatShortLang(code)))
            .ToArray();
    }

    public LibraryFontItem Item { get; }
    public string DisplayName => Item.DisplayName;
    public string FilePath => Item.FilePath;
    public FontSourceKind Source => Item.Source;
    public string? StyleCategory => Item.StyleCategory;
    public IReadOnlyList<LibraryLanguageBadgeItem> LanguageBadges { get; }

    public string SourceBadge => Item.Source switch
    {
        FontSourceKind.PortableStarter => "Starter",
        FontSourceKind.LanguagePack => "Pack",
        FontSourceKind.Custom => _loc.Get("Matcher.Source.Custom"),
        _ => "Win"
    };

    public string MetaPrefixLine => string.IsNullOrWhiteSpace(StyleCategory)
        ? SourceBadge
        : $"{StyleCategory} · {SourceBadge}";

    public string LanguageBadgesText => Item.SupportedLanguageCodes.Count > 0
        ? string.Join(" · ", Item.SupportedLanguageCodes.Select(FormatShortLang))
        : "—";

    public string SubtitleLine => string.IsNullOrWhiteSpace(StyleCategory)
        ? $"{SourceBadge} · {LanguageBadgesText}"
        : $"{StyleCategory} · {SourceBadge} · {LanguageBadgesText}";

    public void UpdateHighlightedLanguage(string? targetCode)
    {
        bool hasTarget = !string.IsNullOrWhiteSpace(targetCode);
        foreach (LibraryLanguageBadgeItem badge in LanguageBadges)
        {
            badge.IsHighlighted = hasTarget && badge.Code.Equals(targetCode, StringComparison.OrdinalIgnoreCase);
        }
    }

    public bool IsCurrentlyAssigned
    {
        get => _isCurrentlyAssigned;
        set
        {
            if (SetProperty(ref _isCurrentlyAssigned, value))
            {
                OnPropertyChanged(nameof(AssignButtonLabel));
            }
        }
    }

    public string AssignButtonLabel => IsCurrentlyAssigned
        ? _loc.Get("Matcher.AssignedButton")
        : _loc.Get("Matcher.AssignButton");

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(SourceBadge));
        OnPropertyChanged(nameof(MetaPrefixLine));
        OnPropertyChanged(nameof(SubtitleLine));
        OnPropertyChanged(nameof(AssignButtonLabel));
    }

    private static string FormatShortLang(string code) => code.ToUpperInvariant() switch
    {
        "ZH-CN" => "ZH",
        _ => code.ToUpperInvariant()
    };
}

public sealed class FontMatcherViewModel : ObservableObject
{
    private const string DefaultFontKey = "__default__";
    private const double StageBaselineY = 92.0;
    private const double BasePreviewFontSize = 30.0;
    private const double DefaultBaselineRatio = 0.86;
    private const double DefaultCapRatio = 0.70;

    private static readonly Dictionary<string, string> LocalizedNewGameSamples = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = "New Game",
        ["vi"] = "Trò chơi mới",
        ["zh-CN"] = "新游戏",
        ["ru"] = "Новая игра",
        ["ja"] = "ニューゲーム",
        ["ko"] = "새 게임"
    };

    private readonly FontCacheStore _cacheStore;
    private readonly FontLibraryService _libraryService;
    private readonly FontPackService _packService;
    private readonly GameFontProfileStore _profileStore;
    private readonly AppSettings _settings;
    private readonly string _coreBinariesRoot;
    private readonly DialogService _dialogService;
    private readonly ToastService _toastService;
    private readonly LocalizationService _loc = LocalizationService.Instance;
    private readonly Func<IReadOnlyList<GameItemViewModel>> _getLibraryGames;
    private readonly Action<GameItemViewModel?> _selectGameCallback;
    private readonly Action _navigateLibraryCallback;
    private readonly Action _navigateScannerCallback;
    private readonly Action<GameItemViewModel>? _onGamePatchStateChanged;
    private readonly Func<string, List<TextureMatchRule>?>? _getUnsavedTextureRules;

    private readonly List<MatcherTargetFontItem> _allTargetFonts = [];
    private readonly List<LibraryFontRowViewModel> _allLibraryFonts = [];
    private readonly Dictionary<string, HashSet<int>> _codepointCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FontFamily?> _fontFamilyCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ExtractedFontMetrics?> _metricsCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (int Width, int Height, byte[] Rgba)> _decodedAtlasCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FontCompatibilityReport> _compatibilityCache = new(StringComparer.OrdinalIgnoreCase);

    private readonly RelayCommand _saveProfileCommand;
    private readonly RelayCommand _applyPatchCommand;
    private readonly RelayCommand _launchGameCommand;
    private readonly RelayCommand _openGameLogsCommand;
    private readonly RelayCommand _resetProfileCommand;
    private readonly RelayCommand _clearAssignmentCommand;
    private readonly RelayCommand _applyToUnassignedCommand;
    private readonly RelayCommand _resetMetricsCommand;
    private readonly RelayCommand _autoMatchScaleCommand;
    private readonly RelayCommand _zoomOutPreviewCommand;
    private readonly RelayCommand _zoomInPreviewCommand;
    private readonly RelayCommand<LibraryFontRowViewModel> _assignLibraryFontCommand;

    private bool _isSyncingGames;
    private bool _hasLoadedLibraryOnce;
    private bool _isLibraryLoading;
    private bool _hasScannedManifest;
    private GameItemViewModel? _activeGame;
    private MatcherTargetFontItem? _selectedTarget;
    private string _targetSearchText = string.Empty;
    private string _librarySearchText = string.Empty;
    private LibrarySourceFilter _sourceFilter = LibrarySourceFilter.All;
    private string _requiredLanguageFilter = "all";
    private string _originalPreviewText = "New Game";
    private bool _isOriginalAutoSampled;
    private bool _isOriginalIconOnlyFont;
    private string _previewLanguageCode = "en";
    private string _replacementPreviewText = "New Game";
    private bool _showAlignmentGuides = true;
    private double _previewZoom = 1.00;

    private BitmapSource? _originalAtlasPreviewBitmap;
    private double _originalAtlasCanvasTop;
    private double _originalAtlasCanvasWidth = 360;
    private FontFamily? _originalEmbeddedFontFamily;
    private double _originalTtfCanvasTop;
    private double _originalTtfCanvasWidth = 360;
    private double _originalCapGuideY = 66.0;
    private IReadOnlyList<MaskedTextSegment> _originalMaskedSegments = [];
    private int _originalMissingCount;

    private FontFamily? _replacementEmbeddedFontFamily;
    private double _replacementCanvasTop;
    private double _replacementCanvasWidth = 360;
    private double _replacementCapGuideY = 66.0;
    private IReadOnlyList<MaskedTextSegment> _replacementMaskedSegments = [];
    private int _replacementMissingCount;
    private FontCompatibilityReport? _selectedCompatibilityReport;

    public FontMatcherViewModel(
        FontCacheStore cacheStore,
        FontLibraryService libraryService,
        FontPackService packService,
        GameFontProfileStore profileStore,
        AppSettings settings,
        string coreBinariesRoot,
        DialogService dialogService,
        ToastService toastService,
        Func<IReadOnlyList<GameItemViewModel>> getLibraryGames,
        Action<GameItemViewModel?> selectGameCallback,
        Action navigateLibraryCallback,
        Action navigateScannerCallback,
        Action<GameItemViewModel>? onGamePatchStateChanged = null,
        Func<string, List<TextureMatchRule>?>? getUnsavedTextureRules = null)
    {
        _cacheStore = cacheStore ?? throw new ArgumentNullException(nameof(cacheStore));
        _libraryService = libraryService ?? throw new ArgumentNullException(nameof(libraryService));
        _packService = packService ?? throw new ArgumentNullException(nameof(packService));
        _profileStore = profileStore ?? throw new ArgumentNullException(nameof(profileStore));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _coreBinariesRoot = coreBinariesRoot ?? throw new ArgumentNullException(nameof(coreBinariesRoot));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));
        _getLibraryGames = getLibraryGames ?? throw new ArgumentNullException(nameof(getLibraryGames));
        _selectGameCallback = selectGameCallback ?? throw new ArgumentNullException(nameof(selectGameCallback));
        _navigateLibraryCallback = navigateLibraryCallback ?? throw new ArgumentNullException(nameof(navigateLibraryCallback));
        _navigateScannerCallback = navigateScannerCallback ?? throw new ArgumentNullException(nameof(navigateScannerCallback));
        _onGamePatchStateChanged = onGamePatchStateChanged;
        _getUnsavedTextureRules = getUnsavedTextureRules;

        _previewLanguageCode = ResolveSampleLanguageCode(_loc.CurrentLanguageCode);
        _replacementPreviewText = GetLocalizedSample(_previewLanguageCode);

        GoToLibraryCommand = new RelayCommand(_navigateLibraryCallback);
        GoToScannerCommand = new RelayCommand(_navigateScannerCallback);
        _saveProfileCommand = new RelayCommand(SaveProfile, () => ShowWorkspace);
        _applyPatchCommand = new RelayCommand(ApplyPatch, () => ShowWorkspace && ActiveGame is { CanQuickPatch: true });
        _launchGameCommand = new RelayCommand(LaunchActiveGame, () => CanLaunchActiveGame);
        _openGameLogsCommand = new RelayCommand(OpenGameLogs, () => CanOpenGameLogs);
        _resetProfileCommand = new RelayCommand(ResetProfile, () => ShowWorkspace);
        _clearAssignmentCommand = new RelayCommand(ClearCurrentAssignment, () => SelectedTarget is { HasAssignment: true });
        _applyToUnassignedCommand = new RelayCommand(ApplyCurrentToUnassigned, () => SelectedTarget is { HasAssignment: true });
        _resetMetricsCommand = new RelayCommand(ResetCurrentMetrics, () => SelectedTarget is not null);
        _autoMatchScaleCommand = new RelayCommand(ApplyRecommendedScale, () => HasRecommendedScale);
        _zoomOutPreviewCommand = new RelayCommand(() => PreviewZoom -= 0.15, () => PreviewZoom > 0.61);
        _zoomInPreviewCommand = new RelayCommand(() => PreviewZoom += 0.15, () => PreviewZoom < 1.39);
        ResetPreviewZoomCommand = new RelayCommand(() => PreviewZoom = 1.00);
        ImportFontCommand = new RelayCommand(BrowseAndImportFonts);
        OpenFontPacksCommand = new RelayCommand(OpenFontPacksDialog);
        RefreshLibraryCommand = new RelayCommand(() => _ = LoadLibraryAsync(forceRescan: true));
        _assignLibraryFontCommand = new RelayCommand<LibraryFontRowViewModel>(AssignLibraryFont, row => row is not null && SelectedTarget is not null);

        SetSourceFilterCommand = new RelayCommand<string>(key =>
        {
            if (Enum.TryParse(key, ignoreCase: true, out LibrarySourceFilter parsed))
            {
                SourceFilter = parsed;
            }
        });

        SetLangFilterCommand = new RelayCommand<string>(code =>
        {
            RequiredLanguageFilter = string.IsNullOrWhiteSpace(code) ? "all" : code;
        });

        SetPreviewLanguageCommand = new RelayCommand<string>(code =>
        {
            string resolved = ResolveSampleLanguageCode(code);
            _previewLanguageCode = resolved;
            _replacementPreviewText = GetLocalizedSample(resolved);
            OnPropertyChanged(nameof(PreviewLanguageCode));
            OnPropertyChanged(nameof(ReplacementPreviewText));
            NotifyPreviewLanguageFlags();
            SyncLibraryLanguageHighlights();
            UpdateReplacementPreview();
            RefreshAllTargetCompatibilities();
        });
    }

    public event EventHandler? PreviewContentChanged;

    public ObservableCollection<GameItemViewModel> AvailableGames { get; } = [];
    public ObservableCollection<MatcherTargetFontItem> FilteredTargetFonts { get; } = [];
    public ObservableCollection<LibraryFontRowViewModel> FilteredLibraryFonts { get; } = [];

    public ICommand GoToLibraryCommand { get; }
    public ICommand GoToScannerCommand { get; }
    public ICommand SaveProfileCommand => _saveProfileCommand;
    public ICommand ApplyPatchCommand => _applyPatchCommand;
    public ICommand LaunchGameCommand => _launchGameCommand;
    public ICommand OpenGameLogsCommand => _openGameLogsCommand;
    public ICommand ResetProfileCommand => _resetProfileCommand;
    public ICommand ClearAssignmentCommand => _clearAssignmentCommand;
    public ICommand ApplyToUnassignedCommand => _applyToUnassignedCommand;
    public ICommand ResetMetricsCommand => _resetMetricsCommand;
    public ICommand AutoMatchScaleCommand => _autoMatchScaleCommand;
    public ICommand ZoomOutPreviewCommand => _zoomOutPreviewCommand;
    public ICommand ZoomInPreviewCommand => _zoomInPreviewCommand;
    public ICommand ResetPreviewZoomCommand { get; }
    public ICommand ImportFontCommand { get; }
    public ICommand OpenFontPacksCommand { get; }
    public ICommand RefreshLibraryCommand { get; }
    public ICommand AssignLibraryFontCommand => _assignLibraryFontCommand;
    public ICommand SetSourceFilterCommand { get; }
    public ICommand SetLangFilterCommand { get; }
    public ICommand SetPreviewLanguageCommand { get; }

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

                LoadGameTargetsAndProfile();
                NotifyHeaderState();
            }
        }
    }

    public MatcherTargetFontItem? SelectedTarget
    {
        get => _selectedTarget;
        set
        {
            if (SetProperty(ref _selectedTarget, value))
            {
                SyncLibraryAssignedMarkers();
                NotifySelectedTargetChanged();
                ApplySmartOriginalPreviewSample();
                UpdateOriginalPreview();
                UpdateReplacementPreview();
                UpdateSelectedCompatibilityReport();
                RaiseCommandStates();
            }
        }
    }

    public string TargetSearchText
    {
        get => _targetSearchText;
        set
        {
            if (SetProperty(ref _targetSearchText, value ?? string.Empty))
            {
                ApplyTargetFilter();
            }
        }
    }

    public string LibrarySearchText
    {
        get => _librarySearchText;
        set
        {
            if (SetProperty(ref _librarySearchText, value ?? string.Empty))
            {
                ApplyLibraryFilter();
            }
        }
    }

    public LibrarySourceFilter SourceFilter
    {
        get => _sourceFilter;
        set
        {
            if (SetProperty(ref _sourceFilter, value))
            {
                OnPropertyChanged(nameof(IsSourceAll));
                OnPropertyChanged(nameof(IsSourcePortable));
                OnPropertyChanged(nameof(IsSourceCustom));
                OnPropertyChanged(nameof(IsSourceWindows));
                ApplyLibraryFilter();
            }
        }
    }

    public string RequiredLanguageFilter
    {
        get => _requiredLanguageFilter;
        set
        {
            string normalized = string.IsNullOrWhiteSpace(value) ? "all" : value;
            if (SetProperty(ref _requiredLanguageFilter, normalized))
            {
                OnPropertyChanged(nameof(IsLangAll));
                OnPropertyChanged(nameof(IsLangEn));
                OnPropertyChanged(nameof(IsLangVi));
                OnPropertyChanged(nameof(IsLangZh));
                OnPropertyChanged(nameof(IsLangRu));
                OnPropertyChanged(nameof(IsLangJa));
                OnPropertyChanged(nameof(IsLangKo));
                SyncLibraryLanguageHighlights();
                ApplyLibraryFilter();
            }
        }
    }

    public bool IsSourceAll => SourceFilter == LibrarySourceFilter.All;
    public bool IsSourcePortable => SourceFilter == LibrarySourceFilter.Portable;
    public bool IsSourceCustom => SourceFilter == LibrarySourceFilter.Custom;
    public bool IsSourceWindows => SourceFilter == LibrarySourceFilter.Windows;

    public bool IsLangAll => RequiredLanguageFilter.Equals("all", StringComparison.OrdinalIgnoreCase);
    public bool IsLangEn => RequiredLanguageFilter.Equals("en", StringComparison.OrdinalIgnoreCase);
    public bool IsLangVi => RequiredLanguageFilter.Equals("vi", StringComparison.OrdinalIgnoreCase);
    public bool IsLangZh => RequiredLanguageFilter.Equals("zh-CN", StringComparison.OrdinalIgnoreCase);
    public bool IsLangRu => RequiredLanguageFilter.Equals("ru", StringComparison.OrdinalIgnoreCase);
    public bool IsLangJa => RequiredLanguageFilter.Equals("ja", StringComparison.OrdinalIgnoreCase);
    public bool IsLangKo => RequiredLanguageFilter.Equals("ko", StringComparison.OrdinalIgnoreCase);

    public string PreviewLanguageCode => _previewLanguageCode;
    public bool IsPreviewEn => _previewLanguageCode.Equals("en", StringComparison.OrdinalIgnoreCase);
    public bool IsPreviewVi => _previewLanguageCode.Equals("vi", StringComparison.OrdinalIgnoreCase);
    public bool IsPreviewZh => _previewLanguageCode.Equals("zh-CN", StringComparison.OrdinalIgnoreCase);
    public bool IsPreviewRu => _previewLanguageCode.Equals("ru", StringComparison.OrdinalIgnoreCase);
    public bool IsPreviewJa => _previewLanguageCode.Equals("ja", StringComparison.OrdinalIgnoreCase);
    public bool IsPreviewKo => _previewLanguageCode.Equals("ko", StringComparison.OrdinalIgnoreCase);

    public string OriginalPreviewText
    {
        get => _originalPreviewText;
        set
        {
            if (SetProperty(ref _originalPreviewText, value ?? string.Empty))
            {
                if (_isOriginalAutoSampled)
                {
                    _isOriginalAutoSampled = false;
                    OnPropertyChanged(nameof(OriginalInfoNoteText));
                    OnPropertyChanged(nameof(ShowOriginalInfoNote));
                }

                UpdateOriginalPreview();
            }
        }
    }

    public bool ShowOriginalInfoNote => !string.IsNullOrEmpty(OriginalInfoNoteText);

    public string OriginalInfoNoteText => _isOriginalIconOnlyFont
        ? _loc.Get("Matcher.IconFontHint")
        : (_isOriginalAutoSampled ? _loc.Get("Matcher.AutoSampleHint") : string.Empty);

    public string ReplacementPreviewText
    {
        get => _replacementPreviewText;
        set
        {
            if (SetProperty(ref _replacementPreviewText, value ?? string.Empty))
            {
                UpdateReplacementPreview();
                UpdateSelectedCompatibilityReport();
            }
        }
    }

    public bool ShowAlignmentGuides
    {
        get => _showAlignmentGuides;
        set => SetProperty(ref _showAlignmentGuides, value);
    }

    public double PreviewZoom
    {
        get => _previewZoom;
        set
        {
            double clamped = Math.Clamp(Math.Round(value, 2), 0.60, 1.40);
            if (SetProperty(ref _previewZoom, clamped))
            {
                OnPropertyChanged(nameof(PreviewZoomLabel));
                OnPropertyChanged(nameof(OriginalTtfFontSize));
                UpdateOriginalPreview();
                UpdateReplacementPreview();
                RaiseCommandStates();
            }
        }
    }

    public string PreviewZoomLabel => $"{Math.Round(PreviewZoom * 100):0}%";

    public double SelectedScale
    {
        get => SelectedTarget?.Scale ?? 1.0;
        set
        {
            if (SelectedTarget is null)
            {
                return;
            }

            SelectedTarget.Scale = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedScaleLabel));
            UpdateReplacementPreview();
        }
    }

    public double SelectedLineHeightScale
    {
        get => SelectedTarget?.LineHeightScale ?? 1.0;
        set
        {
            if (SelectedTarget is null)
            {
                return;
            }

            SelectedTarget.LineHeightScale = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedLineHeightScaleLabel));
            UpdateReplacementPreview();
        }
    }

    public bool SelectedReverseFallback
    {
        get => SelectedTarget?.ReverseFallback ?? true;
        set
        {
            if (SelectedTarget is not null)
            {
                SelectedTarget.ReverseFallback = value;
                OnPropertyChanged();
            }
        }
    }

    public bool SelectedCloneMaterial
    {
        get => SelectedTarget?.CloneMaterialProperties ?? true;
        set
        {
            if (SelectedTarget is not null)
            {
                SelectedTarget.CloneMaterialProperties = value;
                OnPropertyChanged();
            }
        }
    }

    public bool SelectedRuleEnabled
    {
        get => SelectedTarget?.Enabled ?? true;
        set
        {
            if (SelectedTarget is not null)
            {
                SelectedTarget.Enabled = value;
                OnPropertyChanged();
                UpdateSummaryCounts();
            }
        }
    }

    public string SelectedScaleLabel => $"{SelectedScale:0.00}x";
    public string SelectedLineHeightScaleLabel => $"{SelectedLineHeightScale:0.00}x";
    public bool IsSelectedSpecificFont => SelectedTarget is { IsDefaultFont: false };

    public bool HasActiveGame => ActiveGame is not null;
    public bool HasScannedFonts => HasActiveGame && _hasScannedManifest;
    public bool CanLaunchActiveGame => ActiveGame is { CanLaunchGame: true };
    public bool CanOpenGameLogs => ActiveGame is not null &&
        (ActiveGame.IsPatched || Directory.Exists(Path.Combine(ActiveGame.GameDirectory, ContractConstants.GameSubdirName, ContractConstants.LogsSubdirName)));
    public bool ShowNoGamesState => AvailableGames.Count == 0;
    public bool ShowGameSelectorBar => AvailableGames.Count > 0;
    public bool ShowNotScannedState => HasActiveGame && !_hasScannedManifest;
    public bool ShowWorkspace => HasActiveGame && _hasScannedManifest;

    public bool IsLibraryLoading
    {
        get => _isLibraryLoading;
        private set
        {
            if (SetProperty(ref _isLibraryLoading, value))
            {
                OnPropertyChanged(nameof(ShowEmptyLibraryHint));
                OnPropertyChanged(nameof(IsLibraryListVisible));
            }
        }
    }

    public bool IsLibraryListVisible => !IsLibraryLoading && FilteredLibraryFonts.Count > 0;
    public bool ShowEmptyLibraryHint => !IsLibraryLoading && FilteredLibraryFonts.Count == 0;

    public string AssignedSummaryText
    {
        get
        {
            int total = _allTargetFonts.Count(f => !f.IsDefaultFont);
            int assigned = _allTargetFonts.Count(f => !f.IsDefaultFont && f.HasAssignment && f.Enabled);
            return _loc.Format("Matcher.SummaryAssignedFormat", assigned, total);
        }
    }

    public string OriginalPreviewModeBadge
    {
        get
        {
            if (SelectedTarget?.SourceEntry is null)
            {
                return _loc.Get("Matcher.PreviewModeNone");
            }

            if (OriginalAtlasPreviewBitmap is not null)
            {
                return _loc.Get("Matcher.PreviewModeAtlas");
            }

            if (OriginalEmbeddedFontFamily is not null)
            {
                return _loc.Get("Matcher.PreviewModeTtf");
            }

            return _loc.Get("Matcher.PreviewModeNone");
        }
    }

    public BitmapSource? OriginalAtlasPreviewBitmap
    {
        get => _originalAtlasPreviewBitmap;
        private set => SetProperty(ref _originalAtlasPreviewBitmap, value);
    }

    public double OriginalAtlasCanvasTop
    {
        get => _originalAtlasCanvasTop;
        private set => SetProperty(ref _originalAtlasCanvasTop, value);
    }

    public double OriginalAtlasCanvasWidth
    {
        get => _originalAtlasCanvasWidth;
        private set => SetProperty(ref _originalAtlasCanvasWidth, value);
    }

    public FontFamily? OriginalEmbeddedFontFamily
    {
        get => _originalEmbeddedFontFamily;
        private set => SetProperty(ref _originalEmbeddedFontFamily, value);
    }

    public double OriginalTtfFontSize => Math.Clamp(BasePreviewFontSize * PreviewZoom, 14.0, 56.0);

    public double OriginalTtfCanvasTop
    {
        get => _originalTtfCanvasTop;
        private set => SetProperty(ref _originalTtfCanvasTop, value);
    }

    public double OriginalTtfCanvasWidth
    {
        get => _originalTtfCanvasWidth;
        private set => SetProperty(ref _originalTtfCanvasWidth, value);
    }

    public double OriginalCapGuideY
    {
        get => _originalCapGuideY;
        private set => SetProperty(ref _originalCapGuideY, value);
    }

    public double SharedBaselineGuideY => StageBaselineY;
    public IReadOnlyList<MaskedTextSegment> OriginalMaskedSegments => _originalMaskedSegments;
    public bool ShowOriginalAtlasImage => OriginalAtlasPreviewBitmap is not null;
    public bool ShowOriginalTtfText => OriginalAtlasPreviewBitmap is null && OriginalEmbeddedFontFamily is not null;
    public bool ShowOriginalNoVisual => !ShowOriginalAtlasImage && !ShowOriginalTtfText;
    public bool HasOriginalMissingGlyphs => _originalMissingCount > 0;

    public FontFamily? ReplacementEmbeddedFontFamily
    {
        get => _replacementEmbeddedFontFamily;
        private set => SetProperty(ref _replacementEmbeddedFontFamily, value);
    }

    public double ReplacementFontSize => Math.Clamp(BasePreviewFontSize * SelectedScale * PreviewZoom, 12.0, 88.0);
    public double ReplacementLineHeight => Math.Clamp(ReplacementFontSize * 1.20 * SelectedLineHeightScale, 16.0, 140.0);

    public double ReplacementCanvasTop
    {
        get => _replacementCanvasTop;
        private set => SetProperty(ref _replacementCanvasTop, value);
    }

    public double ReplacementCanvasWidth
    {
        get => _replacementCanvasWidth;
        private set => SetProperty(ref _replacementCanvasWidth, value);
    }

    public double ReplacementCapGuideY
    {
        get => _replacementCapGuideY;
        private set => SetProperty(ref _replacementCapGuideY, value);
    }

    public IReadOnlyList<MaskedTextSegment> ReplacementMaskedSegments => _replacementMaskedSegments;
    public bool HasReplacementAssigned => SelectedTarget is { HasAssignment: true } && ReplacementEmbeddedFontFamily is not null;
    public bool ShowReplacementMissingHint => !HasReplacementAssigned;
    public bool HasReplacementMissingGlyphs => _replacementMissingCount > 0;
    public string ReplacementHeaderBadge => SelectedTarget is { HasAssignment: true }
        ? (string.IsNullOrWhiteSpace(SelectedTarget.AssignedFontDisplayName)
            ? Path.GetFileName(SelectedTarget.AssignedFontPath)
            : SelectedTarget.AssignedFontDisplayName)
        : _loc.Get("Matcher.Status.Unassigned");

    public bool ShowCompatibilityBanner => SelectedTarget is { HasAssignment: true } && _selectedCompatibilityReport is not null;
    public bool IsCompatibilityPass => _selectedCompatibilityReport?.Level == FontCompatibilityLevel.Compatible;
    public bool IsCompatibilityWarning => _selectedCompatibilityReport?.Level == FontCompatibilityLevel.Warning;
    public bool IsCompatibilityError => _selectedCompatibilityReport?.Level == FontCompatibilityLevel.Incompatible;
    public bool HasRecommendedScale => SelectedTarget is { HasAssignment: true } && _selectedCompatibilityReport?.RecommendedScale is not null;

    public string AutoMatchScaleLabel => _loc.Format(
        "Matcher.AutoMatchScaleFormat",
        _selectedCompatibilityReport?.RecommendedScale ?? 1.0);

    public string CompatibilityBadgeText => _selectedCompatibilityReport?.Level switch
    {
        FontCompatibilityLevel.Compatible => _loc.Get("Matcher.Compat.Badge.Compatible"),
        FontCompatibilityLevel.Warning => _loc.Get("Matcher.Compat.Badge.Warning"),
        FontCompatibilityLevel.Incompatible => _loc.Get("Matcher.Compat.Badge.Incompatible"),
        _ => string.Empty
    };

    public string CompatibilityStatusTitle => _selectedCompatibilityReport?.Level switch
    {
        FontCompatibilityLevel.Compatible => _loc.Get("Matcher.Compat.Title.Compatible"),
        FontCompatibilityLevel.Warning => _loc.Get("Matcher.Compat.Title.Warning"),
        FontCompatibilityLevel.Incompatible => _loc.Get("Matcher.Compat.Title.Incompatible"),
        _ => string.Empty
    };

    public string CompatibilityDetailText => _selectedCompatibilityReport is null
        ? string.Empty
        : BuildCompatibilityDetailText(_selectedCompatibilityReport);

    public void EnsureLibraryLoaded()
    {
        if (_hasLoadedLibraryOnce || IsLibraryLoading)
        {
            return;
        }

        AsyncTaskHelper.RunSafe(
            () => LoadLibraryAsync(forceRescan: false),
            ex => _toastService.ShowError(ex.Message));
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

        LoadGameTargetsAndProfile();
        NotifyHeaderState();
    }

    public void ReloadCurrentGameTargets()
    {
        _metricsCache.Clear();
        _decodedAtlasCache.Clear();
        _codepointCache.Clear();
        _fontFamilyCache.Clear();
        _compatibilityCache.Clear();
        LoadGameTargetsAndProfile();
    }

    public void ResetAfterFactoryCleanup()
    {
        _allTargetFonts.Clear();
        _allLibraryFonts.Clear();
        FilteredTargetFonts.Clear();
        FilteredLibraryFonts.Clear();
        _metricsCache.Clear();
        _decodedAtlasCache.Clear();
        _codepointCache.Clear();
        _fontFamilyCache.Clear();
        _compatibilityCache.Clear();
        _hasLoadedLibraryOnce = false;
        SyncLibraryGames(null);
        OnPropertyChanged(nameof(ShowEmptyLibraryHint));
        OnPropertyChanged(nameof(IsLibraryListVisible));
    }

    public void SelectFontEntry(FontEntryViewModel entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        MatcherTargetFontItem? match = _allTargetFonts.FirstOrDefault(
            t => !t.IsDefaultFont &&
                 string.Equals(t.NormalizedName, entry.NormalizedName, StringComparison.OrdinalIgnoreCase));

        if (match is not null)
        {
            SelectedTarget = match;
        }
    }

    public void ImportDroppedFonts(IEnumerable<string> paths)
    {
        int imported = 0;
        string? lastImportedPath = null;
        string? lastError = null;

        foreach (string path in paths)
        {
            try
            {
                LibraryFontItem item = _libraryService.ImportCustomFont(path);
                imported++;
                lastImportedPath = item.DisplayName;
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
            }
        }

        if (imported > 0)
        {
            _ = LoadLibraryAsync(forceRescan: true);
            _toastService.ShowSuccess(_loc.Format("Toast.FontImported", lastImportedPath ?? $"{imported} font(s)"));
        }
        else if (!string.IsNullOrWhiteSpace(lastError))
        {
            _toastService.ShowError(_loc.Format("Toast.FontImportFailed", lastError));
        }
    }

    public void RefreshLocalization()
    {
        _previewLanguageCode = ResolveSampleLanguageCode(_loc.CurrentLanguageCode);
        _replacementPreviewText = GetLocalizedSample(_previewLanguageCode);
        OnPropertyChanged(nameof(PreviewLanguageCode));
        OnPropertyChanged(nameof(ReplacementPreviewText));
        NotifyPreviewLanguageFlags();
        UpdateReplacementPreview();

        foreach (MatcherTargetFontItem target in _allTargetFonts)
        {
            target.RefreshLocalizedText();
        }

        foreach (LibraryFontRowViewModel row in _allLibraryFonts)
        {
            row.RefreshLocalizedText();
        }

        SyncLibraryLanguageHighlights();
        OnPropertyChanged(nameof(AssignedSummaryText));
        OnPropertyChanged(nameof(OriginalPreviewModeBadge));
        OnPropertyChanged(nameof(ReplacementHeaderBadge));
        OnPropertyChanged(nameof(OriginalInfoNoteText));
        OnPropertyChanged(nameof(ShowOriginalInfoNote));
        RefreshAllTargetCompatibilities();
    }

    private async Task LoadLibraryAsync(bool forceRescan)
    {
        if (IsLibraryLoading)
        {
            return;
        }

        if (_hasLoadedLibraryOnce && !forceRescan)
        {
            return;
        }

        IsLibraryLoading = true;
        try
        {
            IReadOnlyList<LibraryFontItem> items = await Task.Run(() => _libraryService.ScanLibrary());
            _allLibraryFonts.Clear();
            foreach (LibraryFontItem item in items)
            {
                _allLibraryFonts.Add(new LibraryFontRowViewModel(item));
            }

            _hasLoadedLibraryOnce = true;
            SyncLibraryAssignedMarkers();
            SyncLibraryLanguageHighlights();
            ApplyLibraryFilter();
        }
        finally
        {
            IsLibraryLoading = false;
        }
    }

    private void LoadGameTargetsAndProfile()
    {
        string? previousSelectedNorm = SelectedTarget?.NormalizedName;
        bool wasDefaultSelected = SelectedTarget?.IsDefaultFont == true;

        _allTargetFonts.Clear();

        if (ActiveGame is null)
        {
            _hasScannedManifest = false;
            _selectedTarget = null;
            ApplyTargetFilter();
            NotifySelectedTargetChanged();
            ApplySmartOriginalPreviewSample();
            UpdateOriginalPreview();
            UpdateReplacementPreview();
            UpdateSelectedCompatibilityReport();
            UpdateSummaryCounts();
            NotifyHeaderState();
            return;
        }

        var defaultTarget = new MatcherTargetFontItem(
            isDefaultFont: true,
            originalName: DefaultFontKey,
            normalizedName: DefaultFontKey,
            sourceEntry: null);
        _allTargetFonts.Add(defaultTarget);

        if (ActiveGame.GameInfo is not null)
        {
            RuntimeInspectMerger.TryMergeFromGameRuntimeArtifacts(
                ActiveGame.GameInfo,
                _cacheStore.CacheRootDirectory,
                onlyIfNewerThanManifest: true);
        }

        FontCacheManifest? manifest = _cacheStore.TryLoadManifest(ActiveGame.GameId);
        _hasScannedManifest = manifest is not null;
        if (manifest is not null)
        {
            foreach (ExtractedFontEntry entry in manifest.Fonts)
            {
                var entryVm = new FontEntryViewModel(ActiveGame.GameId, entry, _cacheStore);
                _allTargetFonts.Add(new MatcherTargetFontItem(
                    isDefaultFont: false,
                    originalName: entry.OriginalName,
                    normalizedName: entry.NormalizedName,
                    sourceEntry: entryVm));
            }
        }

        GameFontProfile? profile = _profileStore.Load(ActiveGame.GameId);
        if (profile is not null)
        {
            defaultTarget.Enabled = profile.DefaultFont.Enabled;
            defaultTarget.AssignedFontPath = profile.DefaultFont.FontPath;
            defaultTarget.AssignedFontDisplayName = profile.DefaultFont.FontDisplayName;
            defaultTarget.Scale = profile.DefaultFont.Scale;
            defaultTarget.LineHeightScale = profile.DefaultFont.LineHeightScale;

            foreach (MatcherTargetFontItem target in _allTargetFonts.Where(t => !t.IsDefaultFont))
            {
                FontMatchRule? rule = profile.Mappings.FirstOrDefault(m =>
                    string.Equals(m.NormalizedName, target.NormalizedName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(m.OriginalName, target.OriginalName, StringComparison.OrdinalIgnoreCase));

                if (rule is not null)
                {
                    target.AssignedFontPath = rule.FontPath;
                    target.AssignedFontDisplayName = rule.FontDisplayName;
                    target.Scale = rule.Scale;
                    target.LineHeightScale = rule.LineHeightScale;
                    target.ReverseFallback = rule.ReverseFallback;
                    target.CloneMaterialProperties = rule.CloneMaterialProperties;
                    target.Enabled = rule.Enabled;
                }
            }
        }

        MatcherTargetFontItem? restored = wasDefaultSelected
            ? defaultTarget
            : _allTargetFonts.FirstOrDefault(t => !t.IsDefaultFont && string.Equals(t.NormalizedName, previousSelectedNorm, StringComparison.OrdinalIgnoreCase))
              ?? _allTargetFonts.FirstOrDefault(t => !t.IsDefaultFont)
              ?? defaultTarget;

        _selectedTarget = restored;
        ApplyTargetFilter();
        SyncLibraryAssignedMarkers();
        NotifySelectedTargetChanged();
        ApplySmartOriginalPreviewSample();
        UpdateOriginalPreview();
        UpdateReplacementPreview();
        RefreshAllTargetCompatibilities();
        UpdateSummaryCounts();
        NotifyHeaderState();
    }

    private void ApplyTargetFilter()
    {
        FilteredTargetFonts.Clear();
        string q = TargetSearchText.Trim();

        foreach (MatcherTargetFontItem target in _allTargetFonts)
        {
            if (!target.IsDefaultFont && !string.IsNullOrEmpty(q) &&
                !target.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !target.NormalizedName.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            FilteredTargetFonts.Add(target);
        }

        OnPropertyChanged(nameof(SelectedTarget));
    }

    private void ApplyLibraryFilter()
    {
        FilteredLibraryFonts.Clear();
        string q = LibrarySearchText.Trim();

        foreach (LibraryFontRowViewModel row in _allLibraryFonts)
        {
            bool sourceOk = SourceFilter switch
            {
                LibrarySourceFilter.Portable => row.Source is FontSourceKind.PortableStarter or FontSourceKind.LanguagePack,
                LibrarySourceFilter.Custom => row.Source == FontSourceKind.Custom,
                LibrarySourceFilter.Windows => row.Source == FontSourceKind.WindowsSystem,
                _ => true
            };

            if (!sourceOk)
            {
                continue;
            }

            if (!RequiredLanguageFilter.Equals("all", StringComparison.OrdinalIgnoreCase) &&
                !row.Item.SupportedLanguageCodes.Contains(RequiredLanguageFilter, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!string.IsNullOrEmpty(q) &&
                !row.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !(row.StyleCategory?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) &&
                !Path.GetFileName(row.FilePath).Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            FilteredLibraryFonts.Add(row);
        }

        OnPropertyChanged(nameof(ShowEmptyLibraryHint));
        OnPropertyChanged(nameof(IsLibraryListVisible));
    }

    private void AssignLibraryFont(LibraryFontRowViewModel? row)
    {
        if (row is null || SelectedTarget is null)
        {
            return;
        }

        SelectedTarget.AssignedFontPath = row.FilePath;
        SelectedTarget.AssignedFontDisplayName = row.DisplayName;
        if (!SelectedTarget.Enabled)
        {
            SelectedTarget.Enabled = true;
        }

        SyncLibraryAssignedMarkers();
        UpdateReplacementPreview();
        UpdateTargetCompatibilityStatus(SelectedTarget);
        UpdateSelectedCompatibilityReport();
        UpdateSummaryCounts();
        NotifySelectedTargetChanged();
    }

    private void ClearCurrentAssignment()
    {
        if (SelectedTarget is null)
        {
            return;
        }

        SelectedTarget.AssignedFontPath = string.Empty;
        SelectedTarget.AssignedFontDisplayName = string.Empty;
        SyncLibraryAssignedMarkers();
        UpdateReplacementPreview();
        UpdateSelectedCompatibilityReport();
        UpdateSummaryCounts();
        NotifySelectedTargetChanged();
    }

    private void ApplyCurrentToUnassigned()
    {
        if (SelectedTarget is null || !SelectedTarget.HasAssignment)
        {
            return;
        }

        string fontPath = SelectedTarget.AssignedFontPath;
        string fontName = SelectedTarget.AssignedFontDisplayName;
        double scale = SelectedTarget.Scale;
        double lineHeight = SelectedTarget.LineHeightScale;

        int updated = 0;
        foreach (MatcherTargetFontItem item in _allTargetFonts)
        {
            if (item == SelectedTarget || item.HasAssignment)
            {
                continue;
            }

            item.AssignedFontPath = fontPath;
            item.AssignedFontDisplayName = fontName;
            item.Scale = scale;
            item.LineHeightScale = lineHeight;
            UpdateTargetCompatibilityStatus(item);
            updated++;
        }

        UpdateSummaryCounts();
        _toastService.ShowSuccess(_loc.Format("Toast.AppliedToUnassignedFormat", fontName, updated));
    }

    private void ResetCurrentMetrics()
    {
        if (SelectedTarget is null)
        {
            return;
        }

        SelectedScale = 1.0;
        SelectedLineHeightScale = 1.0;
    }

    private void ApplyRecommendedScale()
    {
        if (SelectedTarget is null || _selectedCompatibilityReport?.RecommendedScale is not double recScale)
        {
            return;
        }

        SelectedScale = recScale;
        double targetLineHeight = _selectedCompatibilityReport.RecommendedLineHeightScale ?? SelectedLineHeightScale;
        if (_selectedCompatibilityReport.RecommendedLineHeightScale is double recLine)
        {
            SelectedLineHeightScale = recLine;
        }

        _toastService.ShowInfo(_loc.Format("Toast.AutoMatchScaleApplied", recScale, targetLineHeight));
    }

    public (DefaultFontProfileRule DefaultFont, List<FontMatchRule> Mappings)? TryCaptureCurrentFontRules(string gameId)
    {
        if (ActiveGame is null ||
            !string.Equals(ActiveGame.GameId, gameId, StringComparison.OrdinalIgnoreCase) ||
            _allTargetFonts.Count == 0)
        {
            return null;
        }

        MatcherTargetFontItem? defaultTarget = _allTargetFonts.FirstOrDefault(t => t.IsDefaultFont);
        var defaultFont = new DefaultFontProfileRule
        {
            Enabled = defaultTarget?.Enabled ?? true,
            FontPath = defaultTarget?.AssignedFontPath ?? string.Empty,
            FontDisplayName = defaultTarget?.AssignedFontDisplayName ?? string.Empty,
            Scale = (float)(defaultTarget?.Scale ?? 1.0),
            LineHeightScale = (float)(defaultTarget?.LineHeightScale ?? 1.0)
        };

        List<FontMatchRule> mappings = _allTargetFonts
            .Where(t => !t.IsDefaultFont && t.HasAssignment)
            .Select(t => new FontMatchRule
            {
                OriginalName = t.OriginalName,
                NormalizedName = t.NormalizedName,
                MatchMode = ContractConstants.MatchModes.Normalized,
                FontPath = t.AssignedFontPath,
                FontDisplayName = t.AssignedFontDisplayName,
                Scale = (float)t.Scale,
                LineHeightScale = (float)t.LineHeightScale,
                ReverseFallback = t.ReverseFallback,
                CloneMaterialProperties = t.CloneMaterialProperties,
                Enabled = t.Enabled
            })
            .ToList();

        return (defaultFont, mappings);
    }

    private GameFontProfile BuildCurrentProfile(GameItemViewModel gameVm)
    {
        List<TextureMatchRule> existingTextures = _getUnsavedTextureRules?.Invoke(gameVm.GameId)
                                                  ?? _profileStore.Load(gameVm.GameId)?.TextureMappings
                                                  ?? [];
        MatcherTargetFontItem? defaultTarget = _allTargetFonts.FirstOrDefault(t => t.IsDefaultFont);
        return new GameFontProfile
        {
            SchemaVersion = 1,
            GameId = gameVm.GameId,
            DisplayName = gameVm.DisplayName,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
            DefaultFont = new DefaultFontProfileRule
            {
                Enabled = defaultTarget?.Enabled ?? true,
                FontPath = defaultTarget?.AssignedFontPath ?? string.Empty,
                FontDisplayName = defaultTarget?.AssignedFontDisplayName ?? string.Empty,
                Scale = (float)(defaultTarget?.Scale ?? 1.0),
                LineHeightScale = (float)(defaultTarget?.LineHeightScale ?? 1.0)
            },
            Mappings = _allTargetFonts
                .Where(t => !t.IsDefaultFont && t.HasAssignment)
                .Select(t => new FontMatchRule
                {
                    OriginalName = t.OriginalName,
                    NormalizedName = t.NormalizedName,
                    MatchMode = ContractConstants.MatchModes.Normalized,
                    FontPath = t.AssignedFontPath,
                    FontDisplayName = t.AssignedFontDisplayName,
                    Scale = (float)t.Scale,
                    LineHeightScale = (float)t.LineHeightScale,
                    ReverseFallback = t.ReverseFallback,
                    CloneMaterialProperties = t.CloneMaterialProperties,
                    Enabled = t.Enabled
                })
                .ToList(),
            TextureMappings = existingTextures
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
        if (ActiveGame is null)
        {
            return;
        }

        PatchUiCoordinator.LaunchGame(ActiveGame, _toastService);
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
            Process.Start(new ProcessStartInfo
            {
                FileName = targetDir,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _toastService.ShowError(_loc.Format("Toast.OpenFolderFailed", ex.Message));
        }
    }

    private void ResetProfile()
    {
        if (ActiveGame is null)
        {
            return;
        }

        bool confirmed = _dialogService.ShowConfirm(
            title: _loc.Get("Matcher.ConfirmResetTitle"),
            message: _loc.Format("Matcher.ConfirmResetMessage", ActiveGame.DisplayName),
            confirmText: _loc.Get("Matcher.ConfirmResetButton"),
            isDanger: true);

        if (!confirmed)
        {
            return;
        }

        List<TextureMatchRule> existingTextures = _profileStore.Load(ActiveGame.GameId)?.TextureMappings ?? [];
        if (existingTextures.Count > 0)
        {
            _profileStore.Save(new GameFontProfile
            {
                SchemaVersion = 1,
                GameId = ActiveGame.GameId,
                DisplayName = ActiveGame.DisplayName,
                UpdatedAtUtc = DateTimeOffset.UtcNow,
                DefaultFont = new DefaultFontProfileRule(),
                Mappings = [],
                TextureMappings = existingTextures
            });
        }
        else
        {
            _profileStore.Delete(ActiveGame.GameId);
        }

        LoadGameTargetsAndProfile();
        _toastService.ShowInfo(_loc.Format("Toast.ProfileReset", ActiveGame.DisplayName));
    }

    private void BrowseAndImportFonts()
    {
        string[] files = _dialogService.BrowseFontFiles();
        if (files.Length > 0)
        {
            ImportDroppedFonts(files);
        }
    }

    private void OpenFontPacksDialog()
    {
        var vm = new FontPackDialogViewModel(_packService, _libraryService.PortableFontsRoot, _toastService);
        var win = new FontPackDialogWindow(vm);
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
        if (vm.DidLibraryChange)
        {
            foreach (string stalePath in _fontFamilyCache.Keys.Where(p => !File.Exists(p)).ToList())
            {
                _fontFamilyCache.Remove(stalePath);
                _codepointCache.Remove(stalePath);
            }

            _compatibilityCache.Clear();
            _ = LoadLibraryAsync(forceRescan: true);
            UpdateReplacementPreview();
            RefreshAllTargetCompatibilities();
        }
    }

    private void ApplySmartOriginalPreviewSample()
    {
        var selection = new PreviewSampleSelection("New Game", false, false);

        FontEntryViewModel? entryVm = SelectedTarget?.SourceEntry;
        if (entryVm is not null && ActiveGame is not null)
        {
            ExtractedFontMetrics? metrics = LoadMetricsCached(ActiveGame.GameId, entryVm);
            if (!string.IsNullOrEmpty(entryVm.AtlasFullPath) && metrics is not null && metrics.Characters.Count > 0)
            {
                selection = AtlasTextComposer.PickBestPreviewSample(metrics);
            }
            else if (!string.IsNullOrEmpty(entryVm.TtfFullPath))
            {
                HashSet<int> supported = ReadCodepointsCached(entryVm.TtfFullPath);
                if (supported.Count > 0)
                {
                    selection = AtlasTextComposer.PickBestPreviewSample(supported, entryVm.DisplayName);
                }
            }
        }

        _originalPreviewText = selection.SampleText;
        _isOriginalAutoSampled = selection.IsAutoSampled;
        _isOriginalIconOnlyFont = selection.IsIconOnlyFont;

        OnPropertyChanged(nameof(OriginalPreviewText));
        OnPropertyChanged(nameof(OriginalInfoNoteText));
        OnPropertyChanged(nameof(ShowOriginalInfoNote));
        RefreshAllTargetCompatibilities();
    }

    private void UpdateOriginalPreview()
    {
        OriginalAtlasPreviewBitmap = null;
        OriginalEmbeddedFontFamily = null;
        _originalMaskedSegments = [];
        _originalMissingCount = 0;

        FontEntryViewModel? entryVm = SelectedTarget?.SourceEntry;
        if (entryVm is not null && ActiveGame is not null)
        {
            string? atlasPath = entryVm.AtlasFullPath;
            ExtractedFontMetrics? metrics = LoadMetricsCached(ActiveGame.GameId, entryVm);

            if (!string.IsNullOrEmpty(atlasPath) && metrics is not null && metrics.Characters.Count > 0)
            {
                float targetPx = (float)Math.Clamp(BasePreviewFontSize * PreviewZoom, 14.0, 56.0);
                RenderedAtlasText? rendered = ComposeAtlasCached(atlasPath, metrics, OriginalPreviewText, targetPx);
                if (rendered is not null)
                {
                    OriginalAtlasPreviewBitmap = CreateBgraBitmapSource(rendered);
                    OriginalAtlasCanvasTop = Math.Clamp(StageBaselineY - rendered.BaselineY, 4.0, 108.0);
                    OriginalAtlasCanvasWidth = Math.Max(340.0, rendered.Width + 32.0);
                    double capHeight = Math.Max(10.0, rendered.BaselineY - rendered.CapTopY);
                    OriginalCapGuideY = Math.Clamp(StageBaselineY - capHeight, 8.0, StageBaselineY - 8.0);
                    _originalMissingCount = rendered.MissingGlyphCount;
                }
            }

            if (OriginalAtlasPreviewBitmap is null && !string.IsNullOrEmpty(entryVm.TtfFullPath))
            {
                FontFamily? ff = LoadFontFamilyCached(entryVm.TtfFullPath);
                if (ff is not null)
                {
                    OriginalEmbeddedFontFamily = ff;
                    double fontSize = OriginalTtfFontSize;
                    double baselineRatio = ff.Baseline > 0.2 && ff.Baseline < 1.5 ? ff.Baseline : DefaultBaselineRatio;
                    OriginalTtfCanvasTop = Math.Clamp(StageBaselineY - baselineRatio * fontSize, 4.0, 108.0);
                    OriginalTtfCanvasWidth = EstimatePreviewCanvasWidth(OriginalPreviewText, fontSize);
                    OriginalCapGuideY = Math.Clamp(StageBaselineY - DefaultCapRatio * fontSize, 8.0, StageBaselineY - 8.0);

                    HashSet<int> supported = ReadCodepointsCached(entryVm.TtfFullPath);
                    _originalMaskedSegments = supported.Count > 0
                        ? FontCoverageAnalyzer.MaskUnsupportedText(OriginalPreviewText, supported)
                        : [new MaskedTextSegment(OriginalPreviewText, false)];
                    _originalMissingCount = _originalMaskedSegments.Count(s => s.IsMissing);
                }
            }
        }

        OnPropertyChanged(nameof(OriginalTtfFontSize));
        OnPropertyChanged(nameof(OriginalAtlasPreviewBitmap));
        OnPropertyChanged(nameof(OriginalEmbeddedFontFamily));
        OnPropertyChanged(nameof(OriginalMaskedSegments));
        OnPropertyChanged(nameof(ShowOriginalAtlasImage));
        OnPropertyChanged(nameof(ShowOriginalTtfText));
        OnPropertyChanged(nameof(ShowOriginalNoVisual));
        OnPropertyChanged(nameof(HasOriginalMissingGlyphs));
        OnPropertyChanged(nameof(OriginalPreviewModeBadge));
        PreviewContentChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateReplacementPreview()
    {
        ReplacementEmbeddedFontFamily = null;
        _replacementMaskedSegments = [];
        _replacementMissingCount = 0;

        string? assignedPath = SelectedTarget?.AssignedFontPath;
        if (!string.IsNullOrEmpty(assignedPath) && File.Exists(assignedPath))
        {
            FontFamily? ff = LoadFontFamilyCached(assignedPath);
            if (ff is not null)
            {
                ReplacementEmbeddedFontFamily = ff;
                double fontSize = ReplacementFontSize;
                double baselineRatio = ff.Baseline > 0.2 && ff.Baseline < 1.5 ? ff.Baseline : DefaultBaselineRatio;
                ReplacementCanvasTop = Math.Clamp(StageBaselineY - baselineRatio * fontSize, -8.0, 108.0);
                ReplacementCanvasWidth = EstimatePreviewCanvasWidth(ReplacementPreviewText, fontSize);
                ReplacementCapGuideY = Math.Clamp(StageBaselineY - DefaultCapRatio * fontSize, 6.0, StageBaselineY - 6.0);

                HashSet<int> supported = ReadCodepointsCached(assignedPath);
                _replacementMaskedSegments = supported.Count > 0
                    ? FontCoverageAnalyzer.MaskUnsupportedText(ReplacementPreviewText, supported)
                    : [new MaskedTextSegment(ReplacementPreviewText, false)];
                _replacementMissingCount = _replacementMaskedSegments.Count(s => s.IsMissing);
            }
        }

        OnPropertyChanged(nameof(ReplacementFontSize));
        OnPropertyChanged(nameof(ReplacementLineHeight));
        OnPropertyChanged(nameof(ReplacementEmbeddedFontFamily));
        OnPropertyChanged(nameof(ReplacementMaskedSegments));
        OnPropertyChanged(nameof(HasReplacementAssigned));
        OnPropertyChanged(nameof(ShowReplacementMissingHint));
        OnPropertyChanged(nameof(HasReplacementMissingGlyphs));
        OnPropertyChanged(nameof(ReplacementHeaderBadge));
        PreviewContentChanged?.Invoke(this, EventArgs.Empty);
    }

    private ExtractedFontMetrics? LoadMetricsCached(string gameId, FontEntryViewModel entryVm)
    {
        string key = $"{gameId}:{entryVm.Entry.Id}";
        if (_metricsCache.TryGetValue(key, out ExtractedFontMetrics? cached))
        {
            return cached;
        }

        ExtractedFontMetrics? loaded = _cacheStore.TryLoadMetrics(gameId, entryVm.Entry);
        _metricsCache[key] = loaded;
        return loaded;
    }

    private RenderedAtlasText? ComposeAtlasCached(
        string atlasPath,
        ExtractedFontMetrics metrics,
        string text,
        float targetPixelHeight)
    {
        if (!_decodedAtlasCache.TryGetValue(atlasPath, out (int Width, int Height, byte[] Rgba) decoded))
        {
            byte[] bytes = File.ReadAllBytes(atlasPath);
            if (!AtlasTextComposer.TryDecodeRgbaPng(bytes, out int w, out int h, out byte[] rgba))
            {
                return null;
            }

            decoded = (w, h, rgba);
            _decodedAtlasCache[atlasPath] = decoded;
        }

        return AtlasTextComposer.ComposeFromDecodedRgba(decoded.Rgba, decoded.Width, decoded.Height, metrics, text, targetPixelHeight);
    }

    private FontFamily? LoadFontFamilyCached(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            _fontFamilyCache.Remove(path);
            return null;
        }

        if (_fontFamilyCache.TryGetValue(path, out FontFamily? cached))
        {
            return cached;
        }

        FontFamily? loaded = WpfFontPreviewLoader.LoadSafely(path);
        _fontFamilyCache[path] = loaded;
        return loaded;
    }

    private HashSet<int> ReadCodepointsCached(string fontPath)
    {
        if (_codepointCache.TryGetValue(fontPath, out HashSet<int>? cached))
        {
            return cached;
        }

        HashSet<int> set = FontCoverageAnalyzer.ReadSupportedCodepointsFromFontFile(fontPath);
        _codepointCache[fontPath] = set;
        return set;
    }

    private static BitmapSource CreateBgraBitmapSource(RenderedAtlasText rendered)
    {
        byte[] bgra = new byte[rendered.RgbaPixels.Length];
        for (int i = 0; i < rendered.RgbaPixels.Length; i += 4)
        {
            bgra[i] = rendered.RgbaPixels[i + 2];     // B
            bgra[i + 1] = rendered.RgbaPixels[i + 1]; // G
            bgra[i + 2] = rendered.RgbaPixels[i];     // R
            bgra[i + 3] = rendered.RgbaPixels[i + 3]; // A
        }

        var bmp = BitmapSource.Create(
            rendered.Width,
            rendered.Height,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            bgra,
            rendered.Width * 4);
        bmp.Freeze();
        return bmp;
    }

    private void SyncLibraryAssignedMarkers()
    {
        string? assignedPath = SelectedTarget?.AssignedFontPath;
        foreach (LibraryFontRowViewModel row in _allLibraryFonts)
        {
            row.IsCurrentlyAssigned = !string.IsNullOrWhiteSpace(assignedPath) &&
                                      string.Equals(row.FilePath, assignedPath, StringComparison.OrdinalIgnoreCase);
        }
    }

    private string? GetEffectiveHighlightLanguageCode() =>
        !string.IsNullOrWhiteSpace(RequiredLanguageFilter) &&
        !RequiredLanguageFilter.Equals("all", StringComparison.OrdinalIgnoreCase)
            ? RequiredLanguageFilter
            : _previewLanguageCode;

    private void SyncLibraryLanguageHighlights()
    {
        string? highlightCode = GetEffectiveHighlightLanguageCode();
        foreach (LibraryFontRowViewModel row in _allLibraryFonts)
        {
            row.UpdateHighlightedLanguage(highlightCode);
        }
    }

    private void UpdateSummaryCounts()
    {
        OnPropertyChanged(nameof(AssignedSummaryText));
    }

    private void NotifyHeaderState()
    {
        OnPropertyChanged(nameof(HasActiveGame));
        OnPropertyChanged(nameof(HasScannedFonts));
        OnPropertyChanged(nameof(CanLaunchActiveGame));
        OnPropertyChanged(nameof(CanOpenGameLogs));
        OnPropertyChanged(nameof(ShowNoGamesState));
        OnPropertyChanged(nameof(ShowGameSelectorBar));
        OnPropertyChanged(nameof(ShowNotScannedState));
        OnPropertyChanged(nameof(ShowWorkspace));
        OnPropertyChanged(nameof(AssignedSummaryText));
        RaiseCommandStates();
    }

    private void NotifySelectedTargetChanged()
    {
        OnPropertyChanged(nameof(SelectedScale));
        OnPropertyChanged(nameof(SelectedScaleLabel));
        OnPropertyChanged(nameof(SelectedLineHeightScale));
        OnPropertyChanged(nameof(SelectedLineHeightScaleLabel));
        OnPropertyChanged(nameof(SelectedReverseFallback));
        OnPropertyChanged(nameof(SelectedCloneMaterial));
        OnPropertyChanged(nameof(SelectedRuleEnabled));
        OnPropertyChanged(nameof(IsSelectedSpecificFont));
        OnPropertyChanged(nameof(ReplacementHeaderBadge));
        RaiseCommandStates();
    }

    private void RaiseCommandStates()
    {
        _saveProfileCommand.RaiseCanExecuteChanged();
        _applyPatchCommand.RaiseCanExecuteChanged();
        _launchGameCommand.RaiseCanExecuteChanged();
        _openGameLogsCommand.RaiseCanExecuteChanged();
        _resetProfileCommand.RaiseCanExecuteChanged();
        _clearAssignmentCommand.RaiseCanExecuteChanged();
        _applyToUnassignedCommand.RaiseCanExecuteChanged();
        _resetMetricsCommand.RaiseCanExecuteChanged();
        _autoMatchScaleCommand.RaiseCanExecuteChanged();
        _zoomOutPreviewCommand.RaiseCanExecuteChanged();
        _zoomInPreviewCommand.RaiseCanExecuteChanged();
        _assignLibraryFontCommand.RaiseCanExecuteChanged();
    }

    private void RefreshAllTargetCompatibilities()
    {
        foreach (MatcherTargetFontItem target in _allTargetFonts)
        {
            if (target.HasAssignment)
            {
                UpdateTargetCompatibilityStatus(target);
            }
            else
            {
                target.CompatibilityLevel = null;
                target.CompatibilitySummary = null;
            }
        }

        UpdateSelectedCompatibilityReport();
    }

    private FontCompatibilityReport? UpdateTargetCompatibilityStatus(MatcherTargetFontItem? target)
    {
        if (target is null || !target.HasAssignment)
        {
            if (target is not null)
            {
                target.CompatibilityLevel = null;
                target.CompatibilitySummary = null;
            }

            return null;
        }

        FontCompatibilityReport report = ValidateTargetCompatibility(target);
        target.CompatibilityLevel = report.Level;
        target.CompatibilitySummary = BuildCompatibilityDetailText(report);
        return report;
    }

    private void UpdateSelectedCompatibilityReport()
    {
        if (SelectedTarget is { HasAssignment: true })
        {
            FontCompatibilityReport report = ValidateTargetCompatibility(SelectedTarget, ReplacementPreviewText);
            SelectedTarget.CompatibilityLevel = report.Level;
            SelectedTarget.CompatibilitySummary = BuildCompatibilityDetailText(report);
            _selectedCompatibilityReport = report;
        }
        else
        {
            _selectedCompatibilityReport = UpdateTargetCompatibilityStatus(SelectedTarget);
        }

        OnPropertyChanged(nameof(ShowCompatibilityBanner));
        OnPropertyChanged(nameof(IsCompatibilityPass));
        OnPropertyChanged(nameof(IsCompatibilityWarning));
        OnPropertyChanged(nameof(IsCompatibilityError));
        OnPropertyChanged(nameof(HasRecommendedScale));
        OnPropertyChanged(nameof(AutoMatchScaleLabel));
        OnPropertyChanged(nameof(CompatibilityBadgeText));
        OnPropertyChanged(nameof(CompatibilityStatusTitle));
        OnPropertyChanged(nameof(CompatibilityDetailText));
        _autoMatchScaleCommand.RaiseCanExecuteChanged();
    }

    private FontCompatibilityReport ValidateTargetCompatibility(MatcherTargetFontItem target, string? customPreviewText = null)
    {
        string targetLang = _previewLanguageCode;
        string previewKey = customPreviewText ?? string.Empty;
        string origKey = ActiveGame is not null && target.SourceEntry is not null
            ? $"{ActiveGame.GameId}:{target.SourceEntry.Entry.Id}"
            : "none";
        string cacheKey = $"{target.AssignedFontPath}|{targetLang}|{origKey}|{previewKey}";

        if (_compatibilityCache.TryGetValue(cacheKey, out FontCompatibilityReport? cached))
        {
            return cached;
        }

        ExtractedFontMetrics? origMetrics = ActiveGame is not null && target.SourceEntry is not null
            ? LoadMetricsCached(ActiveGame.GameId, target.SourceEntry)
            : null;
        string? origTtfPath = target.SourceEntry?.TtfFullPath;

        FontCompatibilityReport report = FontCompatibilityValidator.Validate(
            target.AssignedFontPath,
            targetLang,
            origMetrics,
            origTtfPath,
            customPreviewText);
        _compatibilityCache[cacheKey] = report;
        return report;
    }

    private string BuildCompatibilityDetailText(FontCompatibilityReport report)
    {
        var parts = new List<string>();

        if (report.IsContainerValid)
        {
            parts.Add(report.GdiVerified
                ? _loc.Format("Matcher.Compat.GdiOk", report.FormatLabel)
                : _loc.Format("Matcher.Compat.GdiNotChecked", report.FormatLabel));

            LanguageMissingGlyphsResult cov = report.TargetLanguageCoverage;
            if (cov.TotalProbeChars > 0)
            {
                if (cov.MissingCharacters.Count == 0)
                {
                    parts.Add(_loc.Format("Matcher.Compat.CoverageOkFormat", cov.DisplayName, cov.SupportedChars, cov.TotalProbeChars));
                }
                else
                {
                    string missingJoined = string.Join(" ", cov.MissingCharacters);
                    parts.Add(_loc.Format("Matcher.Compat.MissingGlyphsFormat", cov.DisplayName, cov.SupportedChars, cov.TotalProbeChars, missingJoined));
                }
            }
        }

        foreach (FontCompatibilityIssue issue in report.Issues)
        {
            if (issue.Code == FontCompatibilityIssueCode.MissingTargetLanguageGlyphs)
            {
                continue; // Already included with explicit missing characters above.
            }

            string text = FormatCompatibilityIssue(issue);
            if (!string.IsNullOrEmpty(text))
            {
                parts.Add(text);
            }
        }

        if (report.IsContainerValid && report.RecommendedScale is double recScale)
        {
            double recLine = report.RecommendedLineHeightScale ?? 1.0;
            parts.Add(_loc.Format("Matcher.Compat.RecommendScaleFormat", recScale, recLine));
        }

        return string.Join("  ·  ", parts);
    }

    private string FormatCompatibilityIssue(FontCompatibilityIssue issue) => issue.Code switch
    {
        FontCompatibilityIssueCode.FileMissing => _loc.Get("Matcher.Compat.Issue.FileMissing"),
        FontCompatibilityIssueCode.InvalidHeader => _loc.Format("Matcher.Compat.Issue.InvalidHeader", issue.Detail),
        FontCompatibilityIssueCode.UnsupportedContainer => _loc.Get("Matcher.Compat.Issue.UnsupportedContainer"),
        FontCompatibilityIssueCode.EmptyCodepoints => _loc.Get("Matcher.Compat.Issue.EmptyCodepoints"),
        FontCompatibilityIssueCode.MissingNameTable => _loc.Get("Matcher.Compat.Issue.MissingNameTable"),
        FontCompatibilityIssueCode.FamilyNameTooLongForGdi => _loc.Format("Matcher.Compat.Issue.FamilyNameTooLongForGdi", issue.Detail),
        FontCompatibilityIssueCode.GdiLoadFailed => _loc.Format("Matcher.Compat.Issue.GdiLoadFailed", issue.Detail),
        FontCompatibilityIssueCode.GdiFallbackSubstituted => _loc.Format("Matcher.Compat.Issue.GdiFallbackSubstituted", issue.Detail),
        FontCompatibilityIssueCode.GdiGlyphOutlineFailed => _loc.Format("Matcher.Compat.Issue.GdiGlyphOutlineFailed", issue.Detail),
        FontCompatibilityIssueCode.MissingPreviewTextGlyphs => _loc.Format("Matcher.Compat.Issue.MissingPreviewTextGlyphs", issue.Detail),
        _ => issue.Detail
    };

    private static double EstimatePreviewCanvasWidth(string? text, double fontSize)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 340.0;
        }

        int maxLineLen = 0;
        foreach (string line in text.Split('\n'))
        {
            if (line.Length > maxLineLen)
            {
                maxLineLen = line.Length;
            }
        }

        return Math.Max(340.0, 48.0 + maxLineLen * fontSize * 1.15);
    }

    private void NotifyPreviewLanguageFlags()
    {
        OnPropertyChanged(nameof(IsPreviewEn));
        OnPropertyChanged(nameof(IsPreviewVi));
        OnPropertyChanged(nameof(IsPreviewZh));
        OnPropertyChanged(nameof(IsPreviewRu));
        OnPropertyChanged(nameof(IsPreviewJa));
        OnPropertyChanged(nameof(IsPreviewKo));
    }

    private static string ResolveSampleLanguageCode(string? code)
    {
        if (!string.IsNullOrWhiteSpace(code) && LocalizedNewGameSamples.ContainsKey(code))
        {
            return LocalizedNewGameSamples.Keys.First(k => k.Equals(code, StringComparison.OrdinalIgnoreCase));
        }

        return "en";
    }

    private static string GetLocalizedSample(string code)
        => LocalizedNewGameSamples.TryGetValue(code, out string? sample) ? sample : "New Game";
}
