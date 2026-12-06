using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AnyFontUnity.Core.Contracts;

namespace AnyFontUnity.Core.Detection;

/// <summary>
/// Authoritative Unity game detector inspecting executable identity, CPU architecture,
/// engine version/year, scripting backend, text rendering modules, asset layout, and proxy conflicts.
/// </summary>
public static class UnityGameDetector
{
    private const uint Il2CppMetadataMagic = 0xFAB11BAF;
    private const int MaxProxyInspectSizeBytes = 4 * 1024 * 1024;
    private const int MetadataScanChunkBytes = 1024 * 1024;

    private static readonly string[] CandidateProxyDllNames =
    [
        "winhttp.dll",
        "version.dll",
        "winmm.dll",
        "dxgi.dll",
        "d3d11.dll",
        "dinput8.dll"
    ];

    private static readonly string[] AuxiliaryExePatterns =
    [
        "UnityCrashHandler",
        "CrashReport",
        "Settings GSE",
        "GSE -",
        "__Start game",
        "unins0"
    ];

    private static readonly string[] TrackedTextAssemblies =
    [
        "Unity.TextMeshPro.dll",
        "UnityEngine.TextCoreTextEngineModule.dll",
        "UnityEngine.TextCoreFontEngineModule.dll",
        "UnityEngine.TextCoreModule.dll",
        "UnityEngine.UIElementsModule.dll",
        "UnityEngine.UI.dll",
        "UnityEngine.TextRenderingModule.dll",
        "Unity.Localization.dll"
    ];

    /// <summary>
    /// Detects Unity game metadata from an <c>.exe</c>, a <c>.lnk</c> shortcut, or a game directory.
    /// </summary>
    public static GameDetectionResult Detect(string inputPath)
    {
        var warnings = new List<string>();
        string normalizedInput = inputPath?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(normalizedInput))
        {
            return Failure(DetectionErrorCode.PathNotFound, "Input path is empty.", normalizedInput, null, null, warnings);
        }

        string resolvedPath;
        try
        {
            resolvedPath = Path.GetFullPath(normalizedInput);
        }
        catch (Exception ex)
        {
            return Failure(DetectionErrorCode.IoError, $"Invalid path: {ex.Message}", normalizedInput, null, null, warnings);
        }

        if (!File.Exists(resolvedPath) && !Directory.Exists(resolvedPath))
        {
            return Failure(DetectionErrorCode.PathNotFound, $"Path does not exist: {resolvedPath}", normalizedInput, resolvedPath, null, warnings);
        }

        if (File.Exists(resolvedPath) && resolvedPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            string? shortcutTarget = ShortcutResolver.TryResolveShortcut(resolvedPath, out string? shortcutError);
            if (string.IsNullOrWhiteSpace(shortcutTarget))
            {
                return Failure(
                    DetectionErrorCode.ShortcutResolutionFailed,
                    $"Failed to resolve shortcut '.lnk': {shortcutError ?? "unknown error"}",
                    normalizedInput,
                    resolvedPath,
                    null,
                    warnings);
            }

            resolvedPath = shortcutTarget;
            if (!File.Exists(resolvedPath) && !Directory.Exists(resolvedPath))
            {
                return Failure(
                    DetectionErrorCode.PathNotFound,
                    $"Shortcut target does not exist: {resolvedPath}",
                    normalizedInput,
                    resolvedPath,
                    null,
                    warnings);
            }
        }

        string? exePath;
        string? dataDir;
        string? gameDir;

