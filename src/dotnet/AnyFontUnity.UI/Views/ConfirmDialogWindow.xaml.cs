using System.Windows;

namespace AnyFontUnity.UI.Views;

public partial class ConfirmDialogWindow : Window
{
    public ConfirmDialogWindow(
        string title,
        string message,
        string confirmText,
        string cancelText,
        bool isDanger = false,
        IReadOnlyList<string>? detailItems = null,
        string? noticeText = null)
    {
        DialogTitle = title;
        Message = message;
        ConfirmButtonText = confirmText;
        CancelButtonText = cancelText;
        DetailItems = detailItems ?? [];
        NoticeText = noticeText;

        InitializeComponent();
        DataContext = this;

        BtnConfirm.Style = (Style)FindResource(isDanger ? "SolidDangerButtonStyle" : "PrimaryButtonStyle");
    }

    public string DialogTitle { get; }
    public string Message { get; }
    public string ConfirmButtonText { get; }
    public string CancelButtonText { get; }
    public IReadOnlyList<string> DetailItems { get; }
    public string? NoticeText { get; }
    public bool HasDetails => DetailItems.Count > 0;
    public bool HasNotice => !string.IsNullOrWhiteSpace(NoticeText);

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
