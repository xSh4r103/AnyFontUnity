using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using AnyFontUnity.Core.Extraction;
using AnyFontUnity.UI.ViewModels;

namespace AnyFontUnity.UI.Views;

public partial class FontMatcherView : UserControl
{
    private static readonly Brush SupportedTextBrush = CreateFrozenBrush("#F4F4F5");
    private static readonly Brush MissingGlyphBrush = CreateFrozenBrush("#FBBF24");
    private static readonly FontFamily MissingGlyphFont = new("Segoe UI");

    private FontMatcherViewModel? _subscribedVm;

    public FontMatcherView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        IsVisibleChanged += OnIsVisibleChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_subscribedVm is not null)
        {
            _subscribedVm.PreviewContentChanged -= OnPreviewContentChanged;
        }

        _subscribedVm = DataContext as FontMatcherViewModel;
        if (_subscribedVm is not null)
        {
            _subscribedVm.PreviewContentChanged += OnPreviewContentChanged;
            RefreshMaskedTextBlocks();
        }
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible && DataContext is FontMatcherViewModel vm)
        {
            vm.EnsureLibraryLoaded();
            RefreshMaskedTextBlocks();
        }
    }

    private void OnPreviewContentChanged(object? sender, EventArgs e)
    {
        RefreshMaskedTextBlocks();
    }

    private void RefreshMaskedTextBlocks()
    {
        if (_subscribedVm is null)
        {
            return;
        }

        ApplyMaskedRuns(
            TxtOriginalTtfPreview,
            _subscribedVm.OriginalEmbeddedFontFamily,
            _subscribedVm.OriginalMaskedSegments);

        ApplyMaskedRuns(
            TxtReplacementPreview,
            _subscribedVm.ReplacementEmbeddedFontFamily,
            _subscribedVm.ReplacementMaskedSegments);
    }

    private static void ApplyMaskedRuns(
        TextBlock target,
        FontFamily? embeddedFont,
        IReadOnlyList<MaskedTextSegment> segments)
    {
        target.Inlines.Clear();
        if (embeddedFont is null || segments.Count == 0)
        {
            return;
        }

        foreach (MaskedTextSegment seg in segments)
        {
            var run = new Run(seg.Text);
            if (seg.IsMissing)
            {
                run.FontFamily = MissingGlyphFont;
                run.FontWeight = FontWeights.Bold;
                run.Foreground = MissingGlyphBrush;
            }
            else
            {
                run.FontFamily = embeddedFont;
                run.Foreground = SupportedTextBrush;
            }

            target.Inlines.Add(run);
        }
    }

    private static Brush CreateFrozenBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private void OnListBoxItemRequestBringIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        e.Handled = true;
    }
}
