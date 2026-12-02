using System.IO;
using AnyFontUnity.Core.Detection;
using AnyFontUnity.Core.Extraction;
using AnyFontUnity.Core.Management;
using AnyFontUnity.Core.Probing;
using AnyFontUnity.UI.Localization;

namespace AnyFontUnity.UI.ViewModels;

/// <summary>
/// Presentation wrapper combining persisted <see cref="GameLibraryEntry"/> metadata
/// with live <see cref="UnityGameInfo"/> state detected on disk.
/// </summary>
public sealed class GameItemViewModel : ObservableObject
{
    private readonly LocalizationService _loc = LocalizationService.Instance;
    private readonly FontCacheStore? _cacheStore;
    private GameLibraryEntry _entry;
    private UnityGameInfo? _gameInfo;
    private bool _isGameRunning;
    private bool _isMissingOnDisk;
    private bool _hasScannedFonts;
    private bool _isSelected;
    private IReadOnlyList<string> _protectedDlls = [];

    public GameItemViewModel(GameLibraryEntry entry, FontCacheStore? cacheStore = null)
    {
        _entry = entry ?? throw new ArgumentNullException(nameof(entry));
        _cacheStore = cacheStore;
        RefreshDetection();
    }

    public GameLibraryEntry Entry
    {
        get => _entry;
        private set
        {
            if (SetProperty(ref _entry, value))
            {
                OnPropertyChanged(nameof(GameId));
                OnPropertyChanged(nameof(DisplayName));
                OnPropertyChanged(nameof(GameDirectory));
                OnPropertyChanged(nameof(ExecutablePath));
                OnPropertyChanged(nameof(CompanyDisplay));
                OnPropertyChanged(nameof(AddedAtDisplay));
            }
        }
    }

    public UnityGameInfo? GameInfo
    {
        get => _gameInfo;
        private set
        {
            if (SetProperty(ref _gameInfo, value))
            {
                NotifyComputedProperties();
            }
        }
    }

    public bool IsGameRunning
    {
        get => _isGameRunning;
        private set
        {
            if (SetProperty(ref _isGameRunning, value))
            {
                OnPropertyChanged(nameof(CanRemovePatch));
            }
        }
    }

