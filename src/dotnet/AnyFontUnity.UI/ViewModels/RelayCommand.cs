using System.IO;
using System.Windows.Input;
using AnyFontUnity.Core;
using AnyFontUnity.Core.Management;

namespace AnyFontUnity.UI.ViewModels;

public static class AsyncTaskHelper
{
    public static void RunSafe(Func<Task> taskFactory, Action<Exception>? onException = null)
    {
        if (taskFactory is null)
        {
            return;
        }

        RunSafeInternalAsync(taskFactory, onException);
    }

    private static async void RunSafeInternalAsync(Func<Task> taskFactory, Action<Exception>? onException)
    {
        try
        {
            await taskFactory();
        }
        catch (OperationCanceledException)
        {
            // Expected cancellation.
        }
        catch (Exception ex)
        {
            try
            {
                if (onException is not null)
                {
                    onException(ex);
                }
                else
                {
                    CrashLogWriter.WriteCrashEntry(
                        Path.Combine(AppContext.BaseDirectory, "logs"),
                        "AsyncCommand",
                        ex,
                        BuildInfo.Version);
                }
            }
            catch (Exception handlerEx)
            {
                CrashLogWriter.WriteCrashEntry(
                    Path.Combine(AppContext.BaseDirectory, "logs"),
                    "AsyncCommand.Handler",
                    handlerEx,
                    BuildInfo.Version);
            }
        }
    }
}

public sealed class RelayCommand : ICommand
{
    private readonly Action _execute;
    private readonly Func<bool>? _canExecute;

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => _canExecute?.Invoke() ?? true;

    public void Execute(object? parameter) => _execute();

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

public sealed class RelayCommand<T> : ICommand
{
    private readonly Action<T?> _execute;
    private readonly Predicate<T?>? _canExecute;

    public RelayCommand(Action<T?> execute, Predicate<T?>? canExecute = null)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter)
    {
        if (_canExecute is null)
        {
            return true;
        }

        return parameter is T typed ? _canExecute(typed) : _canExecute(default);
    }

    public void Execute(object? parameter)
    {
        T? typed = parameter is T value ? value : default;
        _execute(typed);
    }

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

public sealed class AsyncRelayCommand : ICommand
{
    private readonly Func<Task> _executeAsync;
    private readonly Func<bool>? _canExecute;
    private readonly Action<Exception>? _onException;
    private bool _isRunning;

    public AsyncRelayCommand(
        Func<Task> executeAsync,
        Func<bool>? canExecute = null,
        Action<Exception>? onException = null)
    {
        _executeAsync = executeAsync ?? throw new ArgumentNullException(nameof(executeAsync));
        _canExecute = canExecute;
        _onException = onException;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => !_isRunning && (_canExecute?.Invoke() ?? true);

    public void Execute(object? parameter)
    {
        if (_isRunning)
        {
            return;
        }

        AsyncTaskHelper.RunSafe(async () =>
        {
            _isRunning = true;
            RaiseCanExecuteChanged();
            try
            {
                await _executeAsync();
            }
            finally
            {
                _isRunning = false;
                RaiseCanExecuteChanged();
            }
        }, _onException);
    }

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

public sealed class AsyncRelayCommand<T> : ICommand
{
    private readonly Func<T?, Task> _executeAsync;
    private readonly Predicate<T?>? _canExecute;
    private readonly Action<Exception>? _onException;
    private bool _isRunning;

    public AsyncRelayCommand(
        Func<T?, Task> executeAsync,
        Predicate<T?>? canExecute = null,
        Action<Exception>? onException = null)
    {
        _executeAsync = executeAsync ?? throw new ArgumentNullException(nameof(executeAsync));
        _canExecute = canExecute;
        _onException = onException;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter)
    {
        if (_isRunning)
        {
            return false;
        }

        if (_canExecute is null)
        {
            return true;
        }

        return parameter is T typed ? _canExecute(typed) : _canExecute(default);
    }

    public void Execute(object? parameter)
    {
        if (_isRunning)
        {
            return;
        }

        T? typed = parameter is T value ? value : default;
        AsyncTaskHelper.RunSafe(async () =>
        {
            _isRunning = true;
            RaiseCanExecuteChanged();
            try
            {
                await _executeAsync(typed);
            }
            finally
            {
                _isRunning = false;
                RaiseCanExecuteChanged();
            }
        }, _onException);
    }

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
