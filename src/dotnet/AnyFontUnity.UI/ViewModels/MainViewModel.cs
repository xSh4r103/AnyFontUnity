using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Input;
using AnyFontUnity.Core;
using AnyFontUnity.Core.Contracts;
using AnyFontUnity.Core.Detection;
using AnyFontUnity.Core.Extraction;
using AnyFontUnity.Core.Fonts;
using AnyFontUnity.Core.Management;
using AnyFontUnity.UI.Localization;
using AnyFontUnity.UI.Services;
using AnyFontUnity.UI.Themes;
using AnyFontUnity.UI.Views;

namespace AnyFontUnity.UI.ViewModels;

public enum AppPage
{
    Library = 0,
    Scanner = 1,
    Matcher = 2,
    Textures = 3,
    Guide = 4,
    Settings = 5
}

public sealed class MainViewModel : ObservableObject
{
    private const string GitHubRepoUrl = "https://github.com/xSh4r103/AnyFontUnity";
    private const string AuthorDiscordUrl = "https://discord.com/users/1425047328003325992";

    private readonly AppSettingsStore _settingsStore;
    private readonly GameFontProfileStore _profileStore;
    private readonly ThemeService _themeService;
    private readonly DialogService _dialogService;
    private readonly LocalizationService _loc = LocalizationService.Instance;

    private AppPage _activePage = AppPage.Library;
    private bool _isDragOver;
    private bool _isSyncingSelection;
    private bool _isMainWindowReady;
    private bool _autoUpdatePopupShown;
    private bool _isShuttingDown;
    private FontEntryViewModel? _selectedFontForMatcher;
    private UpdateCheckResult? _latestUpdateResult;

    public event Action<double, double>? WindowBoundsResetRequested;

