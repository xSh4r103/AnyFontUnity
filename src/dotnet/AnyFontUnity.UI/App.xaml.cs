using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using AnyFontUnity.Core;
using AnyFontUnity.Core.Extraction;
using AnyFontUnity.Core.Fonts;
using AnyFontUnity.Core.Management;
using AnyFontUnity.UI.Localization;
using AnyFontUnity.UI.Services;
using AnyFontUnity.UI.Themes;
using AnyFontUnity.UI.ViewModels;

namespace AnyFontUnity.UI;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\AnyFontUnity_SingleInstance_v2";
    private static readonly IntPtr HwndBroadcast = new(0xFFFF);

    internal static readonly uint ActivateExistingWindowMessage =
        RegisterWindowMessageW("AnyFontUnity_ActivateExistingWindow_v2");

    private Mutex? _singleInstanceMutex;
    private bool _ownsSingleInstanceMutex;
    private int _isHandlingFatalCrash;
    private ThemeService? _themeService;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            NotifyExistingInstance();
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            Shutdown(0);
            return;
        }

        _ownsSingleInstanceMutex = true;
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        string logsDir = Path.Combine(baseDir, "logs");

        RegisterGlobalExceptionHandlers(logsDir);
        WpfFontPreviewLoader.CleanupStaleSessions();

        string configDir = Path.Combine(baseDir, "config");

        var settingsStore = new AppSettingsStore(configDir);
        bool hadExistingSettings = File.Exists(settingsStore.SettingsPath);
        AppSettings settings = settingsStore.Load(CultureInfo.CurrentUICulture);

        LocalizationService loc = LocalizationService.Instance;
        string resolvedLang = loc.SetLanguage(settings.LanguageCode);
        settings.LanguageCode = resolvedLang;

        _themeService = new ThemeService();
        _themeService.ApplyTheme(settings.ThemeMode);

        if (!hadExistingSettings)
        {
            try
            {
                settingsStore.Save(settings);
            }
            catch
            {
                // Portable directory may be read-only; defer persistence silently.
            }
        }

        var libraryStore = new GameLibraryStore(configDir);
        var cacheStore = new FontCacheStore(Path.Combine(baseDir, "cache"));
        var fontLibraryService = new FontLibraryService(Path.Combine(baseDir, "fonts"));
        var fontPackService = new FontPackService();
        var profileStore = new GameFontProfileStore(Path.Combine(baseDir, "profiles"), baseDir);
        string coreBinariesRoot = Path.Combine(baseDir, "core");
        var dialogService = new DialogService();
        var toastService = new ToastService();

        var mainVm = new MainViewModel(
            settings,
            settingsStore,
            libraryStore,
            cacheStore,
            fontLibraryService,
            fontPackService,
            profileStore,
            coreBinariesRoot,
            _themeService,
            dialogService,
            toastService);

        var mainWindow = new MainWindow(mainVm);
        MainWindow = mainWindow;
        mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_ownsSingleInstanceMutex)
        {
            WpfFontPreviewLoader.CleanupCurrentSession();
            try
            {
                _singleInstanceMutex?.ReleaseMutex();
            }
            catch
            {
                // Ignore mutex ownership edge cases on shutdown.
            }
        }

        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;
        base.OnExit(e);
    }

    private void RegisterGlobalExceptionHandlers(string logsDir)
    {
        DispatcherUnhandledException += (_, args) =>
        {
            if (IsTransientDirectWriteFontException(args.Exception))
            {
                CrashLogWriter.WriteCrashEntry(logsDir, "UIThread (TransientDirectWrite)", args.Exception, BuildInfo.Version);
                args.Handled = true;
                return;
            }

            string? writtenPath = CrashLogWriter.WriteCrashEntry(logsDir, "UIThread", args.Exception, BuildInfo.Version);
            if (Interlocked.Exchange(ref _isHandlingFatalCrash, 1) == 0)
            {
                string logDisplay = writtenPath ?? Path.Combine(logsDir, CrashLogWriter.CrashLogFileName);
                try
                {
                    MessageBox.Show(
                        $"AnyFontUnity encountered an unexpected UI error and needs to close.\n\n" +
                        $"Error: {args.Exception.Message}\n\n" +
                        $"Crash log saved to:\n{logDisplay}",
                        $"AnyFontUnity v{BuildInfo.Version}",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                }
                catch
                {
                    // Ignore dialog errors during fatal shutdown.
                }

                args.Handled = true;
                Shutdown(1);
            }
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                CrashLogWriter.WriteCrashEntry(logsDir, "AppDomain", ex, BuildInfo.Version);
            }
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            CrashLogWriter.WriteCrashEntry(logsDir, "UnobservedTask", args.Exception, BuildInfo.Version);
            args.SetObserved();
        };
    }

    private static void NotifyExistingInstance()
    {
        try
        {
            using var current = Process.GetCurrentProcess();
            foreach (Process peer in Process.GetProcessesByName(current.ProcessName))
            {
                using (peer)
                {
                    if (peer.Id != current.Id)
                    {
                        AllowSetForegroundWindow(peer.Id);
                    }
                }
            }
        }
        catch
        {
            // Foreground permission grant is best-effort.
        }

        if (ActivateExistingWindowMessage != 0)
        {
            PostMessageW(HwndBroadcast, ActivateExistingWindowMessage, IntPtr.Zero, IntPtr.Zero);
        }
    }

    private static bool IsTransientDirectWriteFontException(Exception ex)
    {
        for (Exception? current = ex; current is not null; current = current.InnerException)
        {
            if (current is IOException &&
                current.StackTrace is { } stack &&
                (stack.Contains("MS.Internal.FontCache", StringComparison.Ordinal) ||
                 stack.Contains("MS.Internal.Text.TextInterface", StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }
}
