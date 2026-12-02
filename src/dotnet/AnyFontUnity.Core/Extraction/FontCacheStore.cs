using System.Text.Json;
using System.Text.Json.Serialization;

namespace AnyFontUnity.Core.Extraction;

/// <summary>
/// Disk cache presence and size statistics for a specific Unity game.
/// </summary>
public sealed record FontCacheStats(
    bool Exists,
    string GameCacheDirectory,
    int FileCount,
    long TotalBytes,
    DateTimeOffset? ScannedAtUtc,
    DateTimeOffset? RuntimeProbedAtUtc);

/// <summary>
/// Manages reading, resolving, inspecting, and clearing per-game font caches under <c>cache/&lt;GameId&gt;/</c>.
/// </summary>
public sealed class FontCacheStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public FontCacheStore(string cacheRootDirectory)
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
           && File.Exists(Path.Combine(GetGameCacheDirectory(gameId), "manifest.json"));

    public FontCacheManifest? TryLoadManifest(string gameId)
        => string.IsNullOrWhiteSpace(gameId)
            ? null
            : StaticFontExtractor.TryLoadManifest(CacheRootDirectory, gameId);

    public ExtractedFontMetrics? TryLoadMetrics(string gameId, ExtractedFontEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        string? metricsPath = ResolveCachedFilePath(gameId, entry.MetricsRelativePath);
        if (string.IsNullOrEmpty(metricsPath))
        {
            return null;
        }

        try
        {
            string json = File.ReadAllText(metricsPath);
            return JsonSerializer.Deserialize<ExtractedFontMetrics>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Safely resolves a cache-relative file path while rejecting directory traversal outside <c>cache/&lt;GameId&gt;/</c>.
    /// </summary>
    public string? ResolveCachedFilePath(string gameId, string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(gameId) || string.IsNullOrWhiteSpace(relativePath))
        {
            return null;
        }

        try
        {
            string gameCacheDir = Path.GetFullPath(GetGameCacheDirectory(gameId));
            string normalizedRel = relativePath.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
            string fullPath = Path.GetFullPath(Path.Combine(gameCacheDir, normalizedRel));

            string dirWithSep = gameCacheDir.EndsWith(Path.DirectorySeparatorChar)
                ? gameCacheDir
                : gameCacheDir + Path.DirectorySeparatorChar;

            if (!fullPath.StartsWith(dirWithSep, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return File.Exists(fullPath) ? fullPath : null;
        }
        catch
        {
            return null;
        }
    }

    public FontCacheStats GetStats(string gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId))
        {
            return new FontCacheStats(false, CacheRootDirectory, 0, 0, null, null);
        }

        string gameCacheDir = GetGameCacheDirectory(gameId);
        FontCacheManifest? manifest = TryLoadManifest(gameId);

        if (!Directory.Exists(gameCacheDir))
        {
            return new FontCacheStats(false, gameCacheDir, 0, 0, manifest?.ScannedAtUtc, manifest?.RuntimeProbedAtUtc);
        }

        int fileCount = 0;
        long totalBytes = 0;

        try
        {
            foreach (FileInfo file in new DirectoryInfo(gameCacheDir).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                fileCount++;
                totalBytes += file.Length;
            }
        }
        catch
        {
            // Return best-effort counts if transient IO occurs.
        }

        return new FontCacheStats(
            Exists: fileCount > 0,
            GameCacheDirectory: gameCacheDir,
            FileCount: fileCount,
            TotalBytes: totalBytes,
            ScannedAtUtc: manifest?.ScannedAtUtc,
            RuntimeProbedAtUtc: manifest?.RuntimeProbedAtUtc);
    }

    public bool DeleteGameCache(string gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId))
        {
            return false;
        }

        string gameCacheDir = GetGameCacheDirectory(gameId);
        if (!Directory.Exists(gameCacheDir))
        {
            return false;
        }

        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                foreach (string file in Directory.EnumerateFiles(gameCacheDir, "*", SearchOption.AllDirectories))
                {
                    FileAttributes attrs = File.GetAttributes(file);
                    if ((attrs & FileAttributes.ReadOnly) != 0)
                    {
                        File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
                    }
                }

                Directory.Delete(gameCacheDir, recursive: true);
                return true;
            }
            catch when (attempt < 3)
            {
                Thread.Sleep(120);
            }
        }

        return false;
    }
}