    public MainViewModel(
        AppSettings settings,
        AppSettingsStore settingsStore,
        GameLibraryStore libraryStore,
        FontCacheStore cacheStore,
        FontLibraryService fontLibraryService,
        FontPackService fontPackService,
        GameFontProfileStore profileStore,
        string coreBinariesRoot,
        ThemeService themeService,
        DialogService dialogService,
        ToastService toastService)
    {
        Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        ArgumentNullException.ThrowIfNull(cacheStore);
        ArgumentNullException.ThrowIfNull(fontLibraryService);
        ArgumentNullException.ThrowIfNull(fontPackService);
        _profileStore = profileStore ?? throw new ArgumentNullException(nameof(profileStore));
        ArgumentException.ThrowIfNullOrWhiteSpace(coreBinariesRoot);
        _themeService = themeService ?? throw new ArgumentNullException(nameof(themeService));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        ToastService = toastService ?? throw new ArgumentNullException(nameof(toastService));

        GameLibrary = new GameLibraryViewModel(
            libraryStore,
            Settings,
            profileStore,
            cacheStore,
            coreBinariesRoot,
            dialogService,
            toastService,
            Settings.LastSelectedGameId,
            OnSelectedGameChanged,
            OnScanGameRequested,
            OnOpenMatcherRequestedForGame,
            OnLibraryCollectionChanged,
            OnGameToolDataCleared,
            OnOpenTexturesRequestedForGame);

        FontScannerVm = new FontScannerViewModel(
            cacheStore,
            Settings,
            dialogService,
            toastService,
            () => GameLibrary.Games,
            OnSubpageActiveGameChanged,
            () => ActivePage = AppPage.Library,
            OnOpenMatcherForFont,
            () =>
            {
                GameLibrary.RefreshScanStates();
                FontMatcherVm?.ReloadCurrentGameTargets();
            });

        FontMatcherVm = new FontMatcherViewModel(
            cacheStore,
            fontLibraryService,
            fontPackService,
            profileStore,
            Settings,
            coreBinariesRoot,
            dialogService,
            toastService,
            () => GameLibrary.Games,
            OnSubpageActiveGameChanged,
            () => ActivePage = AppPage.Library,
            () => ActivePage = AppPage.Scanner,
            _ => GameLibrary.RefreshLibrarySummary(),
            id => TextureReplacerVm?.TryCaptureCurrentTextureRules(id));

        TextureReplacerVm = new TextureReplacerViewModel(
            new TextureCacheStore(cacheStore.CacheRootDirectory),
            profileStore,
            Settings,
            coreBinariesRoot,
            dialogService,
            toastService,
            () => GameLibrary.Games,
            OnSubpageActiveGameChanged,
            () => ActivePage = AppPage.Library,
            _ => GameLibrary.RefreshLibrarySummary(),
            id => FontMatcherVm?.TryCaptureCurrentFontRules(id));

        FontScannerVm.SyncLibraryGames(GameLibrary.SelectedGame);
        FontMatcherVm.SyncLibraryGames(GameLibrary.SelectedGame);
        TextureReplacerVm.SyncLibraryGames(GameLibrary.SelectedGame);

        SettingsVm = new SettingsViewModel(
            Settings,
            ApplyTheme,
            ApplyLanguage,
            SaveSettings,
            ExecuteFactoryReset,
            toastService,
            checkUpdatesCallback: () => OpenUpdatesDialog(forceRefresh: true));

        NavigateLibraryCommand = new RelayCommand(() => ActivePage = AppPage.Library);
        NavigateScannerCommand = new RelayCommand(() => ActivePage = AppPage.Scanner);
        NavigateMatcherCommand = new RelayCommand(() => ActivePage = AppPage.Matcher);
        NavigateTexturesCommand = new RelayCommand(() => ActivePage = AppPage.Textures);
        NavigateGuideCommand = new RelayCommand(() => ActivePage = AppPage.Guide);
        NavigateSettingsCommand = new RelayCommand(() => ActivePage = AppPage.Settings);
        CycleThemeCommand = new RelayCommand(CycleTheme);
        OpenGitHubCommand = new RelayCommand(() => OpenExternalUrl(GitHubRepoUrl));
        OpenBugReportCommand = new RelayCommand(ExecuteBugReportFlow);
        CheckAndOpenUpdatesCommand = new RelayCommand(() => OpenUpdatesDialog(forceRefresh: true));
        DismissToastCommand = new RelayCommand<ToastMessage>(toast =>
        {
            if (toast is not null)
            {
                ToastService.Dismiss(toast);
            }
        });

        _loc.LanguageChanged += (_, _) =>
        {
            GameLibrary.RefreshLocalization();
            FontScannerVm.RefreshLocalization();
            FontMatcherVm.RefreshLocalization();
            TextureReplacerVm.RefreshLocalization();
            SettingsVm.RefreshLocalization();
            NotifyNavigationProperties();
        };

        _themeService.ThemeChanged += (_, _) => OnPropertyChanged(nameof(ThemeQuickToggleGlyph));

        _ = CheckForUpdatesSilentlyOnStartupAsync();
    }

    public AppSettings Settings { get; }
    public GameLibraryViewModel GameLibrary { get; }
    public FontScannerViewModel FontScannerVm { get; }
    public FontMatcherViewModel FontMatcherVm { get; }
    public TextureReplacerViewModel TextureReplacerVm { get; }
    public SettingsViewModel SettingsVm { get; }
    public ToastService ToastService { get; }
    public ObservableCollection<ToastMessage> Toasts => ToastService.Toasts;

    public FontEntryViewModel? SelectedFontForMatcher
    {
        get => _selectedFontForMatcher;
        private set => SetProperty(ref _selectedFontForMatcher, value);
    }

    public string AppVersionText => $"v{BuildInfo.Version}";
    public bool HasAvailableUpdate => _latestUpdateResult is { HasUpdate: true };
    public string TitleBarUpdateButtonText => _latestUpdateResult?.LatestUpdate is { } latest
        ? _loc.Format("TitleBar.UpdatePillFormat", $"v{latest.NormalizedVersion}")
        : _loc.Get("TitleBar.UpdatePillFallback");

    public ICommand NavigateLibraryCommand { get; }
    public ICommand NavigateScannerCommand { get; }
    public ICommand NavigateMatcherCommand { get; }
    public ICommand NavigateTexturesCommand { get; }
    public ICommand NavigateGuideCommand { get; }
    public ICommand NavigateSettingsCommand { get; }
    public ICommand CycleThemeCommand { get; }
    public ICommand OpenGitHubCommand { get; }
    public ICommand OpenBugReportCommand { get; }
    public ICommand CheckAndOpenUpdatesCommand { get; }
    public ICommand DismissToastCommand { get; }

