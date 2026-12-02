using System.Windows;
using AnyFontUnity.UI.ViewModels;

namespace AnyFontUnity.UI.Views;

public partial class FontPackDialogWindow : Window
{
    public FontPackDialogWindow(FontPackDialogViewModel viewModel)
    {
        DataContext = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is FontPackDialogViewModel vm && vm.IsBusy)
        {
            return;
        }

        Close();
    }
}
