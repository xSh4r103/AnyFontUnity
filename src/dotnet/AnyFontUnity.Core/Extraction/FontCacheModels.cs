namespace AnyFontUnity.Core.Extraction;

public enum ExtractedFontKind
{
    UnityFont = 0,
    TextMeshPro = 1,
    TextCore = 2,
    NguiFont = 3
}

public enum FontAtlasChannelMode
{
    Unknown = 0,
    Alpha = 1,
    Red = 2,
    Color = 3
}

public enum FontDiscoverySource
{
    Static = 0,
    Runtime = 1,
    StaticAndRuntime = 2
}

/// <summary>
/// Typography metrics parsed from a TMP_FontAsset / TextCore.Text.FontAsset FaceInfo block.
/// </summary>
public sealed record FontFaceMetrics(
    string FamilyName,
    string StyleName,
    float PointSize,
    float Scale,
    float LineHeight,
    float AscentLine,
    float CapLine,
    float MeanLine,
    float Baseline,
    float DescentLine,
    float SuperscriptOffset,
    float SubscriptOffset,
    float UnderlineOffset,
    float UnderlineThickness,
    float TabWidth);

/// <summary>
/// Atlas texture metadata describing dimensions, padding, render mode, and SDF channel layout.
/// </summary>
public sealed record FontAtlasInfo(
    int Width,
    int Height,
    int Padding,
    int RenderMode,
    string TextureFormat,
    FontAtlasChannelMode ChannelMode,
    string PopulationMode);

/// <summary>
/// Glyph bounding box within the baked atlas texture (Unity bottom-left pixel coordinates).
/// </summary>
public sealed record FontGlyphRect(int X, int Y, int Width, int Height);

/// <summary>
/// Per-glyph bearing and advance metrics stored in pixels relative to FaceInfo.PointSize.
/// </summary>
public sealed record FontGlyphMetrics(
    float Width,
    float Height,
    float HorizontalBearingX,
    float HorizontalBearingY,
    float HorizontalAdvance);

/// <summary>
/// Single glyph entry stored inside <c>metrics.json</c>.
/// </summary>
public sealed record FontGlyphEntry(
    uint Index,
    FontGlyphMetrics Metrics,
    FontGlyphRect Rect,
    float Scale,
    int AtlasIndex);

/// <summary>
/// Unicode codepoint mapping from character code to glyph index.
/// </summary>
public sealed record FontCharacterEntry(
    uint Unicode,
    uint GlyphIndex,
    float Scale);

/// <summary>
/// Full glyph, character, and face metrics written to <c>metrics.json</c> for each extracted font.
/// </summary>
public sealed record ExtractedFontMetrics(
    string OriginalName,
    string NormalizedName,
    ExtractedFontKind FontKind,
    string Version,
    FontFaceMetrics? FaceInfo,
    FontAtlasInfo AtlasInfo,
    IReadOnlyList<FontGlyphEntry> Glyphs,
    IReadOnlyList<FontCharacterEntry> Characters);

/// <summary>
/// Summary entry inside <c>cache/&lt;game_id&gt;/manifest.json</c> pointing to cached font files.
/// </summary>
public sealed record ExtractedFontEntry(
    string Id,
    string OriginalName,
    string NormalizedName,
    ExtractedFontKind FontKind,
    string SourceAssetFile,
    long PathId,
    string? TtfRelativePath,
    string? AtlasRelativePath,
    string? MetricsRelativePath,
    int AtlasWidth,
    int AtlasHeight,
    int GlyphCount,
    int CharacterCount,
    string AtlasPopulationMode,
    bool IsDynamicEmpty,
    string? ShaderHint,
    string? SourceFontName,
    FontDiscoverySource DiscoverySource = FontDiscoverySource.Static,
    bool SeenAtRuntime = false,
    float? RuntimePointSize = null,
    float? RuntimeLineHeight = null,
    int? RuntimeGlyphCount = null);

/// <summary>
/// Root cache manifest persisted at <c>cache/&lt;game_id&gt;/manifest.json</c>.
/// </summary>
public sealed record FontCacheManifest(
    int SchemaVersion,
    string GameId,
    string DisplayName,
    string UnityVersion,
    string Backend,
    DateTimeOffset ScannedAtUtc,
    int ScannedAssetFiles,
    int ScannedBundleFiles,
    long ElapsedMilliseconds,
    bool IncludeAddressables,
    IReadOnlyList<ExtractedFontEntry> Fonts,
    IReadOnlyList<string> Warnings,
    DateTimeOffset? RuntimeProbedAtUtc = null);

/// <summary>
/// Options controlling static font extraction and cache storage location.
/// </summary>
public sealed record FontScanOptions(
    string CacheRootDirectory,
    bool IncludeAddressables = true,
    int MaxAddressablesBundles = 0);

/// <summary>
/// Progress payload emitted during multi-file / Addressables font scans.
/// </summary>
public sealed record FontScanProgress(
    string Stage,
    string CurrentFile,
    int ProcessedCount,
    int TotalCount,
    int FontsFoundSoFar);
