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
/// Fast static Unity texture, Sprite, and NGUI UIAtlas metadata scanner plus on-demand PNG decoder/exporter.
/// Scanning reads headers/metadata only so large games finish quickly; pixel decoding happens only when previewing,
/// exporting, or recompositing sub-sprites during patch deployment.
/// </summary>
public static class StaticTextureExtractor
{
    private const string EmbeddedTpkName = "AnyFontUnity.Core.Resources.classdata.tpk";
    private const string ManifestFileName = "textures_manifest.json";

    private static readonly UTF8EncodingNoBom Utf8NoBom = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private sealed record TextureMetaRecord(
        string SourceAssetFile,
        long PathId,
        string Name,
        int Width,
        int Height,
        string FormatName);

    private sealed record SpriteAtlasEntryRecord(
        string TextureSourceAssetFile,
        long TexturePathId,
        float RectX,
        float RectY,
        float RectW,
        float RectH,
        float OffsetX,
        float OffsetY);

    private sealed record DeferredAtlasSpriteRecord(
        string Name,
        string SourceAssetFile,
        (uint G0, uint G1, uint G2, uint G3, long SubId) Key,
        int FullW,
        int FullH);

    private sealed class ScanAccumulator
    {
        public Dictionary<(string AssetFile, long PathId), TextureMetaRecord> BaseTextures { get; } = [];
        public Dictionary<(string AssetFile, long PathId), int> ChildSpriteCounts { get; } = [];
        public Dictionary<(uint G0, uint G1, uint G2, uint G3, long SubId), SpriteAtlasEntryRecord> AtlasRenderMap { get; } = [];
        public List<SpriteMetaRecord> Sprites { get; } = [];
        public List<DeferredAtlasSpriteRecord> DeferredAtlasSprites { get; } = [];
        public List<string> Warnings { get; } = [];
    }

    private sealed record SpriteMetaRecord(
        ExtractedTextureKind Kind,
        string Name,
        string SourceAssetFile,
        string TextureSourceAssetFile,
        long TexturePathId,
        string FallbackParentName,
        int Width,
        int Height,
        int CropX,
        int CropY,
        int CropWidth,
        int CropHeight,
        int PadLeft,
        int PadRight,
        int PadTop,
        int PadBottom);

    public static TextureCacheManifest ScanToCache(
        UnityGameInfo gameInfo,
        TextureScanOptions options,
        IProgress<TextureScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(gameInfo);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.CacheRootDirectory);

        var sw = Stopwatch.StartNew();
        var acc = new ScanAccumulator();
        int scannedAssetFiles = 0;
        int scannedBundleFiles = 0;

        string gameCacheDir = Path.Combine(options.CacheRootDirectory, gameInfo.GameId);
        string previewDir = Path.Combine(gameCacheDir, "textures_preview");
        ResetDirectoryCleanly(previewDir);
        Directory.CreateDirectory(gameCacheDir);

        var manager = CreateConfiguredManager();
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

            List<string> looseFiles = EnumerateLooseAssetFiles(gameInfo.DataDirectory);
            for (int i = 0; i < looseFiles.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string filePath = looseFiles[i];
                string relSource = MakeRelativePath(gameInfo.DataDirectory, filePath);
                progress?.Report(new TextureScanProgress(
                    "LooseAssets",
                    relSource,
                    i + 1,
                    looseFiles.Count,
                    acc.BaseTextures.Count,
                    acc.Sprites.Count));

                try
                {
                    AssetsFileInstance afileInst = manager.LoadAssetsFile(filePath, loadDeps: false);
                    scannedAssetFiles++;
                    EnsureClassDatabaseLoaded(manager, afileInst.file, gameInfo.UnityVersion.Raw);
                    ScanAssetsFile(manager, afileInst, relSource, acc, cancellationToken);
                    manager.UnloadAssetsFile(afileInst);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    acc.Warnings.Add($"Skipped loose asset '{relSource}': {ex.Message}");
                }
            }

            string dataUnity3dPath = Path.Combine(gameInfo.DataDirectory, "data.unity3d");
            if (File.Exists(dataUnity3dPath))
            {
                cancellationToken.ThrowIfCancellationRequested();
                scannedBundleFiles++;
                progress?.Report(new TextureScanProgress(
                    "PackedUnity3D",
                    "data.unity3d",
                    1,
                    1,
                    acc.BaseTextures.Count,
                    acc.Sprites.Count));
                ScanBundleFile(manager, dataUnity3dPath, "data.unity3d", gameInfo.UnityVersion.Raw, ref scannedAssetFiles, acc, cancellationToken);
            }

