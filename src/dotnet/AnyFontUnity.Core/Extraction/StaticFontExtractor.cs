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
using AnyFontUnity.Core.Probing;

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

            // Phase B: Packed data.unity3d.
            string dataUnity3dPath = Path.Combine(gameInfo.DataDirectory, "data.unity3d");
            if (File.Exists(dataUnity3dPath))
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new FontScanProgress("PackedUnity3D", "data.unity3d", 1, 1, candidates.Count));
                scannedBundleFiles++;
                ScanBundleFile(manager, dataUnity3dPath, "PackedUnity3D", "data.unity3d", gameInfo.UnityVersion.Raw, ref scannedAssetFiles, candidates, warnings, reportEntryProgress: true, progress, cancellationToken);
            }

            // Phase C: Addressables / StreamingAssets / external AssetBundles folders.
            if (options.IncludeAddressables)
            {
                List<string> bundleFiles = EnumerateFontCandidateBundles(gameInfo.GameDirectory, gameInfo.DataDirectory);
                if (options.MaxAddressablesBundles > 0 && bundleFiles.Count > options.MaxAddressablesBundles)
                {
                    bundleFiles = bundleFiles.Take(options.MaxAddressablesBundles).ToList();
                }

                for (int i = 0; i < bundleFiles.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string bundlePath = bundleFiles[i];
                    string relBase = IsInsideDirectory(bundlePath, gameInfo.DataDirectory)
                        ? gameInfo.DataDirectory
                        : gameInfo.GameDirectory;
                    string relSource = MakeRelativePath(relBase, bundlePath);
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

        TryAppendBuiltInUnityArial(gameInfo, fontsRootDir, manifestEntries);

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
        RuntimeMergeSummary? runtimeMerge = RuntimeInspectMerger.TryMergeFromGameRuntimeArtifacts(
            gameInfo,
            options.CacheRootDirectory,
            onlyIfNewerThanManifest: false);
        if (runtimeMerge is not null)
        {
            return runtimeMerge.Manifest;
        }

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

                    ExtractedFontKind? kind = ResolveAndClassifyScript(manager, afileInst, ptr.FileId, ptr.PathId, scriptKindByPPtr, warnings);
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

                    fontKind = ResolveAndClassifyScript(manager, afileInst, scriptFileId, scriptPathId, scriptKindByPPtr, warnings);
                }

                if (fontKind is null)
                {
                    continue;
                }

                try
                {
                    EnsureDependencies();
                    EnsureClassDatabaseLoaded(manager, afile, fallbackUnityVersion);
                    if (fontKind == ExtractedFontKind.NguiFont)
                    {
                        FontCandidate? nguiExtracted = ExtractNguiFontAsset(
                            manager,
                            afileInst,
                            mbInfo,
                            sourceLabel,
                            warnings);
                        if (nguiExtracted is not null)
                        {
                            candidates.Add(nguiExtracted);
                            progress?.Report(new FontScanProgress(stageName, sourceLabel, stageIndex, stageTotal, candidates.Count));
                        }
                        continue;
                    }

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
        Dictionary<(int FileId, long PathId), ExtractedFontKind?> cache,
        List<string> warnings)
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
                if (resolved is null && string.Equals(cls, "tk2dFontData", StringComparison.Ordinal))
                {
                    warnings.Add("Detected 2D Toolkit (tk2dFontData) bitmap font(s); NGUI, TextMeshPro, and Legacy fonts are extracted separately.");
                }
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

        if (string.Equals(className, "UIFont", StringComparison.Ordinal) ||
            string.Equals(className, "NGUIFont", StringComparison.Ordinal))
        {
            return ExtractedFontKind.NguiFont;
        }

        return null;
    }

    private static FontCandidate? ExtractNguiFontAsset(
        AssetsManager manager,
        AssetsFileInstance afileInst,
        AssetFileInfo mbInfo,
        string sourceLabel,
        List<string> warnings)
    {
        AssetTypeValueField mbField;
        try
        {
            mbField = manager.GetBaseField(afileInst, mbInfo);
        }
        catch
        {
            return null;
        }

        if (mbField.IsDummy)
        {
            return null;
        }

        string originalName = ReadStringField(mbField, "m_Name").Trim();
        if (string.IsNullOrEmpty(originalName) &&
            TryGet(mbField, "m_GameObject", out AssetTypeValueField goField) &&
            ReadPPtrField(goField, out int goFileId, out long goPathId) &&
            goPathId != 0)
        {
            try
            {
                AssetExternal goExt = manager.GetExtAsset(afileInst, goFileId, goPathId, onlyGetInfo: false);
                if (!goExt.baseField.IsDummy)
                {
                    originalName = ReadStringField(goExt.baseField, "m_Name").Trim();
                }
            }
            catch
            {
                // Non-fatal prefab name lookup failure.
            }
        }

        int bmSize = 0;
        int bmBase = 0;
        int bmWidth = 0;
        int bmHeight = 0;
        string spriteName = string.Empty;
        var glyphs = new List<FontGlyphEntry>();
        var chars = new List<FontCharacterEntry>();

        if (TryGet(mbField, "mFont", out AssetTypeValueField mFont))
        {
            bmSize = ReadIntField(mFont, "mSize", 0);
            bmBase = ReadIntField(mFont, "mBase", 0);
            bmWidth = ReadIntField(mFont, "mWidth", 0);
            bmHeight = ReadIntField(mFont, "mHeight", 0);
            spriteName = ReadStringField(mFont, "mSpriteName").Trim();
        }

        if (string.IsNullOrEmpty(originalName))
        {
            originalName = !string.IsNullOrEmpty(spriteName) ? spriteName : $"NGUIFont_{mbInfo.PathId}";
        }

        byte[]? sourceFontBytes = null;
        string? sourceFontExt = null;
        string? sourceFontName = null;
        if (TryGet(mbField, "mDynamicFont", out AssetTypeValueField dynPtr) &&
            ReadPPtrField(dynPtr, out int dynFileId, out long dynPathId) &&
            dynPathId != 0)
        {
            TryExtractFontFromPPtr(
                manager,
                afileInst,
                dynFileId,
                dynPathId,
                out sourceFontBytes,
                out sourceFontExt,
                out sourceFontName);
        }

        int matFileId = 0;
        long matPathId = 0;
        if (TryGet(mbField, "mMat", out AssetTypeValueField matPtr))
        {
            ReadPPtrField(matPtr, out matFileId, out matPathId);
        }

        int atlasFileId = 0;
        long atlasPathId = 0;
        if (TryGet(mbField, "mAtlas", out AssetTypeValueField atlasPtr))
        {
            ReadPPtrField(atlasPtr, out atlasFileId, out atlasPathId);
        }

        bool hasSpriteData = false;
        int spX = 0, spY = 0, spW = 0, spH = 0;
        int padL = 0, padR = 0, padT = 0, padB = 0;

        AssetsFileInstance matLookupFile = afileInst;
        if (atlasPathId != 0)
        {
            try
            {
                AssetExternal atlasExt = manager.GetExtAsset(afileInst, atlasFileId, atlasPathId, onlyGetInfo: false);
                if (!atlasExt.baseField.IsDummy)
                {
                    if (matPathId == 0 &&
                        TryGet(atlasExt.baseField, "material", out AssetTypeValueField atlasMatPtr) &&
                        ReadPPtrField(atlasMatPtr, out int amF, out long amP) &&
                        amP != 0)
                    {
                        matFileId = amF;
                        matPathId = amP;
                        matLookupFile = atlasExt.file;
                    }

                    if (!string.IsNullOrEmpty(spriteName) &&
                        TryGet(atlasExt.baseField, "mSprites", out AssetTypeValueField spritesField) &&
                        TryGet(spritesField, "Array", out AssetTypeValueField spritesArr))
                    {
                        AssetTypeValueField? matchedSprite = null;
                        foreach (AssetTypeValueField sp in spritesArr.Children)
                        {
                            string candidateName = ReadStringField(sp, "name");
                            if (string.Equals(candidateName, spriteName, StringComparison.Ordinal))
                            {
                                matchedSprite = sp;
                                break;
                            }

                            if (matchedSprite is null &&
                                string.Equals(candidateName, spriteName, StringComparison.OrdinalIgnoreCase))
                            {
                                matchedSprite = sp;
                            }
                        }

                        if (matchedSprite is not null)
                        {
                            spX = ReadIntField(matchedSprite, "x");
                            spY = ReadIntField(matchedSprite, "y");
                            spW = ReadIntField(matchedSprite, "width");
                            spH = ReadIntField(matchedSprite, "height");
                            padL = ReadIntField(matchedSprite, "paddingLeft");
                            padR = ReadIntField(matchedSprite, "paddingRight");
                            padT = ReadIntField(matchedSprite, "paddingTop");
                            padB = ReadIntField(matchedSprite, "paddingBottom");
                            hasSpriteData = spW > 0 && spH > 0;
                        }
                    }
                }
            }
            catch
            {
                // Ignore external UIAtlas lookup error.
            }
        }

        string? shaderHint = null;
        int mainTexFileId = 0;
        long mainTexPathId = 0;
        if (matPathId != 0)
        {
            ResolveMaterialMetadata(
                manager,
                matLookupFile,
                matFileId,
                matPathId,
                out shaderHint,
                out mainTexFileId,
                out mainTexPathId);
        }

        byte[]? atlasPngBytes = null;
        int spriteW = bmWidth;
        int spriteH = bmHeight;
        string texFormatName = "None";
        FontAtlasChannelMode channelMode = FontAtlasChannelMode.Unknown;

        if (mainTexPathId != 0 &&
            TryExtractTextureRgba(
                manager,
                matLookupFile,
                mainTexFileId,
                mainTexPathId,
                warnings,
                originalName,
                out byte[]? rawRgba,
                out int texW,
                out int texH,
                out texFormatName) &&
            rawRgba is not null)
        {
            byte[] encodeRgba = rawRgba;
            spriteW = texW;
            spriteH = texH;

            if (atlasPathId != 0)
            {
                if (hasSpriteData && spW > 0 && spH > 0)
                {
                    int fullW = Math.Max(bmWidth, Math.Max(spW, padL + spW + padR));
                    int fullH = Math.Max(bmHeight, Math.Max(spH, padT + spH + padB));
                    byte[] cropped = new byte[fullW * fullH * 4];
                    int srcStride = texW * 4;
                    int dstStride = fullW * 4;
                    int srcStartX = Math.Max(0, spX);
                    int dstStartX = padL + (srcStartX - spX);
                    int copyW = Math.Min(spW - (srcStartX - spX), Math.Min(texW - srcStartX, fullW - dstStartX));
                    if (copyW > 0 && dstStartX >= 0)
                    {
                        for (int r = 0; r < spH; r++)
                        {
                            int srcTopY = spY + r;
                            int dstTopY = padT + r;
                            if (srcTopY < 0 || srcTopY >= texH || dstTopY < 0 || dstTopY >= fullH)
                            {
                                continue;
                            }

                            int srcBottomRow = texH - 1 - srcTopY;
                            int dstBottomRow = fullH - 1 - dstTopY;
                            Buffer.BlockCopy(
                                rawRgba,
                                srcBottomRow * srcStride + srcStartX * 4,
                                cropped,
                                dstBottomRow * dstStride + dstStartX * 4,
                                copyW * 4);
                        }
                    }

                    encodeRgba = cropped;
                    spriteW = fullW;
                    spriteH = fullH;
                }
                else if (TryGet(mbField, "mUVRect", out AssetTypeValueField uvRect))
                {
                    float uvX = ReadFloatField(uvRect, "x");
                    float uvY = ReadFloatField(uvRect, "y");
                    float uvW = ReadFloatField(uvRect, "width");
                    float uvH = ReadFloatField(uvRect, "height");
                    if (uvW > 0.001f && uvH > 0.001f &&
                        (uvW < 0.999f || uvH < 0.999f))
                    {
                        int rawX = (int)MathF.Round(uvX * texW);
                        int rawY = (int)MathF.Round(uvY * texH);
                        int cropW = Math.Max(1, (int)MathF.Round(uvW * texW));
                        int cropH = Math.Max(1, (int)MathF.Round(uvH * texH));

                        byte[] cropped = new byte[cropW * cropH * 4];
                        int srcStartCol = Math.Max(0, rawX);
                        int dstStartCol = srcStartCol - rawX;
                        int copyW = Math.Min(cropW - dstStartCol, texW - srcStartCol);
                        if (copyW > 0)
                        {
                            int srcStride = texW * 4;
                            int dstStride = cropW * 4;
                            for (int row = 0; row < cropH; row++)
                            {
                                int srcRow = rawY + row;
                                if (srcRow < 0 || srcRow >= texH)
                                {
                                    continue;
                                }

                                Buffer.BlockCopy(
                                    rawRgba,
                                    srcRow * srcStride + srcStartCol * 4,
                                    cropped,
                                    row * dstStride + dstStartCol * 4,
                                    copyW * 4);
                            }
                        }

                        encodeRgba = cropped;
                        spriteW = cropW;
                        spriteH = cropH;
                    }
                }
            }

            atlasPngBytes = PngEncoder.EncodeFromUnityRgba(encodeRgba, spriteW, spriteH, texFormatName, out channelMode);
        }

        int coordHeight = spriteH > 0 ? spriteH : bmHeight;
        int fontSize = bmSize > 0 ? bmSize : ReadIntField(mbField, "mDynamicFontSize", 24);
        if (fontSize <= 0) fontSize = 24;
        int baseline = bmBase > 0 ? bmBase : (int)MathF.Round(fontSize * 0.80f);

        if (coordHeight > 0 &&
            TryGet(mbField, "mFont", out AssetTypeValueField bmNode) &&
            TryGet(bmNode, "mSaved", out AssetTypeValueField savedNode) &&
            TryGet(savedNode, "Array", out AssetTypeValueField savedArr))
        {
            var seenChars = new HashSet<uint>();
            foreach (AssetTypeValueField g in savedArr.Children)
            {
                int cp = ReadIntField(g, "index");
                if (cp <= 0)
                {
                    continue;
                }

                uint ucp = unchecked((uint)cp);
                float gx = ReadIntField(g, "x");
                float gy = ReadIntField(g, "y");
                float gw = ReadIntField(g, "width");
                float gh = ReadIntField(g, "height");
                int ox = ReadIntField(g, "offsetX");
                int oy = ReadIntField(g, "offsetY");
                int adv = ReadIntField(g, "advance");

                glyphs.Add(new FontGlyphEntry(
                    Index: ucp,
                    Metrics: new FontGlyphMetrics(
                        Width: gw,
                        Height: gh,
                        HorizontalBearingX: ox,
                        HorizontalBearingY: baseline - oy,
                        HorizontalAdvance: adv),
                    Rect: TmpBinaryFallbackReader.ConvertLegacyTmp10Rect(gx, gy, gw, gh, coordHeight),
                    Scale: 1f,
                    AtlasIndex: 0));

                if (seenChars.Add(ucp))
                {
                    chars.Add(new FontCharacterEntry(ucp, ucp, 1f));
                }
            }
        }

        float capLine = baseline * 0.78f;
        var capBearings = new List<float>(9);
        float maxAsciiBearing = 0f;
        foreach (FontGlyphEntry glyph in glyphs)
        {
            if (glyph.Rect.Height <= 0 || glyph.Metrics.HorizontalBearingY <= 0f)
            {
                continue;
            }

            if (glyph.Index is >= 0x21 and <= 0x7E)
            {
                maxAsciiBearing = Math.Max(maxAsciiBearing, glyph.Metrics.HorizontalBearingY);
            }

            if (glyph.Index is 'H' or 'N' or 'M' or 'E' or 'A' or 'T' or 'I' or 'X' or '0')
            {
                capBearings.Add(glyph.Metrics.HorizontalBearingY);
            }
        }

        if (capBearings.Count > 0)
        {
            capBearings.Sort();
            capLine = capBearings[capBearings.Count / 2];
        }

        float ascentLine = baseline > capLine * 1.55f
            ? Math.Max(capLine * 1.25f, Math.Min(baseline, (maxAsciiBearing > 0f ? maxAsciiBearing : capLine) + 2f))
            : baseline;

        string popMode = sourceFontBytes is not null ? "NGUI Dynamic" : "NGUI Bitmap";
        var faceInfo = new FontFaceMetrics(
            FamilyName: originalName,
            StyleName: "Regular",
            PointSize: fontSize,
            Scale: 1f,
            LineHeight: fontSize * 1.15f,
            AscentLine: ascentLine,
            CapLine: capLine,
            MeanLine: capLine * 0.72f,
            Baseline: 0f,
            DescentLine: -(Math.Max(2f, fontSize - baseline)),
            SuperscriptOffset: 0f,
            SubscriptOffset: 0f,
            UnderlineOffset: -2f,
            UnderlineThickness: 1f,
            TabWidth: fontSize * 0.5f);

        string normalized = FontNameNormalizer.Normalize(originalName);
        var metrics = new ExtractedFontMetrics(
            OriginalName: originalName,
            NormalizedName: normalized,
            FontKind: ExtractedFontKind.NguiFont,
            Version: "NGUI",
            FaceInfo: faceInfo,
            AtlasInfo: new FontAtlasInfo(
                Width: spriteW,
                Height: spriteH,
                Padding: 1,
                RenderMode: 4122, // Raster bitmap atlas rendering in AtlasTextComposer
                TextureFormat: texFormatName,
                ChannelMode: channelMode,
                PopulationMode: popMode),
            Glyphs: glyphs,
            Characters: chars);

        return new FontCandidate(
            OriginalName: originalName,
            NormalizedName: normalized,
            Kind: ExtractedFontKind.NguiFont,
            SourceAssetFile: sourceLabel,
            PathId: mbInfo.PathId,
            FontBytes: sourceFontBytes,
            FontExtension: sourceFontExt,
            AtlasPngBytes: atlasPngBytes,
            AtlasWidth: spriteW,
            AtlasHeight: spriteH,
            GlyphCount: glyphs.Count,
            CharacterCount: chars.Count,
            PopulationMode: popMode,
            ShaderHint: string.IsNullOrWhiteSpace(shaderHint) ? "NGUI UIFont" : shaderHint,
            SourceFontName: sourceFontName,
            Metrics: metrics);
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
        channelMode = FontAtlasChannelMode.Unknown;
        if (!TryExtractTextureRgba(
                manager,
                fromFile,
                texFileId,
                texPathId,
                warnings,
                fontName,
                out byte[]? rgba,
                out width,
                out height,
                out formatName) ||
            rgba is null)
        {
            return;
        }

        try
        {
            pngBytes = PngEncoder.EncodeFromUnityRgba(rgba, width, height, formatName, out channelMode);
        }
        catch (Exception ex)
        {
            warnings.Add($"Atlas encode failed for '{fontName}': {ex.Message}");
        }
    }

    private static bool TryExtractTextureRgba(
        AssetsManager manager,
        AssetsFileInstance fromFile,
        int texFileId,
        long texPathId,
        List<string> warnings,
        string fontName,
        out byte[]? rgba,
        out int width,
        out int height,
        out string formatName)
    {
        rgba = null;
        width = 0;
        height = 0;
        formatName = "None";

        try
        {
            AssetExternal texExt = manager.GetExtAsset(fromFile, texFileId, texPathId, onlyGetInfo: false);
            if (texExt.baseField.IsDummy)
            {
                return false;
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
                return false;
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
                return false;
            }

            byte[] decoded = tex.DecodeTextureRaw(rawTexData, useBgra: false);
            if (decoded is null || decoded.Length < width * height * 4)
            {
                warnings.Add($"Unsupported TextureFormat '{formatName}' while decoding atlas for '{fontName}'.");
                return false;
            }

            rgba = decoded;
            return true;
        }
        catch (Exception ex)
        {
            warnings.Add($"Atlas decode failed for '{fontName}': {ex.Message}");
            return false;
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

    private static readonly string[] FontLikelyBundleTokens =
    [
        "font", "ttf", "otf", "tmp", "text", "glyph", "locale", "lang", "i18n",
        "dialog", "subtitle", "caption", "string"
    ];

    private static readonly string[] NonFontMediaBundleTokens =
    [
        "audio", "sound", "music", "bgm", "voice", "movie", "video",
        "animation", "anim_", "character_", "scene_", "terrain", "effect_",
        "vfx", "shader", "material", "image_", "portrait", "protrait",
        "icon_", "lightmap", "cubemap", "skybox", "eventcube", "config"
    ];

    private static readonly HashSet<string> IgnoredBundleExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".webm", ".avi", ".mov", ".wav", ".ogg", ".mp3", ".bank",
        ".txt", ".json", ".xml", ".csv", ".yaml", ".yml", ".ini", ".cfg",
        ".dll", ".exe", ".pdb", ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".tga",
        ".ttf", ".otf", ".srt", ".log", ".meta", ".hash", ".catalog", ".bin",
        ".sheet", ".manifest", ".html", ".md", ".zip", ".rar", ".7z"
    };

    private static readonly HashSet<string> ExternalBundleFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "AssetBundles", "AssetBundle", "Bundles", "Bundle", "StreamingAssets"
    };

    internal static bool HasUnityBundleSignature(string filePath)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length < 8)
            {
                return false;
            }

            Span<byte> header = stackalloc byte[8];
            int read = fs.Read(header);
            if (read < 7)
            {
                return false;
            }

            return header[..7].SequenceEqual("UnityFS"u8) ||
                   header[..7].SequenceEqual("UnityRa"u8) ||
                   header[..7].SequenceEqual("UnityWe"u8);
        }
        catch
        {
            return false;
        }
    }

    internal static bool ShouldSkipBundleForFontScan(string filePath, long fileLength, bool isInsideAddressablesDir)
    {
        string stem = Path.GetFileNameWithoutExtension(filePath);
        if (ContainsAnyToken(stem, FontLikelyBundleTokens))
        {
            return false;
        }

        bool hasNonFontMediaToken = ContainsAnyToken(stem, NonFontMediaBundleTokens);
        if (isInsideAddressablesDir)
        {
            return fileLength > 128L * 1024 * 1024 && hasNonFontMediaToken;
        }

        return hasNonFontMediaToken || fileLength > 64L * 1024 * 1024;
    }

    internal static List<string> EnumerateFontCandidateBundles(string gameDir, string dataDir)
    {
        var searchRoots = new List<string>();
        var seenRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddRoot(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            {
                return;
            }

            string full = Path.GetFullPath(path);
            if (seenRoots.Add(full))
            {
                searchRoots.Add(full);
            }
        }

        string dataStreamingAssets = Path.Combine(dataDir, "StreamingAssets");
        string addressablesDir = Path.Combine(dataStreamingAssets, "aa");
        AddRoot(dataStreamingAssets);

        if (!string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir))
        {
            try
            {
                foreach (string subDir in Directory.EnumerateDirectories(gameDir))
                {
                    string name = Path.GetFileName(subDir);
                    if (ExternalBundleFolderNames.Contains(name))
                    {
                        AddRoot(subDir);
                    }
                }
            }
            catch
            {
                // Ignore inaccessible directories next to the executable.
            }
        }

        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var bundles = new List<string>();

        foreach (string root in searchRoots)
        {
            try
            {
                foreach (string path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                {
                    string full = Path.GetFullPath(path);
                    if (!seenFiles.Add(full))
                    {
                        continue;
                    }

                    string ext = Path.GetExtension(full);
                    if (!string.IsNullOrEmpty(ext) && IgnoredBundleExtensions.Contains(ext))
                    {
                        continue;
                    }

                    long length;
                    try
                    {
                        length = new FileInfo(full).Length;
                    }
                    catch
                    {
                        continue;
                    }

                    bool isInAa = IsInsideDirectory(full, addressablesDir);
                    if (ShouldSkipBundleForFontScan(full, length, isInAa))
                    {
                        continue;
                    }

                    if (string.Equals(ext, ".bundle", StringComparison.OrdinalIgnoreCase) ||
                        HasUnityBundleSignature(full))
                    {
                        bundles.Add(full);
                    }
                }
            }
            catch
            {
                // Ignore unreadable directories.
            }
        }

        return bundles
            .OrderByDescending(p => ContainsAnyToken(Path.GetFileNameWithoutExtension(p), FontLikelyBundleTokens))
            .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void TryAppendBuiltInUnityArial(
        UnityGameInfo gameInfo,
        string fontsRootDir,
        List<ExtractedFontEntry> manifestEntries)
    {
        if (!gameInfo.TextEngine.HasLegacyUi || gameInfo.TextEngine.Kind == TextEngineKind.Unknown)
        {
            return;
        }

        if (manifestEntries.Any(e =>
                e.FontKind == ExtractedFontKind.UnityFont &&
                (string.Equals(e.NormalizedName, "Arial", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(e.OriginalName, "Arial", StringComparison.OrdinalIgnoreCase))))
        {
            return;
        }

        string safeFolder = $"{manifestEntries.Count + 1:D3}_Arial";
        string fontDirRel = Path.Combine("fonts", safeFolder).Replace('\\', '/');
        string fontDirAbs = Path.Combine(fontsRootDir, safeFolder);
        Directory.CreateDirectory(fontDirAbs);

        string? ttfRel = null;
        try
        {
            string winArial = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf");
            if (File.Exists(winArial))
            {
                File.Copy(winArial, Path.Combine(fontDirAbs, "font.ttf"), overwrite: true);
                ttfRel = $"{fontDirRel}/font.ttf";
            }
        }
        catch
        {
            ttfRel = null;
        }

        manifestEntries.Add(new ExtractedFontEntry(
            Id: safeFolder,
            OriginalName: "Arial",
            NormalizedName: "Arial",
            FontKind: ExtractedFontKind.UnityFont,
            SourceAssetFile: "unity builtin resources",
            PathId: 0,
            TtfRelativePath: ttfRel,
            AtlasRelativePath: null,
            MetricsRelativePath: null,
            AtlasWidth: 0,
            AtlasHeight: 0,
            GlyphCount: 0,
            CharacterCount: 0,
            AtlasPopulationMode: "Built-in",
            IsDynamicEmpty: false,
            ShaderHint: "GUI/Text Shader",
            SourceFontName: "Arial"));
    }

    private static bool ContainsAnyToken(string text, string[] tokens)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        foreach (string token in tokens)
        {
            if (text.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsInsideDirectory(string filePath, string dirPath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(dirPath))
        {
            return false;
        }

        try
        {
            string fullFile = Path.GetFullPath(filePath);
            string fullDir = Path.GetFullPath(dirPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                             + Path.DirectorySeparatorChar;
            return fullFile.StartsWith(fullDir, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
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
