using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using AnyFontUnity.Core;
using AnyFontUnity.Core.Management;
using AnyFontUnity.UI.Localization;
using AnyFontUnity.UI.Services;

namespace AnyFontUnity.UI.ViewModels;

public sealed class ChoiceOption<T> : ObservableObject
{
    private string _displayName;

    public ChoiceOption(T value, string displayName)
    {
        Value = value;
        _displayName = displayName;
    }

    public T Value { get; }

    public string DisplayName
    {
        get => _displayName;
        set => SetProperty(ref _displayName, value);
    }

    public override string ToString() => DisplayName;
}

public sealed record LocaleChoiceOption(string Code, string NativeName, string EnglishName, string Author)
{
    public string DisplayLabel => string.Equals(NativeName, EnglishName, StringComparison.OrdinalIgnoreCase)
        ? NativeName
        : $"{NativeName} ({EnglishName})";

    public override string ToString() => DisplayLabel;
}

public sealed record DiagnosticCheckItem(string RelativePath, bool Exists, string StatusLabel);

public sealed class SettingsViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly Action<AppThemeMode> _applyThemeCallback;
    private readonly Action<string> _applyLanguageCallback;
    private readonly Action _saveSettingsCallback;
    private readonly Action _factoryResetCallback;
    private readonly Action? _checkUpdatesCallback;
    private readonly Action? _viewUpdatesHistoryCallback;
    private readonly ToastService _toastService;
    private readonly LocalizationService _loc = LocalizationService.Instance;

    private bool _isSynchronizing;
    private AppThemeMode _selectedThemeMode;
    private string _selectedLanguageCode;
    private string _selectedProxyDll;
    private UpdateCheckResult? _latestUpdateResult;
    private bool _isCheckingUpdates;

    public SettingsViewModel(
        AppSettings settings,
        Action<AppThemeMode> applyThemeCallback,
        Action<string> applyLanguageCallback,
        Action saveSettingsCallback,
        Action factoryResetCallback,
        ToastService toastService,
        Action? checkUpdatesCallback = null,
        Action? viewUpdatesHistoryCallback = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _applyThemeCallback = applyThemeCallback ?? throw new ArgumentNullException(nameof(applyThemeCallback));
        _applyLanguageCallback = applyLanguageCallback ?? throw new ArgumentNullException(nameof(applyLanguageCallback));
        _saveSettingsCallback = saveSettingsCallback ?? throw new ArgumentNullException(nameof(saveSettingsCallback));
        _factoryResetCallback = factoryResetCallback ?? throw new ArgumentNullException(nameof(factoryResetCallback));
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));
        _checkUpdatesCallback = checkUpdatesCallback;
        _viewUpdatesHistoryCallback = viewUpdatesHistoryCallback;

        _selectedThemeMode = _settings.ThemeMode;
        _selectedLanguageCode = _loc.CurrentLanguageCode;
        _selectedProxyDll = _settings.PreferredProxyDll;

        OpenLocalesFolderCommand = new RelayCommand(() => OpenDirectory(_loc.LocalesDirectory));
        OpenConfigFolderCommand = new RelayCommand(() => OpenDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config")));
        RefreshDiagnosticsCommand = new RelayCommand(RefreshDiagnostics);
        FactoryResetCommand = new RelayCommand(_factoryResetCallback);
        CheckUpdatesCommand = new RelayCommand(() => _checkUpdatesCallback?.Invoke());
        ViewUpdatesHistoryCommand = new RelayCommand(() => _viewUpdatesHistoryCallback?.Invoke());

        ThemeOptions.Add(new ChoiceOption<AppThemeMode>(AppThemeMode.System, _loc.Get("Settings.ThemeSystem")));
        ThemeOptions.Add(new ChoiceOption<AppThemeMode>(AppThemeMode.Dark, _loc.Get("Settings.ThemeDark")));
        ThemeOptions.Add(new ChoiceOption<AppThemeMode>(AppThemeMode.Light, _loc.Get("Settings.ThemeLight")));

        ProxyOptions.Add(new ChoiceOption<string>("auto", _loc.Get("Settings.ProxyAuto")));
        ProxyOptions.Add(new ChoiceOption<string>("winhttp.dll", _loc.Get("Settings.ProxyWinhttp")));
        ProxyOptions.Add(new ChoiceOption<string>("version.dll", _loc.Get("Settings.ProxyVersion")));

        RebuildLocaleOptions();
        RefreshDiagnostics();
    }

    public ObservableCollection<ChoiceOption<AppThemeMode>> ThemeOptions { get; } = [];
    public ObservableCollection<LocaleChoiceOption> LocaleOptions { get; } = [];
    public ObservableCollection<ChoiceOption<string>> ProxyOptions { get; } = [];
    public ObservableCollection<DiagnosticCheckItem> Diagnostics { get; } = [];

    public ICommand OpenLocalesFolderCommand { get; }
    public ICommand OpenConfigFolderCommand { get; }
    public ICommand RefreshDiagnosticsCommand { get; }
    public ICommand FactoryResetCommand { get; }
    public ICommand CheckUpdatesCommand { get; }
    public ICommand ViewUpdatesHistoryCommand { get; }

    public bool HasAvailableUpdate => _latestUpdateResult is { HasUpdate: true };

    public string CurrentVersionAndStatusText
    {
        get
        {
            string currentVer = $"v{BuildInfo.Version}";
            if (_isCheckingUpdates)
            {
                return _loc.Format("Settings.UpdatesCheckingFormat", currentVer);
            }

            if (_latestUpdateResult is null)
            {
                return _loc.Format("Settings.UpdatesReadyFormat", currentVer);
            }

            if (!_latestUpdateResult.Success)
            {
                return _loc.Format("Settings.UpdatesCheckErrorFormat", currentVer);
            }

            if (_latestUpdateResult.LatestUpdate is { } latest)
            {
                return _loc.Format("Settings.UpdatesAvailableFormat", currentVer, $"v{latest.NormalizedVersion}");
            }

            return _loc.Format("Settings.UpdatesUpToDateFormat", currentVer);
        }
    }

    public AppThemeMode SelectedThemeMode
    {
        get => _selectedThemeMode;
        set
        {
            if (SetProperty(ref _selectedThemeMode, value) && !_isSynchronizing)
            {
                _settings.ThemeMode = value;
                _applyThemeCallback(value);
                _saveSettingsCallback();
                _toastService.ShowSuccess(_loc.Format("Toast.ThemeChanged", GetThemeDisplayName(value)));
            }
        }
    }

    public string SelectedLanguageCode
    {
        get => _selectedLanguageCode;
        set
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            if (SetProperty(ref _selectedLanguageCode, value) && !_isSynchronizing)
            {
                _settings.LanguageCode = value;
                _applyLanguageCallback(value);
                _saveSettingsCallback();

                LocaleChoiceOption? chosen = LocaleOptions.FirstOrDefault(o =>
                    string.Equals(o.Code, value, StringComparison.OrdinalIgnoreCase));
                _toastService.ShowSuccess(_loc.Format("Toast.LanguageChanged", chosen?.NativeName ?? value));
            }
        }
    }

    public string SelectedProxyDll
    {
        get => _selectedProxyDll;
        set
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            if (SetProperty(ref _selectedProxyDll, value) && !_isSynchronizing)
            {
                _settings.PreferredProxyDll = value;
                _saveSettingsCallback();
                _toastService.ShowInfo(_loc.Get("Toast.SettingsSaved"));
            }
        }
    }

    public string CurrentLocaleAuthorLine
    {
        get
        {
            LocaleChoiceOption? current = LocaleOptions.FirstOrDefault(o =>
                string.Equals(o.Code, SelectedLanguageCode, StringComparison.OrdinalIgnoreCase));
            return current is not null
                ? _loc.Format("Settings.LanguageAuthorFormat", current.Author, current.Code)
                : string.Empty;
        }
    }

    public string DiagnosticsSummaryText
    {
        get
        {
            int ready = Diagnostics.Count(d => d.Exists);
            return _loc.Format("Settings.DiagnosticsSummaryFormat", ready, Diagnostics.Count, LocaleOptions.Count);
        }
    }

    public void UpdateCheckState(UpdateCheckResult? result, bool isChecking)
    {
        _latestUpdateResult = result;
        _isCheckingUpdates = isChecking;
        OnPropertyChanged(nameof(HasAvailableUpdate));
        OnPropertyChanged(nameof(CurrentVersionAndStatusText));
    }

    public void SyncFromExternalThemeChange(AppThemeMode mode)
    {
        _isSynchronizing = true;
        try
        {
            SelectedThemeMode = mode;
        }
        finally
        {
            _isSynchronizing = false;
        }
    }

    public void RefreshLocalization()
    {
        ThemeOptions[0].DisplayName = _loc.Get("Settings.ThemeSystem");
        ThemeOptions[1].DisplayName = _loc.Get("Settings.ThemeDark");
        ThemeOptions[2].DisplayName = _loc.Get("Settings.ThemeLight");

        ProxyOptions[0].DisplayName = _loc.Get("Settings.ProxyAuto");
        ProxyOptions[1].DisplayName = _loc.Get("Settings.ProxyWinhttp");
        ProxyOptions[2].DisplayName = _loc.Get("Settings.ProxyVersion");

        _isSynchronizing = true;
        try
        {
            SelectedThemeMode = _settings.ThemeMode;
            SelectedLanguageCode = _loc.CurrentLanguageCode;
            SelectedProxyDll = _settings.PreferredProxyDll;
        }
        finally
        {
            _isSynchronizing = false;
        }

        RefreshDiagnostics();
        OnPropertyChanged(nameof(CurrentLocaleAuthorLine));
        OnPropertyChanged(nameof(CurrentVersionAndStatusText));
    }

    public void RefreshDiagnostics()
    {
        _loc.ReloadCatalog();
        if (LocaleOptions.Count != _loc.AvailableLocales.Count)
        {
            _isSynchronizing = true;
            try
            {
                RebuildLocaleOptions();
                SelectedLanguageCode = _loc.CurrentLanguageCode;
            }
            finally
            {
                _isSynchronizing = false;
            }
        }

        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        Diagnostics.Clear();

        string okLabel = _loc.Get("Settings.DiagnosticsStatusOk");
        string missingLabel = _loc.Get("Settings.DiagnosticsStatusMissing");

        foreach (string relPath in BuildInfo.GetExpectedCoreFiles())
        {
            string full = Path.Combine(baseDir, relPath.Replace('/', Path.DirectorySeparatorChar));
            bool exists = File.Exists(full);
            Diagnostics.Add(new DiagnosticCheckItem(relPath, exists, exists ? okLabel : missingLabel));
        }

        foreach (string folder in BuildInfo.GetExpectedWorkspaceFolders())
        {
            string full = Path.Combine(baseDir, folder);
            bool exists = Directory.Exists(full);
            Diagnostics.Add(new DiagnosticCheckItem($"{folder}/", exists, exists ? okLabel : missingLabel));
        }

        OnPropertyChanged(nameof(DiagnosticsSummaryText));
        OnPropertyChanged(nameof(CurrentLocaleAuthorLine));
    }

    private void RebuildLocaleOptions()
    {
        LocaleOptions.Clear();
        foreach (LocalePack pack in _loc.AvailableLocales)
        {
            LocaleOptions.Add(new LocaleChoiceOption(
                pack.Meta.Code,
                pack.Meta.NativeName,
                pack.Meta.EnglishName,
                pack.Meta.Author));
        }
    }

    private string GetThemeDisplayName(AppThemeMode mode) => mode switch
    {
        AppThemeMode.Dark => _loc.Get("Settings.ThemeDark"),
        AppThemeMode.Light => _loc.Get("Settings.ThemeLight"),
        _ => _loc.Get("Settings.ThemeSystem")
    };

    private void OpenDirectory(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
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
}
