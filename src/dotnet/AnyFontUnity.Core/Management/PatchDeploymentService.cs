using AnyFontUnity.Core.Contracts;
using AnyFontUnity.Core.Detection;
using AnyFontUnity.Core.Extraction;
using AnyFontUnity.Core.Probing;

namespace AnyFontUnity.Core.Management;

public sealed record PatchDeploymentOptions(
    string CoreBinariesRootDirectory,
    string PreferredProxyStrategy = "auto",
    bool EnableLogging = true,
    string LogLevel = "info",
    bool EnableTmp = true,
    bool EnableTextCore = true,
    bool EnableLegacyUi = true);

public sealed record PlannedFontCopy(
    string SourcePath,
    string TargetFileName,
    string ConfigRelativePath);

public sealed record PlannedTextureDeploy(
    string TargetTextureName,
    int OrigWidth,
    int OrigHeight,
    string TargetFileName,
    string ConfigRelativePath,
    string? WholeTextureSourcePath,
    IReadOnlyList<TextureMatchRule> SubSpriteRules);

public sealed record PatchDeploymentPreview(
    bool CanDeploy,
    string? BlockingReason,
    string SelectedProxyDllName,
    string SelectedCoreDllName,
    string ArchitectureFolder,
    string BackendFolder,
    int ActiveMappingsCount,
    bool HasDefaultFont,
    bool IsUpdatingExistingPatch,
    IReadOnlyList<PlannedFontCopy> PlannedFontCopies,
    IReadOnlyList<string> MissingSourceFonts,
    IReadOnlyList<string> StaleProxyDllsToRemove,
    IReadOnlyList<string> PreservedThirdPartyDlls,
    int ActiveTextureMappingsCount = 0,
    IReadOnlyList<PlannedTextureDeploy>? PlannedTextureDeploys = null,
    IReadOnlyList<string>? MissingSourceTextures = null,
    int PreservedExistingFontRulesCount = 0);

public sealed record PatchDeploymentResult(
    bool Success,
    bool BlockedByRunningProcess,
    string? ErrorMessage,
    string? DeployedProxyPath,
    string? DeployedCorePath,
    string? DeployedConfigPath,
    int CopiedFontCount,
    IReadOnlyList<string> PreservedThirdPartyDlls,
    IReadOnlyList<string> Warnings,
    int CopiedTextureCount = 0);

/// <summary>
/// Atomically deploys the non-destructive AnyFontUnity runtime patch (<c>winhttp.dll</c>/<c>version.dll</c>,
/// <c>afu_core_*.dll</c>, deduplicated fonts, and validated <c>AnyFontUnity/config.json</c>)
/// without ever modifying original game archives or overwriting third-party DLLs.
/// </summary>
public static class PatchDeploymentService
{
    private static readonly string[] ManagedProxyNames = ["winhttp.dll", "version.dll"];

    private static readonly string[] KnownThirdPartyProxyNames =
    [
        "winmm.dll",
        "dinput8.dll",
        "dxgi.dll",
        "bink2w64.dll",
        "steam_api64.dll",
        "steam_api.dll"
    ];

