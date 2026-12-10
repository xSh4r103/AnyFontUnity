using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace AnyFontUnity.UI.Services;

/// <summary>
/// Lightweight GitHub-flavored Markdown renderer for WPF <see cref="Panel"/> controls
/// (headings, bullets, numbered lists, bold, italic, inline code pills, fenced code, and hyperlinks).
/// </summary>
public static class MarkdownBlockRenderer
{
    private static readonly Regex BareUrlRegex = new(@"https?://[^\s\)<>]+", RegexOptions.Compiled);

    public static readonly DependencyProperty MarkdownProperty = DependencyProperty.RegisterAttached(
        "Markdown",
        typeof(string),
        typeof(MarkdownBlockRenderer),
        new PropertyMetadata(string.Empty, OnMarkdownChanged));

    public static string GetMarkdown(DependencyObject obj) => (string)obj.GetValue(MarkdownProperty);
    public static void SetMarkdown(DependencyObject obj, string value) => obj.SetValue(MarkdownProperty, value);

    private static void OnMarkdownChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Panel panel)
        {
            return;
        }

        Render(panel, e.NewValue as string ?? string.Empty);
    }

    private static void Render(Panel panel, string markdown)
    {
        panel.Children.Clear();
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return;
        }

        string[] lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        bool inCodeBlock = false;
        var codeLines = new List<string>();

        for (int i = 0; i < lines.Length; i++)
        {
            string rawLine = lines[i];
            string trimmed = rawLine.Trim();

            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                if (!inCodeBlock)
                {
                    inCodeBlock = true;
                    codeLines.Clear();
                }
                else
                {
                    inCodeBlock = false;
                    AddCodeBlock(panel, string.Join(Environment.NewLine, codeLines));
                    codeLines.Clear();
                }

                continue;
            }

            if (inCodeBlock)
            {
                codeLines.Add(rawLine);
                continue;
            }

            if (string.IsNullOrWhiteSpace(trimmed))
            {
                continue;
            }

            if (trimmed is "---" or "***" or "___")
            {
                var rule = new Border
                {
                    Height = 1,
                    Margin = new Thickness(0, 6, 0, 8),
                    SnapsToDevicePixels = true
                };
                rule.SetResourceReference(Border.BackgroundProperty, "BorderSubtleBrush");
                panel.Children.Add(rule);
                continue;
            }

            int headingLevel = CountLeadingHashes(trimmed);
            if (headingLevel is >= 1 and <= 4 && trimmed.Length > headingLevel && trimmed[headingLevel] == ' ')
            {
                string headingText = trimmed[(headingLevel + 1)..].Trim();
                AddHeading(panel, headingLevel, headingText);
                continue;
            }

            if (TryParseListItem(rawLine, out int indentLevel, out string prefixText, out string itemText))
            {
                AddListItem(panel, indentLevel, prefixText, itemText);
                continue;
            }

            var tb = CreateBodyTextBlock();
            tb.Margin = new Thickness(0, 0, 0, 7);
            AddInlineMarkdown(tb, trimmed);
            panel.Children.Add(tb);
        }

        if (inCodeBlock && codeLines.Count > 0)
        {
            AddCodeBlock(panel, string.Join(Environment.NewLine, codeLines));
        }
    }

    private static void AddHeading(Panel panel, int level, string text)
    {
        double size = level switch
        {
            1 => 16.5,
            2 => 14.5,
            3 => 13.2,
            _ => 12.5
        };

        var tb = new TextBlock
        {
            FontSize = size,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, panel.Children.Count > 0 ? 6 : 0, 0, level <= 2 ? 4 : 6)
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        AddInlineMarkdown(tb, text);
        panel.Children.Add(tb);

        if (level <= 2)
        {
            var divider = new Border
            {
                Height = 1,
                Opacity = 0.7,
                Margin = new Thickness(0, 0, 0, 7),
                SnapsToDevicePixels = true
            };
            divider.SetResourceReference(Border.BackgroundProperty, "BorderSubtleBrush");
            panel.Children.Add(divider);
        }
    }

    private static void AddListItem(Panel panel, int indentLevel, string prefix, string text)
    {
        var grid = new Grid
        {
            Margin = new Thickness(indentLevel * 16, 0, 0, 5)
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var bulletTb = new TextBlock
        {
            Text = prefix,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Top
        };
        bulletTb.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        Grid.SetColumn(bulletTb, 0);

        var bodyTb = CreateBodyTextBlock();
        AddInlineMarkdown(bodyTb, text);
        Grid.SetColumn(bodyTb, 1);

        grid.Children.Add(bulletTb);
        grid.Children.Add(bodyTb);
        panel.Children.Add(grid);
    }

    private static void AddCodeBlock(Panel panel, string codeText)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 2, 0, 8),
            BorderThickness = new Thickness(1)
        };
        border.SetResourceReference(Border.BackgroundProperty, "InputBgBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");

        var tb = new TextBox
        {
            Text = codeText,
            IsReadOnly = true,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            FontFamily = new FontFamily("Consolas, Segoe UI"),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Padding = new Thickness(0)
        };
        tb.SetResourceReference(TextBox.ForegroundProperty, "TextPrimaryBrush");

        border.Child = tb;
        panel.Children.Add(border);
    }

    private static TextBlock CreateBodyTextBlock()
    {
        var tb = new TextBlock
        {
            FontSize = 12.5,
            LineHeight = 19,
            TextWrapping = TextWrapping.Wrap
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        return tb;
    }

    private static void AddInlineMarkdown(TextBlock tb, string text)
    {
        int pos = 0;
        while (pos < text.Length)
        {
            // 1. Inline code `...`
            if (text[pos] == '`')
            {
                int close = text.IndexOf('`', pos + 1);
                if (close > pos + 1)
                {
                    string code = text[(pos + 1)..close];
                    tb.Inlines.Add(CreateInlineCodeChip(code));
                    pos = close + 1;
                    continue;
                }
            }

            // 2. Bold **...**
            if (pos + 1 < text.Length && text[pos] == '*' && text[pos + 1] == '*')
            {
                int close = text.IndexOf("**", pos + 2, StringComparison.Ordinal);
                if (close > pos + 2)
                {
                    string boldInner = text[(pos + 2)..close];
                    var span = new Span { FontWeight = FontWeights.SemiBold };
                    span.SetResourceReference(TextElement.ForegroundProperty, "TextPrimaryBrush");
                    AddFormattedSegment(span.Inlines, boldInner);
                    tb.Inlines.Add(span);
                    pos = close + 2;
                    continue;
                }
            }

            // 3. Markdown link [label](https://...)
            if (text[pos] == '[')
            {
                int labelClose = text.IndexOf("](", pos + 1, StringComparison.Ordinal);
                if (labelClose > pos + 1)
                {
                    int urlEnd = text.IndexOf(')', labelClose + 2);
                    if (urlEnd > labelClose + 2)
                    {
                        string label = text[(pos + 1)..labelClose];
                        string url = text[(labelClose + 2)..urlEnd].Trim();
                        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
                            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                        {
                            tb.Inlines.Add(CreateHyperlink(label, uri));
                            pos = urlEnd + 1;
                            continue;
                        }
                    }
                }
            }

            // 4. Italic *...* (only when not a literal multiplication space)
            if (text[pos] == '*' && pos + 1 < text.Length && !char.IsWhiteSpace(text[pos + 1]))
            {
                int close = text.IndexOf('*', pos + 1);
                if (close > pos + 1)
                {
                    string italicInner = text[(pos + 1)..close];
                    var span = new Span { FontStyle = FontStyles.Italic };
                    AddFormattedSegment(span.Inlines, italicInner);
                    tb.Inlines.Add(span);
                    pos = close + 1;
                    continue;
                }
            }

            // Advance until next special token
            int nextSpecial = FindNextSpecialToken(text, pos + 1);
            string plainChunk = text[pos..nextSpecial];
            AddPlainWithBareUrls(tb.Inlines, plainChunk);
            pos = nextSpecial;
        }
    }

    private static void AddFormattedSegment(InlineCollection inlines, string text)
    {
        int pos = 0;
        while (pos < text.Length)
        {
            if (text[pos] == '`')
            {
                int close = text.IndexOf('`', pos + 1);
                if (close > pos + 1)
                {
                    inlines.Add(CreateInlineCodeChip(text[(pos + 1)..close]));
                    pos = close + 1;
                    continue;
                }
            }

            int nextTick = text.IndexOf('`', pos + 1);
            int end = nextTick >= 0 ? nextTick : text.Length;
            AddPlainWithBareUrls(inlines, text[pos..end]);
            pos = end;
        }
    }

    private static void AddPlainWithBareUrls(InlineCollection inlines, string plain)
    {
        int last = 0;
        foreach (Match match in BareUrlRegex.Matches(plain))
        {
            if (match.Index > last)
            {
                inlines.Add(new Run(plain[last..match.Index]));
            }

            string url = match.Value.TrimEnd('.', ',', ';', ':');
            if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
            {
                inlines.Add(CreateHyperlink(url, uri));
                last = match.Index + url.Length;
            }
            else
            {
                inlines.Add(new Run(match.Value));
                last = match.Index + match.Length;
            }
        }

        if (last < plain.Length)
        {
            inlines.Add(new Run(plain[last..]));
        }
    }

    private static Inline CreateInlineCodeChip(string code)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(5, 0, 5, 1),
            Margin = new Thickness(1, 0, 1, 0),
            SnapsToDevicePixels = true
        };
        border.SetResourceReference(Border.BackgroundProperty, "BadgeBgBrush");

        var codeTb = new TextBlock
        {
            Text = code,
            FontFamily = new FontFamily("Consolas, Segoe UI"),
            FontSize = 11.5
        };
        codeTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        border.Child = codeTb;

        return new InlineUIContainer(border)
        {
            BaselineAlignment = BaselineAlignment.Center
        };
    }

    private static Hyperlink CreateHyperlink(string label, Uri uri)
    {
        var link = new Hyperlink(new Run(label))
        {
            NavigateUri = uri
        };
        link.SetResourceReference(TextElement.ForegroundProperty, "AccentBrush");
        link.Click += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = uri.AbsoluteUri,
                    UseShellExecute = true
                });
            }
            catch
            {
                // Ignore browser launch errors cleanly.
            }
        };
        return link;
    }

    private static int FindNextSpecialToken(string text, int start)
    {
        for (int i = start; i < text.Length; i++)
        {
            char c = text[i];
            if (c is '`' or '*' or '[')
            {
                return i;
            }
        }

        return text.Length;
    }

    private static int CountLeadingHashes(string trimmed)
    {
        int count = 0;
        while (count < trimmed.Length && trimmed[count] == '#')
        {
            count++;
        }

        return count;
    }

    private static bool TryParseListItem(string rawLine, out int indentLevel, out string prefix, out string itemText)
    {
        indentLevel = 0;
        prefix = string.Empty;
        itemText = string.Empty;

        int leadingSpaces = 0;
        while (leadingSpaces < rawLine.Length && rawLine[leadingSpaces] == ' ')
        {
            leadingSpaces++;
        }

        string rest = rawLine[leadingSpaces..];
        indentLevel = Math.Min(3, leadingSpaces / 2);

        if ((rest.StartsWith("- ", StringComparison.Ordinal) || rest.StartsWith("* ", StringComparison.Ordinal)) &&
            rest.Length > 2)
        {
            prefix = indentLevel == 0 ? "•" : "◦";
            itemText = rest[2..].Trim();
            return true;
        }

        int dotIdx = rest.IndexOf(". ", StringComparison.Ordinal);
        if (dotIdx is >= 1 and <= 3 && rest[..dotIdx].All(char.IsDigit))
        {
            prefix = rest[..(dotIdx + 1)];
            itemText = rest[(dotIdx + 2)..].Trim();
            return true;
        }

        return false;
    }
}