    public AppPage ActivePage
    {
        get => _activePage;
        set
        {
            if (SetProperty(ref _activePage, value))
            {
                NotifyNavigationProperties();
            }
        }
    }

    public bool IsLibraryActive
    {
        get => ActivePage == AppPage.Library;
        set { if (value) ActivePage = AppPage.Library; }
    }

    public bool IsScannerActive
    {
        get => ActivePage == AppPage.Scanner;
        set { if (value) ActivePage = AppPage.Scanner; }
    }

    public bool IsMatcherActive
    {
        get => ActivePage == AppPage.Matcher;
        set { if (value) ActivePage = AppPage.Matcher; }
    }

    public bool IsTexturesActive
    {
        get => ActivePage == AppPage.Textures;
        set { if (value) ActivePage = AppPage.Textures; }
    }

    public bool IsGuideActive
    {
        get => ActivePage == AppPage.Guide;
        set { if (value) ActivePage = AppPage.Guide; }
    }

    public bool IsSettingsActive
    {
        get => ActivePage == AppPage.Settings;
        set { if (value) ActivePage = AppPage.Settings; }
    }

    public bool IsDragOver
    {
        get => _isDragOver;
        set => SetProperty(ref _isDragOver, value);
    }

    public string ThemeQuickToggleGlyph => _themeService.EffectiveIsDark ? "☀" : "☾";

    public string SelectedGameBannerText => GameLibrary.SelectedGame is not null
        ? $"{GameLibrary.SelectedGame.DisplayName} ({GameLibrary.SelectedGame.ArchBadge})"
        : _loc.Get("Nav.NoGameSelected");

