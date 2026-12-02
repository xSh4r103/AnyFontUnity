using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using AssetsTools.NET.Texture;
using AnyFontUnity.Core.Contracts;
using AnyFontUnity.Core.Detection;

namespace AnyFontUnity.Core.Extraction;

/// <summary>
/// Tier-1 static Unity asset &amp; bundle font extractor using <see cref="AssetsManager"/> + <c>classdata.tpk</c>,
/// <c>MonoCecilTempGenerator</c>, and <see cref="TmpBinaryFallbackReader"/> for stripped IL2CPP games.
/// </summary>
public static class StaticFontExtractor
{
    private const string EmbeddedTpkName = "AnyFontUnity.Core.Resources.classdata.tpk";
    private const string ManifestFileName = "manifest.json";
    private const string MetricsFileName = "metrics.json";

    private static readonly UTF8EncodingNoBom Utf8NoBom = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>
    /// Scans all eligible Unity asset files and bundles for fonts, extracts <c>.ttf/.otf</c>, baked
    /// <c>atlas.png</c>, and <c>metrics.json</c> into <c>cache/&lt;GameId&gt;/</c>, and writes <c>manifest.json</c>.
    /// </summary>
    public static FontCacheManifest ExtractToCache(
        UnityGameInfo gameInfo,
        FontScanOptions options,
        IProgress<FontScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(gameInfo);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.CacheRootDirectory);

        var sw = Stopwatch.StartNew();
        var warnings = new List<string>();
        var candidates = new List<FontCandidate>();
        int scannedAssetFiles = 0;
        int scannedBundleFiles = 0;

        string gameCacheDir = Path.Combine(options.CacheRootDirectory, gameInfo.GameId);
        string fontsRootDir = Path.Combine(gameCacheDir, "fonts");
        ResetDirectoryCleanly(fontsRootDir);
        Directory.CreateDirectory(fontsRootDir);

        var manager = new AssetsManager
        {
            UseTemplateFieldCache = true,
            UseMonoTemplateFieldCache = true,
            UseRefTypeManagerCache = true,
            UseQuickLookup = true
        };

