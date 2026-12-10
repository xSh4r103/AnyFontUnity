using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using AnyFontUnity.UI.ViewModels;

namespace AnyFontUnity.UI;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow(MainViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        DataContext = _viewModel;

        ApplyClampedWindowBounds(_viewModel.Settings.WindowWidth, _viewModel.Settings.WindowHeight);
        if (_viewModel.Settings.IsMaximized)
        {
            WindowState = WindowState.Maximized;
        }

        _viewModel.WindowBoundsResetRequested += OnWindowBoundsResetRequested;
        ContentRendered += (_, _) => _viewModel.NotifyMainWindowShown();
        StateChanged += (_, _) => UpdateMaximizeGlyph();
        Closing += OnWindowClosing;
        UpdateMaximizeGlyph();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if ((uint)msg == App.ActivateExistingWindowMessage && App.ActivateExistingWindowMessage != 0)
        {
            RestoreAndFocusWindow();
            handled = true;
        }

        return IntPtr.Zero;
    }

    private void RestoreAndFocusWindow()
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Show();
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void ApplyClampedWindowBounds(double desiredWidth, double desiredHeight)
    {
        Rect workArea = SystemParameters.WorkArea;
        Width = Math.Min(desiredWidth, Math.Max(MinWidth, workArea.Width - 24));
        Height = Math.Min(desiredHeight, Math.Max(MinHeight, workArea.Height - 24));
    }

    private void OnWindowBoundsResetRequested(double width, double height)
    {
        WindowState = WindowState.Normal;
        ApplyClampedWindowBounds(width, height);
        Rect workArea = SystemParameters.WorkArea;
        Left = workArea.Left + Math.Max(0, (workArea.Width - Width) / 2.0);
        Top = workArea.Top + Math.Max(0, (workArea.Height - Height) / 2.0);
        UpdateMaximizeGlyph();
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void OnMaximizeRestoreClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void UpdateMaximizeGlyph()
    {
        BtnMaximize.Content = WindowState == WindowState.Maximized ? "❐" : "▢";
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        _viewModel.NotifyMainWindowClosing();
        double width = WindowState == WindowState.Normal ? Width : RestoreBounds.Width;
        double height = WindowState == WindowState.Normal ? Height : RestoreBounds.Height;
        _viewModel.PersistWindowBounds(width, height, WindowState == WindowState.Maximized);
    }

    private void OnWindowDragEnter(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            _viewModel.IsDragOver = true;
            e.Handled = true;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
    }

    private void OnWindowDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnWindowDragLeave(object sender, DragEventArgs e)
    {
        _viewModel.IsDragOver = false;
    }

    private void OnWindowDrop(object sender, DragEventArgs e)
    {
        _viewModel.IsDragOver = false;
        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            _viewModel.HandleDroppedFiles(files);
            e.Handled = true;
        }
    }
}