    public bool IsMissingOnDisk
    {
        get => _isMissingOnDisk;
        private set
        {
            if (SetProperty(ref _isMissingOnDisk, value))
            {
                OnPropertyChanged(nameof(CanOpenFolder));
                OnPropertyChanged(nameof(CanRemovePatch));
            }
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public bool HasScannedFonts
    {
        get => _hasScannedFonts;
        private set
        {
            if (SetProperty(ref _hasScannedFonts, value))
            {
                OnPropertyChanged(nameof(CanQuickPatch));
                OnPropertyChanged(nameof(ApplyPatchButtonTooltip));
            }
        }
    }

    public string GameId => Entry.GameId;
    public string DisplayName => GameInfo?.DisplayName ?? Entry.DisplayName;
    public string GameDirectory => GameInfo?.GameDirectory ?? Entry.GameDirectory;
    public string ExecutablePath => GameInfo?.ExecutablePath ?? Entry.ExecutablePath;
    public bool IsPatched => GameInfo?.PatchStatus.IsPatched == true;
    public bool CanOpenFolder => Directory.Exists(GameDirectory);
    public bool CanScanFonts => !IsMissingOnDisk && GameInfo is not null;
    public bool CanQuickPatch => !IsMissingOnDisk && GameInfo is not null && HasScannedFonts;
    public string ApplyPatchButtonTooltip => HasScannedFonts
        ? _loc.Get("Library.ApplyPatchTooltip")
        : _loc.Get("Library.ApplyPatchNeedScanTooltip");
    public bool CanLaunchGame => !IsMissingOnDisk && File.Exists(ExecutablePath);
    public bool CanRemovePatch => !IsMissingOnDisk && IsPatched;

    public override string ToString() => $"{DisplayName} ({ArchBadge})";

    public bool HasProtectedThirdPartyDlls => _protectedDlls.Count > 0;

    public string CompanyDisplay
    {
        get
        {
            string? company = GameInfo?.CompanyName ?? Entry.CompanyName;
            return string.IsNullOrWhiteSpace(company) ? _loc.Get("Library.CompanyUnknown") : company;
        }
    }

    public string AddedAtDisplay => _loc.Format("Library.AddedAtFormat", Entry.AddedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));

    public string UnityVersionBadge
    {
        get
        {
            if (GameInfo is null)
            {
                return _loc.Get("Badge.MissingOnDisk");
            }

            UnityVersionInfo v = GameInfo.UnityVersion;
            string cleanVersion = v.DisplayName.StartsWith("Unity ", StringComparison.OrdinalIgnoreCase)
                ? v.DisplayName[6..].Trim()
                : v.DisplayName;

            return v.EstimatedReleaseYear.HasValue
                ? _loc.Format("Badge.UnityVersionWithYearFormat", cleanVersion, v.EstimatedReleaseYear.Value)
                : _loc.Format("Badge.UnityVersionFormat", cleanVersion);
        }
    }

    public string ArchBadge => GameInfo?.Architecture switch
    {
        GameArchitecture.X64 => "x64",
        GameArchitecture.X86 => "x86",
        GameArchitecture.Arm64 => "ARM64",
        _ => _loc.Get("Badge.ArchUnknown")
    };

    public string BackendBadge => GameInfo?.Backend.VariantLabel ?? "Unknown";

    public string TextEngineBadge => GameInfo?.TextEngine.SummaryLabel ?? "Unknown";

    public string MetadataSummaryLine => GameInfo is null
        ? _loc.Get("Badge.MissingOnDisk")
        : $"{UnityVersionBadge}  •  {ArchBadge}  •  {BackendBadge}  •  {TextEngineBadge}";

    public string PatchStatusBadge
    {
        get
        {
            if (IsMissingOnDisk || GameInfo is null)
            {
                return _loc.Get("Badge.MissingOnDisk");
            }

            if (!GameInfo.PatchStatus.IsPatched)
            {
                return _loc.Get("Badge.Clean");
            }

            string? active = GameInfo.PatchStatus.ActiveProxyDll;
            return !string.IsNullOrWhiteSpace(active)
                ? _loc.Format("Badge.PatchedFormat", active)
                : _loc.Get("Badge.PatchedGeneric");
        }
    }

    public string ThirdPartyProtectedBadge => HasProtectedThirdPartyDlls
        ? _loc.Format("Badge.ThirdPartyProtectedFormat", string.Join(", ", _protectedDlls))
        : string.Empty;

    public void UpdateEntry(GameLibraryEntry entry)
    {
        Entry = entry;
    }

    public void RefreshScanState()
    {
        HasScannedFonts = _cacheStore?.HasManifest(Entry.GameId) == true;
    }

    public void RefreshDetection()
    {
        RefreshScanState();

        if (!File.Exists(Entry.ExecutablePath))
        {
            _protectedDlls = [];
            IsMissingOnDisk = true;
            IsGameRunning = false;
            GameInfo = null;
            NotifyComputedProperties();
            return;
        }

        GameDetectionResult detected = UnityGameDetector.Detect(Entry.ExecutablePath);
        if (!detected.IsSuccess || detected.GameInfo is null)
        {
            _protectedDlls = [];
            IsMissingOnDisk = true;
            IsGameRunning = false;
            GameInfo = null;
            NotifyComputedProperties();
            return;
        }

        IsMissingOnDisk = false;
        GameInfo = detected.GameInfo;
        IsGameRunning = RuntimeProbeSession.IsGameProcessRunning(detected.GameInfo);
        _protectedDlls = PatchRemovalService.PreviewRemoval(detected.GameInfo).PreservedThirdPartyDlls;
        NotifyComputedProperties();
    }

    public void RefreshLocalizedText()
    {
        NotifyComputedProperties();
    }

    public bool MatchesFilter(string filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
        {
            return true;
        }

        string query = filter.Trim();
        return DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
               || CompanyDisplay.Contains(query, StringComparison.OrdinalIgnoreCase)
               || ExecutablePath.Contains(query, StringComparison.OrdinalIgnoreCase)
               || UnityVersionBadge.Contains(query, StringComparison.OrdinalIgnoreCase)
               || BackendBadge.Contains(query, StringComparison.OrdinalIgnoreCase)
               || TextEngineBadge.Contains(query, StringComparison.OrdinalIgnoreCase)
               || ArchBadge.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void NotifyComputedProperties()
    {
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(GameDirectory));
        OnPropertyChanged(nameof(ExecutablePath));
        OnPropertyChanged(nameof(CompanyDisplay));
        OnPropertyChanged(nameof(AddedAtDisplay));
        OnPropertyChanged(nameof(UnityVersionBadge));
        OnPropertyChanged(nameof(ArchBadge));
        OnPropertyChanged(nameof(BackendBadge));
        OnPropertyChanged(nameof(TextEngineBadge));
        OnPropertyChanged(nameof(MetadataSummaryLine));
        OnPropertyChanged(nameof(PatchStatusBadge));
        OnPropertyChanged(nameof(IsPatched));
        OnPropertyChanged(nameof(HasScannedFonts));
        OnPropertyChanged(nameof(CanOpenFolder));
        OnPropertyChanged(nameof(CanScanFonts));
        OnPropertyChanged(nameof(CanQuickPatch));
        OnPropertyChanged(nameof(ApplyPatchButtonTooltip));
        OnPropertyChanged(nameof(CanLaunchGame));
        OnPropertyChanged(nameof(CanRemovePatch));
        OnPropertyChanged(nameof(HasProtectedThirdPartyDlls));
        OnPropertyChanged(nameof(ThirdPartyProtectedBadge));
    }
}
