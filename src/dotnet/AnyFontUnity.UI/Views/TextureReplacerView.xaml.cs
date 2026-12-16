using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AnyFontUnity.UI.ViewModels;

namespace AnyFontUnity.UI.Views;

public partial class TextureReplacerView : UserControl
{
    private TextureReplacerViewModel? _subscribedVm;

    public TextureReplacerView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachVm(DataContext as TextureReplacerViewModel);
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        AttachVm(e.NewValue as TextureReplacerViewModel);
    }

    private void AttachVm(TextureReplacerViewModel? vm)
    {
        if (ReferenceEquals(_subscribedVm, vm))
        {
            return;
        }

        if (_subscribedVm is not null)
        {
            _subscribedVm.FilterApplied -= OnVmFilterApplied;
            _subscribedVm = null;
        }

        if (vm is not null)
        {
            _subscribedVm = vm;
            _subscribedVm.FilterApplied += OnVmFilterApplied;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribedVm is not null)
        {
            _subscribedVm.FilterApplied -= OnVmFilterApplied;
            _subscribedVm = null;
        }
    }

    private void OnVmFilterApplied()
    {
        ScrollViewer? sv = FindScrollViewer(LstTextures);
        sv?.ScrollToVerticalOffset(0);
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject? root)
    {
        if (root is null)
        {
            return null;
        }

        if (root is ScrollViewer sv)
        {
            return sv;
        }

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            ScrollViewer? found = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private void OnListBoxItemRequestBringIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        e.Handled = true;
    }
}
