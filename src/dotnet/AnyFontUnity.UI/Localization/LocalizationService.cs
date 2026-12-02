using System.ComponentModel;
using System.IO;
using AnyFontUnity.Core.Management;

namespace AnyFontUnity.UI.Localization;

/// <summary>
/// Provides live reactive localization bindings (<c>{Binding [Key], Source=...}</c>)
/// backed by external <c>locales/*.json</c> packs.
/// </summary>
public sealed class LocalizationService : INotifyPropertyChanged
{
    public static LocalizationService Instance { get; } = new();

    private LocalizationCatalog _catalog;
    private string _currentLanguageCode = "en";

    private LocalizationService()
    {
        string localesDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "locales");
        _catalog = LocalizationCatalog.LoadFromDirectory(localesDir);
        _currentLanguageCode = _catalog.ResolveAvailableCode("en");
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? LanguageChanged;

    public string LocalesDirectory => _catalog.LocalesDirectory;
    public IReadOnlyList<LocalePack> AvailableLocales => _catalog.Locales;

    public string CurrentLanguageCode
    {
        get => _currentLanguageCode;
        private set
        {
            if (!string.Equals(_currentLanguageCode, value, StringComparison.OrdinalIgnoreCase))
            {
                _currentLanguageCode = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentLanguageCode)));
            }
        }
    }

    public string this[string key] => Get(key);

    public string Get(string key) => _catalog.GetString(_currentLanguageCode, key);

    public string Format(string key, params object[] args) => _catalog.Format(_currentLanguageCode, key, args);

    public void ReloadCatalog(string? localesDirectory = null)
    {
        string targetDir = localesDirectory ?? _catalog.LocalesDirectory;
        _catalog = LocalizationCatalog.LoadFromDirectory(targetDir);
        _currentLanguageCode = _catalog.ResolveAvailableCode(_currentLanguageCode);
        NotifyAllBindings();
    }

    public string SetLanguage(string? requestedCode)
    {
        string resolved = _catalog.ResolveAvailableCode(requestedCode);
        CurrentLanguageCode = resolved;
        NotifyAllBindings();
        LanguageChanged?.Invoke(this, EventArgs.Empty);
        return resolved;
    }

    private void NotifyAllBindings()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AvailableLocales)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }
}
