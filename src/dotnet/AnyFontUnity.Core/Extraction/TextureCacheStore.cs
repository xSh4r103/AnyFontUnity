using AnyFontUnity.Core.Detection;

namespace AnyFontUnity.Core.Extraction;

/// <summary>
/// Manages cached texture/sprite manifests (<c>textures_manifest.json</c>) and lazily decoded
/// preview PNG files under <c>cache/&lt;GameId&gt;/textures_preview/</c>.
/// </summary>
public sealed class TextureCacheStore
{
    public TextureCacheStore(string cacheRootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheRootDirectory);
        CacheRootDirectory = Path.GetFullPath(cacheRootDirectory);
    }

    public string CacheRootDirectory { get; }

    public string GetGameCacheDirectory(string gameId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        return Path.Combine(CacheRootDirectory, gameId);
    }

    public bool HasManifest(string gameId)
        => !string.IsNullOrWhiteSpace(gameId)
           && File.Exists(Path.Combine(GetGameCacheDirectory(gameId), "textures_manifest.json"));

    public TextureCacheManifest? TryLoadManifest(string gameId)
        => string.IsNullOrWhiteSpace(gameId)
            ? null
            : StaticTextureExtractor.TryLoadManifest(CacheRootDirectory, gameId);

    public string? GetOrExtractPreviewPngPath(
        UnityGameInfo gameInfo,
        ExtractedTextureEntry entry,
        out string? errorMessage)
    {
        ArgumentNullException.ThrowIfNull(gameInfo);
        ArgumentNullException.ThrowIfNull(entry);
        errorMessage = null;

        string previewDir = Path.Combine(GetGameCacheDirectory(gameInfo.GameId), "textures_preview");
        string safeFile = $"{FontFileHelper.SanitizeFolderSegment(entry.Id)}.png";
        string previewPath = Path.Combine(previewDir, safeFile);

        if (File.Exists(previewPath) && new FileInfo(previewPath).Length > 0)
        {
            return previewPath;
        }

        byte[]? pngBytes = StaticTextureExtractor.ExtractEntryPngBytes(gameInfo, entry, out errorMessage);
        if (pngBytes is null || pngBytes.Length == 0)
        {
            return null;
        }

        Directory.CreateDirectory(previewDir);
        string tmp = previewPath + ".tmp";
        File.WriteAllBytes(tmp, pngBytes);
        File.Move(tmp, previewPath, overwrite: true);
        return previewPath;
    }

    public bool DeleteGameTextureCache(string gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId))
        {
            return false;
        }

        string gameDir = GetGameCacheDirectory(gameId);
        bool deleted = false;
        string manifestPath = Path.Combine(gameDir, "textures_manifest.json");
        if (File.Exists(manifestPath))
        {
            File.Delete(manifestPath);
            deleted = true;
        }

        string previewDir = Path.Combine(gameDir, "textures_preview");
        if (Directory.Exists(previewDir))
        {
            Directory.Delete(previewDir, recursive: true);
            deleted = true;
        }

        return deleted;
    }
}
