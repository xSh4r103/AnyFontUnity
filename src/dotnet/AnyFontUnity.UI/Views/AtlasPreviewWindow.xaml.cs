using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AnyFontUnity.Core.Extraction;
using AnyFontUnity.UI.Localization;
using AnyFontUnity.UI.Services;
using AnyFontUnity.UI.ViewModels;

namespace AnyFontUnity.UI.Views;

public sealed record MetricKeyValue(string Label, string Value);

public sealed record LanguageCoverageDisplayRow(
    string Code,
    string DisplayName,
    LanguageSupportStatus Status,
    string StatusLabel,
    string RatioLabel);

public sealed record MaskedPreviewLineItem(
    string Label,
    IReadOnlyList<MaskedTextSegment> Segments);

public partial class AtlasPreviewWindow : Window
{
    private static readonly Brush SupportedDarkBrush = CreateFrozenBrush("#F4F4F5");
    private static readonly Brush MissingGlyphBrush = CreateFrozenBrush("#FBBF24");
    private static readonly FontFamily MissingGlyphFont = new("Segoe UI");

    private readonly HashSet<int> _supportedCodepoints;

    public AtlasPreviewWindow(FontEntryViewModel fontVm, ExtractedFontMetrics? metrics)
    {
        ArgumentNullException.ThrowIfNull(fontVm);
        LocalizationService loc = LocalizationService.Instance;

        WindowTitle = loc.Format("AtlasPreview.TitleFormat", fontVm.DisplayName);
        AtlasBitmap = LoadBitmapSafely(fontVm.AtlasFullPath);
        EmbeddedFontFamily = LoadEmbeddedFontSafely(fontVm.TtfFullPath);

        _supportedCodepoints = FontCoverageAnalyzer.ReadSupportedCodepointsFromFontFile(fontVm.TtfFullPath);
        if (_supportedCodepoints.Count == 0)
        {
            _supportedCodepoints = FontCoverageAnalyzer.ExtractSupportedCodepointsFromMetrics(metrics);
        }

        FontCoverageReport coverage = FontCoverageAnalyzer.Analyze(_supportedCodepoints);
        HasCoverageData = coverage.HasRealCodepointData;
        LanguageSupportCaption = coverage.HasRealCodepointData
            ? loc.Get("AtlasPreview.LanguageSupportNote")
            : loc.Get("AtlasPreview.Status.NoData");

        LanguageSupportRows = coverage.Languages.Select(lang =>
        {
            string statusLabel = lang.Status switch
            {
                LanguageSupportStatus.Supported => loc.Get("AtlasPreview.Status.Supported"),
                LanguageSupportStatus.Partial => loc.Get("AtlasPreview.Status.Partial"),
                _ => loc.Get("AtlasPreview.Status.Unsupported")
            };
            return new LanguageCoverageDisplayRow(
                lang.Code,
                lang.DisplayName,
                lang.Status,
                statusLabel,
                $"({lang.SupportedChars}/{lang.TotalProbeChars})");
        }).ToList();

        FaceInfoRows = BuildFaceInfoRows(metrics?.FaceInfo);
        AtlasInfoRows = BuildAtlasInfoRows(fontVm.Entry, metrics);

        InitializeComponent();
        DataContext = this;

        if (HasEmbeddedTtf)
        {
            PopulateMaskedTextBlock(TxtLargeMainSample, loc.Get("AtlasPreview.SampleText"), useThemePrimary: false);
            PopulateMaskedTextBlock(TxtLargeLatinSample, "Aa Bb Cc Dd Ee Ff Gg Hh Ii Jj Kk Ll Mm Nn Oo Pp Qq Rr Ss Tt Uu Vv Ww Xx Yy Zz", useThemePrimary: false);
            PopulateMaskedTextBlock(TxtLargeDigitsSample, "0123456789  !? @ # $ % & ( ) [ ] + - = / * : ; . ,", useThemePrimary: false);

            LargeLanguageSamples.ItemsSource = coverage.Languages
                .Select(l => new MaskedPreviewLineItem(
                    $"{l.Code.ToUpperInvariant()} ·",
                    FontCoverageAnalyzer.MaskUnsupportedText(l.SampleText, _supportedCodepoints)))
                .ToList();

            PopulateMaskedTextBlock(TxtCompactSample, "New Game", useThemePrimary: true);
            PopulateMaskedTextBlock(
                TxtCompactMultiLang,
                "Trò chơi mới · 新游戏 · Новая игра · ニューゲーム · 새 게임",
                useThemePrimary: true);
        }
    }