    public static PatchDeploymentPreview PreviewDeployment(
        UnityGameInfo gameInfo,
        GameFontProfile profile,
        PatchDeploymentOptions options)
    {
        ArgumentNullException.ThrowIfNull(gameInfo);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(options);

        string archFolder = gameInfo.Architecture switch
        {
            GameArchitecture.X64 => "x64",
            GameArchitecture.X86 => "x86",
            _ => string.Empty
        };

        (string backendFolder, string coreDllName) = gameInfo.Backend.Kind switch
        {
            ScriptingBackendKind.Il2Cpp => ("il2cpp", "afu_core_il2cpp.dll"),
            ScriptingBackendKind.Mono => ("mono", "afu_core_mono.dll"),
            _ => (string.Empty, string.Empty)
        };

        var preservedThirdParty = CollectPreservedThirdPartyDlls(gameInfo);

        if (string.IsNullOrEmpty(archFolder))
        {
            return BlockedPreview($"Unsupported CPU architecture '{gameInfo.Architecture}'.", archFolder, backendFolder, coreDllName, preservedThirdParty);
        }

        if (string.IsNullOrEmpty(backendFolder))
        {
            return BlockedPreview($"Unsupported scripting backend '{gameInfo.Backend.Kind}'.", archFolder, backendFolder, coreDllName, preservedThirdParty);
        }

        if (string.IsNullOrWhiteSpace(options.CoreBinariesRootDirectory))
        {
            return BlockedPreview("Core binaries root directory is not configured.", archFolder, backendFolder, coreDllName, preservedThirdParty);
        }

        string coreRoot = Path.GetFullPath(options.CoreBinariesRootDirectory);
        string[] candidateProxies = GetCandidateOrder(options.PreferredProxyStrategy);
        string? selectedProxy = null;

        foreach (string candidate in candidateProxies)
        {
            string candidatePath = Path.Combine(gameInfo.GameDirectory, candidate);
            if (!File.Exists(candidatePath) || UnityGameDetector.IsAnyFontUnityProxyDll(candidatePath))
            {
                selectedProxy = candidate;
                break;
            }
        }

        if (string.IsNullOrEmpty(selectedProxy))
        {
            return BlockedPreview(
                "Both winhttp.dll and version.dll are occupied by third-party DLLs.",
                archFolder,
                backendFolder,
                coreDllName,
                preservedThirdParty);
        }

        var staleProxies = new List<string>();
        foreach (string proxyName in ManagedProxyNames)
        {
            if (proxyName.Equals(selectedProxy, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string otherPath = Path.Combine(gameInfo.GameDirectory, proxyName);
            if (File.Exists(otherPath) && UnityGameDetector.IsAnyFontUnityProxyDll(otherPath))
            {
                staleProxies.Add(otherPath);
            }
        }

        string srcProxyPath = Path.Combine(coreRoot, "proxy", archFolder, selectedProxy);
        string srcCorePath = Path.Combine(coreRoot, backendFolder, archFolder, coreDllName);

        if (!File.Exists(srcProxyPath))
        {
            return BlockedPreview(
                $"Missing proxy binary: {srcProxyPath}",
                archFolder,
                backendFolder,
                coreDllName,
                preservedThirdParty,
                selectedProxy);
        }

        if (!File.Exists(srcCorePath))
        {
            return BlockedPreview(
                $"Missing core binary: {srcCorePath}",
                archFolder,
                backendFolder,
                coreDllName,
                preservedThirdParty,
                selectedProxy);
        }

        bool hasDefaultFont = profile.DefaultFont.Enabled && !string.IsNullOrWhiteSpace(profile.DefaultFont.FontPath);
        List<FontMatchRule> activeMappings = (profile.Mappings ?? [])
            .Where(m => m.Enabled && !string.IsNullOrWhiteSpace(m.FontPath))
            .ToList();
        List<TextureMatchRule> activeTextureRules = (profile.TextureMappings ?? [])
            .Where(t => t.Enabled && !string.IsNullOrWhiteSpace(t.ReplacementImagePath))
            .ToList();

        if (!hasDefaultFont && activeMappings.Count == 0 && activeTextureRules.Count == 0)
        {
            return new PatchDeploymentPreview(
                CanDeploy: false,
                BlockingReason: "No replacement font or image assigned.",
                SelectedProxyDllName: selectedProxy,
                SelectedCoreDllName: coreDllName,
                ArchitectureFolder: archFolder,
                BackendFolder: backendFolder,
                ActiveMappingsCount: 0,
                HasDefaultFont: false,
                IsUpdatingExistingPatch: gameInfo.PatchStatus.IsPatched,
                PlannedFontCopies: [],
                MissingSourceFonts: [],
                StaleProxyDllsToRemove: staleProxies,
                PreservedThirdPartyDlls: preservedThirdParty,
                ActiveTextureMappingsCount: 0,
                PlannedTextureDeploys: [],
                MissingSourceTextures: []);
        }

        var plannedCopies = new List<PlannedFontCopy>();
        var missingSources = new List<string>();
        var seenSourcePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usedTargetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void RegisterSourceFont(string rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                return;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(rawPath);
            }
            catch
            {
                if (!missingSources.Contains(rawPath, StringComparer.OrdinalIgnoreCase))
                {
                    missingSources.Add(rawPath);
                }

                return;
            }

            if (!seenSourcePaths.Add(fullPath))
            {
                return;
            }

            if (!File.Exists(fullPath))
            {
                missingSources.Add(fullPath);
                return;
            }

            string ext = Path.GetExtension(fullPath);
            if (string.IsNullOrWhiteSpace(ext))
            {
                ext = ".ttf";
            }

            string stem = FontFileHelper.SanitizeFolderSegment(Path.GetFileNameWithoutExtension(fullPath));
            string targetFileName = $"{stem}{ext}";
            int suffix = 2;
            while (!usedTargetNames.Add(targetFileName))
            {
                targetFileName = $"{stem}_{suffix}{ext}";
                suffix++;
            }

            plannedCopies.Add(new PlannedFontCopy(
                SourcePath: fullPath,
                TargetFileName: targetFileName,
                ConfigRelativePath: $"{ContractConstants.GameSubdirName}/{ContractConstants.FontsSubdirName}/{targetFileName}"));
        }

        if (hasDefaultFont)
        {
            RegisterSourceFont(profile.DefaultFont.FontPath);
        }

        foreach (FontMatchRule rule in activeMappings)
        {
            RegisterSourceFont(rule.FontPath);
        }

        var plannedTextures = new List<PlannedTextureDeploy>();
        var missingTextures = new List<string>();
        var usedTexFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (IGrouping<(string ParentName, int OrigW, int OrigH), TextureMatchRule> group in
                 activeTextureRules.GroupBy(t => (
                     ParentName: string.IsNullOrWhiteSpace(t.ParentTextureName) ? t.Name : t.ParentTextureName,
                     OrigW: t.TextureWidth > 0 ? t.TextureWidth : t.Width,
                     OrigH: t.TextureHeight > 0 ? t.TextureHeight : t.Height)))
        {
            string? wholeSourcePath = null;
            var subSprites = new List<TextureMatchRule>();
            bool groupMissingSource = false;

            foreach (TextureMatchRule rule in group)
            {
                string fullImgPath;
                try
                {
                    fullImgPath = Path.GetFullPath(rule.ReplacementImagePath);
                }
                catch
                {
                    if (!missingTextures.Contains(rule.ReplacementImagePath, StringComparer.OrdinalIgnoreCase))
                    {
                        missingTextures.Add(rule.ReplacementImagePath);
                    }
                    groupMissingSource = true;
                    continue;
                }

                if (!File.Exists(fullImgPath))
                {
                    if (!missingTextures.Contains(fullImgPath, StringComparer.OrdinalIgnoreCase))
                    {
                        missingTextures.Add(fullImgPath);
                    }
                    groupMissingSource = true;
                    continue;
                }

                if (rule.Kind == ExtractedTextureKind.Texture2D)
                {
                    wholeSourcePath = fullImgPath;
                }
                else
                {
                    subSprites.Add(rule);
                }
            }

            if (groupMissingSource || (wholeSourcePath is null && subSprites.Count == 0))
            {
                continue;
            }

            string targetTexName = string.IsNullOrWhiteSpace(group.Key.ParentName)
                ? group.First().Name
                : group.Key.ParentName;
            string stem = FontFileHelper.SanitizeFolderSegment(targetTexName);
            string targetFileName = $"{stem}.png";
            int suffix = 2;
            while (!usedTexFileNames.Add(targetFileName))
            {
                targetFileName = $"{stem}_{suffix}.png";
                suffix++;
            }

            plannedTextures.Add(new PlannedTextureDeploy(
                TargetTextureName: targetTexName,
                OrigWidth: Math.Max(0, group.Key.OrigW),
                OrigHeight: Math.Max(0, group.Key.OrigH),
                TargetFileName: targetFileName,
                ConfigRelativePath: $"{ContractConstants.GameSubdirName}/{ContractConstants.TexturesSubdirName}/{targetFileName}",
                WholeTextureSourcePath: wholeSourcePath,
                SubSpriteRules: subSprites));
        }

        bool hasAnyFonts = hasDefaultFont || activeMappings.Count > 0;
        bool hasAnyTextures = activeTextureRules.Count > 0;
        int preservedFontRulesCount = 0;
        if (!hasAnyFonts && hasAnyTextures &&
            TryReadPreservedDeployedFonts(gameInfo, out DefaultFontConfig? preservedDefault, out List<FontMappingEntry> preservedMappings, out _))
        {
            preservedFontRulesCount = (preservedDefault is not null ? 1 : 0) + preservedMappings.Count;
        }

        bool canDeploy = missingSources.Count == 0 && missingTextures.Count == 0 &&
                         ((hasAnyFonts && plannedCopies.Count > 0) || (hasAnyTextures && plannedTextures.Count > 0));
        string? blockingReason = missingSources.Count > 0
            ? $"Missing {missingSources.Count} replacement font file(s): {Path.GetFileName(missingSources[0])}"
            : missingTextures.Count > 0
                ? $"Missing {missingTextures.Count} replacement image file(s): {Path.GetFileName(missingTextures[0])}"
                : (!canDeploy ? "No valid replacement fonts or images to deploy." : null);

        return new PatchDeploymentPreview(
            CanDeploy: canDeploy,
            BlockingReason: blockingReason,
            SelectedProxyDllName: selectedProxy,
            SelectedCoreDllName: coreDllName,
            ArchitectureFolder: archFolder,
            BackendFolder: backendFolder,
            ActiveMappingsCount: activeMappings.Count,
            HasDefaultFont: hasDefaultFont,
            IsUpdatingExistingPatch: gameInfo.PatchStatus.IsPatched,
            PlannedFontCopies: plannedCopies,
            MissingSourceFonts: missingSources,
            StaleProxyDllsToRemove: staleProxies,
            PreservedThirdPartyDlls: preservedThirdParty,
            ActiveTextureMappingsCount: activeTextureRules.Count,
            PlannedTextureDeploys: plannedTextures,
            MissingSourceTextures: missingTextures,
            PreservedExistingFontRulesCount: preservedFontRulesCount);
    }

    public static PatchDeploymentResult DeployPatch(
        UnityGameInfo gameInfo,
        GameFontProfile profile,
        PatchDeploymentOptions options,
        Func<UnityGameInfo, bool>? isProcessRunningOverride = null)
    {
        ArgumentNullException.ThrowIfNull(gameInfo);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(options);

        Func<UnityGameInfo, bool> runningCheck = isProcessRunningOverride ?? RuntimeProbeSession.IsGameProcessRunning;
        PatchDeploymentPreview preview = PreviewDeployment(gameInfo, profile, options);

        if (runningCheck(gameInfo))
        {
            return new PatchDeploymentResult(
                Success: false,
                BlockedByRunningProcess: true,
                ErrorMessage: $"Cannot deploy patch while '{gameInfo.ExecutableName}' is running. Please close the game first.",
                DeployedProxyPath: null,
                DeployedCorePath: null,
                DeployedConfigPath: null,
                CopiedFontCount: 0,
                PreservedThirdPartyDlls: preview.PreservedThirdPartyDlls,
                Warnings: []);
        }

        if (!preview.CanDeploy)
        {
            return new PatchDeploymentResult(
                Success: false,
                BlockedByRunningProcess: false,
                ErrorMessage: preview.BlockingReason ?? "Deployment pre-check failed.",
                DeployedProxyPath: null,
                DeployedCorePath: null,
                DeployedConfigPath: null,
                CopiedFontCount: 0,
                PreservedThirdPartyDlls: preview.PreservedThirdPartyDlls,
                Warnings: []);
        }

        var warnings = new List<string>();
        string coreRoot = Path.GetFullPath(options.CoreBinariesRootDirectory);
        string srcProxyPath = Path.Combine(coreRoot, "proxy", preview.ArchitectureFolder, preview.SelectedProxyDllName);
        string srcCorePath = Path.Combine(coreRoot, preview.BackendFolder, preview.ArchitectureFolder, preview.SelectedCoreDllName);

        string dstProxyPath = Path.Combine(gameInfo.GameDirectory, preview.SelectedProxyDllName);
        string afuDir = Path.Combine(gameInfo.GameDirectory, ContractConstants.GameSubdirName);
        string afuFontsDir = Path.Combine(afuDir, ContractConstants.FontsSubdirName);
        string afuLogsDir = Path.Combine(afuDir, ContractConstants.LogsSubdirName);
        string dstCorePath = Path.Combine(afuDir, preview.SelectedCoreDllName);
        string dstConfigPath = Path.Combine(afuDir, ContractConstants.ConfigFileName);

        // 1. Clean stale AnyFontUnity proxy if switching winhttp.dll <-> version.dll.
        foreach (string stalePath in preview.StaleProxyDllsToRemove)
        {
            if (File.Exists(stalePath) && UnityGameDetector.IsAnyFontUnityProxyDll(stalePath))
            {
                try
                {
                    ClearReadOnlyAndDeleteFile(stalePath);
                }
                catch (Exception ex)
                {
                    warnings.Add($"Could not remove old AnyFontUnity proxy '{Path.GetFileName(stalePath)}': {ex.Message}");
                }
            }
        }

        // 2. Final safety re-check: never overwrite a third-party proxy DLL.
        if (File.Exists(dstProxyPath) && !UnityGameDetector.IsAnyFontUnityProxyDll(dstProxyPath))
        {
            return new PatchDeploymentResult(
                Success: false,
                BlockedByRunningProcess: false,
                ErrorMessage: $"Refusing to overwrite third-party DLL '{preview.SelectedProxyDllName}'.",
                DeployedProxyPath: null,
                DeployedCorePath: null,
                DeployedConfigPath: null,
                CopiedFontCount: 0,
                PreservedThirdPartyDlls: preview.PreservedThirdPartyDlls,
                Warnings: warnings);
        }

        try
        {
            CopyFileClearingReadOnly(srcProxyPath, dstProxyPath);

            Directory.CreateDirectory(afuDir);
            Directory.CreateDirectory(afuFontsDir);
            Directory.CreateDirectory(afuLogsDir);

            CopyFileClearingReadOnly(srcCorePath, dstCorePath);

            // 3. Remove obsolete font files from previous patch runs, then copy planned fonts.
            DefaultFontConfig? preservedDefault = null;
            List<FontMappingEntry>? preservedMappings = null;
            var plannedNames = new HashSet<string>(
                preview.PlannedFontCopies.Select(p => p.TargetFileName),
                StringComparer.OrdinalIgnoreCase);

            if (!preview.HasDefaultFont && preview.ActiveMappingsCount == 0 && preview.ActiveTextureMappingsCount > 0 &&
                TryReadPreservedDeployedFonts(gameInfo, out preservedDefault, out List<FontMappingEntry> foundMappings, out HashSet<string> preservedFileNames))
            {
                preservedMappings = foundMappings;
                foreach (string keepName in preservedFileNames)
                {
                    plannedNames.Add(keepName);
                }
            }

            foreach (string existingFont in Directory.EnumerateFiles(afuFontsDir, "*.*", SearchOption.TopDirectoryOnly))
            {
                string ext = Path.GetExtension(existingFont);
                if (!ext.Equals(".ttf", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".otf", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string fileName = Path.GetFileName(existingFont);
                if (!plannedNames.Contains(fileName))
                {
                    try
                    {
                        ClearReadOnlyAndDeleteFile(existingFont);
                    }
                    catch (Exception ex)
                    {
                        warnings.Add($"Could not remove stale font '{fileName}': {ex.Message}");
                    }
                }
            }

            var pathMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (PlannedFontCopy copy in preview.PlannedFontCopies)
            {
                string dstFont = Path.Combine(afuFontsDir, copy.TargetFileName);
                CopyFileClearingReadOnly(copy.SourcePath, dstFont);
                pathMap[copy.SourcePath] = copy.ConfigRelativePath;
            }

            // 3b. Deploy replacement textures (copy whole PNGs or composite edited sub-sprites onto base atlases).
            IReadOnlyList<PlannedTextureDeploy> plannedTextures = preview.PlannedTextureDeploys ?? [];
            string afuTexturesDir = Path.Combine(afuDir, ContractConstants.TexturesSubdirName);
            int copiedTextures = 0;

            if (plannedTextures.Count > 0)
            {
                Directory.CreateDirectory(afuTexturesDir);
                var plannedTexNames = new HashSet<string>(
                    plannedTextures.Select(t => t.TargetFileName),
                    StringComparer.OrdinalIgnoreCase);

                foreach (string existingTex in Directory.EnumerateFiles(afuTexturesDir, "*.png", SearchOption.TopDirectoryOnly))
                {
                    if (!plannedTexNames.Contains(Path.GetFileName(existingTex)))
                    {
                        try
                        {
                            ClearReadOnlyAndDeleteFile(existingTex);
                        }
                        catch (Exception ex)
                        {
                            warnings.Add($"Could not remove stale texture '{Path.GetFileName(existingTex)}': {ex.Message}");
                        }
                    }
                }

                foreach (PlannedTextureDeploy texDeploy in plannedTextures)
                {
                    string dstTexPath = Path.Combine(afuTexturesDir, texDeploy.TargetFileName);
                    if (texDeploy.SubSpriteRules.Count == 0 && texDeploy.WholeTextureSourcePath is not null)
                    {
                        byte[] rawFileBytes = File.ReadAllBytes(texDeploy.WholeTextureSourcePath);
                        if (AtlasTextComposer.TryDecodeRgbaPng(rawFileBytes, out int normW, out int normH, out byte[] normRgba))
                        {
                            byte[] cleanPng = PngEncoder.EncodeRgba(normRgba, normW, normH, flipVertical: false);
                            WriteFileClearingReadOnly(dstTexPath, cleanPng);
                        }
                        else
                        {
                            warnings.Add($"Could not normalize '{Path.GetFileName(texDeploy.WholeTextureSourcePath)}'; copying raw PNG bytes.");
                            CopyFileClearingReadOnly(texDeploy.WholeTextureSourcePath, dstTexPath);
                        }

                        copiedTextures++;
                        continue;
                    }

                    byte[]? baseTopDown = null;
                    int baseW = 0;
                    int baseH = 0;

                    if (texDeploy.WholeTextureSourcePath is not null)
                    {
                        byte[] wholeBytes = File.ReadAllBytes(texDeploy.WholeTextureSourcePath);
                        if (!AtlasTextComposer.TryDecodeRgbaPng(wholeBytes, out baseW, out baseH, out baseTopDown))
                        {
                            warnings.Add($"Failed to decode whole replacement PNG '{Path.GetFileName(texDeploy.WholeTextureSourcePath)}'.");
                            continue;
                        }
                    }
                    else if (texDeploy.SubSpriteRules.Count > 0)
                    {
                        TextureMatchRule anchor = texDeploy.SubSpriteRules[0];
                        baseTopDown = StaticTextureExtractor.ExtractBaseTextureTopDownRgba(
                            gameInfo,
                            anchor.TextureSourceAssetFile,
                            anchor.TexturePathId,
                            out baseW,
                            out baseH,
                            out string? extractErr);

                        if (baseTopDown is null || baseW <= 0 || baseH <= 0)
                        {
                            return new PatchDeploymentResult(
                                Success: false,
                                BlockedByRunningProcess: false,
                                ErrorMessage: $"Could not decode base atlas '{texDeploy.TargetTextureName}' for sub-sprite compositing: {extractErr ?? "Unknown error"}",
                                DeployedProxyPath: dstProxyPath,
                                DeployedCorePath: dstCorePath,
                                DeployedConfigPath: null,
                                CopiedFontCount: preview.PlannedFontCopies.Count,
                                PreservedThirdPartyDlls: preview.PreservedThirdPartyDlls,
                                Warnings: warnings,
                                CopiedTextureCount: copiedTextures);
                        }
                    }

                    if (baseTopDown is null || baseW <= 0 || baseH <= 0)
                    {
                        continue;
                    }

                    var subInputs = new List<SubSpritePatchInput>(texDeploy.SubSpriteRules.Count);
                    foreach (TextureMatchRule rule in texDeploy.SubSpriteRules)
                    {
                        byte[] repPng = File.ReadAllBytes(Path.GetFullPath(rule.ReplacementImagePath));
                        subInputs.Add(new SubSpritePatchInput(
                            Width: Math.Max(1, rule.Width),
                            Height: Math.Max(1, rule.Height),
                            CropX: rule.CropX,
                            CropY: rule.CropY,
                            CropWidth: rule.CropWidth,
                            CropHeight: rule.CropHeight,
                            PadLeft: rule.PadLeft,
                            PadTop: rule.PadTop,
                            ReplacementPngBytes: repPng));
                    }

                    byte[] mergedPng = TextureAtlasCompositor.CompositeSubSpritesOntoBase(baseTopDown, baseW, baseH, subInputs);
                    WriteFileClearingReadOnly(dstTexPath, mergedPng);
                    copiedTextures++;
                }
            }
            else if (Directory.Exists(afuTexturesDir))
            {
                foreach (string staleTex in Directory.EnumerateFiles(afuTexturesDir, "*.png", SearchOption.TopDirectoryOnly))
                {
                    try
                    {
                        ClearReadOnlyAndDeleteFile(staleTex);
                    }
                    catch (Exception ex)
                    {
                        warnings.Add($"Could not remove stale texture '{Path.GetFileName(staleTex)}': {ex.Message}");
                    }
                }
            }

            // 4. Build, validate, and atomically write AnyFontUnity/config.json.
            RuntimeConfig runtimeConfig = BuildRuntimeConfig(
                gameInfo,
                profile,
                preview,
                options,
                pathMap,
                preservedDefault,
                preservedMappings);
            IReadOnlyList<string> validationErrors = ContractSerializer.ValidateConfig(runtimeConfig);
            if (validationErrors.Count > 0)
            {
                return new PatchDeploymentResult(
                    Success: false,
                    BlockedByRunningProcess: false,
                    ErrorMessage: $"Config validation failed: {string.Join("; ", validationErrors)}",
                    DeployedProxyPath: dstProxyPath,
                    DeployedCorePath: dstCorePath,
                    DeployedConfigPath: null,
                    CopiedFontCount: preview.PlannedFontCopies.Count,
                    PreservedThirdPartyDlls: preview.PreservedThirdPartyDlls,
                    Warnings: warnings,
                    CopiedTextureCount: copiedTextures);
            }

            ContractSerializer.WriteConfigAtomic(dstConfigPath, runtimeConfig);

            return new PatchDeploymentResult(
                Success: true,
                BlockedByRunningProcess: false,
                ErrorMessage: null,
                DeployedProxyPath: dstProxyPath,
                DeployedCorePath: dstCorePath,
                DeployedConfigPath: dstConfigPath,
                CopiedFontCount: preview.PlannedFontCopies.Count,
                PreservedThirdPartyDlls: preview.PreservedThirdPartyDlls,
                Warnings: warnings,
                CopiedTextureCount: copiedTextures);
        }
        catch (Exception ex)
        {
            return new PatchDeploymentResult(
                Success: false,
                BlockedByRunningProcess: false,
                ErrorMessage: ex.Message,
                DeployedProxyPath: null,
                DeployedCorePath: null,
                DeployedConfigPath: null,
                CopiedFontCount: 0,
                PreservedThirdPartyDlls: preview.PreservedThirdPartyDlls,
                Warnings: warnings);
        }
    }

    private static RuntimeConfig BuildRuntimeConfig(
        UnityGameInfo gameInfo,
        GameFontProfile profile,
        PatchDeploymentPreview preview,
        PatchDeploymentOptions options,
        Dictionary<string, string> relativePathByFullSource,
        DefaultFontConfig? preservedDefaultFont = null,
        List<FontMappingEntry>? preservedFontMappings = null)
    {
        string defaultRelPath = ContractConstants.DefaultFontRelativePath;
        if (preview.HasDefaultFont)
        {
            string fullDefault = Path.GetFullPath(profile.DefaultFont.FontPath);
            if (relativePathByFullSource.TryGetValue(fullDefault, out string? mapped))
            {
                defaultRelPath = mapped;
            }
        }
        else if (preview.PlannedFontCopies.Count > 0)
        {
            defaultRelPath = preview.PlannedFontCopies[0].ConfigRelativePath;
        }

        var mappings = new List<FontMappingEntry>();
        foreach (FontMatchRule rule in profile.Mappings ?? [])
        {
            if (!rule.Enabled || string.IsNullOrWhiteSpace(rule.FontPath))
            {
                continue;
            }

            string fullSource = Path.GetFullPath(rule.FontPath);
            if (!relativePathByFullSource.TryGetValue(fullSource, out string? relPath))
            {
                continue;
            }

            mappings.Add(new FontMappingEntry
            {
                OriginalName = rule.OriginalName,
                MatchMode = string.IsNullOrWhiteSpace(rule.MatchMode) ? ContractConstants.MatchModes.Normalized : rule.MatchMode,
                FontFile = relPath,
                Scale = Math.Clamp(rule.Scale > 0.05f ? rule.Scale : 1.0f, 0.25f, 3.0f),
                LineHeightScale = Math.Clamp(rule.LineHeightScale > 0.1f ? rule.LineHeightScale : 1.0f, 0.35f, 2.5f),
                ReverseFallback = rule.ReverseFallback,
                CloneMaterialProperties = rule.CloneMaterialProperties,
                Enabled = true
            });
        }

        return new RuntimeConfig
        {
            SchemaVersion = ContractConstants.SchemaVersion,
            Mode = ContractConstants.Modes.Patch,
            GameInfo = new GameInfoConfig
            {
                Name = gameInfo.DisplayName,
                UnityVersion = gameInfo.UnityVersion.Raw,
                Backend = preview.BackendFolder,
                Arch = preview.ArchitectureFolder,
                TextEngine = MapTextEngine(gameInfo.TextEngine.Kind)
            },
            Logging = new LoggingConfig
            {
                Enabled = options.EnableLogging,
                Level = string.IsNullOrWhiteSpace(options.LogLevel) ? ContractConstants.LogLevels.Info : options.LogLevel
            },
            GlobalOptions = new GlobalOptionsConfig
            {
                ReverseFallback = true,
                CloneMaterialProperties = true,
                EnableTmp = options.EnableTmp,
                EnableTextCore = options.EnableTextCore,
                EnableLegacyUi = options.EnableLegacyUi,
                TmpSamplingSize = 90,
                TmpPadding = 9,
                TmpAtlasWidth = 1024,
                TmpAtlasHeight = 1024
            },
            DefaultFont = (!preview.HasDefaultFont && preview.ActiveMappingsCount == 0 && preservedDefaultFont is not null)
                ? preservedDefaultFont
                : new DefaultFontConfig
                {
                    Enabled = preview.HasDefaultFont,
                    FontFile = defaultRelPath,
                    Scale = Math.Clamp(profile.DefaultFont.Scale > 0.05f ? profile.DefaultFont.Scale : 1.0f, 0.25f, 3.0f),
                    LineHeightScale = Math.Clamp(profile.DefaultFont.LineHeightScale > 0.1f ? profile.DefaultFont.LineHeightScale : 1.0f, 0.35f, 2.5f)
                },
            FontMappings = (!preview.HasDefaultFont && preview.ActiveMappingsCount == 0 && preservedFontMappings is not null)
                ? preservedFontMappings
                : mappings,
            TextureMappings = (preview.PlannedTextureDeploys ?? [])
                .Select(t => new TextureMappingEntry
                {
                    TextureName = t.TargetTextureName,
                    OrigWidth = t.OrigWidth,
                    OrigHeight = t.OrigHeight,
                    ImageFile = t.ConfigRelativePath,
                    Enabled = true
                })
                .ToList()
        };
    }

    private static bool TryReadPreservedDeployedFonts(
        UnityGameInfo gameInfo,
        out DefaultFontConfig? preservedDefault,
        out List<FontMappingEntry> preservedMappings,
        out HashSet<string> preservedFontFileNames)
    {
        preservedDefault = null;
        preservedMappings = [];
        var keptFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        preservedFontFileNames = keptFiles;

        string existingConfigPath = Path.Combine(
            gameInfo.GameDirectory,
            ContractConstants.GameSubdirName,
            ContractConstants.ConfigFileName);
        if (!File.Exists(existingConfigPath))
        {
            return false;
        }

        RuntimeConfig existingConfig;
        try
        {
            existingConfig = ContractSerializer.ReadConfig(existingConfigPath);
        }
        catch
        {
            return false;
        }

        string gameDirFull = Path.GetFullPath(gameInfo.GameDirectory);
        string afuFontsDir = Path.GetFullPath(Path.Combine(gameDirFull, ContractConstants.GameSubdirName, ContractConstants.FontsSubdirName));

        string? TryResolveExistingFontFile(string? relOrFullPath)
        {
            if (string.IsNullOrWhiteSpace(relOrFullPath))
            {
                return null;
            }

            try
            {
                string candidate = Path.IsPathRooted(relOrFullPath)
                    ? Path.GetFullPath(relOrFullPath)
                    : Path.GetFullPath(Path.Combine(gameDirFull, relOrFullPath.Replace('/', Path.DirectorySeparatorChar)));
                return File.Exists(candidate) ? candidate : null;
            }
            catch
            {
                return null;
            }
        }

        void TrackFontFile(string resolvedPath)
        {
            string? dir = Path.GetDirectoryName(resolvedPath);
            if (dir is not null && string.Equals(Path.GetFullPath(dir), afuFontsDir, StringComparison.OrdinalIgnoreCase))
            {
                keptFiles.Add(Path.GetFileName(resolvedPath));
            }
        }

        if (existingConfig.DefaultFont is { Enabled: true } prevDefault)
        {
            string? resolved = TryResolveExistingFontFile(prevDefault.FontFile);
            if (resolved is not null)
            {
                preservedDefault = new DefaultFontConfig
                {
                    Enabled = true,
                    FontFile = prevDefault.FontFile,
                    Scale = prevDefault.Scale,
                    LineHeightScale = prevDefault.LineHeightScale
                };
                TrackFontFile(resolved);
            }
        }

        if (existingConfig.FontMappings is { Count: > 0 })
        {
            foreach (FontMappingEntry entry in existingConfig.FontMappings)
            {
                if (!entry.Enabled)
                {
                    continue;
                }

                string? resolved = TryResolveExistingFontFile(entry.FontFile);
                if (resolved is not null)
                {
                    preservedMappings.Add(new FontMappingEntry
                    {
                        OriginalName = entry.OriginalName,
                        MatchMode = entry.MatchMode,
                        FontFile = entry.FontFile,
                        Scale = entry.Scale,
                        LineHeightScale = entry.LineHeightScale,
                        ReverseFallback = entry.ReverseFallback,
                        CloneMaterialProperties = entry.CloneMaterialProperties,
                        Enabled = true
                    });
                    TrackFontFile(resolved);
                }
            }
        }

        return preservedDefault is not null || preservedMappings.Count > 0;
    }

    private static string[] GetCandidateOrder(string? preferredProxyStrategy)
    {
        return preferredProxyStrategy?.Trim().ToLowerInvariant() switch
        {
            "version.dll" => ["version.dll", "winhttp.dll"],
            "winhttp.dll" => ["winhttp.dll", "version.dll"],
            _ => ["winhttp.dll", "version.dll"]
        };
    }

    private static List<string> CollectPreservedThirdPartyDlls(UnityGameInfo gameInfo)
    {
        var preserved = new HashSet<string>(gameInfo.PatchStatus.ThirdPartyProxyDlls, StringComparer.OrdinalIgnoreCase);

        foreach (string proxyName in ManagedProxyNames)
        {
            string fullPath = Path.Combine(gameInfo.GameDirectory, proxyName);
            if (File.Exists(fullPath) && !UnityGameDetector.IsAnyFontUnityProxyDll(fullPath))
            {
                preserved.Add(proxyName);
            }
        }

        foreach (string knownThirdParty in KnownThirdPartyProxyNames)
        {
            string fullPath = Path.Combine(gameInfo.GameDirectory, knownThirdParty);
            if (File.Exists(fullPath))
            {
                preserved.Add(knownThirdParty);
            }
        }

        return preserved.OrderBy(static s => s, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string MapTextEngine(TextEngineKind kind) => kind switch
    {
        TextEngineKind.TextMeshPro => "tmp",
        TextEngineKind.TextCoreUiToolkit => "textcore",
        TextEngineKind.LegacyUi => "legacy",
        TextEngineKind.Hybrid => "hybrid",
        _ => "auto"
    };

    private static PatchDeploymentPreview BlockedPreview(
        string reason,
        string archFolder,
        string backendFolder,
        string coreDllName,
        IReadOnlyList<string> preservedThirdParty,
        string selectedProxy = "")
        => new(
            CanDeploy: false,
            BlockingReason: reason,
            SelectedProxyDllName: selectedProxy,
            SelectedCoreDllName: coreDllName,
            ArchitectureFolder: archFolder,
            BackendFolder: backendFolder,
            ActiveMappingsCount: 0,
            HasDefaultFont: false,
            IsUpdatingExistingPatch: false,
            PlannedFontCopies: [],
            MissingSourceFonts: [],
            StaleProxyDllsToRemove: [],
            PreservedThirdPartyDlls: preservedThirdParty);

    private static void ClearReadOnlyAndDeleteFile(string path)
    {
        if (!File.Exists(path))
        {
            return;
        }

        FileAttributes attrs = File.GetAttributes(path);
        if ((attrs & FileAttributes.ReadOnly) != 0)
        {
            File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
        }

        File.Delete(path);
    }

    private static void CopyFileClearingReadOnly(string sourcePath, string destinationPath)
    {
        if (File.Exists(destinationPath))
        {
            FileAttributes attrs = File.GetAttributes(destinationPath);
            if ((attrs & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(destinationPath, attrs & ~FileAttributes.ReadOnly);
            }
        }

        File.Copy(sourcePath, destinationPath, overwrite: true);
    }

    private static void WriteFileClearingReadOnly(string destinationPath, byte[] bytes)
    {
        if (File.Exists(destinationPath))
        {
            FileAttributes attrs = File.GetAttributes(destinationPath);
            if ((attrs & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(destinationPath, attrs & ~FileAttributes.ReadOnly);
            }
        }

        string tmp = destinationPath + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, destinationPath, overwrite: true);
    }
}
