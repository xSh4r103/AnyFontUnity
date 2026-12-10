using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using AnyFontUnity.Core.Contracts;
using AnyFontUnity.Core.Detection;
using AnyFontUnity.Core.Extraction;
using AnyFontUnity.Core.Management;
using AnyFontUnity.Core.Probing;

namespace AnyFontUnity.Cli;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };

    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        if (args.Length == 0)
        {
            PrintUsage();
            return 1;
        }

        string command = args[0].ToLowerInvariant();
        return command switch
        {
            "detect" => RunDetect(args[1..]),
            "scan" => RunScan(args[1..]),
            "scan-textures" => RunScanTextures(args[1..]),
            "export-texture" => RunExportTexture(args[1..]),
            "merge-inspect" => RunMergeInspect(args[1..]),
            "probe" => RunProbe(args[1..]),
            "apply" => RunApply(args[1..]),
            _ => PrintUsageAndFail()
        };
    }

    private static int RunDetect(string[] args)
    {
        bool asJson = false;
        string? scanDir = null;
        var targets = new List<string>();

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (string.Equals(arg, "--json", StringComparison.OrdinalIgnoreCase))
            {
                asJson = true;
            }
            else if (string.Equals(arg, "--scan-dir", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length)
                {
                    Console.Error.WriteLine("Error: --scan-dir requires a directory path argument.");
                    return 1;
                }

                scanDir = args[++i];
            }
            else
            {
                targets.Add(arg);
            }
        }

        if (!string.IsNullOrWhiteSpace(scanDir))
        {
            if (!Directory.Exists(scanDir))
            {
                Console.Error.WriteLine($"Error: Directory does not exist: {scanDir}");
                return 1;
            }

            foreach (string childDir in Directory.EnumerateDirectories(scanDir, "*", SearchOption.TopDirectoryOnly)
                         .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                targets.Add(childDir);
            }
        }

        if (targets.Count == 0)
        {
            return PrintUsageAndFail();
        }

        var results = targets.Select(UnityGameDetector.Detect).ToList();

        if (asJson)
        {
            Console.WriteLine(JsonSerializer.Serialize(results, JsonOptions));
        }
        else
        {
            foreach (GameDetectionResult result in results)
            {
                PrintHumanDetectResult(result);
            }
        }

        return results.All(r => r.IsSuccess) ? 0 : 1;
    }

    private static int RunScan(string[] args)
    {
        bool asJson = false;
        bool includeAddressables = true;
        int maxBundles = 0;
        string cacheRoot = Path.Combine(AppContext.BaseDirectory, "cache");
        var targets = new List<string>();

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (string.Equals(arg, "--json", StringComparison.OrdinalIgnoreCase))
            {
                asJson = true;
            }
            else if (string.Equals(arg, "--no-addressables", StringComparison.OrdinalIgnoreCase))
            {
                includeAddressables = false;
            }
            else if (string.Equals(arg, "--out", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length)
                {
                    Console.Error.WriteLine("Error: --out requires a cache root directory argument.");
                    return 1;
                }

                cacheRoot = Path.GetFullPath(args[++i]);
            }
            else if (string.Equals(arg, "--max-bundles", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length || !int.TryParse(args[++i], out maxBundles) || maxBundles < 0)
                {
                    Console.Error.WriteLine("Error: --max-bundles requires a non-negative integer.");
                    return 1;
                }
            }
            else
            {
                targets.Add(arg);
            }
        }

        if (targets.Count == 0)
        {
            return PrintUsageAndFail();
        }

        var manifests = new List<FontCacheManifest>();
        bool anyFailed = false;
        var options = new FontScanOptions(cacheRoot, includeAddressables, maxBundles);

        foreach (string target in targets)
        {
            GameDetectionResult detected = UnityGameDetector.Detect(target);
            if (!detected.IsSuccess || detected.GameInfo is null)
            {
                anyFailed = true;
                if (!asJson)
                {
                    PrintHumanDetectResult(detected);
                }

                continue;
            }

            FontCacheManifest manifest = StaticFontExtractor.ExtractToCache(detected.GameInfo, options);
            manifests.Add(manifest);

            if (!asJson)
            {
                PrintHumanScanResult(detected.GameInfo, manifest, cacheRoot);
            }
        }

        if (asJson)
        {
            Console.WriteLine(JsonSerializer.Serialize(manifests, JsonOptions));
        }

        return anyFailed ? 1 : 0;
    }

    private static int RunMergeInspect(string[] args)
    {
        bool asJson = false;
        string? inspectOverride = null;
        string cacheRoot = Path.Combine(AppContext.BaseDirectory, "cache");
        var targets = new List<string>();

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (string.Equals(arg, "--json", StringComparison.OrdinalIgnoreCase))
            {
                asJson = true;
            }
            else if (string.Equals(arg, "--inspect", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                inspectOverride = Path.GetFullPath(args[++i]);
            }
            else if (string.Equals(arg, "--out", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                cacheRoot = Path.GetFullPath(args[++i]);
            }
            else
            {
                targets.Add(arg);
            }
        }

        if (targets.Count == 0)
        {
            return PrintUsageAndFail();
        }

        var summaries = new List<RuntimeMergeSummary>();
        bool anyFailed = false;

        foreach (string target in targets)
        {
            GameDetectionResult detected = UnityGameDetector.Detect(target);
            if (!detected.IsSuccess || detected.GameInfo is null)
            {
                anyFailed = true;
                if (!asJson) PrintHumanDetectResult(detected);
                continue;
            }

            string inspectPath = inspectOverride ?? Path.Combine(
                detected.GameInfo.GameDirectory,
                ContractConstants.GameSubdirName,
                ContractConstants.InspectFileName);

            if (!File.Exists(inspectPath))
            {
                anyFailed = true;
                Console.Error.WriteLine($"[FAIL] inspect.json not found for '{detected.GameInfo.DisplayName}': {inspectPath}");
                continue;
            }

            RuntimeMergeSummary summary = RuntimeInspectMerger.MergeFromInspectFile(detected.GameInfo, inspectPath, cacheRoot);
            summaries.Add(summary);

            if (!asJson)
            {
                Console.WriteLine(new string('=', 88));
                Console.WriteLine($"[MERGE-INSPECT] {detected.GameInfo.DisplayName} [{detected.GameInfo.GameId}]");
                Console.WriteLine($"  InspectFile: {inspectPath}");
                Console.WriteLine($"  Result:      Runtime={summary.TotalRuntimeFonts}, Enriched={summary.EnrichedExistingCount}, AddedRuntimeOnly={summary.AddedRuntimeOnlyCount}, LinkedTTF={summary.LinkedTtfCount}");
                PrintHumanScanResult(detected.GameInfo, summary.Manifest, cacheRoot);
            }
        }

        if (asJson)
        {
            Console.WriteLine(JsonSerializer.Serialize(summaries, JsonOptions));
        }

        return anyFailed ? 1 : 0;
    }

    private static int RunProbe(string[] args)
    {
        bool asJson = false;
        bool launch = false;
        bool keepFiles = false;
        int timeoutSeconds = 120;
        string? coreRoot = null;
        string? preferredProxy = null;
        string cacheRoot = Path.Combine(AppContext.BaseDirectory, "cache");
        string? target = null;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (string.Equals(arg, "--json", StringComparison.OrdinalIgnoreCase)) asJson = true;
            else if (string.Equals(arg, "--launch", StringComparison.OrdinalIgnoreCase)) launch = true;
            else if (string.Equals(arg, "--keep-files", StringComparison.OrdinalIgnoreCase)) keepFiles = true;
            else if (string.Equals(arg, "--core-root", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) coreRoot = Path.GetFullPath(args[++i]);
            else if (string.Equals(arg, "--out", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) cacheRoot = Path.GetFullPath(args[++i]);
            else if (string.Equals(arg, "--proxy", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) preferredProxy = args[++i];
            else if (string.Equals(arg, "--timeout", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length && int.TryParse(args[++i], out int t) && t > 0) timeoutSeconds = t;
            else target = arg;
        }

        if (string.IsNullOrWhiteSpace(target))
        {
            return PrintUsageAndFail();
        }

        coreRoot ??= ResolveDefaultCoreRoot();
        if (string.IsNullOrWhiteSpace(coreRoot) || !Directory.Exists(coreRoot))
        {
            Console.Error.WriteLine("Error: Could not locate AnyFontUnity 'core' binaries directory. Pass --core-root <path>.");
            return 1;
        }

        GameDetectionResult detected = UnityGameDetector.Detect(target);
        if (!detected.IsSuccess || detected.GameInfo is null)
        {
            PrintHumanDetectResult(detected);
            return 1;
        }

        using RuntimeProbeSession session = RuntimeProbeSession.Prepare(
            detected.GameInfo,
            new RuntimeProbeOptions(coreRoot, cacheRoot, preferredProxy));

        if (!asJson)
        {
            Console.WriteLine(new string('=', 88));
            Console.WriteLine($"[PROBE] Prepared inspect environment for {detected.GameInfo.DisplayName} [{detected.GameInfo.GameId}]");
            Console.WriteLine($"  Proxy:      {session.ProxyDllName} (PreExisting={session.WasAlreadyPatched})");
            Console.WriteLine($"  CoreDLL:    {session.CoreDllPath}");
        }

        if (launch)
        {
            if (!asJson)
            {
                Console.WriteLine($"  Launching game (timeout {timeoutSeconds}s)...");
            }

            session.WaitForInspectReportAsync(TimeSpan.FromSeconds(timeoutSeconds), launchGame: true, waitForProcessExit: true)
                .GetAwaiter()
                .GetResult();
        }
        else
        {
            Console.WriteLine("  Ready! Launch the game (e.g. via Steam/Launcher), browse menus so fonts load, close the game, then press [Enter]...");
            Console.ReadLine();
        }

        RuntimeProbeResult result = session.CompleteAndCleanup(mergeIntoCache: true, keepDeployedFiles: keepFiles);
        if (asJson)
        {
            Console.WriteLine(JsonSerializer.Serialize(result, JsonOptions));
        }
        else
        {
            Console.WriteLine($"  ProbeSuccess: {result.Success} | CleanedUp: {result.CleanedUpCleanly}");
            if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
            {
                Console.WriteLine($"  Error:        {result.ErrorMessage}");
            }

            foreach (string note in result.Notes)
            {
                Console.WriteLine($"  Note:         {note}");
            }

            if (result.MergeSummary is not null)
            {
                PrintHumanScanResult(detected.GameInfo, result.MergeSummary.Manifest, cacheRoot);
            }
        }

        return result.Success ? 0 : 1;
    }

    private static string? ResolveDefaultCoreRoot()
    {
        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "core"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "dist", "AnyFontUnity", "core")),
            Path.Combine(Environment.CurrentDirectory, "dist", "AnyFontUnity", "core")
        ];

        return candidates.FirstOrDefault(Directory.Exists);
    }

    private static void PrintHumanDetectResult(GameDetectionResult result)
    {
        Console.WriteLine(new string('=', 72));
        if (!result.IsSuccess || result.GameInfo is null)
        {
            Console.WriteLine($"[FAIL] Input:  {result.InputPath}");
            Console.WriteLine($"  ErrorCode:   {result.ErrorCode}");
            Console.WriteLine($"  Message:     {result.ErrorMessage}");
            if (!string.IsNullOrWhiteSpace(result.SuggestedExecutablePath))
            {
                Console.WriteLine($"  Suggested:   {result.SuggestedExecutablePath}");
            }

            return;
        }

        UnityGameInfo g = result.GameInfo;
        string yearText = g.UnityVersion.EstimatedReleaseYear?.ToString() ?? "?";
        string companyText = string.IsNullOrWhiteSpace(g.CompanyName) ? "Unknown" : g.CompanyName;
        string locBadge = g.TextEngine.HasUnityLocalization ? " + Unity.Localization" : string.Empty;
        string patchBadge = g.PatchStatus.IsPatched
            ? $"Patched (proxy={g.PatchStatus.ActiveProxyDll ?? "none"}, config={g.PatchStatus.HasConfigJson}, inspect={g.PatchStatus.HasInspectJson})"
            : "Clean (unpatched)";
        string thirdParty = g.PatchStatus.ThirdPartyProxyDlls.Count > 0
            ? string.Join(", ", g.PatchStatus.ThirdPartyProxyDlls)
            : "None";

        Console.WriteLine($"[OK] {g.DisplayName} (Studio: {companyText}) [GameId: {g.GameId}]");
        Console.WriteLine($"  Executable:  {g.ExecutableName} ({g.Architecture})");
        Console.WriteLine($"  Path:        {g.ExecutablePath}");
        Console.WriteLine($"  Unity:       {g.UnityVersion.DisplayName} | Year={yearText} | Source={g.UnityVersion.Source}");
        Console.WriteLine($"  Backend:     {g.Backend.VariantLabel}");
        Console.WriteLine($"  TextEngine:  {g.TextEngine.SummaryLabel}{locBadge}");
        Console.WriteLine($"  AssetLayout: {g.AssetLayout.Kind} (GGM={g.AssetLayout.HasGlobalGameManagers}, data.unity3d={g.AssetLayout.HasDataUnity3d}, loose={g.AssetLayout.LooseAssetCount}, aa={g.AssetLayout.HasAddressables})");
        Console.WriteLine($"  PatchStatus: {patchBadge}");
        Console.WriteLine($"  ProxyAdvice: Recommended={g.PatchStatus.RecommendedProxyDll ?? "NONE"} | ThirdParty={thirdParty}");

        foreach (string warning in result.Warnings)
        {
            Console.WriteLine($"  [WARN]       {warning}");
        }
    }

    private static void PrintHumanScanResult(UnityGameInfo game, FontCacheManifest manifest, string cacheRoot)
    {
        string gameCacheDir = Path.Combine(cacheRoot, game.GameId);
        Console.WriteLine(new string('=', 88));
        Console.WriteLine($"[SCAN] {manifest.DisplayName} [{manifest.GameId}] | {manifest.UnityVersion} | {manifest.Backend}");
        Console.WriteLine($"  CacheDir:   {gameCacheDir}");
        Console.WriteLine($"  Stats:      Assets={manifest.ScannedAssetFiles}, Bundles={manifest.ScannedBundleFiles}, Fonts={manifest.Fonts.Count}, Time={manifest.ElapsedMilliseconds} ms");

        for (int i = 0; i < manifest.Fonts.Count; i++)
        {
            ExtractedFontEntry f = manifest.Fonts[i];
            string ttfFlag = f.TtfRelativePath is not null ? Path.GetExtension(f.TtfRelativePath) : "-";
            string atlasFlag = f.AtlasRelativePath is not null ? $"{f.AtlasWidth}x{f.AtlasHeight}" : "-";
            string dynTag = f.IsDynamicEmpty ? " [DynamicEmpty]" : string.Empty;
            string srcTag = f.DiscoverySource switch
            {
                FontDiscoverySource.StaticAndRuntime => " [ACTIVE]",
                FontDiscoverySource.Runtime => " [RUNTIME-ONLY]",
                _ => string.Empty
            };
            string shaderTag = string.IsNullOrWhiteSpace(f.ShaderHint) ? "-" : f.ShaderHint;
            Console.WriteLine($"  {i + 1,2}. {f.OriginalName} ({f.FontKind}){srcTag} | TTF={ttfFlag} | Atlas={atlasFlag} | Glyphs={f.GlyphCount} | Chars={f.CharacterCount} | Mode={f.AtlasPopulationMode}{dynTag} | Shader={shaderTag} | Src={f.SourceAssetFile}");
        }

        if (manifest.Warnings.Count > 0)
        {
            Console.WriteLine($"  Warnings ({manifest.Warnings.Count}):");
            foreach (string w in manifest.Warnings.Take(5))
            {
                Console.WriteLine($"    - {w}");
            }

            if (manifest.Warnings.Count > 5)
            {
                Console.WriteLine($"    ... and {manifest.Warnings.Count - 5} more (see manifest.json).");
            }
        }
    }

    private static int RunApply(string[] args)
    {
        bool asJson = false;
        string? profilePath = null;
        string? coreDir = null;
        string proxyStrategy = "auto";
        string? target = null;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (string.Equals(arg, "--json", StringComparison.OrdinalIgnoreCase)) asJson = true;
            else if (string.Equals(arg, "--profile", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) profilePath = Path.GetFullPath(args[++i]);
            else if ((string.Equals(arg, "--core-dir", StringComparison.OrdinalIgnoreCase) || string.Equals(arg, "--core-root", StringComparison.OrdinalIgnoreCase)) && i + 1 < args.Length) coreDir = Path.GetFullPath(args[++i]);
            else if (string.Equals(arg, "--proxy", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) proxyStrategy = args[++i];
            else target = arg;
        }

        if (string.IsNullOrWhiteSpace(target))
        {
            return PrintUsageAndFail();
        }

        coreDir ??= ResolveDefaultCoreRoot();
        if (string.IsNullOrWhiteSpace(coreDir) || !Directory.Exists(coreDir))
        {
            Console.Error.WriteLine("Error: Could not locate AnyFontUnity 'core' binaries directory. Pass --core-dir <path>.");
            return 1;
        }

        GameDetectionResult detected = UnityGameDetector.Detect(target);
        if (!detected.IsSuccess || detected.GameInfo is null)
        {
            PrintHumanDetectResult(detected);
            return 1;
        }

        string portableRoot = Path.GetFullPath(Path.Combine(coreDir, ".."));
        GameFontProfile? profile;
        if (!string.IsNullOrWhiteSpace(profilePath))
        {
            if (!File.Exists(profilePath))
            {
                Console.Error.WriteLine($"Error: Profile file not found: {profilePath}");
                return 1;
            }

            string profileDir = Path.GetDirectoryName(profilePath)!;
            var tempStore = new GameFontProfileStore(profileDir, portableRoot);
            profile = JsonSerializer.Deserialize<GameFontProfile>(
                File.ReadAllText(profilePath),
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
                    Converters = { new JsonStringEnumConverter() }
                });
            if (profile is not null)
            {
                profile.DefaultFont.FontPath = tempStore.ResolveFontPath(profile.DefaultFont.FontPath);
                foreach (FontMatchRule m in profile.Mappings)
                {
                    m.FontPath = tempStore.ResolveFontPath(m.FontPath);
                }

                foreach (TextureMatchRule t in profile.TextureMappings)
                {
                    t.ReplacementImagePath = tempStore.ResolveFontPath(t.ReplacementImagePath);
                }
            }
        }
        else
        {
            string defaultProfilesDir = Path.Combine(portableRoot, "profiles");
            var store = new GameFontProfileStore(defaultProfilesDir, portableRoot);
            profile = store.Load(detected.GameInfo.GameId);
        }

        if (profile is null)
        {
            Console.Error.WriteLine($"Error: No font profile found for '{detected.GameInfo.DisplayName}' [{detected.GameInfo.GameId}]. Pass --profile <path>.");
            return 1;
        }

        var options = new PatchDeploymentOptions(coreDir, proxyStrategy);
        PatchDeploymentResult result = PatchDeploymentService.DeployPatch(detected.GameInfo, profile, options);

        if (asJson)
        {
            Console.WriteLine(JsonSerializer.Serialize(result, JsonOptions));
        }
        else if (result.Success)
        {
            Console.WriteLine($"[APPLY OK] {detected.GameInfo.DisplayName}");
            Console.WriteLine($"  Proxy:    {result.DeployedProxyPath}");
            Console.WriteLine($"  Core:     {result.DeployedCorePath}");
            Console.WriteLine($"  Config:   {result.DeployedConfigPath}");
            Console.WriteLine($"  Fonts:    {result.CopiedFontCount}");
            Console.WriteLine($"  Textures: {result.CopiedTextureCount}");
        }
        else
        {
            Console.Error.WriteLine($"[APPLY FAIL] {result.ErrorMessage}");
        }

        return result.Success ? 0 : 1;
    }

    private static int RunScanTextures(string[] args)
    {
        bool asJson = false;
        bool includeAddressables = true;
        bool uiOnly = false;
        string cacheRoot = Path.Combine(AppContext.BaseDirectory, "cache");
        var targets = new List<string>();

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (string.Equals(arg, "--json", StringComparison.OrdinalIgnoreCase)) asJson = true;
            else if (string.Equals(arg, "--no-addressables", StringComparison.OrdinalIgnoreCase)) includeAddressables = false;
            else if (string.Equals(arg, "--ui-only", StringComparison.OrdinalIgnoreCase)) uiOnly = true;
            else if (string.Equals(arg, "--out", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) cacheRoot = Path.GetFullPath(args[++i]);
            else targets.Add(arg);
        }

        if (targets.Count == 0)
        {
            return PrintUsageAndFail();
        }

        var manifests = new List<TextureCacheManifest>();
        bool anyFailed = false;
        var options = new TextureScanOptions(cacheRoot, includeAddressables);

        foreach (string target in targets)
        {
            GameDetectionResult detected = UnityGameDetector.Detect(target);
            if (!detected.IsSuccess || detected.GameInfo is null)
            {
                anyFailed = true;
                if (!asJson) PrintHumanDetectResult(detected);
                continue;
            }

            TextureCacheManifest manifest = StaticTextureExtractor.ScanToCache(detected.GameInfo, options);
            manifests.Add(manifest);

            if (!asJson)
            {
                var shown = uiOnly
                    ? manifest.Textures.Where(t => t.IsUiCandidate).ToList()
                    : manifest.Textures;

                int texCount = manifest.Textures.Count(t => t.Kind == ExtractedTextureKind.Texture2D);
                int spriteCount = manifest.Textures.Count - texCount;
                Console.WriteLine(new string('=', 88));
                Console.WriteLine($"[SCAN-TEXTURES] {manifest.DisplayName} [{manifest.GameId}] | {manifest.UnityVersion} | {manifest.Backend}");
                Console.WriteLine($"  CacheDir:   {Path.Combine(cacheRoot, detected.GameInfo.GameId)}");
                Console.WriteLine($"  Stats:      Assets={manifest.ScannedAssetFiles}, Bundles={manifest.ScannedBundleFiles}, BaseTex={texCount}, Sprites={spriteCount}, Time={manifest.ElapsedMilliseconds} ms");

                foreach ((ExtractedTextureEntry entry, int idx) in shown.Take(60).Select((e, idx) => (e, idx + 1)))
                {
                    string extra = entry.Kind == ExtractedTextureKind.Texture2D
                        ? $"Children={entry.ChildSpriteCount}, Fmt={entry.TextureFormat}"
                        : $"Parent={entry.ParentTextureName} @ ({entry.CropX},{entry.CropY} {entry.CropWidth}x{entry.CropHeight})";
                    Console.WriteLine($"  {idx,3}. [{entry.Kind}] {entry.Name} ({entry.Width}x{entry.Height}) | {extra} | Src={entry.SourceAssetFile}");
                }

                if (shown.Count > 60)
                {
                    Console.WriteLine($"  ... and {shown.Count - 60} more entries in textures_manifest.json.");
                }
            }
        }

        if (asJson)
        {
            Console.WriteLine(JsonSerializer.Serialize(manifests, JsonOptions));
        }

        return anyFailed ? 1 : 0;
    }

    private static int RunExportTexture(string[] args)
    {
        string? nameQuery = null;
        string? outPath = null;
        string cacheRoot = Path.Combine(AppContext.BaseDirectory, "cache");
        string? target = null;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (string.Equals(arg, "--name", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) nameQuery = args[++i];
            else if (string.Equals(arg, "--out", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) outPath = Path.GetFullPath(args[++i]);
            else if (string.Equals(arg, "--cache", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) cacheRoot = Path.GetFullPath(args[++i]);
            else target = arg;
        }

        if (string.IsNullOrWhiteSpace(target) || string.IsNullOrWhiteSpace(nameQuery) || string.IsNullOrWhiteSpace(outPath))
        {
            return PrintUsageAndFail();
        }

        GameDetectionResult detected = UnityGameDetector.Detect(target);
        if (!detected.IsSuccess || detected.GameInfo is null)
        {
            PrintHumanDetectResult(detected);
            return 1;
        }

        TextureCacheManifest? manifest = StaticTextureExtractor.TryLoadManifest(cacheRoot, detected.GameInfo.GameId);
        manifest ??= StaticTextureExtractor.ScanToCache(detected.GameInfo, new TextureScanOptions(cacheRoot));

        List<ExtractedTextureEntry> matches = manifest.Textures
            .Where(t => string.Equals(t.Name, nameQuery, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(t.Id, nameQuery, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (matches.Count == 0)
        {
            matches = manifest.Textures
                .Where(t => t.Name.Contains(nameQuery, StringComparison.OrdinalIgnoreCase))
                .Take(20)
                .ToList();
        }

        if (matches.Count == 0)
        {
            Console.Error.WriteLine($"No texture/sprite matching '{nameQuery}' found.");
            return 1;
        }

        if (outPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && matches.Count == 1)
        {
            byte[]? png = StaticTextureExtractor.ExtractEntryPngBytes(detected.GameInfo, matches[0], out string? err);
            if (png is null)
            {
                Console.Error.WriteLine($"Export failed: {err}");
                return 1;
            }

            string? dir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(outPath, png);
            Console.WriteLine($"[EXPORT OK] {matches[0].Name} ({matches[0].Width}x{matches[0].Height}) -> {outPath}");
            return 0;
        }

        IReadOnlyList<string> files = StaticTextureExtractor.ExportEntriesToDirectory(detected.GameInfo, matches, outPath);
        Console.WriteLine($"[EXPORT OK] Exported {files.Count} file(s) to {outPath}");
        foreach (string f in files)
        {
            Console.WriteLine($"  - {f}");
        }

        return files.Count > 0 ? 0 : 1;
    }

    private static int PrintUsageAndFail()
    {
        PrintUsage();
        return 1;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("AnyFontUnity CLI (M4.1 Detector + M4.2 Static Extractor + M4.3 Runtime Probe)");
        Console.WriteLine("Usage:");
        Console.WriteLine("  AnyFontUnity.Cli detect <path1> [path2 ...] [--json]");
        Console.WriteLine("  AnyFontUnity.Cli detect --scan-dir <gamesRootDir> [--json]");
        Console.WriteLine("  AnyFontUnity.Cli scan <gamePath1> [...] [--out <cacheRoot>] [--no-addressables] [--max-bundles <N>] [--json]");
        Console.WriteLine("  AnyFontUnity.Cli scan-textures <gamePath1> [...] [--out <cacheRoot>] [--no-addressables] [--ui-only] [--json]");
        Console.WriteLine("  AnyFontUnity.Cli export-texture <gamePath> --name <query> --out <dirOrPng> [--cache <cacheRoot>]");
        Console.WriteLine("  AnyFontUnity.Cli merge-inspect <gamePath> [--inspect <inspect.json>] [--out <cacheRoot>] [--json]");
        Console.WriteLine("  AnyFontUnity.Cli probe <gamePath> [--core-root <coreDir>] [--out <cacheRoot>] [--proxy <winhttp.dll|version.dll>] [--launch] [--timeout <sec>] [--keep-files] [--json]");
        Console.WriteLine("  AnyFontUnity.Cli apply <gamePath> [--profile <profile.json>] [--core-dir <coreDir>] [--proxy auto|winhttp.dll|version.dll] [--json]");
    }
}