        if (Directory.Exists(resolvedPath))
        {
            List<(string ExePath, string DataDir)> candidates = FindUnityPairsInDirectory(resolvedPath);
            if (candidates.Count == 0)
            {
                return Failure(
                    DetectionErrorCode.NotUnityGame,
                    $"No valid Unity '<Game>_Data' and matching '.exe' pair found in directory: {resolvedPath}",
                    normalizedInput,
                    resolvedPath,
                    null,
                    warnings);
            }

            if (candidates.Count > 1)
            {
                warnings.Add($"Multiple Unity executables detected in directory ({candidates.Count}); selected '{Path.GetFileName(candidates[0].ExePath)}'.");
            }

            (exePath, dataDir) = candidates[0];
            gameDir = Path.GetDirectoryName(exePath) ?? resolvedPath;
        }
        else
        {
            if (!resolvedPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return Failure(
                    DetectionErrorCode.NotExecutableOrDirectory,
                    $"Expected a '.exe', '.lnk', or game directory, got: {resolvedPath}",
                    normalizedInput,
                    resolvedPath,
                    null,
                    warnings);
            }

            exePath = resolvedPath;
            gameDir = Path.GetDirectoryName(exePath) ?? string.Empty;
            string exeBaseName = Path.GetFileNameWithoutExtension(exePath);
            string expectedDataDir = Path.Combine(gameDir, $"{exeBaseName}_Data");

            if (!Directory.Exists(expectedDataDir))
            {
                List<(string ExePath, string DataDir)> dirCandidates = FindUnityPairsInDirectory(gameDir);
                string? suggestedExe = dirCandidates.Count > 0 ? dirCandidates[0].ExePath : null;
                if (suggestedExe is not null || IsAuxiliaryExeName(exeBaseName))
                {
                    string reason = suggestedExe is not null
                        ? $"'{Path.GetFileName(exePath)}' is not the main Unity game executable (missing '{exeBaseName}_Data'). Suggested main executable: '{Path.GetFileName(suggestedExe)}'."
                        : $"'{Path.GetFileName(exePath)}' looks like an auxiliary/crash-handler executable and has no '{exeBaseName}_Data' folder.";
                    return Failure(
                        DetectionErrorCode.UnsupportedAuxiliaryExecutable,
                        reason,
                        normalizedInput,
                        resolvedPath,
                        suggestedExe,
                        warnings);
                }

                return Failure(
                    DetectionErrorCode.NotUnityGame,
                    $"Missing Unity data folder '{exeBaseName}_Data' next to executable.",
                    normalizedInput,
                    resolvedPath,
                    null,
                    warnings);
            }

            if (IsAuxiliaryExeName(exeBaseName))
            {
                return Failure(
                    DetectionErrorCode.UnsupportedAuxiliaryExecutable,
                    $"'{Path.GetFileName(exePath)}' matches an auxiliary executable pattern.",
                    normalizedInput,
                    resolvedPath,
                    null,
                    warnings);
            }

            dataDir = expectedDataDir;
        }

        if (!HasUnityStructuralMarkers(gameDir, dataDir))
        {
            return Failure(
                DetectionErrorCode.NotUnityGame,
                $"Directory '{dataDir}' lacks core Unity structural markers (UnityPlayer.dll / Managed / il2cpp_data / asset files).",
                normalizedInput,
                exePath,
                null,
                warnings);
        }

