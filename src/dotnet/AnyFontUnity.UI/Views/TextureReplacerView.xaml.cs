using System.Windows;
using System.Windows.Controls;

namespace AnyFontUnity.UI.Views;

public partial class TextureReplacerView : UserControl
{
    public TextureReplacerView()
    {
        InitializeComponent();
    }

    private void OnListBoxItemRequestBringIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        e.Handled = true;
    }
}
