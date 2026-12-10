using AnyFontUnity.Core.Contracts;

namespace AnyFontUnity.Core.Extraction;

public enum ExtractedTextureKind
{
    Texture2D = 0,
    UnitySprite = 1,
    NguiSprite = 2
}

public sealed record TextureScanOptions(
    string CacheRootDirectory,
    bool IncludeAddressables = true,
    int MaxAddressablesBundles = 0);

public sealed record TextureScanProgress(
    string Stage,
    string CurrentFile,
    int CompletedUnits,
    int TotalUnits,
    int FoundTextures,
    int FoundSprites);

public sealed record ExtractedTextureEntry(
    string Id,
    string Name,
    string ParentTextureName,
    ExtractedTextureKind Kind,
    string SourceAssetFile,
    string TextureSourceAssetFile,
    long TexturePathId,
    int TextureWidth,
    int TextureHeight,
    string TextureFormat,
    int Width,
    int Height,
    int CropX,
    int CropY,
    int CropWidth,
    int CropHeight,
    int PadLeft,
    int PadRight,
    int PadTop,
    int PadBottom,
    int ChildSpriteCount,
    bool IsUiCandidate);

public sealed record TextureCacheManifest(
    int SchemaVersion,
    string GameId,
    string DisplayName,
    string UnityVersion,
    string Backend,
    DateTimeOffset ScannedAtUtc,
    int ScannedAssetFiles,
    int ScannedBundleFiles,
    long ElapsedMilliseconds,
    List<ExtractedTextureEntry> Textures,
    List<string> Warnings)
{
    public static TextureCacheManifest Empty(string gameId, string displayName) => new(
        SchemaVersion: ContractConstants.SchemaVersion,
        GameId: gameId,
        DisplayName: displayName,
        UnityVersion: string.Empty,
        Backend: string.Empty,
        ScannedAtUtc: DateTimeOffset.UtcNow,
        ScannedAssetFiles: 0,
        ScannedBundleFiles: 0,
        ElapsedMilliseconds: 0,
        Textures: [],
        Warnings: []);
}