        MonoCecilTempGenerator? monoTempGen = null;
        try
        {
            LoadEmbeddedClassPackage(manager);

            string managedDir = Path.Combine(gameInfo.DataDirectory, "Managed");
            if (gameInfo.Backend.Kind == ScriptingBackendKind.Mono && Directory.Exists(managedDir))
            {
                monoTempGen = new MonoCecilTempGenerator(managedDir);
                manager.MonoTempGenerator = monoTempGen;
            }

            // Phase A: Loose serialized asset files inside *_Data.
            List<string> looseFiles = EnumerateLooseAssetFiles(gameInfo.DataDirectory);
            for (int i = 0; i < looseFiles.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string filePath = looseFiles[i];
                string relSource = MakeRelativePath(gameInfo.DataDirectory, filePath);
                progress?.Report(new FontScanProgress("LooseAssets", relSource, i + 1, looseFiles.Count, candidates.Count));

                try
                {
                    AssetsFileInstance afileInst = manager.LoadAssetsFile(filePath, loadDeps: false);
                    scannedAssetFiles++;
                    EnsureClassDatabaseLoaded(manager, afileInst.file, gameInfo.UnityVersion.Raw);
                    ScanAssetsFile(manager, afileInst, "LooseAssets", i + 1, looseFiles.Count, relSource, gameInfo.UnityVersion.Raw, candidates, warnings, progress, cancellationToken);
                    manager.UnloadAssetsFile(afileInst);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    warnings.Add($"Skipped loose asset '{relSource}': {ex.Message}");
                }
            }

            // Phase B: Packed data.unity3d (e.g. Scavland).
            string dataUnity3dPath = Path.Combine(gameInfo.DataDirectory, "data.unity3d");
            if (File.Exists(dataUnity3dPath))
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new FontScanProgress("PackedUnity3D", "data.unity3d", 1, 1, candidates.Count));
                scannedBundleFiles++;
                ScanBundleFile(manager, dataUnity3dPath, "PackedUnity3D", "data.unity3d", gameInfo.UnityVersion.Raw, ref scannedAssetFiles, candidates, warnings, reportEntryProgress: true, progress, cancellationToken);
            }

            // Phase C: Addressables bundles inside StreamingAssets\aa.
            if (options.IncludeAddressables)
            {
                List<string> bundleFiles = EnumerateAddressablesBundles(gameInfo.DataDirectory);
                if (options.MaxAddressablesBundles > 0 && bundleFiles.Count > options.MaxAddressablesBundles)
                {
                    bundleFiles = bundleFiles.Take(options.MaxAddressablesBundles).ToList();
                }

                for (int i = 0; i < bundleFiles.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string bundlePath = bundleFiles[i];
                    string relSource = MakeRelativePath(gameInfo.DataDirectory, bundlePath);
                    progress?.Report(new FontScanProgress("Addressables", relSource, i + 1, bundleFiles.Count, candidates.Count));
                    scannedBundleFiles++;
                    ScanBundleFile(manager, bundlePath, "Addressables", relSource, gameInfo.UnityVersion.Raw, ref scannedAssetFiles, candidates, warnings, reportEntryProgress: false, progress, cancellationToken);
                }
            }
        }
        finally
        {
            manager.UnloadAll(unloadClassData: true);
            monoTempGen?.Dispose();
        }

        List<FontCandidate> merged = DeduplicateAndMergeCandidates(candidates);
        var manifestEntries = new List<ExtractedFontEntry>(merged.Count);

        for (int i = 0; i < merged.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FontCandidate item = merged[i];
            string safeFolder = $"{i + 1:D3}_{FontFileHelper.SanitizeFolderSegment(item.OriginalName)}";
            string fontDirRel = Path.Combine("fonts", safeFolder).Replace('\\', '/');
            string fontDirAbs = Path.Combine(fontsRootDir, safeFolder);
            Directory.CreateDirectory(fontDirAbs);

            string? ttfRel = null;
            if (item.FontBytes is { Length: > 0 } && !string.IsNullOrEmpty(item.FontExtension))
            {
                string fontFileName = "font" + item.FontExtension;
                File.WriteAllBytes(Path.Combine(fontDirAbs, fontFileName), item.FontBytes);
                ttfRel = $"{fontDirRel}/{fontFileName}";
            }

            string? atlasRel = null;
            if (item.AtlasPngBytes is { Length: > 0 })
            {
                File.WriteAllBytes(Path.Combine(fontDirAbs, "atlas.png"), item.AtlasPngBytes);
                atlasRel = $"{fontDirRel}/atlas.png";
            }

            string? metricsRel = null;
            if (item.Metrics is not null)
            {
                string metricsJson = JsonSerializer.Serialize(item.Metrics, JsonOptions);
                File.WriteAllText(Path.Combine(fontDirAbs, MetricsFileName), metricsJson, Utf8NoBom);
                metricsRel = $"{fontDirRel}/{MetricsFileName}";
            }

            bool isDynamicEmpty = (item.AtlasWidth == 0 || item.AtlasHeight == 0 || item.GlyphCount == 0)
                                  && item.PopulationMode.StartsWith("Dynamic", StringComparison.OrdinalIgnoreCase);

            manifestEntries.Add(new ExtractedFontEntry(
                Id: safeFolder,
                OriginalName: item.OriginalName,
                NormalizedName: item.NormalizedName,
                FontKind: item.Kind,
                SourceAssetFile: item.SourceAssetFile,
                PathId: item.PathId,
                TtfRelativePath: ttfRel,
                AtlasRelativePath: atlasRel,
                MetricsRelativePath: metricsRel,
                AtlasWidth: item.AtlasWidth,
                AtlasHeight: item.AtlasHeight,
                GlyphCount: item.GlyphCount,
                CharacterCount: item.CharacterCount,
                AtlasPopulationMode: item.PopulationMode,
                IsDynamicEmpty: isDynamicEmpty,
                ShaderHint: item.ShaderHint,
                SourceFontName: item.SourceFontName));
        }

        sw.Stop();
        var manifest = new FontCacheManifest(
            SchemaVersion: ContractConstants.SchemaVersion,
            GameId: gameInfo.GameId,
            DisplayName: gameInfo.DisplayName,
            UnityVersion: gameInfo.UnityVersion.Raw,
            Backend: gameInfo.Backend.VariantLabel,
            ScannedAtUtc: DateTimeOffset.UtcNow,
            ScannedAssetFiles: scannedAssetFiles,
            ScannedBundleFiles: scannedBundleFiles,
            ElapsedMilliseconds: sw.ElapsedMilliseconds,
            IncludeAddressables: options.IncludeAddressables,
            Fonts: manifestEntries,
            Warnings: warnings.Distinct(StringComparer.Ordinal).ToList());

        WriteManifestAtomic(Path.Combine(gameCacheDir, ManifestFileName), manifest);
        return manifest;
    }

    /// <summary>
    /// Loads a previously persisted <see cref="FontCacheManifest"/> from <c>cache/&lt;GameId&gt;/manifest.json</c>.
    /// </summary>
    public static FontCacheManifest? TryLoadManifest(string cacheRootDir, string gameId)
    {
        if (string.IsNullOrWhiteSpace(cacheRootDir) || string.IsNullOrWhiteSpace(gameId))
        {
            return null;
        }

        string path = Path.Combine(cacheRootDir, gameId, ManifestFileName);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            string json = File.ReadAllText(path, Utf8NoBom);
            return JsonSerializer.Deserialize<FontCacheManifest>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Atomically persists a <see cref="FontCacheManifest"/> to <c>cache/&lt;GameId&gt;/manifest.json</c>.
    /// </summary>
    public static void SaveManifest(string cacheRootDir, FontCacheManifest manifest)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheRootDir);
        ArgumentNullException.ThrowIfNull(manifest);
        WriteManifestAtomic(Path.Combine(cacheRootDir, manifest.GameId, ManifestFileName), manifest);
    }

    internal static void WriteMetricsAtomic(string filePath, ExtractedFontMetrics metrics)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(metrics);

        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tmp = filePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(metrics, JsonOptions), Utf8NoBom);
        File.Move(tmp, filePath, overwrite: true);
    }

    private static void LoadEmbeddedClassPackage(AssetsManager manager)
    {
        using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedTpkName);
        if (stream is null)
        {
            throw new InvalidOperationException($"Missing embedded class package resource '{EmbeddedTpkName}'.");
        }

        manager.LoadClassPackage(stream);
    }

    private static void EnsureClassDatabaseLoaded(AssetsManager manager, AssetsFile afile, string fallbackUnityVersion)
    {
        string fileVersion = afile.Metadata.UnityVersion;
        if (!string.IsNullOrWhiteSpace(fileVersion) &&
            !string.Equals(fileVersion, "0.0.0", StringComparison.Ordinal))
        {
            if (manager.LoadClassDatabaseFromPackage(fileVersion) is not null)
            {
                return;
            }
        }

        if (!string.IsNullOrWhiteSpace(fallbackUnityVersion) &&
            manager.LoadClassDatabaseFromPackage(fallbackUnityVersion) is not null)
        {
            return;
        }

        if (manager.ClassPackage?.TpkTypeTree?.Versions is { Count: > 0 } versions)
        {
            UnityVersion latest = versions[^1];
            manager.LoadClassDatabaseFromPackage(latest);
        }
    }

    private static void ScanBundleFile(
        AssetsManager manager,
        string bundlePath,
        string stageName,
        string relBundleSource,
        string fallbackUnityVersion,
        ref int scannedAssetFiles,
        List<FontCandidate> candidates,
        List<string> warnings,
        bool reportEntryProgress,
        IProgress<FontScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        BundleFileInstance? bunInst = null;
        try
        {
            bunInst = manager.LoadBundleFile(bundlePath, unpackIfPacked: false);
            if (bunInst.file.DataIsCompressed)
            {
                manager.UnloadBundleFile(bunInst);
                bunInst = manager.LoadBundleFile(bundlePath, unpackIfPacked: true);
            }

            List<AssetBundleDirectoryInfo> dirInfos = bunInst.file.BlockAndDirInfo.DirectoryInfos;
            var serializedIndices = new List<int>(dirInfos.Count);
            for (int i = 0; i < dirInfos.Count; i++)
            {
                AssetBundleDirectoryInfo dirEntry = dirInfos[i];
                if (dirEntry.IsSerialized &&
                    !dirEntry.Name.EndsWith(".resS", StringComparison.OrdinalIgnoreCase) &&
                    !dirEntry.Name.EndsWith(".resource", StringComparison.OrdinalIgnoreCase))
                {
                    serializedIndices.Add(i);
                }
            }

            var loadedBundleAssets = new List<AssetsFileInstance>();
            for (int k = 0; k < serializedIndices.Count; k++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int i = serializedIndices[k];
                AssetBundleDirectoryInfo dirEntry = dirInfos[i];
                string sourceLabel = $"{relBundleSource}!/{dirEntry.Name}";

                if (reportEntryProgress)
                {
                    progress?.Report(new FontScanProgress(stageName, dirEntry.Name, k + 1, serializedIndices.Count, candidates.Count));
                }

                try
                {
                    AssetsFileInstance afileInst = manager.LoadAssetsFileFromBundle(bunInst, i, loadDeps: false);
                    scannedAssetFiles++;
                    loadedBundleAssets.Add(afileInst);
                    EnsureClassDatabaseLoaded(manager, afileInst.file, fallbackUnityVersion);

                    ScanAssetsFile(
                        manager,
                        afileInst,
                        stageName,
                        reportEntryProgress ? k + 1 : 1,
                        reportEntryProgress ? serializedIndices.Count : 1,
                        sourceLabel,
                        fallbackUnityVersion,
                        candidates,
                        warnings,
                        reportEntryProgress ? progress : null,
                        cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    warnings.Add($"Skipped bundle entry '{sourceLabel}': {ex.Message}");
                }
            }

            foreach (AssetsFileInstance child in loadedBundleAssets)
            {
                manager.UnloadAssetsFile(child);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            warnings.Add($"Skipped bundle '{relBundleSource}': {ex.Message}");
        }
        finally
        {
            if (bunInst is not null)
            {
                manager.UnloadBundleFile(bunInst);
            }
        }
    }

    private static void ScanAssetsFile(
        AssetsManager manager,
        AssetsFileInstance afileInst,
        string stageName,
        int stageIndex,
        int stageTotal,
        string sourceLabel,
        string fallbackUnityVersion,
        List<FontCandidate> candidates,
        List<string> warnings,
        IProgress<FontScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        AssetsFile afile = afileInst.file;
        IList<AssetFileInfo> assetInfos = afile.Metadata.AssetInfos;

        bool hasFontAsset = false;
        bool hasMonoBehaviour = false;
        for (int i = 0; i < assetInfos.Count; i++)
        {
            int typeId = assetInfos[i].TypeId;
            if (typeId == (int)AssetClassID.Font) hasFontAsset = true;
            else if (typeId == (int)AssetClassID.MonoBehaviour) hasMonoBehaviour = true;
            if (hasFontAsset && hasMonoBehaviour) break;
        }

        if (!hasFontAsset && !hasMonoBehaviour)
        {
            return;
        }

        // Load external dependencies lazily only when needed to resolve external scripts or referenced fonts/textures.
        bool dependenciesLoaded = false;
        void EnsureDependencies()
        {
            if (dependenciesLoaded) return;
            dependenciesLoaded = true;
            try
            {
                if (afileInst.parentBundle is not null)
                {
                    string bundleDir = Path.GetDirectoryName(afileInst.parentBundle.path) ?? string.Empty;
                    manager.LoadBundleDependencies(afileInst, afileInst.parentBundle, bundleDir);
                }
                else
                {
                    manager.LoadDependencies(afileInst);
                }
            }
            catch
            {
                // Some external assets live inside other Addressables bundles; non-fatal.
            }
        }

        // 1. Extract standard UnityEngine.Font (ClassID 128)
        if (hasFontAsset)
        {
            foreach (AssetFileInfo fontInfo in assetInfos)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (fontInfo.TypeId != (int)AssetClassID.Font) continue;

                try
                {
                    EnsureClassDatabaseLoaded(manager, afile, fallbackUnityVersion);
                    AssetTypeValueField baseField = manager.GetBaseField(afileInst, fontInfo);
                    if (baseField.IsDummy) continue;

                    string name = ReadStringField(baseField, "m_Name");
                    byte[] fontBytes = ReadFontDataBytes(baseField);
                    string? ext = FontFileHelper.DetectFontExtension(fontBytes);
                    if (ext is null)
                    {
                        continue; // OS-fallback Unity Font without embedded TTF bytes
                    }

                    string displayName = string.IsNullOrWhiteSpace(name) ? $"Font_{fontInfo.PathId}" : name.Trim();
                    var metrics = new ExtractedFontMetrics(
                        OriginalName: displayName,
                        NormalizedName: FontNameNormalizer.Normalize(displayName),
                        FontKind: ExtractedFontKind.UnityFont,
                        Version: "UnityFont",
                        FaceInfo: null,
                        AtlasInfo: new FontAtlasInfo(0, 0, 0, 0, "None", FontAtlasChannelMode.Unknown, "DynamicTTF"),
                        Glyphs: [],
                        Characters: []);

                    candidates.Add(new FontCandidate(
                        OriginalName: displayName,
                        NormalizedName: FontNameNormalizer.Normalize(displayName),
                        Kind: ExtractedFontKind.UnityFont,
                        SourceAssetFile: sourceLabel,
                        PathId: fontInfo.PathId,
                        FontBytes: fontBytes,
                        FontExtension: ext,
                        AtlasPngBytes: null,
                        AtlasWidth: 0,
                        AtlasHeight: 0,
                        GlyphCount: 0,
                        CharacterCount: 0,
                        PopulationMode: "DynamicTTF",
                        ShaderHint: null,
                        SourceFontName: displayName,
                        Metrics: metrics));
                    progress?.Report(new FontScanProgress(stageName, sourceLabel, stageIndex, stageTotal, candidates.Count));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    warnings.Add($"Failed to extract Font #{fontInfo.PathId} in '{sourceLabel}': {ex.Message}");
                }
            }
        }

        // 2. Extract TMP_FontAsset and UnityEngine.TextCore.Text.FontAsset (ClassID 114)
        if (hasMonoBehaviour)
        {
            var scriptKindByIndex = new Dictionary<ushort, ExtractedFontKind?>();
            var scriptKindByPPtr = new Dictionary<(int FileId, long PathId), ExtractedFontKind?>();

            // Pre-classify ScriptTypes when available so non-font MonoBehaviours never incur repeated lookups.
            IList<AssetPPtr> scriptTypes = afile.Metadata.ScriptTypes;
            bool hasKnownFontScriptType = false;
            if (scriptTypes.Count > 0)
            {
                for (int sIdx = 0; sIdx < scriptTypes.Count && sIdx < ushort.MaxValue; sIdx++)
                {
                    AssetPPtr ptr = scriptTypes[sIdx];
                    if (ptr.PathId == 0)
                    {
                        scriptKindByIndex[(ushort)sIdx] = null;
                        continue;
                    }

                    if (ptr.FileId != 0)
                    {
                        EnsureDependencies();
                    }

                    ExtractedFontKind? kind = ResolveAndClassifyScript(manager, afileInst, ptr.FileId, ptr.PathId, scriptKindByPPtr);
                    scriptKindByIndex[(ushort)sIdx] = kind;
                    if (kind is not null)
                    {
                        hasKnownFontScriptType = true;
                    }
                }
            }

            foreach (AssetFileInfo mbInfo in assetInfos)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (mbInfo.TypeId != (int)AssetClassID.MonoBehaviour) continue;

                ExtractedFontKind? fontKind;
                ushort scriptIdx = mbInfo.GetScriptIndex(afile);
                if (scriptIdx != ushort.MaxValue)
                {
                    if (scriptTypes.Count > 0 && !hasKnownFontScriptType)
                    {
                        continue;
                    }

                    if (!scriptKindByIndex.TryGetValue(scriptIdx, out fontKind))
                    {
                        continue;
                    }
                }
                else
                {
                    if (!TryReadMonoScriptPtrFromHeader(afile, mbInfo, out int scriptFileId, out long scriptPathId) || scriptPathId == 0)
                    {
                        continue;
                    }

                    if (scriptFileId != 0)
                    {
                        EnsureDependencies();
                    }

                    fontKind = ResolveAndClassifyScript(manager, afileInst, scriptFileId, scriptPathId, scriptKindByPPtr);
                }

                if (fontKind is null)
                {
                    continue;
                }

                try
                {
                    EnsureDependencies();
                    EnsureClassDatabaseLoaded(manager, afile, fallbackUnityVersion);
                    FontCandidate? extracted = ExtractScriptableFontAsset(
                        manager,
                        afileInst,
                        mbInfo,
                        fontKind.Value,
                        sourceLabel,
                        warnings);
                    if (extracted is not null)
                    {
                        candidates.Add(extracted);
                        progress?.Report(new FontScanProgress(stageName, sourceLabel, stageIndex, stageTotal, candidates.Count));
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    warnings.Add($"Failed to extract {fontKind.Value} #{mbInfo.PathId} in '{sourceLabel}': {ex.Message}");
                }
            }
        }
    }

    private static ExtractedFontKind? ResolveAndClassifyScript(
        AssetsManager manager,
        AssetsFileInstance afileInst,
        int scriptFileId,
        long scriptPathId,
        Dictionary<(int FileId, long PathId), ExtractedFontKind?> cache)
    {
        var key = (scriptFileId, scriptPathId);
        if (cache.TryGetValue(key, out ExtractedFontKind? cached))
        {
            return cached;
        }

        ExtractedFontKind? resolved = null;
        try
        {
            AssetExternal ext = manager.GetExtAsset(afileInst, scriptFileId, scriptPathId, onlyGetInfo: false);
            if (!ext.baseField.IsDummy)
            {
                string cls = ext.baseField["m_ClassName"].IsDummy ? string.Empty : ext.baseField["m_ClassName"].AsString;
                string ns = ext.baseField["m_Namespace"].IsDummy ? string.Empty : ext.baseField["m_Namespace"].AsString;
                resolved = ClassifyFontScript(cls, ns);
            }
        }
        catch
        {
            resolved = null;
        }

        // Always cache negative misses too so thousands of identical non-font MonoBehaviours finish instantly.
        cache[key] = resolved;
        return resolved;
    }

    private static bool TryReadMonoScriptPtrFromHeader(AssetsFile afile, AssetFileInfo info, out int fileId, out long pathId)
    {
        fileId = 0;
        pathId = 0;
        bool bigPathId = afile.Header.Version >= 14;
        int minBytes = 4 + (bigPathId ? 8 : 4) + 4 + 4 + (bigPathId ? 8 : 4);
        if (info.ByteSize < minBytes)
        {
            return false;
        }

        long abs = info.GetAbsoluteByteOffset(afile);
        Span<byte> buf = stackalloc byte[32];
        lock (afile.Reader)
        {
            afile.Reader.Position = abs;
            if (afile.Reader.Read(buf) < minBytes)
            {
                return false;
            }
        }

        int pos = 4 + (bigPathId ? 8 : 4) + 4; // m_GameObject + m_Enabled (aligned to 4)
        fileId = BinaryPrimitives.ReadInt32LittleEndian(buf.Slice(pos, 4));
        pos += 4;
        pathId = bigPathId
            ? BinaryPrimitives.ReadInt64LittleEndian(buf.Slice(pos, 8))
            : BinaryPrimitives.ReadInt32LittleEndian(buf.Slice(pos, 4));
        return true;
    }

    private static ExtractedFontKind? ClassifyFontScript(string className, string ns)
    {
        if (string.Equals(className, "TMP_FontAsset", StringComparison.Ordinal))
        {
            return ExtractedFontKind.TextMeshPro;
        }

        if (string.Equals(className, "FontAsset", StringComparison.Ordinal) &&
            ns.StartsWith("UnityEngine.TextCore", StringComparison.Ordinal))
        {
            return ExtractedFontKind.TextCore;
        }

        return null;
    }

    private static FontCandidate? ExtractScriptableFontAsset(
        AssetsManager manager,
        AssetsFileInstance afileInst,
        AssetFileInfo mbInfo,
        ExtractedFontKind kind,
        string sourceLabel,
        List<string> warnings)
    {
        string originalName = string.Empty;
        string version = string.Empty;
        string populationMode = "Static";
        FontFaceMetrics? faceInfo = null;
        List<FontGlyphEntry> glyphs = [];
        List<FontCharacterEntry> chars = [];
        int atlasWidth = 0;
        int atlasHeight = 0;
        int atlasPadding = 0;
        int atlasRenderMode = 0;

        int materialFileId = 0;
        long materialPathId = 0;
        int sourceFontFileId = 0;
        long sourceFontPathId = 0;
        var atlasTexturePtrs = new List<(int FileId, long PathId)>();

        bool usedTypeTree = false;
        try
        {
            AssetTypeValueField mbField = manager.GetBaseField(afileInst, mbInfo);
            if (!mbField.IsDummy &&
                (TryGet(mbField, "m_FaceInfo", out _) ||
                 TryGet(mbField, "m_AtlasTextures", out _) ||
                 TryGet(mbField, "m_GlyphTable", out _) ||
                 TryGet(mbField, "m_fontInfo", out _) ||
                 TryGet(mbField, "atlas", out _)))
            {
                usedTypeTree = true;
                originalName = ReadStringField(mbField, "m_Name");
                version = ReadStringField(mbField, "m_Version");
                if (TryGet(mbField, "material", out AssetTypeValueField matField) ||
                    TryGet(mbField, "m_Material", out matField))
                {
                    ReadPPtrField(matField, out materialFileId, out materialPathId);
                }

                if (TryGet(mbField, "m_SourceFontFile", out AssetTypeValueField srcFontField))
                {
                    ReadPPtrField(srcFontField, out sourceFontFileId, out sourceFontPathId);
                }

                int popModeRaw = ReadIntField(mbField, "m_AtlasPopulationMode", 0);
                populationMode = popModeRaw switch
                {
                    0 => "Static",
                    1 => "Dynamic",
                    2 => "DynamicOS",
                    _ => $"Mode({popModeRaw})"
                };

                atlasWidth = ReadIntField(mbField, "m_AtlasWidth", 0);
                atlasHeight = ReadIntField(mbField, "m_AtlasHeight", 0);
                atlasPadding = ReadIntField(mbField, "m_AtlasPadding", 0);
                atlasRenderMode = ReadIntField(mbField, "m_AtlasRenderMode", 0);

                if (TryGet(mbField, "m_fontInfo", out AssetTypeValueField legacyFontInfo))
                {
                    if (atlasWidth == 0) atlasWidth = (int)MathF.Round(ReadFloatField(legacyFontInfo, "AtlasWidth"));
                    if (atlasHeight == 0) atlasHeight = (int)MathF.Round(ReadFloatField(legacyFontInfo, "AtlasHeight"));
                    if (atlasPadding == 0) atlasPadding = (int)MathF.Round(ReadFloatField(legacyFontInfo, "Padding"));
                }

                faceInfo = ParseFaceInfoFromBaseField(mbField);
                glyphs = ParseGlyphsFromBaseField(mbField, atlasHeight);
                chars = ParseCharactersFromBaseField(mbField);

                if (TryGet(mbField, "m_AtlasTextures", out AssetTypeValueField atlasTexRoot) &&
                    TryGet(atlasTexRoot, "Array", out AssetTypeValueField atlasArr) &&
                    atlasArr.Children.Count > 0)
                {
                    foreach (AssetTypeValueField texPtr in atlasArr.Children)
                    {
                        if (ReadPPtrField(texPtr, out int tf, out long tp) && tp != 0)
                        {
                            atlasTexturePtrs.Add((tf, tp));
                        }
                    }
                }
                else if (TryGet(mbField, "atlas", out AssetTypeValueField legacyAtlas) &&
                         ReadPPtrField(legacyAtlas, out int legacyF, out long legacyP) &&
                         legacyP != 0)
                {
                    atlasTexturePtrs.Add((legacyF, legacyP));
                }
            }
        }
        catch
        {
            usedTypeTree = false;
        }

        if (!usedTypeTree)
        {
            ParsedTmpFallback? fallback = TmpBinaryFallbackReader.TryParse(afileInst.file, mbInfo);
            if (fallback is null)
            {
                return null;
            }

            originalName = fallback.Name;
            version = fallback.Version;
            materialFileId = fallback.MaterialFileId;
            materialPathId = fallback.MaterialPathId;
            sourceFontFileId = fallback.SourceFontFileId;
            sourceFontPathId = fallback.SourceFontPathId;
            populationMode = fallback.PopulationMode;
            faceInfo = fallback.FaceInfo;
            glyphs = fallback.Glyphs.ToList();
            chars = fallback.Characters.ToList();
            atlasTexturePtrs.AddRange(fallback.AtlasTextures);
            atlasWidth = fallback.AtlasWidth;
            atlasHeight = fallback.AtlasHeight;
            atlasPadding = fallback.AtlasPadding;
            atlasRenderMode = fallback.AtlasRenderMode;
        }

        if (string.IsNullOrWhiteSpace(originalName))
        {
            originalName = $"{kind}_{mbInfo.PathId}";
        }
        else
        {
            originalName = originalName.Trim();
        }

        // Resolve optional embedded m_SourceFontFile -> .ttf/.otf
        byte[]? sourceFontBytes = null;
        string? sourceFontExt = null;
        string? sourceFontName = null;
        if (sourceFontPathId != 0)
        {
            TryExtractFontFromPPtr(
                manager,
                afileInst,
                sourceFontFileId,
                sourceFontPathId,
                out sourceFontBytes,
                out sourceFontExt,
                out sourceFontName);
        }

        // Resolve Material -> ShaderHint + fallback _MainTex PPtr when atlas array was empty/stripped
        string? shaderHint = null;
        if (materialPathId != 0)
        {
            ResolveMaterialMetadata(
                manager,
                afileInst,
                materialFileId,
                materialPathId,
                out shaderHint,
                out int mainTexFileId,
                out long mainTexPathId);

            if (atlasTexturePtrs.Count == 0 && mainTexPathId != 0)
            {
                atlasTexturePtrs.Add((mainTexFileId, mainTexPathId));
            }
        }

        // Decode primary Texture2D atlas -> atlas.png
        byte[]? atlasPngBytes = null;
        string texFormatName = "None";
        FontAtlasChannelMode channelMode = FontAtlasChannelMode.Unknown;

        if (atlasTexturePtrs.Count > 0)
        {
            var (texFileId, texPathId) = atlasTexturePtrs[0];
            TryExtractAtlasPng(
                manager,
                afileInst,
                texFileId,
                texPathId,
                warnings,
                originalName,
                out atlasPngBytes,
                out int actualW,
                out int actualH,
                out texFormatName,
                out channelMode);

            if (actualW > 0 && actualH > 0)
            {
                atlasWidth = actualW;
                atlasHeight = actualH;
            }
        }

        string normalized = FontNameNormalizer.Normalize(originalName);
        var metrics = new ExtractedFontMetrics(
            OriginalName: originalName,
            NormalizedName: normalized,
            FontKind: kind,
            Version: string.IsNullOrWhiteSpace(version) ? (usedTypeTree ? "TypeTree" : "BinaryFallback") : version,
            FaceInfo: faceInfo,
            AtlasInfo: new FontAtlasInfo(
                Width: atlasWidth,
                Height: atlasHeight,
                Padding: atlasPadding,
                RenderMode: atlasRenderMode,
                TextureFormat: texFormatName,
                ChannelMode: channelMode,
                PopulationMode: populationMode),
            Glyphs: glyphs,
            Characters: chars);

        return new FontCandidate(
            OriginalName: originalName,
            NormalizedName: normalized,
            Kind: kind,
            SourceAssetFile: sourceLabel,
            PathId: mbInfo.PathId,
            FontBytes: sourceFontBytes,
            FontExtension: sourceFontExt,
            AtlasPngBytes: atlasPngBytes,
            AtlasWidth: atlasWidth,
            AtlasHeight: atlasHeight,
            GlyphCount: glyphs.Count,
            CharacterCount: chars.Count,
            PopulationMode: populationMode,
            ShaderHint: shaderHint,
            SourceFontName: sourceFontName,
            Metrics: metrics);
    }

    private static void TryExtractFontFromPPtr(
        AssetsManager manager,
        AssetsFileInstance fromFile,
        int fileId,
        long pathId,
        out byte[]? fontBytes,
        out string? ext,
        out string? fontName)
    {
        fontBytes = null;
        ext = null;
        fontName = null;

        try
        {
            AssetExternal extAsset = manager.GetExtAsset(fromFile, fileId, pathId, onlyGetInfo: false);
            if (extAsset.baseField.IsDummy)
            {
                return;
            }

            fontName = ReadStringField(extAsset.baseField, "m_Name");
            byte[] raw = ReadFontDataBytes(extAsset.baseField);
            string? detectedExt = FontFileHelper.DetectFontExtension(raw);
            if (detectedExt is not null)
            {
                fontBytes = raw;
                ext = detectedExt;
            }
        }
        catch
        {
            // External font file may reside in an unloaded asset/bundle; non-fatal.
        }
    }

    private static void ResolveMaterialMetadata(
        AssetsManager manager,
        AssetsFileInstance fromFile,
        int matFileId,
        long matPathId,
        out string? shaderName,
        out int mainTexFileId,
        out long mainTexPathId)
    {
        shaderName = null;
        mainTexFileId = 0;
        mainTexPathId = 0;

        try
        {
            AssetExternal matExt = manager.GetExtAsset(fromFile, matFileId, matPathId, onlyGetInfo: false);
            if (matExt.baseField.IsDummy)
            {
                return;
            }

            if (TryGet(matExt.baseField, "m_Shader", out AssetTypeValueField shaderPtr) &&
                ReadPPtrField(shaderPtr, out int shF, out long shP) &&
                shP != 0)
            {
                try
                {
                    AssetExternal shExt = manager.GetExtAsset(matExt.file, shF, shP, onlyGetInfo: false);
                    if (!shExt.baseField.IsDummy)
                    {
                        string parsedName = TryGet(shExt.baseField, "m_ParsedForm", out AssetTypeValueField parsedForm)
                            ? ReadStringField(parsedForm, "m_Name")
                            : string.Empty;
                        shaderName = !string.IsNullOrWhiteSpace(parsedName)
                            ? parsedName
                            : ReadStringField(shExt.baseField, "m_Name");
                    }
                }
                catch
                {
                    // Built-in shaders in unity_builtin_extra are occasionally external; ignore lookup failures.
                }
            }

            if (TryGet(matExt.baseField, "m_SavedProperties", out AssetTypeValueField savedProps) &&
                TryGet(savedProps, "m_TexEnvs", out AssetTypeValueField texEnvsRoot) &&
                TryGet(texEnvsRoot, "Array", out AssetTypeValueField texEnvs))
            {
                foreach (AssetTypeValueField pair in texEnvs.Children)
                {
                    string propName = ReadStringField(pair, "first");
                    if (string.Equals(propName, "_MainTex", StringComparison.Ordinal) &&
                        TryGet(pair, "second", out AssetTypeValueField texEnv) &&
                        TryGet(texEnv, "m_Texture", out AssetTypeValueField texPtr))
                    {
                        ReadPPtrField(texPtr, out mainTexFileId, out mainTexPathId);
                        break;
                    }
                }
            }
        }
        catch
        {
            // Non-fatal material inspection error.
        }
    }

    private static void TryExtractAtlasPng(
        AssetsManager manager,
        AssetsFileInstance fromFile,
        int texFileId,
        long texPathId,
        List<string> warnings,
        string fontName,
        out byte[]? pngBytes,
        out int width,
        out int height,
        out string formatName,
        out FontAtlasChannelMode channelMode)
    {
        pngBytes = null;
        width = 0;
        height = 0;
        formatName = "None";
        channelMode = FontAtlasChannelMode.Unknown;

        try
        {
            AssetExternal texExt = manager.GetExtAsset(fromFile, texFileId, texPathId, onlyGetInfo: false);
            if (texExt.baseField.IsDummy)
            {
                return;
            }

            TextureFile tex = TextureFile.ReadTextureFile(texExt.baseField);
            width = tex.m_Width;
            height = tex.m_Height;
            TextureFormat fmt = (TextureFormat)tex.m_TextureFormat;
            formatName = fmt.ToString();

            if (width <= 1 && height <= 1)
            {
                width = 0;
                height = 0;
                return;
            }

            byte[] rawTexData = tex.FillPictureData(texExt.file);
            if ((rawTexData is null || rawTexData.Length == 0) && texExt.file.parentBundle is not null)
            {
                if (tex.SetPictureDataFromBundle(texExt.file.parentBundle))
                {
                    rawTexData = tex.pictureData;
                }
            }

            if (rawTexData is null || rawTexData.Length == 0)
            {
                return;
            }

            byte[] rgba = tex.DecodeTextureRaw(rawTexData, useBgra: false);
            if (rgba is null || rgba.Length < width * height * 4)
            {
                warnings.Add($"Unsupported TextureFormat '{formatName}' while decoding atlas for '{fontName}'.");
                return;
            }

            pngBytes = PngEncoder.EncodeFromUnityRgba(rgba, width, height, formatName, out channelMode);
        }
        catch (Exception ex)
        {
            warnings.Add($"Atlas decode failed for '{fontName}': {ex.Message}");
        }
    }

    private static FontFaceMetrics? ParseFaceInfoFromBaseField(AssetTypeValueField mbField)
    {
        AssetTypeValueField face = mbField["m_FaceInfo"];
        if (!face.IsDummy)
        {
            return new FontFaceMetrics(
                FamilyName: ReadStringField(face, "m_FamilyName"),
                StyleName: ReadStringField(face, "m_StyleName"),
                PointSize: ReadFloatField(face, "m_PointSize"),
                Scale: ReadFloatField(face, "m_Scale", 1f),
                LineHeight: ReadFloatField(face, "m_LineHeight"),
                AscentLine: ReadFloatField(face, "m_AscentLine"),
                CapLine: ReadFloatField(face, "m_CapLine"),
                MeanLine: ReadFloatField(face, "m_MeanLine"),
                Baseline: ReadFloatField(face, "m_Baseline"),
                DescentLine: ReadFloatField(face, "m_DescentLine"),
                SuperscriptOffset: ReadFloatField(face, "m_SuperscriptOffset"),
                SubscriptOffset: ReadFloatField(face, "m_SubscriptOffset"),
                UnderlineOffset: ReadFloatField(face, "m_UnderlineOffset"),
                UnderlineThickness: ReadFloatField(face, "m_UnderlineThickness"),
                TabWidth: ReadFloatField(face, "m_TabWidth"));
        }

        // Legacy TMP 1.0 uses m_fontInfo instead of m_FaceInfo.
        AssetTypeValueField legacy = mbField["m_fontInfo"];
        if (!legacy.IsDummy)
        {
            return new FontFaceMetrics(
                FamilyName: ReadStringField(legacy, "Name"),
                StyleName: string.Empty,
                PointSize: ReadFloatField(legacy, "PointSize"),
                Scale: ReadFloatField(legacy, "Scale", 1f),
                LineHeight: ReadFloatField(legacy, "LineHeight"),
                AscentLine: ReadFloatField(legacy, "Ascender"),
                CapLine: ReadFloatField(legacy, "CapHeight"),
                MeanLine: 0f,
                Baseline: ReadFloatField(legacy, "Baseline"),
                DescentLine: ReadFloatField(legacy, "Descender"),
                SuperscriptOffset: ReadFloatField(legacy, "SuperscriptOffset"),
                SubscriptOffset: ReadFloatField(legacy, "SubscriptOffset"),
                UnderlineOffset: ReadFloatField(legacy, "Underline"),
                UnderlineThickness: ReadFloatField(legacy, "UnderlineThickness"),
                TabWidth: ReadFloatField(legacy, "TabWidth"));
        }

        return null;
    }

    private static List<FontGlyphEntry> ParseGlyphsFromBaseField(AssetTypeValueField mbField, int atlasHeight)
    {
        var list = new List<FontGlyphEntry>();
        if (TryGet(mbField, "m_GlyphTable", out AssetTypeValueField glyphTable) &&
            TryGet(glyphTable, "Array", out AssetTypeValueField arr))
        {
            foreach (AssetTypeValueField g in arr.Children)
            {
                uint index = ReadUIntField(g, "m_Index");
                TryGet(g, "m_Metrics", out AssetTypeValueField m);
                TryGet(g, "m_GlyphRect", out AssetTypeValueField r);
                float scale = ReadFloatField(g, "m_Scale", 1f);
                int atlasIdx = ReadIntField(g, "m_AtlasIndex", 0);

                list.Add(new FontGlyphEntry(
                    Index: index,
                    Metrics: new FontGlyphMetrics(
                        ReadFloatField(m, "m_Width"),
                        ReadFloatField(m, "m_Height"),
                        ReadFloatField(m, "m_HorizontalBearingX"),
                        ReadFloatField(m, "m_HorizontalBearingY"),
                        ReadFloatField(m, "m_HorizontalAdvance")),
                    Rect: new FontGlyphRect(
                        ReadIntField(r, "m_X"),
                        ReadIntField(r, "m_Y"),
                        ReadIntField(r, "m_Width"),
                        ReadIntField(r, "m_Height")),
                    Scale: scale,
                    AtlasIndex: atlasIdx));
            }

            return list;
        }

        // Legacy TMP 1.0 uses m_glyphInfoList.
        if (TryGet(mbField, "m_glyphInfoList", out AssetTypeValueField legacyList) &&
            TryGet(legacyList, "Array", out AssetTypeValueField legacyArr))
        {
            foreach (AssetTypeValueField g in legacyArr.Children)
            {
                uint id = ReadUIntField(g, "id");
                float x = ReadFloatField(g, "x");
                float y = ReadFloatField(g, "y");
                float w = ReadFloatField(g, "width");
                float h = ReadFloatField(g, "height");
                list.Add(new FontGlyphEntry(
                    Index: id,
                    Metrics: new FontGlyphMetrics(w, h, ReadFloatField(g, "xOffset"), ReadFloatField(g, "yOffset"), ReadFloatField(g, "xAdvance")),
                    Rect: TmpBinaryFallbackReader.ConvertLegacyTmp10Rect(x, y, w, h, atlasHeight),
                    Scale: ReadFloatField(g, "scale", 1f),
                    AtlasIndex: 0));
            }
        }

        return list;
    }

    private static List<FontCharacterEntry> ParseCharactersFromBaseField(AssetTypeValueField mbField)
    {
        var list = new List<FontCharacterEntry>();
        if (TryGet(mbField, "m_CharacterTable", out AssetTypeValueField charTable) &&
            TryGet(charTable, "Array", out AssetTypeValueField arr))
        {
            foreach (AssetTypeValueField c in arr.Children)
            {
                uint unicode = ReadUIntField(c, "m_Unicode");
                uint glyphIdx = ReadUIntField(c, "m_GlyphIndex");
                float scale = ReadFloatField(c, "m_Scale", 1f);
                list.Add(new FontCharacterEntry(unicode, glyphIdx, scale));
            }

            return list;
        }

        // Legacy TMP 1.0 maps id == unicode directly in m_glyphInfoList.
        if (TryGet(mbField, "m_glyphInfoList", out AssetTypeValueField legacyList) &&
            TryGet(legacyList, "Array", out AssetTypeValueField legacyArr))
        {
            foreach (AssetTypeValueField g in legacyArr.Children)
            {
                uint id = ReadUIntField(g, "id");
                list.Add(new FontCharacterEntry(id, id, ReadFloatField(g, "scale", 1f)));
            }
        }

        return list;
    }

    private static List<FontCandidate> DeduplicateAndMergeCandidates(List<FontCandidate> raw)
    {
        var map = new Dictionary<(string Normalized, ExtractedFontKind Kind), FontCandidate>();
        foreach (FontCandidate item in raw)
        {
            var key = (item.NormalizedName, item.Kind);
            if (!map.TryGetValue(key, out FontCandidate? existing))
            {
                map[key] = item;
                continue;
            }

            map[key] = MergeCandidates(existing, item);
        }

        return map.Values
            .OrderBy(f => f.Kind)
            .ThenBy(f => f.OriginalName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static FontCandidate MergeCandidates(FontCandidate a, FontCandidate b)
    {
        byte[]? fontBytes = a.FontBytes ?? b.FontBytes;
        string? fontExt = a.FontExtension ?? b.FontExtension;
        string? sourceFontName = a.SourceFontName ?? b.SourceFontName;

        bool pickBAtlas = (b.AtlasPngBytes?.Length ?? 0) > (a.AtlasPngBytes?.Length ?? 0);
        byte[]? atlasBytes = pickBAtlas ? b.AtlasPngBytes : a.AtlasPngBytes;
        int atlasW = pickBAtlas ? b.AtlasWidth : a.AtlasWidth;
        int atlasH = pickBAtlas ? b.AtlasHeight : a.AtlasHeight;

        bool pickBMetrics = b.GlyphCount > a.GlyphCount || (b.GlyphCount == a.GlyphCount && b.CharacterCount > a.CharacterCount);
        ExtractedFontMetrics? metrics = pickBMetrics ? b.Metrics : a.Metrics;
        int glyphCount = pickBMetrics ? b.GlyphCount : a.GlyphCount;
        int charCount = pickBMetrics ? b.CharacterCount : a.CharacterCount;
        string popMode = pickBMetrics ? b.PopulationMode : a.PopulationMode;
        string? shaderHint = a.ShaderHint ?? b.ShaderHint;

        return a with
        {
            FontBytes = fontBytes,
            FontExtension = fontExt,
            SourceFontName = sourceFontName,
            AtlasPngBytes = atlasBytes,
            AtlasWidth = atlasW,
            AtlasHeight = atlasH,
            Metrics = metrics,
            GlyphCount = glyphCount,
            CharacterCount = charCount,
            PopulationMode = popMode,
            ShaderHint = shaderHint
        };
    }

    private static List<string> EnumerateLooseAssetFiles(string dataDir)
    {
        var ordered = new List<string>();
        string[] fixedNames = ["globalgamemanagers.assets", "resources.assets", "mainData"];
        foreach (string fixedName in fixedNames)
        {
            string p = Path.Combine(dataDir, fixedName);
            if (File.Exists(p)) ordered.Add(p);
        }

        IEnumerable<string> rest = Directory.EnumerateFiles(dataDir, "*", SearchOption.TopDirectoryOnly)
            .Where(path =>
            {
                string name = Path.GetFileName(path);
                if (fixedNames.Contains(name, StringComparer.OrdinalIgnoreCase)) return false;
                if (name.EndsWith(".resS", StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith(".resource", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains(".split", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                return name.EndsWith(".assets", StringComparison.OrdinalIgnoreCase)
                       || name.StartsWith("level", StringComparison.OrdinalIgnoreCase);
            })
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase);

        ordered.AddRange(rest);
        return ordered;
    }

    private static List<string> EnumerateAddressablesBundles(string dataDir)
    {
        string aaDir = Path.Combine(dataDir, "StreamingAssets", "aa");
        if (!Directory.Exists(aaDir))
        {
            return [];
        }

        try
        {
            return Directory.EnumerateFiles(aaDir, "*.bundle", SearchOption.AllDirectories)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    private static string MakeRelativePath(string rootDir, string filePath)
    {
        try
        {
            return Path.GetRelativePath(rootDir, filePath).Replace('\\', '/');
        }
        catch
        {
            return Path.GetFileName(filePath);
        }
    }

    private static bool TryGet(AssetTypeValueField parent, string childName, out AssetTypeValueField child)
    {
        if (parent.IsDummy)
        {
            child = AssetTypeValueField.DUMMY_FIELD;
            return false;
        }

        child = parent[childName];
        return !child.IsDummy;
    }

    private static byte[] ReadFontDataBytes(AssetTypeValueField fontBaseField)
    {
        if (!TryGet(fontBaseField, "m_FontData", out AssetTypeValueField fd))
        {
            return [];
        }

        if (fd.Value?.AsObject is byte[] directBytes)
        {
            return directBytes;
        }

        if (!TryGet(fd, "Array", out AssetTypeValueField arr))
        {
            return [];
        }

        if (arr.Value?.AsObject is byte[] arrayBytes)
        {
            return arrayBytes;
        }

        IList<AssetTypeValueField> children = arr.Children;
        if (children is null || children.Count == 0)
        {
            return [];
        }

        byte[] result = new byte[children.Count];
        for (int i = 0; i < children.Count; i++)
        {
            AssetTypeValue? val = children[i].Value;
            if (val is null)
            {
                continue;
            }

            result[i] = val.ValueType switch
            {
                AssetValueType.Int8 => unchecked((byte)val.AsSByte),
                AssetValueType.UInt8 => val.AsByte,
                _ => unchecked((byte)val.AsInt)
            };
        }

        return result;
    }

    private static string ReadStringField(AssetTypeValueField parent, string childName)
    {
        if (parent.IsDummy) return string.Empty;
        AssetTypeValueField child = parent[childName];
        return child.IsDummy || child.Value is null ? string.Empty : child.AsString ?? string.Empty;
    }

    private static int ReadIntField(AssetTypeValueField parent, string childName, int fallback = 0)
    {
        if (parent.IsDummy) return fallback;
        AssetTypeValueField child = parent[childName];
        return child.IsDummy || child.Value is null ? fallback : child.AsInt;
    }

    private static uint ReadUIntField(AssetTypeValueField parent, string childName, uint fallback = 0)
    {
        if (parent.IsDummy) return fallback;
        AssetTypeValueField child = parent[childName];
        return child.IsDummy || child.Value is null ? fallback : child.AsUInt;
    }

    private static float ReadFloatField(AssetTypeValueField parent, string childName, float fallback = 0f)
    {
        if (parent.IsDummy) return fallback;
        AssetTypeValueField child = parent[childName];
        if (child.IsDummy || child.Value is null) return fallback;
        return child.AsFloat;
    }

    private static bool ReadPPtrField(AssetTypeValueField pptrField, out int fileId, out long pathId)
    {
        fileId = 0;
        pathId = 0;
        if (pptrField.IsDummy) return false;
        AssetTypeValueField f = pptrField["m_FileID"];
        AssetTypeValueField p = pptrField["m_PathID"];
        if (f.IsDummy || p.IsDummy || f.Value is null || p.Value is null) return false;
        fileId = f.AsInt;
        pathId = p.AsLong;
        return true;
    }

    private static void ResetDirectoryCleanly(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
            // Keep going if Explorer/viewer temporarily locked a preview handle.
        }
    }

    private static void WriteManifestAtomic(string path, FontCacheManifest manifest)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(manifest, JsonOptions), Utf8NoBom);
        File.Move(tmp, path, overwrite: true);
    }

    private sealed class UTF8EncodingNoBom() : System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private sealed record FontCandidate(
        string OriginalName,
        string NormalizedName,
        ExtractedFontKind Kind,
        string SourceAssetFile,
        long PathId,
        byte[]? FontBytes,
        string? FontExtension,
        byte[]? AtlasPngBytes,
        int AtlasWidth,
        int AtlasHeight,
        int GlyphCount,
        int CharacterCount,
        string PopulationMode,
        string? ShaderHint,
        string? SourceFontName,
        ExtractedFontMetrics? Metrics);
}