        try
        {
            var (companyName, appDisplayName) = ReadAppInfo(dataDir);
            string executableName = Path.GetFileName(exePath);
            string displayName = !string.IsNullOrWhiteSpace(appDisplayName)
                ? appDisplayName
                : Path.GetFileNameWithoutExtension(exePath);

            GameArchitecture architecture = DetectArchitecture(exePath, gameDir, warnings);
            UnityVersionInfo versionInfo = UnityVersionReader.DetectVersion(gameDir, dataDir, exePath);
            ScriptingBackendInfo backend = DetectBackend(gameDir, dataDir, warnings);
            TextEngineInfo textEngine = DetectTextEngine(dataDir, backend, warnings);
            AssetLayoutInfo assetLayout = DetectAssetLayout(dataDir);
            PatchStatusInfo patchStatus = InspectPatchStatus(gameDir, warnings);
            DetectAntiCheatMarkers(gameDir, warnings);

            string gameId = ComputeGameId(exePath);
            var gameInfo = new UnityGameInfo(
                GameId: gameId,
                DisplayName: displayName,
                CompanyName: companyName,
                GameDirectory: gameDir,
                ExecutablePath: exePath,
                ExecutableName: executableName,
                DataDirectory: dataDir,
                Architecture: architecture,
                UnityVersion: versionInfo,
                Backend: backend,
                TextEngine: textEngine,
                AssetLayout: assetLayout,
                PatchStatus: patchStatus);

            return new GameDetectionResult(
                IsSuccess: true,
                ErrorCode: DetectionErrorCode.None,
                ErrorMessage: null,
                InputPath: normalizedInput,
                ResolvedPath: exePath,
                SuggestedExecutablePath: null,
                Warnings: warnings,
                GameInfo: gameInfo);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failure(DetectionErrorCode.IoError, $"I/O error during detection: {ex.Message}", normalizedInput, exePath, null, warnings);
        }
    }

    private static GameDetectionResult Failure(
        DetectionErrorCode code,
        string message,
        string inputPath,
        string? resolvedPath,
        string? suggestedExePath,
        IReadOnlyList<string> warnings) =>
        new(
            IsSuccess: false,
            ErrorCode: code,
            ErrorMessage: message,
            InputPath: inputPath,
            ResolvedPath: resolvedPath,
            SuggestedExecutablePath: suggestedExePath,
            Warnings: warnings,
            GameInfo: null);

    private static List<(string ExePath, string DataDir)> FindUnityPairsInDirectory(string rootDir)
    {
        List<(string ExePath, string DataDir)> direct = FindUnityPairsDirect(rootDir);
        if (direct.Count > 0)
        {
            return direct;
        }

        // Handle wrapper folders (e.g. "GamePack\\ActualGame\\Game.exe") up to 2 levels deep.
        const int maxNestedDepth = 2;
        var currentLevelDirs = new List<string> { rootDir };
        for (int depth = 1; depth <= maxNestedDepth; depth++)
        {
            var nextLevelDirs = new List<string>();
            var foundAtDepth = new List<(string ExePath, string DataDir)>();

            foreach (string parentDir in currentLevelDirs)
            {
                IEnumerable<string> subdirs;
                try
                {
                    subdirs = Directory.EnumerateDirectories(parentDir, "*", SearchOption.TopDirectoryOnly);
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                {
                    continue;
                }

                foreach (string subdir in subdirs)
                {
                    if (ShouldSkipNestedDirectory(Path.GetFileName(subdir)))
                    {
                        continue;
                    }

                    nextLevelDirs.Add(subdir);
                    foundAtDepth.AddRange(FindUnityPairsDirect(subdir));
                }
            }

            if (foundAtDepth.Count > 0)
            {
                foundAtDepth.Sort((a, b) => string.Compare(a.ExePath, b.ExePath, StringComparison.OrdinalIgnoreCase));
                return foundAtDepth;
            }

            if (nextLevelDirs.Count == 0)
            {
                break;
            }

            currentLevelDirs = nextLevelDirs;
        }

        return [];
    }

    private static List<(string ExePath, string DataDir)> FindUnityPairsDirect(string gameDir)
    {
        var results = new List<(string ExePath, string DataDir)>();
        IEnumerable<string> dataDirs;
        try
        {
            dataDirs = Directory.EnumerateDirectories(gameDir, "*_Data", SearchOption.TopDirectoryOnly);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return results;
        }

        foreach (string dataDir in dataDirs)
        {
            string folderName = Path.GetFileName(dataDir);
            if (folderName.Length <= "_Data".Length)
            {
                continue;
            }

            string baseName = folderName[..^"_Data".Length];
            if (IsAuxiliaryExeName(baseName))
            {
                continue;
            }

            string candidateExe = Path.Combine(gameDir, $"{baseName}.exe");
            if (File.Exists(candidateExe) && HasUnityStructuralMarkers(gameDir, dataDir))
            {
                results.Add((candidateExe, dataDir));
            }
        }

        results.Sort((a, b) => string.Compare(a.ExePath, b.ExePath, StringComparison.OrdinalIgnoreCase));
        return results;
    }

    private static bool ShouldSkipNestedDirectory(string folderName)
    {
        return string.IsNullOrWhiteSpace(folderName)
               || folderName.StartsWith(".", StringComparison.Ordinal)
               || folderName.EndsWith("_Data", StringComparison.OrdinalIgnoreCase)
               || folderName.EndsWith("_BurstDebugInformation_DoNotShip", StringComparison.OrdinalIgnoreCase)
               || folderName.StartsWith("Mono", StringComparison.OrdinalIgnoreCase)
               || folderName.StartsWith("LinkNeverDie", StringComparison.OrdinalIgnoreCase)
               || string.Equals(folderName, "Saves", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsAuxiliaryExeName(string baseName)
    {
        foreach (string pattern in AuxiliaryExePatterns)
        {
            if (baseName.Contains(pattern, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasUnityStructuralMarkers(string gameDir, string dataDir)
    {
        return File.Exists(Path.Combine(gameDir, "UnityPlayer.dll"))
               || File.Exists(Path.Combine(gameDir, "GameAssembly.dll"))
               || File.Exists(Path.Combine(dataDir, "globalgamemanagers"))
               || File.Exists(Path.Combine(dataDir, "mainData"))
               || File.Exists(Path.Combine(dataDir, "data.unity3d"))
               || Directory.Exists(Path.Combine(dataDir, "Managed"))
               || Directory.Exists(Path.Combine(dataDir, "il2cpp_data"))
               || File.Exists(Path.Combine(dataDir, "Resources", "unity_builtin_extra"));
    }

    private static (string? CompanyName, string? DisplayName) ReadAppInfo(string dataDir)
    {
        string appInfoPath = Path.Combine(dataDir, "app.info");
        if (!File.Exists(appInfoPath))
        {
            return (null, null);
        }

        try
        {
            string[] lines = File.ReadAllLines(appInfoPath, Encoding.UTF8);
            string? company = lines.Length >= 1 && !string.IsNullOrWhiteSpace(lines[0]) ? lines[0].Trim() : null;
            string? product = lines.Length >= 2 && !string.IsNullOrWhiteSpace(lines[1]) ? lines[1].Trim() : null;
            return (company, product);
        }
        catch
        {
            return (null, null);
        }
    }

    private static GameArchitecture DetectArchitecture(string exePath, string gameDir, List<string> warnings)
    {
        GameArchitecture exeArch = PeArchitectureReader.ReadArchitecture(exePath);
        if (exeArch == GameArchitecture.Arm64)
        {
            warnings.Add("Executable targets ARM64; AnyFontUnity native hook DLLs currently support x64 and x86.");
        }

        string unityPlayerPath = Path.Combine(gameDir, "UnityPlayer.dll");
        if (File.Exists(unityPlayerPath))
        {
            GameArchitecture playerArch = PeArchitectureReader.ReadArchitecture(unityPlayerPath);
            if (playerArch != GameArchitecture.Unknown && exeArch != GameArchitecture.Unknown && playerArch != exeArch)
            {
                warnings.Add($"Architecture mismatch: executable is {exeArch} while UnityPlayer.dll is {playerArch}.");
            }

            if (exeArch == GameArchitecture.Unknown)
            {
                exeArch = playerArch;
            }
        }

        string gameAssemblyPath = Path.Combine(gameDir, "GameAssembly.dll");
        if (File.Exists(gameAssemblyPath))
        {
            GameArchitecture gaArch = PeArchitectureReader.ReadArchitecture(gameAssemblyPath);
            if (gaArch != GameArchitecture.Unknown && exeArch != GameArchitecture.Unknown && gaArch != exeArch)
            {
                warnings.Add($"Architecture mismatch: executable is {exeArch} while GameAssembly.dll is {gaArch}.");
            }
        }

        return exeArch;
    }

    private static ScriptingBackendInfo DetectBackend(string gameDir, string dataDir, List<string> warnings)
    {
        string gameAssemblyPath = Path.Combine(gameDir, "GameAssembly.dll");
        string metadataPath = Path.Combine(dataDir, "il2cpp_data", "Metadata", "global-metadata.dat");
        bool hasGameAssembly = File.Exists(gameAssemblyPath);
        bool hasMetadata = File.Exists(metadataPath);

        if (hasGameAssembly || hasMetadata)
        {
            int? metadataVersion = null;
            bool isEncrypted = false;

            if (hasMetadata)
            {
                ReadIl2CppMetadataHeader(metadataPath, out metadataVersion, out isEncrypted);
                if (isEncrypted)
                {
                    warnings.Add("global-metadata.dat magic/version is non-standard (possibly encrypted); Runtime Inspect probe (M4.3) recommended.");
                }
            }

            string variantLabel = metadataVersion.HasValue
                ? $"IL2CPP (Metadata v{metadataVersion.Value})"
                : isEncrypted
                    ? "IL2CPP (Encrypted/Custom Metadata)"
                    : "IL2CPP";

            return new ScriptingBackendInfo(
                Kind: ScriptingBackendKind.Il2Cpp,
                VariantLabel: variantLabel,
                Il2CppMetadataVersion: metadataVersion,
                IsIl2CppMetadataEncrypted: isEncrypted,
                MonoRuntimeDll: null,
                RuntimePath: hasGameAssembly ? gameAssemblyPath : metadataPath);
        }

        (string RelPath, string DllName, string VariantLabel)[] monoCandidates =
        [
            (Path.Combine(gameDir, "MonoBleedingEdge", "EmbedRuntime", "mono-2.0-bdwgc.dll"), "mono-2.0-bdwgc.dll", "MonoBleedingEdge (mono-2.0-bdwgc)"),
            (Path.Combine(gameDir, "MonoBleedingEdge", "EmbedRuntime", "mono-2.0-sgen.dll"), "mono-2.0-sgen.dll", "MonoBleedingEdge (mono-2.0-sgen)"),
            (Path.Combine(dataDir, "MonoBleedingEdge", "EmbedRuntime", "mono-2.0-bdwgc.dll"), "mono-2.0-bdwgc.dll", "MonoBleedingEdge (mono-2.0-bdwgc)"),
            (Path.Combine(dataDir, "MonoBleedingEdge", "EmbedRuntime", "mono-2.0-sgen.dll"), "mono-2.0-sgen.dll", "MonoBleedingEdge (mono-2.0-sgen)"),
            (Path.Combine(gameDir, "Mono", "EmbedRuntime", "mono.dll"), "mono.dll", "Mono Legacy (mono.dll)"),
            (Path.Combine(dataDir, "Mono", "EmbedRuntime", "mono.dll"), "mono.dll", "Mono Legacy (mono.dll)"),
            (Path.Combine(dataDir, "Mono", "mono.dll"), "mono.dll", "Mono Legacy (mono.dll)")
        ];

        foreach (var (fullPath, dllName, variantLabel) in monoCandidates)
        {
            if (File.Exists(fullPath))
            {
                return new ScriptingBackendInfo(
                    Kind: ScriptingBackendKind.Mono,
                    VariantLabel: variantLabel,
                    Il2CppMetadataVersion: null,
                    IsIl2CppMetadataEncrypted: false,
                    MonoRuntimeDll: dllName,
                    RuntimePath: fullPath);
            }
        }

        string managedDir = Path.Combine(dataDir, "Managed");
        if (Directory.Exists(managedDir) && Directory.EnumerateFiles(managedDir, "*.dll", SearchOption.TopDirectoryOnly).Any())
        {
            warnings.Add("Managed assemblies found without an explicit Mono runtime DLL path; classified as Mono.");
            return new ScriptingBackendInfo(
                Kind: ScriptingBackendKind.Mono,
                VariantLabel: "Mono (Managed folder)",
                Il2CppMetadataVersion: null,
                IsIl2CppMetadataEncrypted: false,
                MonoRuntimeDll: null,
                RuntimePath: managedDir);
        }

        warnings.Add("Unable to identify IL2CPP or Mono runtime markers.");
        return new ScriptingBackendInfo(
            Kind: ScriptingBackendKind.Unknown,
            VariantLabel: "Unknown",
            Il2CppMetadataVersion: null,
            IsIl2CppMetadataEncrypted: false,
            MonoRuntimeDll: null,
            RuntimePath: null);
    }

    private static void ReadIl2CppMetadataHeader(string metadataPath, out int? version, out bool isEncrypted)
    {
        version = null;
        isEncrypted = false;
        try
        {
            using var stream = new FileStream(metadataPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> header = stackalloc byte[8];
            if (stream.Read(header) < 8)
            {
                isEncrypted = true;
                return;
            }

            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(header[..4]);
            int rawVer = BinaryPrimitives.ReadInt32LittleEndian(header.Slice(4, 4));
            if (magic == Il2CppMetadataMagic && rawVer is >= 15 and <= 100)
            {
                version = rawVer;
            }
            else
            {
                isEncrypted = true;
            }
        }
        catch
        {
            isEncrypted = true;
        }
    }

    private static TextEngineInfo DetectTextEngine(string dataDir, ScriptingBackendInfo backend, List<string> warnings)
    {
        var allAssemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string scriptingAssembliesPath = Path.Combine(dataDir, "ScriptingAssemblies.json");
        if (File.Exists(scriptingAssembliesPath))
        {
            ReadScriptingAssembliesJson(scriptingAssembliesPath, allAssemblies, warnings);
        }

        string managedDir = Path.Combine(dataDir, "Managed");
        if (Directory.Exists(managedDir))
        {
            foreach (string dllPath in Directory.EnumerateFiles(managedDir, "*.dll", SearchOption.TopDirectoryOnly))
            {
                allAssemblies.Add(Path.GetFileName(dllPath));
            }
        }

        if (allAssemblies.Count == 0 && backend.Kind == ScriptingBackendKind.Il2Cpp && !backend.IsIl2CppMetadataEncrypted)
        {
            string metadataPath = Path.Combine(dataDir, "il2cpp_data", "Metadata", "global-metadata.dat");
            if (File.Exists(metadataPath))
            {
                ScanMetadataForAssemblyNames(metadataPath, allAssemblies);
            }
        }

        bool hasTmp = allAssemblies.Contains("Unity.TextMeshPro.dll")
                      || allAssemblies.Any(a => a.StartsWith("TextMeshPro", StringComparison.OrdinalIgnoreCase));
        bool hasTextCore = allAssemblies.Contains("UnityEngine.TextCoreTextEngineModule.dll");
        bool hasUiToolkit = allAssemblies.Contains("UnityEngine.UIElementsModule.dll");
        bool hasLegacyUi = allAssemblies.Contains("UnityEngine.UI.dll")
                           || allAssemblies.Contains("UnityEngine.TextRenderingModule.dll");
        bool hasLocalization = allAssemblies.Contains("Unity.Localization.dll");

        var thirdPartyMarkers = ScanThirdPartyUiMarkers(dataDir, backend, allAssemblies);
        bool hasNgui = thirdPartyMarkers.HasNgui;
        bool hasTk2d = thirdPartyMarkers.HasTk2d;

        string[] unsupportedPlugins =
        [
            "SuperTextMesh",
            "FairyGUI",
            "Noesis"
        ];
        List<string> foundCustomPlugins = unsupportedPlugins
            .Where(plugin => allAssemblies.Any(a => a.Contains(plugin, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (hasTk2d)
        {
            foundCustomPlugins.Add("2D Toolkit (tk2dFontData)");
        }

        if (foundCustomPlugins.Count > 0)
        {
            warnings.Add(
                $"Detected custom third-party UI/text plugin(s): {string.Join(", ", foundCustomPlugins)}. " +
                "Text rendered exclusively outside Unity TMP / NGUI / UI.Text / TextCore may not be intercepted.");
        }

        var components = new List<string>();
        if (hasTmp)
        {
            components.Add("TextMeshPro");
        }

        if (hasNgui)
        {
            components.Add("NGUI");
        }

        if (hasTextCore)
        {
            components.Add(hasUiToolkit ? "TextCore/UI Toolkit" : "TextCore");
        }

        if (hasLegacyUi)
        {
            components.Add("Legacy UI");
        }

        TextEngineKind kind;
        string summaryLabel;
        if (components.Count >= 2)
        {
            kind = TextEngineKind.Hybrid;
            summaryLabel = $"Hybrid ({string.Join(" + ", components)})";
        }
        else if (hasTmp)
        {
            kind = TextEngineKind.TextMeshPro;
            summaryLabel = "TextMeshPro";
        }
        else if (hasTextCore)
        {
            kind = TextEngineKind.TextCoreUiToolkit;
            summaryLabel = hasUiToolkit ? "TextCore / UI Toolkit" : "TextCore";
        }
        else if (hasLegacyUi)
        {
            kind = TextEngineKind.LegacyUi;
            summaryLabel = "Legacy UI";
        }
        else
        {
            kind = TextEngineKind.Unknown;
            summaryLabel = "Unknown";
        }

        List<string> detectedTracked = TrackedTextAssemblies
            .Where(allAssemblies.Contains)
            .ToList();

        return new TextEngineInfo(
            Kind: kind,
            SummaryLabel: summaryLabel,
            HasTextMeshPro: hasTmp,
            HasTextCore: hasTextCore,
            HasUiToolkit: hasUiToolkit,
            HasLegacyUi: hasLegacyUi,
            HasUnityLocalization: hasLocalization,
            DetectedAssemblies: detectedTracked,
            HasNgui: hasNgui);
    }

    private static (bool HasNgui, bool HasTk2d) ScanThirdPartyUiMarkers(
        string dataDir,
        ScriptingBackendInfo backend,
        HashSet<string> allAssemblies)
    {
        bool hasNgui = allAssemblies.Any(a => a.Contains("NGUI", StringComparison.OrdinalIgnoreCase));
        bool hasTk2d = allAssemblies.Any(a => a.Contains("tk2d", StringComparison.OrdinalIgnoreCase));

        string? probePath = null;
        if (backend.Kind == ScriptingBackendKind.Mono)
        {
            string asmCSharp = Path.Combine(dataDir, "Managed", "Assembly-CSharp.dll");
            if (File.Exists(asmCSharp))
            {
                probePath = asmCSharp;
            }
        }
        else if (backend.Kind == ScriptingBackendKind.Il2Cpp && !backend.IsIl2CppMetadataEncrypted)
        {
            string metadataPath = Path.Combine(dataDir, "il2cpp_data", "Metadata", "global-metadata.dat");
            if (File.Exists(metadataPath))
            {
                probePath = metadataPath;
            }
        }

        if (probePath is null)
        {
            return (hasNgui, hasTk2d);
        }

        try
        {
            byte[] nguiMarker1 = Encoding.ASCII.GetBytes("UILabel");
            byte[] nguiMarker2 = Encoding.ASCII.GetBytes("UIFont");
            byte[] nguiMarker3 = Encoding.ASCII.GetBytes("NGUIFont");
            byte[] tk2dMarker = Encoding.ASCII.GetBytes("tk2dFontData");
            bool seenLabel = false;
            bool seenFont = false;

            using var stream = new FileStream(probePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            byte[] buffer = new byte[MetadataScanChunkBytes];
            const int overlap = 64;
            int carry = 0;

            while (!hasNgui || !hasTk2d)
            {
                int read = stream.Read(buffer, carry, buffer.Length - carry);
                if (read <= 0)
                {
                    break;
                }

                ReadOnlySpan<byte> window = buffer.AsSpan(0, carry + read);
                if (!hasNgui)
                {
                    if (!seenLabel && window.IndexOf(nguiMarker1) >= 0) seenLabel = true;
                    if (!seenFont && (window.IndexOf(nguiMarker2) >= 0 || window.IndexOf(nguiMarker3) >= 0)) seenFont = true;
                    hasNgui = seenLabel && seenFont;
                }

                if (!hasTk2d && window.IndexOf(tk2dMarker) >= 0)
                {
                    hasTk2d = true;
                }

                if (carry + read >= overlap)
                {
                    Buffer.BlockCopy(buffer, carry + read - overlap, buffer, 0, overlap);
                    carry = overlap;
                }
                else
                {
                    carry = 0;
                }
            }
        }
        catch
        {
            // Marker scan is strictly best-effort.
        }

        return (hasNgui, hasTk2d);
    }

    private static void DetectAntiCheatMarkers(string gameDir, List<string> warnings)
    {
        bool hasEac = Directory.Exists(Path.Combine(gameDir, "EasyAntiCheat"))
                      || File.Exists(Path.Combine(gameDir, "EasyAntiCheat_EOS.exe"))
                      || File.Exists(Path.Combine(gameDir, "EasyAntiCheat_x64.dll"))
                      || File.Exists(Path.Combine(gameDir, "EasyAntiCheat_x86.dll"));
        bool hasBattlEye = Directory.Exists(Path.Combine(gameDir, "BattlEye"))
                           || File.Exists(Path.Combine(gameDir, "BEService.exe"))
                           || File.Exists(Path.Combine(gameDir, "BEService_x64.exe"));

        if (hasEac || hasBattlEye)
        {
            var antiCheats = new List<string>(2);
            if (hasEac)
            {
                antiCheats.Add("EasyAntiCheat");
            }
            if (hasBattlEye)
            {
                antiCheats.Add("BattlEye");
            }

            warnings.Add(
                $"Detected anti-cheat ({string.Join(" + ", antiCheats)}): kernel/driver protection may block user-mode proxy DLL font patching.");
        }
    }

    private static void ReadScriptingAssembliesJson(string jsonPath, HashSet<string> target, List<string> warnings)
    {
        try
        {
            using var stream = new FileStream(jsonPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using JsonDocument doc = JsonDocument.Parse(stream);
            if (doc.RootElement.TryGetProperty("names", out JsonElement namesElement) &&
                namesElement.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in namesElement.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        string? name = item.GetString();
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            target.Add(name.Trim());
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            warnings.Add($"Failed to parse ScriptingAssemblies.json: {ex.Message}");
        }
    }

    private static void ScanMetadataForAssemblyNames(string metadataPath, HashSet<string> target)
    {
        try
        {
            (string Name, byte[] Pattern)[] markers = TrackedTextAssemblies
                .Select(name => (name, Encoding.ASCII.GetBytes(name)))
                .ToArray();
            var remaining = new HashSet<int>(Enumerable.Range(0, markers.Length));

            using var stream = new FileStream(metadataPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            byte[] buffer = new byte[MetadataScanChunkBytes];
            const int overlap = 128;
            int carry = 0;

            while (remaining.Count > 0)
            {
                int read = stream.Read(buffer, carry, buffer.Length - carry);
                if (read <= 0)
                {
                    break;
                }

                int total = carry + read;
                ReadOnlySpan<byte> window = buffer.AsSpan(0, total);

                foreach (int idx in remaining.ToArray())
                {
                    if (window.IndexOf(markers[idx].Pattern) >= 0)
                    {
                        target.Add(markers[idx].Name);
                        remaining.Remove(idx);
                    }
                }

                if (total >= overlap)
                {
                    Buffer.BlockCopy(buffer, total - overlap, buffer, 0, overlap);
                    carry = overlap;
                }
                else
                {
                    carry = 0;
                }
            }
        }
        catch
        {
            // Metadata text-engine scan is strictly best-effort fallback.
        }
    }

    private static AssetLayoutInfo DetectAssetLayout(string dataDir)
    {
        bool hasGgm = File.Exists(Path.Combine(dataDir, "globalgamemanagers"))
                      || File.Exists(Path.Combine(dataDir, "mainData"));
        bool hasDataUnity3d = File.Exists(Path.Combine(dataDir, "data.unity3d"));
        bool hasAddressables = Directory.Exists(Path.Combine(dataDir, "StreamingAssets", "aa"));
        int looseAssets = Directory.EnumerateFiles(dataDir, "*.assets", SearchOption.TopDirectoryOnly).Count();

        AssetLayoutKind kind = (hasGgm || looseAssets > 0, hasDataUnity3d) switch
        {
            (true, true) => AssetLayoutKind.Hybrid,
            (false, true) => AssetLayoutKind.PackedUnity3D,
            (true, false) => AssetLayoutKind.LooseAssets,
            _ => AssetLayoutKind.Unknown
        };

        return new AssetLayoutInfo(
            Kind: kind,
            HasGlobalGameManagers: hasGgm,
            HasDataUnity3d: hasDataUnity3d,
            HasAddressables: hasAddressables,
            LooseAssetCount: looseAssets);
    }

    private static PatchStatusInfo InspectPatchStatus(string gameDir, List<string> warnings)
    {
        var proxyStatuses = new List<ProxyDllStatus>(CandidateProxyDllNames.Length);
        string? activeProxy = null;
        var thirdPartyProxies = new List<string>();

        foreach (string dllName in CandidateProxyDllNames)
        {
            string dllPath = Path.Combine(gameDir, dllName);
            bool exists = File.Exists(dllPath);
            bool isOurs = exists && IsAnyFontUnityProxyDll(dllPath);
            proxyStatuses.Add(new ProxyDllStatus(dllName, exists, isOurs));

            if (isOurs && activeProxy is null)
            {
                activeProxy = dllName;
            }
            else if (exists && !isOurs)
            {
                thirdPartyProxies.Add(dllName);
            }
        }

        string afuDir = Path.Combine(gameDir, ContractConstants.GameSubdirName);
        bool hasConfig = File.Exists(Path.Combine(afuDir, ContractConstants.ConfigFileName));
        bool hasInspect = File.Exists(Path.Combine(afuDir, ContractConstants.InspectFileName));
        bool hasCoreIl2Cpp = File.Exists(Path.Combine(afuDir, "afu_core_il2cpp.dll"));
        bool hasCoreMono = File.Exists(Path.Combine(afuDir, "afu_core_mono.dll"));
        bool isPatched = activeProxy is not null || hasConfig || hasCoreIl2Cpp || hasCoreMono;

        ProxyDllStatus winhttp = proxyStatuses[0];
        ProxyDllStatus version = proxyStatuses[1];
        string? recommendedProxy;

        if (!winhttp.Exists || winhttp.IsAnyFontUnityProxy)
        {
            recommendedProxy = "winhttp.dll";
        }
        else if (!version.Exists || version.IsAnyFontUnityProxy)
        {
            recommendedProxy = "version.dll";
            warnings.Add("winhttp.dll already exists and is not AnyFontUnity; recommended fallback proxy is version.dll.");
        }
        else
        {
            recommendedProxy = null;
            warnings.Add("Both winhttp.dll and version.dll are occupied by third-party DLLs.");
        }

        return new PatchStatusInfo(
            IsPatched: isPatched,
            ActiveProxyDll: activeProxy,
            HasConfigJson: hasConfig,
            HasInspectJson: hasInspect,
            HasCoreIl2CppDll: hasCoreIl2Cpp,
            HasCoreMonoDll: hasCoreMono,
            RecommendedProxyDll: recommendedProxy,
            ThirdPartyProxyDlls: thirdPartyProxies,
            ProxyStatuses: proxyStatuses);
    }

    /// <summary>
    /// Returns true if <paramref name="dllPath"/> carries AnyFontUnity's native proxy markers.
    /// </summary>
    public static bool IsAnyFontUnityProxyDll(string dllPath)
    {
        try
        {
            var info = new FileInfo(dllPath);
            if (!info.Exists || info.Length > MaxProxyInspectSizeBytes)
            {
                return false;
            }

            byte[] bytes = File.ReadAllBytes(dllPath);
            ReadOnlySpan<byte> span = bytes;
            byte[] asciiMarker = Encoding.ASCII.GetBytes("AFU_InitializeCore");
            byte[] utf16Marker = Encoding.Unicode.GetBytes("afu_core_il2cpp");
            return span.IndexOf(asciiMarker) >= 0 && span.IndexOf(utf16Marker) >= 0;
        }
        catch
        {
            return false;
        }
    }

    private static string ComputeGameId(string exePath)
    {
        string normalized = Path.GetFullPath(exePath).ToLowerInvariant();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(hash)[..12].ToLowerInvariant();
    }
}