    public string WindowTitle { get; }
    public BitmapImage? AtlasBitmap { get; }
    public bool HasAtlasBitmap => AtlasBitmap is not null;
    public FontFamily? EmbeddedFontFamily { get; }
    public bool HasEmbeddedTtf => EmbeddedFontFamily is not null;
    public bool ShowLargeTtfPreview => !HasAtlasBitmap && HasEmbeddedTtf;
    public bool ShowSidebarTtfPreview => HasAtlasBitmap && HasEmbeddedTtf;
    public bool ShowNoVisualFallback => !HasAtlasBitmap && !HasEmbeddedTtf;
    public IReadOnlyList<MetricKeyValue> FaceInfoRows { get; }
    public bool HasFaceInfoRows => FaceInfoRows.Count > 0;
    public IReadOnlyList<MetricKeyValue> AtlasInfoRows { get; }
    public bool HasCoverageData { get; }
    public string LanguageSupportCaption { get; }
    public IReadOnlyList<LanguageCoverageDisplayRow> LanguageSupportRows { get; }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnMaskedSampleLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is TextBlock tb && tb.Tag is MaskedPreviewLineItem item)
        {
            ApplySegmentsToTextBlock(tb, item.Segments, useThemePrimary: false);
        }
    }

    private void PopulateMaskedTextBlock(TextBlock tb, string text, bool useThemePrimary)
    {
        IReadOnlyList<MaskedTextSegment> segments = _supportedCodepoints.Count > 0
            ? FontCoverageAnalyzer.MaskUnsupportedText(text, _supportedCodepoints)
            : [new MaskedTextSegment(text, IsMissing: false)];
        ApplySegmentsToTextBlock(tb, segments, useThemePrimary);
    }

    private void ApplySegmentsToTextBlock(TextBlock tb, IReadOnlyList<MaskedTextSegment> segments, bool useThemePrimary)
    {
        tb.Inlines.Clear();
        Brush? themePrimary = useThemePrimary ? TryFindResource("TextPrimaryBrush") as Brush : null;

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
                if (EmbeddedFontFamily is not null)
                {
                    run.FontFamily = EmbeddedFontFamily;
                }

                run.Foreground = themePrimary ?? SupportedDarkBrush;
            }

            tb.Inlines.Add(run);
        }
    }

    private static Brush CreateFrozenBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private static BitmapImage? LoadBitmapSafely(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static FontFamily? LoadEmbeddedFontSafely(string? ttfPath)
        => Services.WpfFontPreviewLoader.LoadSafely(ttfPath);

    private static List<MetricKeyValue> BuildFaceInfoRows(FontFaceMetrics? face)
    {
        if (face is null)
        {
            return [];
        }

        static string F(float val) => val.ToString("0.##", CultureInfo.InvariantCulture);

        return
        [
            new MetricKeyValue("Family", string.IsNullOrWhiteSpace(face.FamilyName) ? "-" : face.FamilyName),
            new MetricKeyValue("Style", string.IsNullOrWhiteSpace(face.StyleName) ? "-" : face.StyleName),
            new MetricKeyValue("Point Size", F(face.PointSize)),
            new MetricKeyValue("Scale", F(face.Scale)),
            new MetricKeyValue("Line Height", F(face.LineHeight)),
            new MetricKeyValue("Ascent / Descent", $"{F(face.AscentLine)} / {F(face.DescentLine)}"),
            new MetricKeyValue("Cap / Mean Line", $"{F(face.CapLine)} / {F(face.MeanLine)}")
        ];
    }

    private static List<MetricKeyValue> BuildAtlasInfoRows(ExtractedFontEntry entry, ExtractedFontMetrics? metrics)
    {
        var rows = new List<MetricKeyValue>
        {
            new("Engine", entry.FontKind.ToString()),
            new("Source Asset", string.IsNullOrWhiteSpace(entry.SourceAssetFile) ? "-" : entry.SourceAssetFile),
            new("Population Mode", string.IsNullOrWhiteSpace(entry.AtlasPopulationMode) ? "-" : entry.AtlasPopulationMode),
            new("Atlas Size", entry.AtlasWidth > 0 && entry.AtlasHeight > 0 ? $"{entry.AtlasWidth} × {entry.AtlasHeight}" : "-"),
            new("Glyphs / Chars", $"{entry.GlyphCount:N0} / {entry.CharacterCount:N0}"),
            new("Shader", string.IsNullOrWhiteSpace(entry.ShaderHint) ? "-" : entry.ShaderHint),
            new("Source TTF", !string.IsNullOrWhiteSpace(entry.TtfRelativePath) ? Path.GetFileName(entry.TtfRelativePath) : "-")
        };

        if (metrics is not null)
        {
            rows.Add(new("Padding / Render", $"{metrics.AtlasInfo.Padding} / {metrics.AtlasInfo.RenderMode}"));
            rows.Add(new("Channel / Format", $"{metrics.AtlasInfo.ChannelMode} / {metrics.AtlasInfo.TextureFormat}"));
        }

        return rows;
    }
}
