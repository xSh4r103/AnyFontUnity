using System.IO;
using AnyFontUnity.Core.Extraction;
using AnyFontUnity.UI.Localization;

namespace AnyFontUnity.UI.ViewModels;

/// <summary>
/// Presentation wrapper around an <see cref="ExtractedFontEntry"/> in the scanner list.
/// </summary>
public sealed class FontEntryViewModel : ObservableObject
{
    private readonly LocalizationService _loc = LocalizationService.Instance;

    public FontEntryViewModel(string gameId, ExtractedFontEntry entry, FontCacheStore cacheStore)
    {
        GameId = gameId;
        Entry = entry ?? throw new ArgumentNullException(nameof(entry));

        TtfFullPath = cacheStore.ResolveCachedFilePath(gameId, entry.TtfRelativePath);
        AtlasFullPath = cacheStore.ResolveCachedFilePath(gameId, entry.AtlasRelativePath);
        MetricsFullPath = cacheStore.ResolveCachedFilePath(gameId, entry.MetricsRelativePath);

        string? samplePath = TtfFullPath ?? AtlasFullPath ?? MetricsFullPath;
        FontFolderPath = !string.IsNullOrEmpty(samplePath) ? Path.GetDirectoryName(samplePath) : null;
    }

    public string GameId { get; }
    public ExtractedFontEntry Entry { get; }

    public string? TtfFullPath { get; }
    public string? AtlasFullPath { get; }
    public string? MetricsFullPath { get; }
    public string? FontFolderPath { get; }

    public string DisplayName => !string.IsNullOrWhiteSpace(Entry.OriginalName)
        ? Entry.OriginalName
        : Entry.NormalizedName;

    public string NormalizedName => Entry.NormalizedName;
    public ExtractedFontKind FontKind => Entry.FontKind;

    public bool HasTtf => !string.IsNullOrEmpty(TtfFullPath);
    public bool HasAtlas => !string.IsNullOrEmpty(AtlasFullPath);
    public bool HasMetrics => !string.IsNullOrEmpty(MetricsFullPath);
    public bool HasPreview => HasTtf || HasAtlas;
    public bool CanInspect => HasAtlas || HasMetrics || HasTtf;
    public bool CanOpenFolder => !string.IsNullOrEmpty(FontFolderPath) && Directory.Exists(FontFolderPath);
    public bool IsDynamicEmpty => Entry.IsDynamicEmpty;

    public string KindBadgeText => Entry.FontKind switch
    {
        ExtractedFontKind.TextCore => _loc.Get("Scanner.Badge.TextCore"),
        ExtractedFontKind.UnityFont => _loc.Get("Scanner.Badge.LegacyFont"),
        ExtractedFontKind.NguiFont => _loc.Get("Scanner.Badge.Ngui"),
        _ => _loc.Get("Scanner.Badge.Tmp")
    };

    public string MetadataSummaryLine
    {
        get
        {
            var parts = new List<string>();

            if (!string.IsNullOrWhiteSpace(Entry.AtlasPopulationMode))
            {
                parts.Add(Entry.AtlasPopulationMode);
            }

            if (Entry.AtlasWidth > 0 && Entry.AtlasHeight > 0)
            {
                parts.Add($"{Entry.AtlasWidth}×{Entry.AtlasHeight}");
            }
            else if (HasTtf && Entry.FontKind == ExtractedFontKind.UnityFont)
            {
                parts.Add(Path.GetExtension(TtfFullPath!).TrimStart('.').ToUpperInvariant());
            }
            else
            {
                parts.Add(_loc.Get("Scanner.FontMeta.NoAtlas"));
            }

            if (Entry.GlyphCount > 0)
            {
                parts.Add(_loc.Format("Scanner.FontMeta.GlyphsFormat", Entry.GlyphCount));
            }

            if (!string.IsNullOrWhiteSpace(Entry.ShaderHint))
            {
                parts.Add(Entry.ShaderHint);
            }

            if (!string.IsNullOrWhiteSpace(Entry.SourceAssetFile))
            {
                parts.Add(Entry.SourceAssetFile);
            }

            return string.Join("  •  ", parts);
        }
    }

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(KindBadgeText));
        OnPropertyChanged(nameof(MetadataSummaryLine));
    }

    public bool MatchesSearch(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return true;
        }

        string q = query.Trim();
        return DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
               || NormalizedName.Contains(q, StringComparison.OrdinalIgnoreCase)
               || Entry.SourceAssetFile.Contains(q, StringComparison.OrdinalIgnoreCase)
               || (Entry.ShaderHint?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
               || (Entry.SourceFontName?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false);
    }
}
