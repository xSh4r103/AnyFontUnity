using System.Globalization;
using System.Text.RegularExpressions;
using AnyFontUnity.Core.Contracts;
using AnyFontUnity.Core.Detection;
using AnyFontUnity.Core.Extraction;

namespace AnyFontUnity.Core.Probing;

/// <summary>
/// Summary of merging a runtime <c>inspect.json</c> report into the local <c>cache/&lt;GameId&gt;/</c> store.
/// </summary>
public sealed record RuntimeMergeSummary(
    FontCacheManifest Manifest,
    int TotalRuntimeFonts,
    int EnrichedExistingCount,
    int AddedRuntimeOnlyCount,
    int LinkedTtfCount);

/// <summary>
/// Tier-2 cache merger combining runtime <see cref="InspectReport"/> observations with static
/// <see cref="FontCacheManifest"/> entries (or synthesizing a new cache manifest for encrypted games).
/// </summary>
public static class RuntimeInspectMerger
{
    private static readonly Regex CoreLogFontDetectedRegex = new(
        @"\[FONT DETECTED\]\s+name=""(?<name>[^""]*)""\s+norm=""(?<norm>[^""]*)""\s+engine=(?<engine>\S+)\s+atlas=(?<atlas>\S+)\s+\(pt=(?<pt>[0-9.\-]+)\s+scale=(?<scale>[0-9.\-]+)\s+lh=(?<lh>[0-9.\-]+)\s+glyphs=(?<glyphs>[0-9\-]+)\)(?:\s+shader=""(?<shader>[^""]*)"")?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static IReadOnlyList<DetectedRuntimeFont> ParseDetectedFontsFromCoreLog(string coreLogPath)
    {
        if (string.IsNullOrWhiteSpace(coreLogPath) || !File.Exists(coreLogPath))
        {
            return [];
        }

        var results = new List<DetectedRuntimeFont>();
        var seen = new HashSet<(string Engine, string Norm)>();

        try
        {
            using var fs = new FileStream(coreLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs);
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                if (!line.Contains("[FONT DETECTED]", StringComparison.Ordinal))
                {
                    continue;
                }

                Match m = CoreLogFontDetectedRegex.Match(line);
                if (!m.Success)
                {
                    continue;
                }

                string name = m.Groups["name"].Value.Trim();
                string norm = m.Groups["norm"].Value.Trim();
                if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(norm))
                {
                    continue;
                }

                if (name.StartsWith("[AFU] ", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(norm))
                {
                    norm = FontNameNormalizer.Normalize(name);
                }

                string engine = m.Groups["engine"].Value.Trim();
                string atlas = m.Groups["atlas"].Value.Trim();
                var key = (engine.ToLowerInvariant(), norm.ToLowerInvariant());
                if (!seen.Add(key))
                {
                    continue;
                }

                float.TryParse(m.Groups["pt"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float pt);
                if (!float.TryParse(m.Groups["scale"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float scale) || scale <= 0f)
                {
                    scale = 1.0f;
                }
                float.TryParse(m.Groups["lh"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float lh);
                int.TryParse(m.Groups["glyphs"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int glyphs);
                string shader = m.Groups["shader"].Success ? m.Groups["shader"].Value.Trim() : string.Empty;

                results.Add(new DetectedRuntimeFont
                {
                    Name = name,
                    NormalizedName = norm,
                    Engine = engine,
                    AtlasMode = atlas,
                    PointSize = pt,
                    Scale = scale,
                    LineHeight = lh,
                    GlyphCount = glyphs,
                    MaterialShader = shader
                });
            }
        }
        catch
        {
            // Ignore locked or malformed log files during non-critical discovery.
        }

        return results;
    }

    public static RuntimeMergeSummary? TryMergeFromGameRuntimeArtifacts(
        UnityGameInfo gameInfo,
        string cacheRootDir,
        bool onlyIfNewerThanManifest = false)
    {
        if (gameInfo is null || string.IsNullOrWhiteSpace(gameInfo.GameDirectory) || string.IsNullOrWhiteSpace(cacheRootDir))
        {
            return null;
        }

        try
        {
            string afuDir = Path.Combine(gameInfo.GameDirectory, ContractConstants.GameSubdirName);
            string inspectJsonPath = Path.Combine(afuDir, ContractConstants.InspectFileName);
            string coreLogPath = Path.Combine(afuDir, ContractConstants.LogsSubdirName, "core.log");

            bool hasInspect = File.Exists(inspectJsonPath);
            bool hasCoreLog = File.Exists(coreLogPath);
            if (!hasInspect && !hasCoreLog)
            {
                return null;
            }

            if (onlyIfNewerThanManifest)
            {
                DateTime latestWriteUtc = DateTime.MinValue;
                if (hasInspect)
                {
                    latestWriteUtc = File.GetLastWriteTimeUtc(inspectJsonPath);
                }

                if (hasCoreLog)
                {
                    DateTime logWriteUtc = File.GetLastWriteTimeUtc(coreLogPath);
                    if (logWriteUtc > latestWriteUtc)
                    {
                        latestWriteUtc = logWriteUtc;
                    }
                }

                FontCacheManifest? existing = StaticFontExtractor.TryLoadManifest(cacheRootDir, gameInfo.GameId);
                if (existing?.RuntimeProbedAtUtc is DateTimeOffset probedUtc && latestWriteUtc <= probedUtc.UtcDateTime)
                {
                    return null;
                }
            }

            var mergedFonts = new List<DetectedRuntimeFont>();
            var seen = new HashSet<(string Engine, string Norm)>();
            bool loadedInspect = false;

            if (hasInspect)
            {
                try
                {
                    InspectReport inspectReport = ContractSerializer.ReadInspectReport(inspectJsonPath);
                    loadedInspect = true;
                    foreach (DetectedRuntimeFont rt in inspectReport.DetectedFonts)
                    {
                        string norm = !string.IsNullOrWhiteSpace(rt.NormalizedName)
                            ? rt.NormalizedName.Trim()
                            : FontNameNormalizer.Normalize(rt.Name);
                        var key = ((rt.Engine ?? string.Empty).Trim().ToLowerInvariant(), norm.ToLowerInvariant());
                        if (seen.Add(key))
                        {
                            mergedFonts.Add(rt);
                        }
                    }
                }
                catch
                {
                    // Ignore malformed inspect.json and fall back to core.log.
                }
            }

            if (hasCoreLog)
            {
                foreach (DetectedRuntimeFont rt in ParseDetectedFontsFromCoreLog(coreLogPath))
                {
                    var key = ((rt.Engine ?? string.Empty).Trim().ToLowerInvariant(), (rt.NormalizedName ?? string.Empty).Trim().ToLowerInvariant());
                    if (seen.Add(key))
                    {
                        mergedFonts.Add(rt);
                    }
                }
            }

            if (mergedFonts.Count == 0)
            {
                return null;
            }

            var report = new InspectReport
            {
                SchemaVersion = ContractConstants.SchemaVersion,
                ProcessName = gameInfo.ExecutableName,
                Backend = gameInfo.Backend.VariantLabel,
                Arch = gameInfo.Architecture.ToString().ToLowerInvariant(),
                DetectedFonts = mergedFonts
            };

            return MergeIntoCache(
                gameInfo,
                report,
                cacheRootDir,
                sourceAssetLabel: loadedInspect ? "runtime:inspect.json" : "runtime:core.log");
        }
        catch
        {
            return null;
        }
    }

    public static RuntimeMergeSummary MergeFromInspectFile(
        UnityGameInfo gameInfo,
        string inspectJsonPath,
        string cacheRootDir)
    {
        ArgumentNullException.ThrowIfNull(gameInfo);
        ArgumentException.ThrowIfNullOrWhiteSpace(inspectJsonPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheRootDir);

        InspectReport report = ContractSerializer.ReadInspectReport(inspectJsonPath);
        return MergeIntoCache(gameInfo, report, cacheRootDir);
    }

    public static RuntimeMergeSummary MergeIntoCache(
        UnityGameInfo gameInfo,
        InspectReport report,
        string cacheRootDir,
        string sourceAssetLabel = "runtime:inspect.json")
    {
        ArgumentNullException.ThrowIfNull(gameInfo);
        ArgumentNullException.ThrowIfNull(report);
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheRootDir);

        FontCacheManifest? existingManifest = StaticFontExtractor.TryLoadManifest(cacheRootDir, gameInfo.GameId);
        List<ExtractedFontEntry> workingFonts = existingManifest?.Fonts.ToList() ?? [];
        List<string> warnings = existingManifest?.Warnings.ToList() ?? [];

        // Build lookup from cached UnityFont entries containing real .ttf/.otf files for automatic fallback linking.
        var cachedTtfByNorm = new Dictionary<string, (string RelPath, string OriginalName)>(StringComparer.OrdinalIgnoreCase);
        foreach (ExtractedFontEntry entry in workingFonts)
        {
            if (entry.FontKind == ExtractedFontKind.UnityFont && !string.IsNullOrWhiteSpace(entry.TtfRelativePath))
            {
                string key = string.IsNullOrWhiteSpace(entry.NormalizedName)
                    ? FontNameNormalizer.Normalize(entry.OriginalName)
                    : entry.NormalizedName;
                cachedTtfByNorm.TryAdd(key, (entry.TtfRelativePath!, entry.OriginalName));
            }
        }

        string gameCacheDir = Path.Combine(cacheRootDir, gameInfo.GameId);
        string fontsRootDir = Path.Combine(gameCacheDir, "fonts");
        Directory.CreateDirectory(fontsRootDir);

        int enrichedCount = 0;
        int addedCount = 0;
        int linkedTtfCount = 0;
        int nextFolderOrdinal = ComputeNextOrdinal(workingFonts);

        foreach (DetectedRuntimeFont rt in report.DetectedFonts)
        {
            if (string.IsNullOrWhiteSpace(rt.Name) && string.IsNullOrWhiteSpace(rt.NormalizedName))
            {
                continue;
            }

            ExtractedFontKind kind = MapEngineToKind(rt.Engine);
            string displayName = !string.IsNullOrWhiteSpace(rt.Name) ? rt.Name.Trim() : rt.NormalizedName.Trim();
            string norm = !string.IsNullOrWhiteSpace(rt.NormalizedName)
                ? rt.NormalizedName.Trim()
                : FontNameNormalizer.Normalize(displayName);

            int matchIndex = FindMatchingFontIndex(workingFonts, kind, norm, displayName);
            if (matchIndex >= 0)
            {
                ExtractedFontEntry cur = workingFonts[matchIndex];
                string? ttfRel = cur.TtfRelativePath;
                string? srcFontName = cur.SourceFontName;
                if (ttfRel is null && cachedTtfByNorm.TryGetValue(norm, out var ttfMatch))
                {
                    ttfRel = ttfMatch.RelPath;
                    srcFontName ??= ttfMatch.OriginalName;
                    linkedTtfCount++;
                }

                string? shader = !string.IsNullOrWhiteSpace(rt.MaterialShader)
                    ? rt.MaterialShader.Trim()
                    : cur.ShaderHint;

                string popMode = !string.IsNullOrWhiteSpace(rt.AtlasMode) &&
                                 !string.Equals(rt.AtlasMode, "unknown", StringComparison.OrdinalIgnoreCase)
                    ? NormalizePopulationModeLabel(rt.AtlasMode, cur.AtlasPopulationMode)
                    : cur.AtlasPopulationMode;

                int effectiveGlyphCount = cur.GlyphCount > 0 ? cur.GlyphCount : rt.GlyphCount;
                bool isDynamicEmpty = cur.IsDynamicEmpty && rt.GlyphCount <= 0 && ttfRel is null;

                workingFonts[matchIndex] = cur with
                {
                    TtfRelativePath = ttfRel,
                    SourceFontName = srcFontName,
                    ShaderHint = shader,
                    AtlasPopulationMode = popMode,
                    GlyphCount = effectiveGlyphCount,
                    IsDynamicEmpty = isDynamicEmpty,
                    DiscoverySource = cur.DiscoverySource == FontDiscoverySource.Runtime
                        ? FontDiscoverySource.Runtime
                        : FontDiscoverySource.StaticAndRuntime,
                    SeenAtRuntime = true,
                    RuntimePointSize = rt.PointSize > 0 ? rt.PointSize : cur.RuntimePointSize,
                    RuntimeLineHeight = rt.LineHeight > 0 ? rt.LineHeight : cur.RuntimeLineHeight,
                    RuntimeGlyphCount = rt.GlyphCount > 0 ? rt.GlyphCount : cur.RuntimeGlyphCount
                };
                enrichedCount++;
            }
            else
            {
                string folderId = $"{nextFolderOrdinal++:D3}_{FontFileHelper.SanitizeFolderSegment(displayName)}";
                string fontDirRel = Path.Combine("fonts", folderId).Replace('\\', '/');
                string fontDirAbs = Path.Combine(fontsRootDir, folderId);
                Directory.CreateDirectory(fontDirAbs);

                string? ttfRel = null;
                string? srcFontName = null;
                if (cachedTtfByNorm.TryGetValue(norm, out var ttfMatch))
                {
                    ttfRel = ttfMatch.RelPath;
                    srcFontName = ttfMatch.OriginalName;
                    linkedTtfCount++;
                }

                string popMode = NormalizePopulationModeLabel(rt.AtlasMode, "Dynamic");
                var faceMetrics = new FontFaceMetrics(
                    FamilyName: displayName,
                    StyleName: string.Empty,
                    PointSize: rt.PointSize,
                    Scale: rt.Scale > 0 ? rt.Scale : 1.0f,
                    LineHeight: rt.LineHeight,
                    AscentLine: 0f,
                    CapLine: 0f,
                    MeanLine: 0f,
                    Baseline: 0f,
                    DescentLine: 0f,
                    SuperscriptOffset: 0f,
                    SubscriptOffset: 0f,
                    UnderlineOffset: 0f,
                    UnderlineThickness: 0f,
                    TabWidth: 0f);

                var metrics = new ExtractedFontMetrics(
                    OriginalName: displayName,
                    NormalizedName: norm,
                    FontKind: kind,
                    Version: "RuntimeInspect",
                    FaceInfo: faceMetrics,
                    AtlasInfo: new FontAtlasInfo(0, 0, 0, 0, "Runtime", FontAtlasChannelMode.Unknown, popMode),
                    Glyphs: [],
                    Characters: []);

                StaticFontExtractor.WriteMetricsAtomic(Path.Combine(fontDirAbs, "metrics.json"), metrics);
                string metricsRel = $"{fontDirRel}/metrics.json";

                workingFonts.Add(new ExtractedFontEntry(
                    Id: folderId,
                    OriginalName: displayName,
                    NormalizedName: norm,
                    FontKind: kind,
                    SourceAssetFile: sourceAssetLabel,
                    PathId: 0,
                    TtfRelativePath: ttfRel,
                    AtlasRelativePath: null,
                    MetricsRelativePath: metricsRel,
                    AtlasWidth: 0,
                    AtlasHeight: 0,
                    GlyphCount: rt.GlyphCount,
                    CharacterCount: 0,
                    AtlasPopulationMode: popMode,
                    IsDynamicEmpty: rt.GlyphCount <= 0 && ttfRel is null,
                    ShaderHint: string.IsNullOrWhiteSpace(rt.MaterialShader) ? null : rt.MaterialShader.Trim(),
                    SourceFontName: srcFontName,
                    DiscoverySource: FontDiscoverySource.Runtime,
                    SeenAtRuntime: true,
                    RuntimePointSize: rt.PointSize > 0 ? rt.PointSize : null,
                    RuntimeLineHeight: rt.LineHeight > 0 ? rt.LineHeight : null,
                    RuntimeGlyphCount: rt.GlyphCount > 0 ? rt.GlyphCount : null));
                addedCount++;
            }
        }

        List<ExtractedFontEntry> sorted = workingFonts
            .OrderByDescending(f => f.SeenAtRuntime)
            .ThenBy(f => f.FontKind)
            .ThenBy(f => f.OriginalName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        DateTimeOffset now = DateTimeOffset.UtcNow;
        var updatedManifest = existingManifest is not null
            ? existingManifest with
            {
                Fonts = sorted,
                Warnings = warnings,
                RuntimeProbedAtUtc = now
            }
            : new FontCacheManifest(
                SchemaVersion: ContractConstants.SchemaVersion,
                GameId: gameInfo.GameId,
                DisplayName: gameInfo.DisplayName,
                UnityVersion: gameInfo.UnityVersion.Raw,
                Backend: gameInfo.Backend.VariantLabel,
                ScannedAtUtc: now,
                ScannedAssetFiles: 0,
                ScannedBundleFiles: 0,
                ElapsedMilliseconds: 0,
                IncludeAddressables: true,
                Fonts: sorted,
                Warnings: warnings,
                RuntimeProbedAtUtc: now);

        StaticFontExtractor.SaveManifest(cacheRootDir, updatedManifest);

        return new RuntimeMergeSummary(
            Manifest: updatedManifest,
            TotalRuntimeFonts: report.DetectedFonts.Count,
            EnrichedExistingCount: enrichedCount,
            AddedRuntimeOnlyCount: addedCount,
            LinkedTtfCount: linkedTtfCount);
    }

    private static ExtractedFontKind MapEngineToKind(string? engine) =>
        (engine ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "textcore" => ExtractedFontKind.TextCore,
            "legacy" or "legacy_ui" => ExtractedFontKind.UnityFont,
            "ngui" => ExtractedFontKind.NguiFont,
            _ => ExtractedFontKind.TextMeshPro
        };

    private static string NormalizePopulationModeLabel(string? rawMode, string fallback) =>
        (rawMode ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "static" => "Static",
            "dynamic" => "Dynamic",
            "dynamicos" => "DynamicOS",
            "bitmap" => string.IsNullOrWhiteSpace(fallback) ? "NGUI Bitmap" : fallback,
            _ => string.IsNullOrWhiteSpace(fallback) ? "Dynamic" : fallback
        };

    private static int FindMatchingFontIndex(
        IReadOnlyList<ExtractedFontEntry> entries,
        ExtractedFontKind kind,
        string normalizedName,
        string originalName)
    {
        for (int i = 0; i < entries.Count; i++)
        {
            ExtractedFontEntry e = entries[i];
            if (e.FontKind != kind) continue;
            if (!string.IsNullOrEmpty(normalizedName) &&
                string.Equals(e.NormalizedName, normalizedName, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        for (int i = 0; i < entries.Count; i++)
        {
            ExtractedFontEntry e = entries[i];
            if (e.FontKind != kind) continue;
            if (string.Equals(e.OriginalName, originalName, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private static int ComputeNextOrdinal(IReadOnlyList<ExtractedFontEntry> entries)
    {
        int maxOrdinal = entries.Count;
        foreach (ExtractedFontEntry entry in entries)
        {
            int underscore = entry.Id.IndexOf('_');
            if (underscore > 0 && int.TryParse(entry.Id[..underscore], out int parsed) && parsed > maxOrdinal)
            {
                maxOrdinal = parsed;
            }
        }

        return maxOrdinal + 1;
    }
}