    public void HandleDroppedFiles(string[]? paths)
    {
        IsDragOver = false;
        if (paths is null || paths.Length == 0)
        {
            return;
        }

        string[] fontDrops = paths
            .Where(p => File.Exists(p) &&
                        (Path.GetExtension(p).Equals(".ttf", StringComparison.OrdinalIgnoreCase) ||
                         Path.GetExtension(p).Equals(".otf", StringComparison.OrdinalIgnoreCase)))
            .ToArray();

        if (ActivePage == AppPage.Matcher && fontDrops.Length > 0 && fontDrops.Length == paths.Length)
        {
            FontMatcherVm.ImportDroppedFonts(fontDrops);
            return;
        }

        string[] pngDrops = paths
            .Where(p => File.Exists(p) && Path.GetExtension(p).Equals(".png", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (ActivePage == AppPage.Textures && pngDrops.Length > 0 && pngDrops.Length == paths.Length)
        {
            TextureReplacerVm.ImportDroppedImage(pngDrops[0]);
            return;
        }

        ActivePage = AppPage.Library;
        GameLibrary.AddPaths(paths.Where(p => File.Exists(p) || Directory.Exists(p)));
    }

    public void PersistWindowBounds(double width, double height, bool isMaximized)
    {
        Settings.IsMaximized = isMaximized;
        if (!isMaximized && width >= 860 && height >= 580)
        {
            Settings.WindowWidth = width;
            Settings.WindowHeight = height;
        }

        SaveSettings();
    }

    private void OnSelectedGameChanged(GameItemViewModel? selected)
    {
        Settings.LastSelectedGameId = selected?.GameId;
        SelectedFontForMatcher = null;
        SaveSettings();

        if (!_isSyncingSelection)
        {
            _isSyncingSelection = true;
            try
            {
                FontScannerVm?.SyncLibraryGames(selected);
                FontMatcherVm?.SyncLibraryGames(selected);
                TextureReplacerVm?.SyncLibraryGames(selected);
            }
            finally
            {
                _isSyncingSelection = false;
            }
        }

        NotifyNavigationProperties();
    }

    private void OnSubpageActiveGameChanged(GameItemViewModel? selected)
    {
        if (_isSyncingSelection)
        {
            return;
        }

        _isSyncingSelection = true;
        try
        {
            if (!ReferenceEquals(GameLibrary.SelectedGame, selected))
            {
                GameLibrary.SelectedGame = selected;
            }

            FontScannerVm?.SyncLibraryGames(selected);
            FontMatcherVm?.SyncLibraryGames(selected);
            TextureReplacerVm?.SyncLibraryGames(selected);
        }
        finally
        {
            _isSyncingSelection = false;
        }

        NotifyNavigationProperties();
    }

    private void OnLibraryCollectionChanged()
    {
        if (!_isSyncingSelection)
        {
            FontScannerVm?.SyncLibraryGames(GameLibrary.SelectedGame);
            FontMatcherVm?.SyncLibraryGames(GameLibrary.SelectedGame);
            TextureReplacerVm?.SyncLibraryGames(GameLibrary.SelectedGame);
        }

        NotifyNavigationProperties();
    }

    private void OnGameToolDataCleared(string gameId)
    {
        if (GameLibrary.SelectedGame is null ||
            string.Equals(GameLibrary.SelectedGame.GameId, gameId, StringComparison.OrdinalIgnoreCase))
        {
            SelectedFontForMatcher = null;
        }

        GameLibrary.RefreshScanStates();
        FontScannerVm?.SyncLibraryGames(GameLibrary.SelectedGame);
        FontMatcherVm?.ReloadCurrentGameTargets();
        TextureReplacerVm?.ReloadCurrentGameTargets();
        NotifyNavigationProperties();
    }

    private void ExecuteFactoryReset()
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        WpfFontPreviewLoader.CleanupCurrentSession();

        ToolResetPreview preview = ToolResetService.PreviewReset(baseDir);
        string[] detailItems = preview.Folders
            .Select(f => $"• {f.FolderName}/  ({f.FileCount} · {FormatSizeMb(f.TotalBytes)})")
            .ToArray();

        bool confirmed = _dialogService.ShowConfirm(
            title: _loc.Get("Dialog.FactoryReset.Title"),
            message: _loc.Get("Dialog.FactoryReset.Message"),
            confirmText: _loc.Get("Dialog.FactoryReset.Confirm"),
            isDanger: true,
            detailItems: detailItems,
            noticeText: _loc.Get("Dialog.FactoryReset.NoticeSafe"));

        if (!confirmed)
        {
            return;
        }

        ToolResetResult result = ToolResetService.ExecuteReset(baseDir);
        if (!result.Success)
        {
            ToastService.ShowError(_loc.Format("Toast.FactoryResetFailed", result.ErrorMessage ?? "Unknown error"));
            return;
        }

        Settings.SchemaVersion = AppSettings.CurrentSchemaVersion;
        Settings.ThemeMode = AppThemeMode.System;
        Settings.PreferredProxyDll = "auto";
        Settings.LastSelectedGameId = null;
        Settings.IsMaximized = false;
        Settings.WindowWidth = AppSettings.DefaultWindowWidth;
        Settings.WindowHeight = AppSettings.DefaultWindowHeight;
        Settings.UpdateReminderSnoozedUntilUtc = null;
        WindowBoundsResetRequested?.Invoke(Settings.WindowWidth, Settings.WindowHeight);

        string defaultLang = AppSettingsStore.ResolveDefaultLanguage(CultureInfo.CurrentUICulture);
        string resolvedLang = _loc.SetLanguage(defaultLang);
        Settings.LanguageCode = resolvedLang;
        _themeService.ApplyTheme(Settings.ThemeMode);
        OnPropertyChanged(nameof(ThemeQuickToggleGlyph));

        SelectedFontForMatcher = null;
        _isSyncingSelection = true;
        try
        {
            GameLibrary.ReloadFromDisk();
            FontScannerVm.SyncLibraryGames(null);
            FontMatcherVm.ResetAfterFactoryCleanup();
            TextureReplacerVm.ResetAfterFactoryCleanup();
        }
        finally
        {
            _isSyncingSelection = false;
        }

        SettingsVm.RefreshLocalization();
        NotifyNavigationProperties();

        ToastService.ShowSuccess(_loc.Format("Toast.FactoryResetSuccess", result.DeletedFiles, FormatSizeMb(result.FreedBytes)));
    }

    private static string FormatSizeMb(long bytes)
    {
        double mb = bytes / (1024.0 * 1024.0);
        return $"{mb:0.0} MB";
    }

    private void OnScanGameRequested(GameItemViewModel game)
    {
        _isSyncingSelection = true;
        try
        {
            if (!ReferenceEquals(GameLibrary.SelectedGame, game))
            {
                GameLibrary.SelectedGame = game;
            }

            FontScannerVm.SyncLibraryGames(game);
            FontMatcherVm.SyncLibraryGames(game);
            TextureReplacerVm.SyncLibraryGames(game);
        }
        finally
        {
            _isSyncingSelection = false;
        }

        ActivePage = AppPage.Scanner;
        NotifyNavigationProperties();
    }

    private void OnOpenMatcherForFont(FontEntryViewModel fontEntry)
    {
        SelectedFontForMatcher = fontEntry;
        FontMatcherVm.SelectFontEntry(fontEntry);
        ActivePage = AppPage.Matcher;
        NotifyNavigationProperties();
        ToastService.ShowInfo(_loc.Format("Toast.MatcherFontQueued", fontEntry.DisplayName));
    }

    private void OnOpenMatcherRequestedForGame(GameItemViewModel game)
    {
        OnSubpageActiveGameChanged(game);
        ActivePage = AppPage.Matcher;
        NotifyNavigationProperties();
    }

    private void OnOpenTexturesRequestedForGame(GameItemViewModel game)
    {
        OnSubpageActiveGameChanged(game);
        ActivePage = AppPage.Textures;
        NotifyNavigationProperties();
    }

    private void ApplyTheme(AppThemeMode mode)
    {
        _themeService.ApplyTheme(mode);
        OnPropertyChanged(nameof(ThemeQuickToggleGlyph));
    }

    private void ApplyLanguage(string code)
    {
        string resolved = _loc.SetLanguage(code);
        Settings.LanguageCode = resolved;
    }

    private void CycleTheme()
    {
        AppThemeMode next = _themeService.ToggleLightDark();
        Settings.ThemeMode = next;
        SettingsVm.SyncFromExternalThemeChange(next);
        SaveSettings();

        string label = next == AppThemeMode.Dark
            ? _loc.Get("Settings.ThemeDark")
            : _loc.Get("Settings.ThemeLight");
        ToastService.ShowSuccess(_loc.Format("Toast.ThemeChanged", label));
    }

    private void SaveSettings()
    {
        try
        {
            _settingsStore.Save(Settings);
        }
        catch
        {
            // Keep UI responsive even if portable folder is read-only.
        }
    }

    private void OpenExternalUrl(string url)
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
            ToastService.ShowError(_loc.Format("Toast.OpenUrlFailed", ex.Message));
        }
    }

    private void ExecuteBugReportFlow()
    {
        BugReportDraft? draft = _dialogService.ShowBugReportDialog(GameLibrary.Games, GameLibrary.SelectedGame);
        if (draft is null)
        {
            return;
        }

        string scopeTag = draft.AttachGameInfo && draft.SelectedGame is not null
            ? SanitizeFileNameSegment(draft.SelectedGame.DisplayName)
            : "Tool";
        string defaultFileName = $"AnyFontUnity_BugReport_{scopeTag}_{DateTime.Now:yyyyMMdd_HHmm}.txt";

        string? savePath = _dialogService.SaveBugReportFile(defaultFileName);
        if (string.IsNullOrWhiteSpace(savePath))
        {
            return;
        }

        try
        {
            string reportContent = BuildBugReportContent(draft);
            File.WriteAllText(savePath, reportContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception ex)
        {
            ToastService.ShowError(_loc.Format("Toast.BugReportSaveFailed", ex.Message));
            return;
        }

        bool openDiscord = _dialogService.ShowConfirm(
            title: _loc.Get("BugReport.ConfirmSend.Title"),
            message: _loc.Get("BugReport.ConfirmSend.Message"),
            confirmText: _loc.Get("BugReport.ConfirmSend.Confirm"),
            isDanger: false,
            detailItems: [savePath],
            noticeText: _loc.Get("BugReport.ConfirmSend.Notice"));

        if (!openDiscord)
        {
            ToastService.ShowInfo(_loc.Format("Toast.BugReportSavedOnly", Path.GetFileName(savePath)));
            return;
        }

        OpenExternalUrl(AuthorDiscordUrl);
        TryRevealFileInExplorer(savePath);
        ToastService.ShowSuccess(_loc.Format("Toast.BugReportSavedAndOpened", Path.GetFileName(savePath)));
    }

    private string BuildBugReportContent(BugReportDraft draft)
    {
        var sb = new StringBuilder();
        sb.AppendLine("============================================================");
        sb.AppendLine($"AnyFontUnity Bug Report (v{BuildInfo.Version})");
        sb.AppendLine("============================================================");
        sb.AppendLine($"Created (Local): {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"OS Version     : {Environment.OSVersion}");
        sb.AppendLine($"Category       : {draft.Category}");
        sb.AppendLine($"Title          : {draft.Title}");
        sb.AppendLine();
        sb.AppendLine("--- Description ---");
        sb.AppendLine(draft.Description);

        if (draft.AttachGameInfo && draft.SelectedGame is { } game)
        {
            sb.AppendLine();
            sb.AppendLine("--- Attached Game Technical Info ---");
            sb.AppendLine($"Game Name      : {game.DisplayName}");
            sb.AppendLine($"Unity Version  : {FormatInvariantUnityVersion(game)}");
            sb.AppendLine($"Architecture   : {FormatInvariantArch(game)}");
            sb.AppendLine($"Backend        : {game.BackendBadge}");
            sb.AppendLine($"Text Engine    : {game.TextEngineBadge}");
            sb.AppendLine($"Patch Status   : {FormatInvariantPatchStatus(game)}");

            GameFontProfile? profile = _profileStore.Load(game.GameId);
            if (profile is not null)
            {
                sb.AppendLine($"Font Rules     : Default={(profile.DefaultFont.Enabled ? "ON" : "OFF")}, Mapped={profile.Mappings.Count(m => m.Enabled)}");
                sb.AppendLine($"Image Rules    : Mapped={profile.TextureMappings.Count(t => t.Enabled)}");
            }

            string logsDir = Path.Combine(game.GameDirectory, ContractConstants.GameSubdirName, ContractConstants.LogsSubdirName);
            AppendRecentLogTail(sb, Path.Combine(logsDir, "afu.log"), "afu.log", 50);
            AppendRecentLogTail(sb, Path.Combine(logsDir, "core.log"), "core.log", 60);
        }

        return sb.ToString();
    }

    private static void AppendRecentLogTail(StringBuilder sb, string logPath, string label, int maxLines)
    {
        if (!File.Exists(logPath))
        {
            return;
        }

        try
        {
            string[] tail = File.ReadLines(logPath).TakeLast(maxLines).ToArray();
            if (tail.Length > 0)
            {
                sb.AppendLine();
                sb.AppendLine($"--- Recent {label} ({tail.Length} line(s)) ---");
                foreach (string line in tail)
                {
                    sb.AppendLine(line);
                }
            }
        }
        catch
        {
            // Ignore transient log read failures when exporting user report.
        }
    }

    private static string FormatInvariantUnityVersion(GameItemViewModel game)
    {
        if (game.GameInfo is null)
        {
            return "Missing on disk";
        }

        UnityVersionInfo v = game.GameInfo.UnityVersion;
        string cleanVersion = v.DisplayName.StartsWith("Unity ", StringComparison.OrdinalIgnoreCase)
            ? v.DisplayName[6..].Trim()
            : v.DisplayName;

        return v.EstimatedReleaseYear.HasValue
            ? $"Unity {cleanVersion} ({v.EstimatedReleaseYear.Value})"
            : $"Unity {cleanVersion}";
    }

    private static string FormatInvariantArch(GameItemViewModel game) => game.GameInfo?.Architecture switch
    {
        GameArchitecture.X64 => "x64",
        GameArchitecture.X86 => "x86",
        GameArchitecture.Arm64 => "ARM64",
        _ => "Unknown"
    };

    private static string FormatInvariantPatchStatus(GameItemViewModel game)
    {
        if (game.IsMissingOnDisk || game.GameInfo is null)
        {
            return "Missing on disk";
        }

        if (!game.GameInfo.PatchStatus.IsPatched)
        {
            return "Clean";
        }

        string? active = game.GameInfo.PatchStatus.ActiveProxyDll;
        return !string.IsNullOrWhiteSpace(active)
            ? $"Patched ({active})"
            : "Patched";
    }

    private static string SanitizeFileNameSegment(string value)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        var cleaned = new StringBuilder(value.Length);
        foreach (char ch in value.Trim())
        {
            cleaned.Append(Array.IndexOf(invalid, ch) >= 0 || char.IsWhiteSpace(ch) ? '_' : ch);
        }

        string result = cleaned.ToString().Trim('_');
        return string.IsNullOrEmpty(result) ? "Game" : result;
    }

    private static void TryRevealFileInExplorer(string filePath)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{filePath}\"",
                UseShellExecute = true
            });
        }
        catch
        {
            // Browser launch already succeeded; Explorer highlight is best-effort convenience.
        }
    }

    private async Task CheckForUpdatesSilentlyOnStartupAsync()
    {
        try
        {
            SettingsVm.UpdateCheckState(_latestUpdateResult, isChecking: true);
            UpdateCheckResult result = await AppUpdateService.CheckForUpdatesAsync(BuildInfo.Version).ConfigureAwait(false);

            void Apply()
            {
                ApplyUpdateCheckResult(result);
            }

            if (Application.Current?.Dispatcher is { } dispatcher)
            {
                await dispatcher.InvokeAsync(Apply);
            }
            else
            {
                Apply();
            }
        }
        catch
        {
            // Startup check is strictly silent when offline or blocked.
        }
    }

    public void NotifyMainWindowShown()
    {
        if (!_isMainWindowReady)
        {
            _isMainWindowReady = true;
            TryTriggerStartupAutoUpdatePopup();
        }
    }

    public void NotifyMainWindowClosing()
    {
        _isShuttingDown = true;
    }

    private void ApplyUpdateCheckResult(UpdateCheckResult result)
    {
        _latestUpdateResult = result;
        SettingsVm.UpdateCheckState(result, isChecking: false);
        OnPropertyChanged(nameof(HasAvailableUpdate));
        OnPropertyChanged(nameof(TitleBarUpdateButtonText));
        TryTriggerStartupAutoUpdatePopup();
    }

    private void TryTriggerStartupAutoUpdatePopup()
    {
        if (_autoUpdatePopupShown || _isShuttingDown || !_isMainWindowReady)
        {
            return;
        }

        if (_latestUpdateResult is not { HasUpdate: true } ||
            !Settings.ShouldShowAutoUpdateReminder(DateTimeOffset.UtcNow))
        {
            return;
        }

        Window? mainWin = Application.Current?.MainWindow;
        if (mainWin is null || !mainWin.IsVisible)
        {
            return;
        }

        _autoUpdatePopupShown = true;
        mainWin.Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background,
            () =>
            {
                if (!_isShuttingDown && mainWin.IsVisible)
                {
                    OpenUpdatesDialog(forceRefresh: false);
                }
            });
    }

    private void OpenUpdatesDialog(bool forceRefresh)
    {
        (bool restartRequested, bool snoozeOneDayRequested) = _dialogService.ShowUpdatesDialog(
            initialResult: _latestUpdateResult,
            checkImmediately: forceRefresh || _latestUpdateResult is null,
            toastService: ToastService,
            onCheckCompleted: ApplyUpdateCheckResult);

        if (snoozeOneDayRequested)
        {
            Settings.UpdateReminderSnoozedUntilUtc = DateTimeOffset.UtcNow.AddHours(24);
            SaveSettings();
            ToastService.ShowInfo(_loc.Get("Toast.UpdateSnoozedOneDay"));
        }

        if (restartRequested)
        {
            Application.Current?.Shutdown(0);
        }
    }

    private void NotifyNavigationProperties()
    {
        OnPropertyChanged(nameof(IsLibraryActive));
        OnPropertyChanged(nameof(IsScannerActive));
        OnPropertyChanged(nameof(IsMatcherActive));
        OnPropertyChanged(nameof(IsTexturesActive));
        OnPropertyChanged(nameof(IsGuideActive));
        OnPropertyChanged(nameof(IsSettingsActive));
        OnPropertyChanged(nameof(SelectedGameBannerText));
        OnPropertyChanged(nameof(HasAvailableUpdate));
        OnPropertyChanged(nameof(TitleBarUpdateButtonText));
    }
}
