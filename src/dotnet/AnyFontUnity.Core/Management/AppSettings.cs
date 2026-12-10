using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AnyFontUnity.Core.Management;

public enum AppThemeMode
{
    System = 0,
    Dark = 1,
    Light = 2
}

/// <summary>
/// Persisted application preferences stored under <c>config/settings.json</c>.
/// </summary>
public sealed class AppSettings
{
    public const int CurrentSchemaVersion = 2;
    public const double DefaultWindowWidth = 1560;
    public const double DefaultWindowHeight = 860;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public AppThemeMode ThemeMode { get; set; } = AppThemeMode.System;
    public string LanguageCode { get; set; } = "en";
    public string PreferredProxyDll { get; set; } = "auto";
    public string? LastSelectedGameId { get; set; }
    public double WindowWidth { get; set; } = DefaultWindowWidth;
    public double WindowHeight { get; set; } = DefaultWindowHeight;
    public bool IsMaximized { get; set; }
    public DateTimeOffset? UpdateReminderSnoozedUntilUtc { get; set; }

    public bool ShouldShowAutoUpdateReminder(DateTimeOffset utcNow)
        => !UpdateReminderSnoozedUntilUtc.HasValue || utcNow >= UpdateReminderSnoozedUntilUtc.Value;

    public AppSettings Clone() => new()
    {
        SchemaVersion = SchemaVersion,
        ThemeMode = ThemeMode,
        LanguageCode = LanguageCode,
        PreferredProxyDll = PreferredProxyDll,
        LastSelectedGameId = LastSelectedGameId,
        WindowWidth = WindowWidth,
        WindowHeight = WindowHeight,
        IsMaximized = IsMaximized,
        UpdateReminderSnoozedUntilUtc = UpdateReminderSnoozedUntilUtc
    };

    public AppSettings Normalize()
    {
        string lang = string.IsNullOrWhiteSpace(LanguageCode) ? "en" : LanguageCode.Trim();
        string proxy = PreferredProxyDll?.Trim().ToLowerInvariant() switch
        {
            "winhttp.dll" => "winhttp.dll",
            "version.dll" => "version.dll",
            _ => "auto"
        };

        return new AppSettings
        {
            SchemaVersion = SchemaVersion <= 0 ? CurrentSchemaVersion : SchemaVersion,
            ThemeMode = Enum.IsDefined(ThemeMode) ? ThemeMode : AppThemeMode.System,
            LanguageCode = lang,
            PreferredProxyDll = proxy,
            LastSelectedGameId = string.IsNullOrWhiteSpace(LastSelectedGameId) ? null : LastSelectedGameId.Trim(),
            WindowWidth = double.IsFinite(WindowWidth) && WindowWidth >= 940 ? Math.Min(WindowWidth, 3840) : DefaultWindowWidth,
            WindowHeight = double.IsFinite(WindowHeight) && WindowHeight >= 580 ? Math.Min(WindowHeight, 2160) : DefaultWindowHeight,
            IsMaximized = IsMaximized,
            UpdateReminderSnoozedUntilUtc = UpdateReminderSnoozedUntilUtc
        };
    }
}

/// <summary>
/// Loads and atomically saves <see cref="AppSettings"/> in <c>config/settings.json</c>.
/// </summary>
public sealed class AppSettingsStore
{
    public const string SettingsFileName = "settings.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public AppSettingsStore(string configDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configDirectory);
        ConfigDirectory = Path.GetFullPath(configDirectory);
        SettingsPath = Path.Combine(ConfigDirectory, SettingsFileName);
    }

    public string ConfigDirectory { get; }
    public string SettingsPath { get; }

    /// <summary>
    /// Maps an OS/UI culture to one of AnyFontUnity's shipped default UI locales.
    /// </summary>
    public static string ResolveDefaultLanguage(CultureInfo? culture = null)
    {
        CultureInfo effective = culture ?? CultureInfo.CurrentUICulture;
        string twoLetter = effective.TwoLetterISOLanguageName.ToLowerInvariant();
        return twoLetter switch
        {
            "vi" => "vi",
            "zh" => "zh-CN",
            "ru" => "ru",
            "ja" => "ja",
            "ko" => "ko",
            _ => "en"
        };
    }

    public static AppSettings CreateDefault(CultureInfo? culture = null) => new()
    {
        SchemaVersion = AppSettings.CurrentSchemaVersion,
        ThemeMode = AppThemeMode.System,
        LanguageCode = ResolveDefaultLanguage(culture),
        PreferredProxyDll = "auto",
        LastSelectedGameId = null,
        WindowWidth = AppSettings.DefaultWindowWidth,
        WindowHeight = AppSettings.DefaultWindowHeight,
        IsMaximized = false
    };

    public AppSettings Load(CultureInfo? fallbackCulture = null)
    {
        if (!File.Exists(SettingsPath))
        {
            return CreateDefault(fallbackCulture);
        }

        try
        {
            string json = File.ReadAllText(SettingsPath);
            AppSettings? parsed = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            if (parsed is null)
            {
                return CreateDefault(fallbackCulture);
            }

            if (parsed.SchemaVersion < AppSettings.CurrentSchemaVersion)
            {
                parsed.WindowWidth = Math.Max(parsed.WindowWidth, AppSettings.DefaultWindowWidth);
                parsed.WindowHeight = Math.Max(parsed.WindowHeight, AppSettings.DefaultWindowHeight);
                parsed.SchemaVersion = AppSettings.CurrentSchemaVersion;
            }

            return parsed.Normalize();
        }
        catch
        {
            return CreateDefault(fallbackCulture);
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Directory.CreateDirectory(ConfigDirectory);

        AppSettings normalized = settings.Normalize();
        string json = JsonSerializer.Serialize(normalized, JsonOptions);
        WriteAtomicUtf8(SettingsPath, json);
    }

    internal static void WriteAtomicUtf8(string destinationPath, string content)
    {
        string tempPath = $"{destinationPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, content);
            File.Move(tempPath, destinationPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Best-effort temp cleanup.
                }
            }
        }
    }
}
