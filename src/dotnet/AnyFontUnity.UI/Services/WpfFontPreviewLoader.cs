using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media;

namespace AnyFontUnity.UI.Services;

/// <summary>
/// Safely loads <see cref="FontFamily"/> instances for WPF UI previews by copying font files into
/// immutable per-session shadow files under <c>cache/.wpf_preview/</c> and eagerly validating
/// DirectWrite font tables before WPF layout touches them.
/// Prevents <see cref="FileNotFoundException"/> crashes when cached game fonts or packs are deleted or re-scanned.
/// </summary>
public static class WpfFontPreviewLoader
{
    private static readonly object SyncRoot = new();
    private static readonly Dictionary<string, FontFamily?> SessionCache = new(StringComparer.Ordinal);
    private static readonly string PreviewRootDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cache", ".wpf_preview");
    private static readonly string SessionDir = Path.Combine(PreviewRootDir, $"s_{Environment.ProcessId}_{Guid.NewGuid():N}");

    /// <summary>
    /// Removes orphaned shadow-copy session folders from earlier launches.
    /// Safe to call at startup before any previews are rendered.
    /// </summary>
    public static void CleanupStaleSessions()
    {
        try
        {
            if (!Directory.Exists(PreviewRootDir))
            {
                return;
            }

            foreach (string dir in Directory.EnumerateDirectories(PreviewRootDir))
            {
                if (string.Equals(Path.GetFullPath(dir), Path.GetFullPath(SessionDir), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    Directory.Delete(dir, recursive: true);
                }
                catch
                {
                    // Another running instance or OS font cache may hold a handle; next startup cleans it.
                }
            }
        }
        catch
        {
            // Never fail startup over temporary preview cleanup.
        }
    }

    /// <summary>
    /// Best-effort cleanup of the current session's shadow-copy folder on application exit.
    /// </summary>
    public static void CleanupCurrentSession()
    {
        lock (SyncRoot)
        {
            SessionCache.Clear();
        }

        try
        {
            if (Directory.Exists(SessionDir))
            {
                Directory.Delete(SessionDir, recursive: true);
            }

            if (Directory.Exists(PreviewRootDir) && !Directory.EnumerateFileSystemEntries(PreviewRootDir).Any())
            {
                Directory.Delete(PreviewRootDir, recursive: false);
            }
        }
        catch
        {
            // DirectWrite may keep memory-mapped handles alive until process termination; CleanupStaleSessions handles leftovers.
        }
    }

    /// <summary>
    /// Loads and pre-validates a <see cref="FontFamily"/> from an immutable shadow copy of <paramref name="sourceFontPath"/>.
    /// Returns <see langword="null"/> instead of letting WPF throw later inside DirectWrite layout passes.
    /// </summary>
    public static FontFamily? LoadSafely(string? sourceFontPath)
    {
        if (string.IsNullOrWhiteSpace(sourceFontPath) || !File.Exists(sourceFontPath))
        {
            return null;
        }

        try
        {
            string fullSource = Path.GetFullPath(sourceFontPath);
            var info = new FileInfo(fullSource);
            if (!info.Exists || info.Length <= 0)
            {
                return null;
            }

            string cacheKey = ComputeSignatureKey(fullSource, info.Length, info.LastWriteTimeUtc.Ticks);
            string ext = NormalizeFontExtension(info.Extension);

            lock (SyncRoot)
            {
                if (SessionCache.TryGetValue(cacheKey, out FontFamily? cached))
                {
                    return cached;
                }

                Directory.CreateDirectory(SessionDir);
                string stagedPath = Path.Combine(SessionDir, cacheKey + ext);
                if (!File.Exists(stagedPath))
                {
                    File.Copy(fullSource, stagedPath, overwrite: false);
                }

                FontFamily? validated = LoadAndValidateInternal(stagedPath);
                SessionCache[cacheKey] = validated;
                return validated;
            }
        }
        catch
        {
            return null;
        }
    }

    private static FontFamily? LoadAndValidateInternal(string stagedFontPath)
    {
        try
        {
            FontFamily? ff = Fonts.GetFontFamilies(stagedFontPath).FirstOrDefault();
            if (ff is null)
            {
                return null;
            }

            // Force DirectWrite to open the staged file and parse GSUB/GPOS tables eagerly inside try/catch.
            var typeface = new Typeface(ff, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var probeText = new FormattedText(
                "A",
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                typeface,
                16.0,
                Brushes.White,
                1.0);
            _ = probeText.Width;
            return ff;
        }
        catch
        {
            return null;
        }
    }

    private static string ComputeSignatureKey(string fullPath, long length, long lastWriteTicks)
    {
        string raw = $"{fullPath.ToUpperInvariant()}|{length}|{lastWriteTicks}";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
    }

    private static string NormalizeFontExtension(string ext)
        => ext.Equals(".otf", StringComparison.OrdinalIgnoreCase) ? ".otf" : ".ttf";
}
