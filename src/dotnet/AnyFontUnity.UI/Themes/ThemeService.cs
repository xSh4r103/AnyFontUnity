using System.Windows;
using AnyFontUnity.Core.Management;
using Microsoft.Win32;

namespace AnyFontUnity.UI.Themes;

/// <summary>
/// Manages dynamic Light / Dark / System resource dictionary swapping across all open WPF windows.
/// </summary>
public sealed class ThemeService
{
    private const string PersonalizeRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string AppsUseLightThemeValue = "AppsUseLightTheme";

    private static readonly Uri DarkUri = new("pack://application:,,,/AnyFontUnity;component/Themes/DarkTheme.xaml", UriKind.Absolute);
    private static readonly Uri LightUri = new("pack://application:,,,/AnyFontUnity;component/Themes/LightTheme.xaml", UriKind.Absolute);

    public AppThemeMode CurrentMode { get; private set; } = AppThemeMode.System;
    public bool EffectiveIsDark { get; private set; } = true;

    public event EventHandler? ThemeChanged;

    public void ApplyTheme(AppThemeMode mode)
    {
        CurrentMode = mode;
        bool useDark = mode switch
        {
            AppThemeMode.Dark => true,
            AppThemeMode.Light => false,
            _ => !IsWindowsLightThemeEnabled()
        };

        EffectiveIsDark = useDark;
        Uri targetUri = useDark ? DarkUri : LightUri;

        Application? app = Application.Current;
        if (app is null)
        {
            ThemeChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        var nextDict = new ResourceDictionary { Source = targetUri };
        var merged = app.Resources.MergedDictionaries;

        int firstThemeIndex = -1;
        for (int i = merged.Count - 1; i >= 0; i--)
        {
            string? src = merged[i].Source?.OriginalString;
            if (!string.IsNullOrEmpty(src) &&
                (src.EndsWith("DarkTheme.xaml", StringComparison.OrdinalIgnoreCase) ||
                 src.EndsWith("LightTheme.xaml", StringComparison.OrdinalIgnoreCase)))
            {
                if (firstThemeIndex < 0)
                {
                    firstThemeIndex = i;
                }
                else
                {
                    merged.RemoveAt(i);
                    firstThemeIndex--;
                }
            }
        }

        if (firstThemeIndex >= 0)
        {
            merged[firstThemeIndex] = nextDict;
        }
        else
        {
            merged.Insert(0, nextDict);
        }

        ThemeChanged?.Invoke(this, EventArgs.Empty);
    }

    public AppThemeMode ToggleLightDark()
    {
        AppThemeMode next = EffectiveIsDark ? AppThemeMode.Light : AppThemeMode.Dark;
        ApplyTheme(next);
        return next;
    }

    private static bool IsWindowsLightThemeEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(PersonalizeRegistryPath);
            object? value = key?.GetValue(AppsUseLightThemeValue);
            if (value is int intVal)
            {
                return intVal != 0;
            }
        }
        catch
        {
            // Fall back to dark mode if registry is unavailable.
        }

        return false;
    }
}