            if (options.IncludeAddressables)
            {
                List<string> bundleFiles = EnumerateTextureCandidateBundles(gameInfo.GameDirectory, gameInfo.DataDirectory, acc.Warnings);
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
                    progress?.Report(new TextureScanProgress(
                        "Addressables",
                        relSource,
                        i + 1,
                        bundleFiles.Count,
                        acc.BaseTextures.Count,
                        acc.Sprites.Count));
                    scannedBundleFiles++;
                    ScanBundleFile(manager, bundlePath, relSource, gameInfo.UnityVersion.Raw, ref scannedAssetFiles, acc, cancellationToken);
                }
            }
        }
        finally
        {
            manager.UnloadAll(unloadClassData: true);
            monoTempGen?.Dispose();
        }

        List<ExtractedTextureEntry> entries = BuildManifestEntries(acc);
        sw.Stop();

        var manifest = new TextureCacheManifest(
            SchemaVersion: ContractConstants.SchemaVersion,
            GameId: gameInfo.GameId,
            DisplayName: gameInfo.DisplayName,
            UnityVersion: gameInfo.UnityVersion.Raw,
            Backend: gameInfo.Backend.VariantLabel,
            ScannedAtUtc: DateTimeOffset.UtcNow,
            ScannedAssetFiles: scannedAssetFiles,
            ScannedBundleFiles: scannedBundleFiles,
            ElapsedMilliseconds: sw.ElapsedMilliseconds,
            Textures: entries,
            Warnings: acc.Warnings.Distinct(StringComparer.Ordinal).ToList());

        WriteManifestAtomic(Path.Combine(gameCacheDir, ManifestFileName), manifest);
        return manifest;
    }

    public static TextureCacheManifest? TryLoadManifest(string cacheRootDir, string gameId)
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
            return JsonSerializer.Deserialize<TextureCacheManifest>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Decodes the owning base <c>Texture2D</c> from disk on demand and returns top-down RGBA32 pixels.
    /// </summary>
    public static byte[]? ExtractBaseTextureTopDownRgba(
        UnityGameInfo gameInfo,
        string textureSourceAssetFile,
        long texturePathId,
        out int width,
        out int height,
        out string? errorMessage)
    {
        ArgumentNullException.ThrowIfNull(gameInfo);
        width = 0;
        height = 0;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(textureSourceAssetFile) || texturePathId == 0)
        {
            errorMessage = "Invalid texture source reference.";
            return null;
        }

        var manager = CreateConfiguredManager();
        try
        {
            LoadEmbeddedClassPackage(manager);
            return DecodeTextureFromSource(manager, gameInfo, textureSourceAssetFile, texturePathId, out width, out height, out errorMessage);
        }
        finally
        {
            manager.UnloadAll(unloadClassData: true);
        }
    }

    /// <summary>
    /// Extracts a single <see cref="ExtractedTextureEntry"/> (whole <c>Texture2D</c> or cropped/padded <c>Sprite</c>)
    /// as PNG bytes on demand.
    /// </summary>
    public static byte[]? ExtractEntryPngBytes(
        UnityGameInfo gameInfo,
        ExtractedTextureEntry entry,
        out string? errorMessage)
    {
        ArgumentNullException.ThrowIfNull(gameInfo);
        ArgumentNullException.ThrowIfNull(entry);

        byte[]? topDown = ExtractBaseTextureTopDownRgba(
            gameInfo,
            entry.TextureSourceAssetFile,
            entry.TexturePathId,
            out int texW,
            out int texH,
            out errorMessage);

        if (topDown is null || texW <= 0 || texH <= 0)
        {
            return null;
        }

        return TextureAtlasCompositor.ExtractEntryPng(topDown, texW, texH, entry);
    }

    /// <summary>
    /// Batch-exports multiple entries into <paramref name="outputDir"/>, grouping by owning <c>Texture2D</c>
    /// so shared atlases are decoded only once.
    /// </summary>
    public static IReadOnlyList<string> ExportEntriesToDirectory(
        UnityGameInfo gameInfo,
        IReadOnlyList<ExtractedTextureEntry> entries,
        string outputDir,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(gameInfo);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDir);

        Directory.CreateDirectory(outputDir);
        var writtenFiles = new List<string>(entries.Count);
        if (entries.Count == 0)
        {
            return writtenFiles;
        }

        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var manager = CreateConfiguredManager();
        try
        {
            LoadEmbeddedClassPackage(manager);

            foreach (IGrouping<(string SourceFile, long PathId), ExtractedTextureEntry> group in
                     entries.GroupBy(e => (e.TextureSourceAssetFile, e.TexturePathId)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                byte[]? topDown = DecodeTextureFromSource(
                    manager,
                    gameInfo,
                    group.Key.SourceFile,
                    group.Key.PathId,
                    out int texW,
                    out int texH,
                    out _);

                if (topDown is null || texW <= 0 || texH <= 0)
                {
                    continue;
                }

                foreach (ExtractedTextureEntry entry in group)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    byte[] png = TextureAtlasCompositor.ExtractEntryPng(topDown, texW, texH, entry);

                    string stem = FontFileHelper.SanitizeFolderSegment(entry.Name);
                    string fileName = $"{stem}.png";
                    int suffix = 2;
                    while (!usedNames.Add(fileName))
                    {
                        fileName = $"{stem}_{suffix}.png";
                        suffix++;
                    }

                    string outPath = Path.Combine(outputDir, fileName);
                    File.WriteAllBytes(outPath, png);
                    writtenFiles.Add(outPath);
                }
            }
        }
        finally
        {
            manager.UnloadAll(unloadClassData: true);
        }

        return writtenFiles;
    }

    private static byte[]? DecodeTextureFromSource(
        AssetsManager manager,
        UnityGameInfo gameInfo,
        string textureSourceAssetFile,
        long texturePathId,
        out int width,
        out int height,
        out string? errorMessage)
    {
        width = 0;
        height = 0;
        errorMessage = null;

        BundleFileInstance? bunInst = null;
        AssetsFileInstance? afileInst = null;

        try
        {
            int splitIdx = textureSourceAssetFile.IndexOf("!/", StringComparison.Ordinal);
            if (splitIdx >= 0)
            {
                string bundleRel = textureSourceAssetFile[..splitIdx];
                string entryName = textureSourceAssetFile[(splitIdx + 2)..];
                string bundlePath = ResolveSourceAssetPath(gameInfo, bundleRel);
                if (!File.Exists(bundlePath))
                {
                    errorMessage = $"Bundle file not found: {bundlePath}";
                    return null;
                }

                bunInst = manager.LoadBundleFile(bundlePath, unpackIfPacked: false);
                if (bunInst.file.DataIsCompressed)
                {
                    manager.UnloadBundleFile(bunInst);
                    bunInst = manager.LoadBundleFile(bundlePath, unpackIfPacked: true);
                }

                List<AssetBundleDirectoryInfo> dirs = bunInst.file.BlockAndDirInfo.DirectoryInfos;
                int entryIndex = -1;
                for (int i = 0; i < dirs.Count; i++)
                {
                    if (string.Equals(dirs[i].Name, entryName, StringComparison.OrdinalIgnoreCase))
                    {
                        entryIndex = i;
                        break;
                    }
                }

                if (entryIndex < 0)
                {
                    errorMessage = $"Bundle entry '{entryName}' not found in '{bundleRel}'.";
                    return null;
                }

                afileInst = manager.LoadAssetsFileFromBundle(bunInst, entryIndex, loadDeps: false);
            }
            else
            {
                string assetPath = ResolveSourceAssetPath(gameInfo, textureSourceAssetFile);
                if (!File.Exists(assetPath))
                {
                    errorMessage = $"Asset file not found: {assetPath}";
                    return null;
                }

                afileInst = manager.LoadAssetsFile(assetPath, loadDeps: false);
            }

            EnsureClassDatabaseLoaded(manager, afileInst.file, gameInfo.UnityVersion.Raw);
            AssetFileInfo? texInfo = afileInst.file.GetAssetInfo(texturePathId);
            if (texInfo is null)
            {
                errorMessage = $"Texture2D PathID {texturePathId} not found in '{textureSourceAssetFile}'.";
                return null;
            }

            AssetTypeValueField baseField = manager.GetBaseField(afileInst, texInfo);
            if (baseField.IsDummy)
            {
                errorMessage = $"Failed to deserialize Texture2D #{texturePathId}.";
                return null;
            }

            TextureFile tex = TextureFile.ReadTextureFile(baseField);
            width = tex.m_Width;
            height = tex.m_Height;
            if (width <= 0 || height <= 0)
            {
                errorMessage = "Texture has zero dimensions.";
                return null;
            }

            byte[]? rawTexData = tex.FillPictureData(afileInst);
            if ((rawTexData is null || rawTexData.Length == 0) && afileInst.parentBundle is not null)
            {
                if (tex.SetPictureDataFromBundle(afileInst.parentBundle))
                {
                    rawTexData = tex.pictureData;
                }
            }

            if ((rawTexData is null || rawTexData.Length == 0) &&
                tex.m_StreamData.size > 0 &&
                !string.IsNullOrWhiteSpace(tex.m_StreamData.path))
            {
                rawTexData = TryReadStreamingFallbackData(gameInfo, textureSourceAssetFile, tex.m_StreamData.path, tex.m_StreamData.offset, tex.m_StreamData.size);
            }

            if (rawTexData is null || rawTexData.Length == 0)
            {
                errorMessage = $"Empty pixel data (streaming resource missing?) for '{tex.m_Name}'.";
                return null;
            }

            byte[] decoded = tex.DecodeTextureRaw(rawTexData, useBgra: false);
            if (decoded is null || decoded.Length < width * height * 4)
            {
                TextureFormat fmt = (TextureFormat)tex.m_TextureFormat;
                errorMessage = $"Unsupported TextureFormat '{fmt}' for '{tex.m_Name}'.";
                return null;
            }

            return TextureAtlasCompositor.FlipVerticalRgba(decoded, width, height);
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return null;
        }
        finally
        {
            if (afileInst is not null)
            {
                manager.UnloadAssetsFile(afileInst);
            }

            if (bunInst is not null)
            {
                manager.UnloadBundleFile(bunInst);
            }
        }
    }

    private static void ScanBundleFile(
        AssetsManager manager,
        string bundlePath,
        string relBundleSource,
        string fallbackUnityVersion,
        ref int scannedAssetFiles,
        ScanAccumulator acc,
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
            var loadedBundleAssets = new List<AssetsFileInstance>();
            for (int i = 0; i < dirInfos.Count; i++)
            {
                AssetBundleDirectoryInfo dirEntry = dirInfos[i];
                if (!dirEntry.IsSerialized ||
                    dirEntry.Name.EndsWith(".resS", StringComparison.OrdinalIgnoreCase) ||
                    dirEntry.Name.EndsWith(".resource", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                cancellationToken.ThrowIfCancellationRequested();
                string sourceLabel = $"{relBundleSource}!/{dirEntry.Name}";
                try
                {
                    AssetsFileInstance afileInst = manager.LoadAssetsFileFromBundle(bunInst, i, loadDeps: false);
                    scannedAssetFiles++;
                    loadedBundleAssets.Add(afileInst);
                    EnsureClassDatabaseLoaded(manager, afileInst.file, fallbackUnityVersion);
                    ScanAssetsFile(manager, afileInst, sourceLabel, acc, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    acc.Warnings.Add($"Skipped bundle entry '{sourceLabel}': {ex.Message}");
                }
            }

            foreach (AssetsFileInstance child in loadedBundleAssets)
            {
                manager.UnloadAssetsFile(child);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            acc.Warnings.Add($"Skipped bundle '{relBundleSource}': {ex.Message}");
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
        string sourceLabel,
        ScanAccumulator acc,
        CancellationToken cancellationToken)
    {
        AssetsFile afile = afileInst.file;
        IList<AssetFileInfo> assetInfos = afile.Metadata.AssetInfos;

        bool hasTexture = false;
        bool hasSprite = false;
        bool hasSpriteAtlas = false;
        bool hasMonoBehaviour = false;
        for (int i = 0; i < assetInfos.Count; i++)
        {
            int typeId = assetInfos[i].TypeId;
            if (typeId == (int)AssetClassID.Texture2D) hasTexture = true;
            else if (typeId == (int)AssetClassID.Sprite) hasSprite = true;
            else if (typeId == (int)AssetClassID.SpriteAtlas) hasSpriteAtlas = true;
            else if (typeId == (int)AssetClassID.MonoBehaviour) hasMonoBehaviour = true;
        }

        var localTexMeta = new Dictionary<long, TextureMetaRecord>();

        if (hasTexture)
        {
            for (int i = 0; i < assetInfos.Count; i++)
            {
                AssetFileInfo texInfo = assetInfos[i];
                if (texInfo.TypeId != (int)AssetClassID.Texture2D)
                {
                    continue;
                }

                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    AssetTypeValueField bf = manager.GetBaseField(afileInst, texInfo);
                    if (bf.IsDummy)
                    {
                        continue;
                    }

                    string name = ReadStringField(bf, "m_Name").Trim();
                    int w = ReadIntField(bf, "m_Width");
                    int h = ReadIntField(bf, "m_Height");
                    if (string.IsNullOrEmpty(name) || (w <= 4 && h <= 4))
                    {
                        continue;
                    }

                    int fmtRaw = ReadIntField(bf, "m_TextureFormat");
                    string fmtName = ((TextureFormat)fmtRaw).ToString();

                    var rec = new TextureMetaRecord(sourceLabel, texInfo.PathId, name, w, h, fmtName);
                    acc.BaseTextures[(sourceLabel, texInfo.PathId)] = rec;
                    localTexMeta[texInfo.PathId] = rec;
                }
                catch
                {
                    // Skip unreadable Texture2D metadata cleanly.
                }
            }
        }

        if (hasSprite)
        {
            for (int i = 0; i < assetInfos.Count; i++)
            {
                AssetFileInfo spInfo = assetInfos[i];
                if (spInfo.TypeId != (int)AssetClassID.Sprite)
                {
                    continue;
                }

                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    AssetTypeValueField bf = manager.GetBaseField(afileInst, spInfo);
                    if (bf.IsDummy)
                    {
                        continue;
                    }

                    string name = ReadStringField(bf, "m_Name").Trim();
                    if (string.IsNullOrEmpty(name))
                    {
                        continue;
                    }

                    int texFileId = 0;
                    long texPathId = 0;
                    AssetTypeValueField rd = bf["m_RD"];
                    if (!rd.IsDummy && TryGet(rd, "texture", out AssetTypeValueField texPtr))
                    {
                        ReadPPtrField(texPtr, out texFileId, out texPathId);
                    }

                    if (texPathId == 0)
                    {
                        if (TryReadRenderDataKey(bf, "m_RenderDataKey", out var renderKey) &&
                            TryGet(bf, "m_Rect", out AssetTypeValueField atlasSpriteRect))
                        {
                            int fw = Math.Max(0, (int)MathF.Round(ReadFloatField(atlasSpriteRect, "width")));
                            int fh = Math.Max(0, (int)MathF.Round(ReadFloatField(atlasSpriteRect, "height")));
                            acc.DeferredAtlasSprites.Add(new DeferredAtlasSpriteRecord(name, sourceLabel, renderKey, fw, fh));
                        }

                        continue;
                    }

                    // Resolve owning Texture2D metadata (same file or dependency).
                    string texAssetLabel = sourceLabel;
                    TextureMetaRecord? parentMeta = null;
                    if (texFileId == 0 && localTexMeta.TryGetValue(texPathId, out TextureMetaRecord? localHit))
                    {
                        parentMeta = localHit;
                    }
                    else
                    {
                        try
                        {
                            AssetExternal ext = manager.GetExtAsset(afileInst, texFileId, texPathId, onlyGetInfo: true);
                            if (ext.file is not null && ext.info is not null && ext.info.TypeId == (int)AssetClassID.Texture2D)
                            {
                                string extName = ext.file.name;
                                texAssetLabel = ResolveDependencySourceLabel(sourceLabel, afile, texFileId, extName);
                                if (!acc.BaseTextures.TryGetValue((texAssetLabel, texPathId), out parentMeta))
                                {
                                    AssetExternal fullTex = manager.GetExtAsset(afileInst, texFileId, texPathId, onlyGetInfo: false);
                                    if (!fullTex.baseField.IsDummy)
                                    {
                                        string pName = ReadStringField(fullTex.baseField, "m_Name").Trim();
                                        int pw = ReadIntField(fullTex.baseField, "m_Width");
                                        int ph = ReadIntField(fullTex.baseField, "m_Height");
                                        string pFmt = ((TextureFormat)ReadIntField(fullTex.baseField, "m_TextureFormat")).ToString();
                                        if (!string.IsNullOrEmpty(pName) && pw > 4 && ph > 4)
                                        {
                                            parentMeta = new TextureMetaRecord(texAssetLabel, texPathId, pName, pw, ph, pFmt);
                                            acc.BaseTextures[(texAssetLabel, texPathId)] = parentMeta;
                                        }
                                    }
                                }
                            }
                        }
                        catch
                        {
                            // Keep sprite only if parent Texture2D is resolvable.
                        }
                    }

                    if (parentMeta is null || parentMeta.Width <= 0 || parentMeta.Height <= 0)
                    {
                        continue;
                    }

                    float rx = 0, ry = 0, rw = 0, rh = 0;
                    if (!rd.IsDummy && TryGet(rd, "textureRect", out AssetTypeValueField tr))
                    {
                        rx = ReadFloatField(tr, "x");
                        ry = ReadFloatField(tr, "y");
                        rw = ReadFloatField(tr, "width");
                        rh = ReadFloatField(tr, "height");
                    }

                    if ((rw <= 0.5f || rh <= 0.5f) && TryGet(bf, "m_Rect", out AssetTypeValueField mr))
                    {
                        rx = ReadFloatField(mr, "x");
                        ry = ReadFloatField(mr, "y");
                        rw = ReadFloatField(mr, "width");
                        rh = ReadFloatField(mr, "height");
                    }

                    int cropX = Math.Clamp((int)MathF.Round(rx), 0, Math.Max(0, parentMeta.Width - 1));
                    int cropW = Math.Clamp((int)MathF.Round(rw), 0, parentMeta.Width - cropX);
                    int cropH = Math.Clamp((int)MathF.Round(rh), 0, parentMeta.Height);
                    // Unity Sprite textureRect y=0 is bottom-up; convert to top-down pixel coordinates.
                    int cropY = Math.Clamp((int)MathF.Round(parentMeta.Height - ry - rh), 0, Math.Max(0, parentMeta.Height - cropH));

                    if (cropW <= 1 || cropH <= 1)
                    {
                        continue;
                    }

                    int fullW = cropW;
                    int fullH = cropH;
                    int padL = 0, padR = 0, padT = 0, padB = 0;
                    if (TryGet(bf, "m_Rect", out AssetTypeValueField fullRectField))
                    {
                        int fw = (int)MathF.Round(ReadFloatField(fullRectField, "width"));
                        int fh = (int)MathF.Round(ReadFloatField(fullRectField, "height"));
                        if (fw > cropW && fh > cropH && fw <= 4096 && fh <= 4096)
                        {
                            fullW = fw;
                            fullH = fh;
                            if (!rd.IsDummy && TryGet(rd, "textureRectOffset", out AssetTypeValueField offField))
                            {
                                float ox = ReadFloatField(offField, "x");
                                float oy = ReadFloatField(offField, "y");
                                padL = Math.Clamp((int)MathF.Round(ox), 0, Math.Max(0, fullW - cropW));
                                padB = Math.Clamp((int)MathF.Round(oy), 0, Math.Max(0, fullH - cropH));
                                padR = Math.Max(0, fullW - cropW - padL);
                                padT = Math.Max(0, fullH - cropH - padB);
                            }
                        }
                    }

                    acc.ChildSpriteCounts[(parentMeta.SourceAssetFile, parentMeta.PathId)] =
                        acc.ChildSpriteCounts.GetValueOrDefault((parentMeta.SourceAssetFile, parentMeta.PathId)) + 1;

                    acc.Sprites.Add(new SpriteMetaRecord(
                        Kind: ExtractedTextureKind.UnitySprite,
                        Name: name,
                        SourceAssetFile: sourceLabel,
                        TextureSourceAssetFile: parentMeta.SourceAssetFile,
                        TexturePathId: parentMeta.PathId,
                        FallbackParentName: parentMeta.Name,
                        Width: fullW,
                        Height: fullH,
                        CropX: cropX,
                        CropY: cropY,
                        CropWidth: cropW,
                        CropHeight: cropH,
                        PadLeft: padL,
                        PadRight: padR,
                        PadTop: padT,
                        PadBottom: padB));
                }
                catch
                {
                    // Skip broken sprite metadata cleanly.
                }
            }
        }

        if (hasMonoBehaviour)
        {
            var scriptAtlasCache = new Dictionary<(int FileId, long PathId), bool>();
            for (int i = 0; i < assetInfos.Count; i++)
            {
                AssetFileInfo mbInfo = assetInfos[i];
                if (mbInfo.TypeId != (int)AssetClassID.MonoBehaviour)
                {
                    continue;
                }

                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (!TryReadMonoScriptPtrFromHeader(afile, mbInfo, out int scriptF, out long scriptP) || scriptP == 0)
                    {
                        continue;
                    }

                    if (!IsNguiAtlasScript(manager, afileInst, scriptF, scriptP, scriptAtlasCache))
                    {
                        continue;
                    }

                    AssetTypeValueField bf = manager.GetBaseField(afileInst, mbInfo);
                    if (bf.IsDummy)
                    {
                        continue;
                    }

                    ExtractNguiAtlasSprites(manager, afileInst, bf, sourceLabel, localTexMeta, acc);
                }
                catch
                {
                    // Ignore malformed MonoBehaviour cleanly.
                }
            }
        }

        if (hasSpriteAtlas)
        {
            for (int i = 0; i < assetInfos.Count; i++)
            {
                AssetFileInfo saInfo = assetInfos[i];
                if (saInfo.TypeId != (int)AssetClassID.SpriteAtlas)
                {
                    continue;
                }

                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    AssetTypeValueField bf = manager.GetBaseField(afileInst, saInfo);
                    if (bf.IsDummy)
                    {
                        continue;
                    }

                    ScanSpriteAtlasEntries(manager, afileInst, bf, sourceLabel, localTexMeta, acc);
                }
                catch
                {
                    // Skip unreadable SpriteAtlas cleanly.
                }
            }
        }
    }

    private static void ExtractNguiAtlasSprites(
        AssetsManager manager,
        AssetsFileInstance afileInst,
        AssetTypeValueField atlasField,
        string sourceLabel,
        Dictionary<long, TextureMetaRecord> localTexMeta,
        ScanAccumulator acc)
    {
        if (!TryGet(atlasField, "material", out AssetTypeValueField matPtr) ||
            !ReadPPtrField(matPtr, out int matFileId, out long matPathId) ||
            matPathId == 0)
        {
            return;
        }

        int texFileId = 0;
        long texPathId = 0;
        AssetsFileInstance matFileInst = afileInst;
        try
        {
            AssetExternal matExt = manager.GetExtAsset(afileInst, matFileId, matPathId, onlyGetInfo: false);
            if (matExt.baseField.IsDummy)
            {
                return;
            }

            matFileInst = matExt.file ?? afileInst;
            if (TryGet(matExt.baseField, "m_SavedProperties", out AssetTypeValueField savedProps) &&
                TryGet(savedProps, "m_TexEnvs", out AssetTypeValueField texEnvsRoot) &&
                TryGet(texEnvsRoot, "Array", out AssetTypeValueField texEnvs))
            {
                foreach (AssetTypeValueField pair in texEnvs.Children)
                {
                    if (string.Equals(ReadStringField(pair, "first"), "_MainTex", StringComparison.Ordinal) &&
                        TryGet(pair, "second", out AssetTypeValueField texEnv) &&
                        TryGet(texEnv, "m_Texture", out AssetTypeValueField texPtr))
                    {
                        ReadPPtrField(texPtr, out texFileId, out texPathId);
                        break;
                    }
                }
            }
        }
        catch
        {
            return;
        }

        if (texPathId == 0)
        {
            return;
        }

        string texAssetLabel = sourceLabel;
        TextureMetaRecord? parentMeta = null;
        if (ReferenceEquals(matFileInst, afileInst) && texFileId == 0 && localTexMeta.TryGetValue(texPathId, out TextureMetaRecord? hit))
        {
            parentMeta = hit;
        }
        else
        {
            try
            {
                AssetExternal extTex = manager.GetExtAsset(matFileInst, texFileId, texPathId, onlyGetInfo: false);
                if (!extTex.baseField.IsDummy && extTex.file is not null)
                {
                    texAssetLabel = ResolveDependencySourceLabel(sourceLabel, matFileInst.file, texFileId, extTex.file.name);
                    if (!acc.BaseTextures.TryGetValue((texAssetLabel, texPathId), out parentMeta))
                    {
                        string pName = ReadStringField(extTex.baseField, "m_Name").Trim();
                        int pw = ReadIntField(extTex.baseField, "m_Width");
                        int ph = ReadIntField(extTex.baseField, "m_Height");
                        string pFmt = ((TextureFormat)ReadIntField(extTex.baseField, "m_TextureFormat")).ToString();
                        if (!string.IsNullOrEmpty(pName) && pw > 4 && ph > 4)
                        {
                            parentMeta = new TextureMetaRecord(texAssetLabel, texPathId, pName, pw, ph, pFmt);
                            acc.BaseTextures[(texAssetLabel, texPathId)] = parentMeta;
                        }
                    }
                }
            }
            catch
            {
                return;
            }
        }

        if (parentMeta is null || parentMeta.Width <= 0 || parentMeta.Height <= 0)
        {
            return;
        }

        if (!TryGet(atlasField, "mSprites", out AssetTypeValueField spritesField) ||
            !TryGet(spritesField, "Array", out AssetTypeValueField spritesArr))
        {
            return;
        }

        foreach (AssetTypeValueField sp in spritesArr.Children)
        {
            string spName = ReadStringField(sp, "name").Trim();
            if (string.IsNullOrEmpty(spName))
            {
                continue;
            }

            int x = ReadIntField(sp, "x");
            int y = ReadIntField(sp, "y");
            int w = ReadIntField(sp, "width");
            int h = ReadIntField(sp, "height");
            int padL = Math.Max(0, ReadIntField(sp, "paddingLeft"));
            int padR = Math.Max(0, ReadIntField(sp, "paddingRight"));
            int padT = Math.Max(0, ReadIntField(sp, "paddingTop"));
            int padB = Math.Max(0, ReadIntField(sp, "paddingBottom"));

            if (w <= 1 || h <= 1)
            {
                continue;
            }

            int fullW = Math.Max(w, padL + w + padR);
            int fullH = Math.Max(h, padT + h + padB);

            acc.ChildSpriteCounts[(parentMeta.SourceAssetFile, parentMeta.PathId)] =
                acc.ChildSpriteCounts.GetValueOrDefault((parentMeta.SourceAssetFile, parentMeta.PathId)) + 1;

            acc.Sprites.Add(new SpriteMetaRecord(
                Kind: ExtractedTextureKind.NguiSprite,
                Name: spName,
                SourceAssetFile: sourceLabel,
                TextureSourceAssetFile: parentMeta.SourceAssetFile,
                TexturePathId: parentMeta.PathId,
                FallbackParentName: parentMeta.Name,
                Width: fullW,
                Height: fullH,
                CropX: x,
                CropY: y,
                CropWidth: w,
                CropHeight: h,
                PadLeft: padL,
                PadRight: padR,
                PadTop: padT,
                PadBottom: padB));
        }
    }

    private static List<ExtractedTextureEntry> BuildManifestEntries(ScanAccumulator acc)
    {
        ResolveDeferredSpriteAtlasEntries(acc);
        var results = new List<ExtractedTextureEntry>();

        // 1. Deduplicate base Texture2D assets by (Name, Width, Height)
        var baseByKey = new Dictionary<(string Name, int W, int H), (TextureMetaRecord Rec, int ChildCount)>();
        foreach (TextureMetaRecord rec in acc.BaseTextures.Values)
        {
            int childCount = acc.ChildSpriteCounts.GetValueOrDefault((rec.SourceAssetFile, rec.PathId));
            var key = (rec.Name, rec.Width, rec.Height);
            if (!baseByKey.TryGetValue(key, out var existing) || childCount > existing.ChildCount)
            {
                baseByKey[key] = (rec, childCount);
            }
        }

        int counter = 1;
        foreach ((TextureMetaRecord rec, int childCount) in baseByKey.Values
                     .OrderByDescending(v => v.ChildCount > 0)
                     .ThenBy(v => v.Rec.Name, StringComparer.OrdinalIgnoreCase))
        {
            string safeId = $"tex_{counter++:D5}_{FontFileHelper.SanitizeFolderSegment(rec.Name)}";
            bool isUi = childCount > 0 || LooksLikeUiName(rec.Name);
            results.Add(new ExtractedTextureEntry(
                Id: safeId,
                Name: rec.Name,
                ParentTextureName: rec.Name,
                Kind: ExtractedTextureKind.Texture2D,
                SourceAssetFile: rec.SourceAssetFile,
                TextureSourceAssetFile: rec.SourceAssetFile,
                TexturePathId: rec.PathId,
                TextureWidth: rec.Width,
                TextureHeight: rec.Height,
                TextureFormat: rec.FormatName,
                Width: rec.Width,
                Height: rec.Height,
                CropX: 0,
                CropY: 0,
                CropWidth: rec.Width,
                CropHeight: rec.Height,
                PadLeft: 0,
                PadRight: 0,
                PadTop: 0,
                PadBottom: 0,
                ChildSpriteCount: childCount,
                IsUiCandidate: isUi));
        }

        // 2. Deduplicate Sprites by (ParentTextureName, Name, CropX, CropY, CropWidth, CropHeight)
        var seenSprites = new HashSet<(string Parent, string Name, int X, int Y, int W, int H)>();
        foreach (SpriteMetaRecord sp in acc.Sprites
                     .OrderBy(s => s.FallbackParentName, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
        {
            acc.BaseTextures.TryGetValue((sp.TextureSourceAssetFile, sp.TexturePathId), out TextureMetaRecord? parent);
            string parentName = parent?.Name ?? sp.FallbackParentName;
            int parentW = parent?.Width ?? 0;
            int parentH = parent?.Height ?? 0;
            string parentFmt = parent?.FormatName ?? "RGBA32";

            var dedupKey = (parentName, sp.Name, sp.CropX, sp.CropY, sp.CropWidth, sp.CropHeight);
            if (!seenSprites.Add(dedupKey))
            {
                continue;
            }

            string safeId = $"sp_{counter++:D5}_{FontFileHelper.SanitizeFolderSegment(sp.Name)}";
            results.Add(new ExtractedTextureEntry(
                Id: safeId,
                Name: sp.Name,
                ParentTextureName: parentName,
                Kind: sp.Kind,
                SourceAssetFile: sp.SourceAssetFile,
                TextureSourceAssetFile: sp.TextureSourceAssetFile,
                TexturePathId: sp.TexturePathId,
                TextureWidth: parentW,
                TextureHeight: parentH,
                TextureFormat: parentFmt,
                Width: sp.Width,
                Height: sp.Height,
                CropX: sp.CropX,
                CropY: sp.CropY,
                CropWidth: sp.CropWidth,
                CropHeight: sp.CropHeight,
                PadLeft: sp.PadLeft,
                PadRight: sp.PadRight,
                PadTop: sp.PadTop,
                PadBottom: sp.PadBottom,
                ChildSpriteCount: 0,
                IsUiCandidate: true));
        }

        return results;
    }

    private static bool LooksLikeUiName(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        return name.Contains("ui", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("menu", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("title", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("btn", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("button", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("logo", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("atlas", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("hud", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("icon", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("gui", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("dialog", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("banner", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsNguiAtlasScript(
        AssetsManager manager,
        AssetsFileInstance afileInst,
        int scriptFileId,
        long scriptPathId,
        Dictionary<(int FileId, long PathId), bool> cache)
    {
        var key = (scriptFileId, scriptPathId);
        if (cache.TryGetValue(key, out bool cached))
        {
            return cached;
        }

        bool isAtlas = false;
        try
        {
            AssetExternal ext = manager.GetExtAsset(afileInst, scriptFileId, scriptPathId, onlyGetInfo: false);
            if (!ext.baseField.IsDummy)
            {
                string cls = ext.baseField["m_ClassName"].IsDummy ? string.Empty : ext.baseField["m_ClassName"].AsString;
                isAtlas = string.Equals(cls, "UIAtlas", StringComparison.Ordinal) ||
                          string.Equals(cls, "NGUIAtlas", StringComparison.Ordinal);
            }
        }
        catch
        {
            isAtlas = false;
        }

        cache[key] = isAtlas;
        return isAtlas;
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

        int pos = 4 + (bigPathId ? 8 : 4) + 4;
        fileId = BinaryPrimitives.ReadInt32LittleEndian(buf.Slice(pos, 4));
        pos += 4;
        pathId = bigPathId
            ? BinaryPrimitives.ReadInt64LittleEndian(buf.Slice(pos, 8))
            : BinaryPrimitives.ReadInt32LittleEndian(buf.Slice(pos, 4));
        return true;
    }

    private static string ResolveDependencySourceLabel(
        string currentSourceLabel,
        AssetsFile currentFile,
        int depFileId,
        string resolvedFileName)
    {
        if (depFileId == 0)
        {
            return currentSourceLabel;
        }

        int bang = currentSourceLabel.IndexOf("!/", StringComparison.Ordinal);
        if (bang >= 0)
        {
            return $"{currentSourceLabel[..bang]}!/{resolvedFileName}";
        }

        return resolvedFileName;
    }

    internal static string ResolveSourceAssetPath(UnityGameInfo gameInfo, string relativePath)
    {
        string dataCandidate = ResolveDataRelativePath(gameInfo.DataDirectory, relativePath);
        if (File.Exists(dataCandidate))
        {
            return dataCandidate;
        }

        if (!string.IsNullOrWhiteSpace(gameInfo.GameDirectory))
        {
            string gameCandidate = ResolveDataRelativePath(gameInfo.GameDirectory, relativePath);
            if (File.Exists(gameCandidate))
            {
                return gameCandidate;
            }
        }

        return dataCandidate;
    }

    private static string ResolveDataRelativePath(string dataDir, string relativePath)
    {
        string normalized = relativePath.Replace('/', Path.DirectorySeparatorChar);
        string candidate = Path.Combine(dataDir, normalized);
        if (File.Exists(candidate))
        {
            return candidate;
        }

        string fileNameOnly = Path.GetFileName(normalized);
        string fallback = Path.Combine(dataDir, fileNameOnly);
        return File.Exists(fallback) ? fallback : candidate;
    }

    private static byte[]? TryReadStreamingFallbackData(
        UnityGameInfo gameInfo,
        string textureSourceAssetFile,
        string streamPath,
        ulong offset,
        uint size)
    {
        if (size == 0 || size > 128u * 1024u * 1024u)
        {
            return null;
        }

        string fileName = Path.GetFileName(streamPath.Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        string normalizedRel = streamPath.Replace('\\', '/');
        if (normalizedRel.StartsWith("archive:/", StringComparison.OrdinalIgnoreCase))
        {
            int slash = normalizedRel.IndexOf('/', "archive:/".Length);
            normalizedRel = slash >= 0 ? normalizedRel[(slash + 1)..] : fileName;
        }

        var candidates = new List<string>
        {
            Path.Combine(gameInfo.DataDirectory, normalizedRel.Replace('/', Path.DirectorySeparatorChar)),
            Path.Combine(gameInfo.DataDirectory, fileName)
        };

        int bangIdx = textureSourceAssetFile.IndexOf("!/", StringComparison.Ordinal);
        string sourceRel = bangIdx >= 0 ? textureSourceAssetFile[..bangIdx] : textureSourceAssetFile;
        string? sourceDir = Path.GetDirectoryName(ResolveSourceAssetPath(gameInfo, sourceRel));
        if (!string.IsNullOrEmpty(sourceDir))
        {
            candidates.Add(Path.Combine(sourceDir, fileName));
        }

        string? matchedPath = candidates.FirstOrDefault(File.Exists);
        if (matchedPath is null)
        {
            try
            {
                matchedPath = Directory.EnumerateFiles(gameInfo.DataDirectory, fileName, SearchOption.AllDirectories)
                    .FirstOrDefault();
            }
            catch
            {
                matchedPath = null;
            }
        }

        if (matchedPath is null)
        {
            return null;
        }

        try
        {
            using var fs = new FileStream(matchedPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if ((long)offset + size > fs.Length)
            {
                return null;
            }

            fs.Position = (long)offset;
            byte[] buf = new byte[size];
            int total = 0;
            while (total < buf.Length)
            {
                int read = fs.Read(buf, total, buf.Length - total);
                if (read <= 0)
                {
                    break;
                }
                total += read;
            }

            return total == buf.Length ? buf : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool TryReadRenderDataKey(
        AssetTypeValueField parent,
        string fieldName,
        out (uint G0, uint G1, uint G2, uint G3, long SubId) key)
    {
        key = default;
        if (!TryGet(parent, fieldName, out AssetTypeValueField keyField))
        {
            return false;
        }

        if (!TryGet(keyField, "first", out AssetTypeValueField guidField))
        {
            return false;
        }

        long subId = keyField["second"].IsDummy || keyField["second"].Value is null ? 0L : keyField["second"].AsLong;

        uint g0 = 0, g1 = 0, g2 = 0, g3 = 0;
        if (TryGet(guidField, "data[0]", out AssetTypeValueField d0) && d0.Value is not null)
        {
            g0 = d0.AsUInt;
            g1 = guidField["data[1]"].Value is null ? 0u : guidField["data[1]"].AsUInt;
            g2 = guidField["data[2]"].Value is null ? 0u : guidField["data[2]"].AsUInt;
            g3 = guidField["data[3]"].Value is null ? 0u : guidField["data[3]"].AsUInt;
        }
        else if (guidField.Children.Count >= 4)
        {
            g0 = guidField.Children[0].Value?.AsUInt ?? 0u;
            g1 = guidField.Children[1].Value?.AsUInt ?? 0u;
            g2 = guidField.Children[2].Value?.AsUInt ?? 0u;
            g3 = guidField.Children[3].Value?.AsUInt ?? 0u;
        }

        if (g0 == 0 && g1 == 0 && g2 == 0 && g3 == 0 && subId == 0)
        {
            return false;
        }

        key = (g0, g1, g2, g3, subId);
        return true;
    }

    private static void ScanSpriteAtlasEntries(
        AssetsManager manager,
        AssetsFileInstance afileInst,
        AssetTypeValueField atlasField,
        string sourceLabel,
        Dictionary<long, TextureMetaRecord> localTexMeta,
        ScanAccumulator acc)
    {
        if (!TryGet(atlasField, "m_RenderDataMap", out AssetTypeValueField mapField) ||
            !TryGet(mapField, "Array", out AssetTypeValueField pairs))
        {
            return;
        }

        foreach (AssetTypeValueField pair in pairs.Children)
        {
            if (!TryReadRenderDataKey(pair, "first", out var key) ||
                !TryGet(pair, "second", out AssetTypeValueField dataField) ||
                !TryGet(dataField, "texture", out AssetTypeValueField texPtr) ||
                !ReadPPtrField(texPtr, out int texFileId, out long texPathId) ||
                texPathId == 0)
            {
                continue;
            }

            string texAssetLabel = sourceLabel;
            TextureMetaRecord? parentMeta = null;
            if (texFileId == 0 && localTexMeta.TryGetValue(texPathId, out TextureMetaRecord? localHit))
            {
                parentMeta = localHit;
            }
            else
            {
                try
                {
                    AssetExternal ext = manager.GetExtAsset(afileInst, texFileId, texPathId, onlyGetInfo: true);
                    if (ext.file is not null && ext.info is not null && ext.info.TypeId == (int)AssetClassID.Texture2D)
                    {
                        texAssetLabel = ResolveDependencySourceLabel(sourceLabel, afileInst.file, texFileId, ext.file.name);
                        if (!acc.BaseTextures.TryGetValue((texAssetLabel, texPathId), out parentMeta))
                        {
                            AssetExternal fullTex = manager.GetExtAsset(afileInst, texFileId, texPathId, onlyGetInfo: false);
                            if (!fullTex.baseField.IsDummy)
                            {
                                string pName = ReadStringField(fullTex.baseField, "m_Name").Trim();
                                int pw = ReadIntField(fullTex.baseField, "m_Width");
                                int ph = ReadIntField(fullTex.baseField, "m_Height");
                                string pFmt = ((TextureFormat)ReadIntField(fullTex.baseField, "m_TextureFormat")).ToString();
                                if (!string.IsNullOrEmpty(pName) && pw > 4 && ph > 4)
                                {
                                    parentMeta = new TextureMetaRecord(texAssetLabel, texPathId, pName, pw, ph, pFmt);
                                    acc.BaseTextures[(texAssetLabel, texPathId)] = parentMeta;
                                }
                            }
                        }
                    }
                }
                catch
                {
                    continue;
                }
            }

            if (parentMeta is null || !TryGet(dataField, "textureRect", out AssetTypeValueField rectField))
            {
                continue;
            }

            float rx = ReadFloatField(rectField, "x");
            float ry = ReadFloatField(rectField, "y");
            float rw = ReadFloatField(rectField, "width");
            float rh = ReadFloatField(rectField, "height");
            if (rw <= 1f || rh <= 1f)
            {
                continue;
            }

            float ox = 0f, oy = 0f;
            if (TryGet(dataField, "textureRectOffset", out AssetTypeValueField offField))
            {
                ox = ReadFloatField(offField, "x");
                oy = ReadFloatField(offField, "y");
            }

            acc.AtlasRenderMap[key] = new SpriteAtlasEntryRecord(
                parentMeta.SourceAssetFile,
                parentMeta.PathId,
                rx,
                ry,
                rw,
                rh,
                ox,
                oy);
        }
    }

    private static void ResolveDeferredSpriteAtlasEntries(ScanAccumulator acc)
    {
        foreach (DeferredAtlasSpriteRecord sp in acc.DeferredAtlasSprites)
        {
            if (!acc.AtlasRenderMap.TryGetValue(sp.Key, out SpriteAtlasEntryRecord? atlasEntry) ||
                !acc.BaseTextures.TryGetValue((atlasEntry.TextureSourceAssetFile, atlasEntry.TexturePathId), out TextureMetaRecord? parentMeta))
            {
                continue;
            }

            int cropX = Math.Clamp((int)MathF.Round(atlasEntry.RectX), 0, Math.Max(0, parentMeta.Width - 1));
            int cropW = Math.Clamp((int)MathF.Round(atlasEntry.RectW), 0, parentMeta.Width - cropX);
            int cropH = Math.Clamp((int)MathF.Round(atlasEntry.RectH), 0, parentMeta.Height);
            int cropY = Math.Clamp((int)MathF.Round(parentMeta.Height - atlasEntry.RectY - atlasEntry.RectH), 0, Math.Max(0, parentMeta.Height - cropH));
            if (cropW <= 1 || cropH <= 1)
            {
                continue;
            }

            int fullW = sp.FullW > cropW && sp.FullW <= 4096 ? sp.FullW : cropW;
            int fullH = sp.FullH > cropH && sp.FullH <= 4096 ? sp.FullH : cropH;
            int padL = 0, padR = 0, padT = 0, padB = 0;
            if (fullW > cropW || fullH > cropH)
            {
                padL = Math.Clamp((int)MathF.Round(atlasEntry.OffsetX), 0, Math.Max(0, fullW - cropW));
                padB = Math.Clamp((int)MathF.Round(atlasEntry.OffsetY), 0, Math.Max(0, fullH - cropH));
                padR = Math.Max(0, fullW - cropW - padL);
                padT = Math.Max(0, fullH - cropH - padB);
            }

            acc.ChildSpriteCounts[(parentMeta.SourceAssetFile, parentMeta.PathId)] =
                acc.ChildSpriteCounts.GetValueOrDefault((parentMeta.SourceAssetFile, parentMeta.PathId)) + 1;

            acc.Sprites.Add(new SpriteMetaRecord(
                Kind: ExtractedTextureKind.UnitySprite,
                Name: sp.Name,
                SourceAssetFile: sp.SourceAssetFile,
                TextureSourceAssetFile: parentMeta.SourceAssetFile,
                TexturePathId: parentMeta.PathId,
                FallbackParentName: parentMeta.Name,
                Width: fullW,
                Height: fullH,
                CropX: cropX,
                CropY: cropY,
                CropWidth: cropW,
                CropHeight: cropH,
                PadLeft: padL,
                PadRight: padR,
                PadTop: padT,
                PadBottom: padB));
        }
    }

    private static AssetsManager CreateConfiguredManager() => new()
    {
        UseTemplateFieldCache = true,
        UseMonoTemplateFieldCache = true,
        UseRefTypeManagerCache = true,
        UseQuickLookup = true
    };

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
            !string.Equals(fileVersion, "0.0.0", StringComparison.Ordinal) &&
            manager.LoadClassDatabaseFromPackage(fileVersion) is not null)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(fallbackUnityVersion) &&
            manager.LoadClassDatabaseFromPackage(fallbackUnityVersion) is not null)
        {
            return;
        }

        if (manager.ClassPackage?.TpkTypeTree?.Versions is { Count: > 0 } versions)
        {
            manager.LoadClassDatabaseFromPackage(versions[^1]);
        }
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

    public static bool HasUnityBundleSignature(string filePath)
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

    private static readonly string[] UiLikelyTextureBundleTokens =
    [
        "ui", "icon", "button", "menu", "hud", "title", "help", "sprite", "atlas"
    ];

    private static readonly string[] NonTextureExternalBundleTokens =
    [
        "audio", "sound", "music", "bgm", "voice", "movie", "video",
        "animation", "anim_", "shader", "ui_font", "font", "config",
        "eventcube", "scene_materials", "scene_dependencies",
        "character_material", "effect_dependencies", "lightmap",
        "cubemap", "skybox"
    ];

    private static readonly HashSet<string> ExternalTextureBundleFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "AssetBundles", "AssetBundle", "Bundles", "Bundle", "StreamingAssets"
    };

    private const long MaxExternalTextureBundleBytes = 256L * 1024 * 1024;

    internal static List<string> EnumerateTextureCandidateBundles(
        string gameDir,
        string dataDir,
        List<string>? warnings = null)
    {
        string[] ignoredExts =
        [
            ".mp4", ".webm", ".avi", ".mov", ".wav", ".ogg", ".mp3", ".bank",
            ".txt", ".json", ".xml", ".csv", ".yaml", ".yml", ".ini", ".cfg",
            ".dll", ".exe", ".pdb", ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".tga",
            ".ttf", ".otf", ".srt", ".log", ".meta", ".hash", ".catalog", ".bin",
            ".sheet", ".manifest", ".html", ".md", ".zip", ".rar", ".7z"
        ];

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

        string saDir = Path.Combine(dataDir, "StreamingAssets");
        string aaDir = Path.Combine(saDir, "aa");
        AddRoot(saDir);

        if (!string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir))
        {
            try
            {
                foreach (string subDir in Directory.EnumerateDirectories(gameDir))
                {
                    if (ExternalTextureBundleFolders.Contains(Path.GetFileName(subDir)))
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
                    if (!string.IsNullOrEmpty(ext) && ignoredExts.Contains(ext, StringComparer.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    bool isInAa = IsInsideDirectory(full, aaDir);
                    if (!isInAa)
                    {
                        string stem = Path.GetFileNameWithoutExtension(full);
                        if (ContainsAnyToken(stem, NonTextureExternalBundleTokens))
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

                        if (length > MaxExternalTextureBundleBytes &&
                            IsOversizedCompressedBundle(full, MaxExternalTextureBundleBytes))
                        {
                            string relBase = IsInsideDirectory(full, dataDir) ? dataDir : gameDir;
                            string relName = MakeRelativePath(relBase, full);
                            long sizeMb = length / (1024L * 1024L);
                            warnings?.Add($"Skipped oversized compressed external bundle '{relName}' ({sizeMb} MB)");
                            continue;
                        }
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
            .OrderByDescending(p => ContainsAnyToken(Path.GetFileNameWithoutExtension(p), UiLikelyTextureBundleTokens))
            .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    internal static bool IsOversizedCompressedBundle(string filePath, long maxDecompressedMetadataBytes)
    {
        if (!HasUnityBundleSignature(filePath))
        {
            return true;
        }

        AssetsManager manager = CreateConfiguredManager();
        try
        {
            BundleFileInstance bunInst = manager.LoadBundleFile(filePath, unpackIfPacked: false);
            if (bunInst.file.DataIsCompressed)
            {
                return true;
            }

            long metadataBytes = 0;
            foreach (AssetBundleDirectoryInfo dirEntry in bunInst.file.BlockAndDirInfo.DirectoryInfos)
            {
                if (!dirEntry.IsSerialized ||
                    dirEntry.Name.EndsWith(".resS", StringComparison.OrdinalIgnoreCase) ||
                    dirEntry.Name.EndsWith(".resource", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                metadataBytes += Math.Max(0L, dirEntry.DecompressedSize);
                if (metadataBytes > maxDecompressedMetadataBytes)
                {
                    return true;
                }
            }

            return false;
        }
        catch
        {
            return true;
        }
        finally
        {
            manager.UnloadAll(unloadClassData: false);
        }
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

    private static float ReadFloatField(AssetTypeValueField parent, string childName, float fallback = 0f)
    {
        if (parent.IsDummy) return fallback;
        AssetTypeValueField child = parent[childName];
        return child.IsDummy || child.Value is null ? fallback : child.AsFloat;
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
            // Keep going if a viewer temporarily holds a preview file open.
        }
    }

    private static void WriteManifestAtomic(string path, TextureCacheManifest manifest)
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
}
