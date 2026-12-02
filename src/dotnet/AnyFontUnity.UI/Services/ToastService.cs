using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;

namespace AnyFontUnity.UI.Services;

public enum ToastKind
{
    Info = 0,
    Success = 1,
    Warning = 2,
    Error = 3
}

public sealed class ToastMessage
{
    public ToastMessage(string text, ToastKind kind)
    {
        Id = Guid.NewGuid();
        Text = text;
        Kind = kind;
    }

    public Guid Id { get; }
    public string Text { get; }
    public ToastKind Kind { get; }

    public string BadgeText => Kind switch
    {
        ToastKind.Success => "OK",
        ToastKind.Warning => "!",
        ToastKind.Error => "X",
        _ => "i"
    };
}

/// <summary>
/// Thread-safe overlay toast notification queue rendered at the bottom-right of the main window.
/// </summary>
public sealed class ToastService
{
    public ObservableCollection<ToastMessage> Toasts { get; } = [];

    public void Show(string message, ToastKind kind = ToastKind.Info, int durationMs = 3800)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            EnqueueOnUiThread(message, kind, durationMs);
        }
        else
        {
            dispatcher.Invoke(() => EnqueueOnUiThread(message, kind, durationMs));
        }
    }

    public void ShowInfo(string message) => Show(message, ToastKind.Info);
    public void ShowSuccess(string message) => Show(message, ToastKind.Success);
    public void ShowWarning(string message) => Show(message, ToastKind.Warning, 5000);
    public void ShowError(string message) => Show(message, ToastKind.Error, 5500);

    public void Dismiss(ToastMessage toast)
    {
        Toasts.Remove(toast);
    }

    private void EnqueueOnUiThread(string message, ToastKind kind, int durationMs)
    {
        while (Toasts.Count >= 4)
        {
            Toasts.RemoveAt(0);
        }

        var toast = new ToastMessage(message, kind);
        Toasts.Add(toast);

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Max(1500, durationMs)) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Toasts.Remove(toast);
        };
        timer.Start();
    }
}
