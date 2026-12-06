namespace AnyFontUnity.Core.Detection;

public enum GameArchitecture
{
    Unknown = 0,
    X64 = 1,
    X86 = 2,
    Arm64 = 3
}

public enum ScriptingBackendKind
{
    Unknown = 0,
    Il2Cpp = 1,
    Mono = 2
}

public enum TextEngineKind
{
    Unknown = 0,
    TextMeshPro = 1,
    TextCoreUiToolkit = 2,
    LegacyUi = 3,
    Hybrid = 4
}

public enum AssetLayoutKind
{
    Unknown = 0,
    LooseAssets = 1,
    PackedUnity3D = 2,
    Hybrid = 3
}

public enum UnityVersionSource
{
    Unknown = 0,
    GlobalGameManagers = 1,
    MainData = 2,
    Level0 = 3,
    DataUnity3d = 4,
    UnityPlayerDll = 5,
    ExecutableFileVersion = 6
}

public enum DetectionErrorCode
{
    None = 0,
    PathNotFound = 1,
    ShortcutResolutionFailed = 2,
    NotExecutableOrDirectory = 3,
    UnsupportedAuxiliaryExecutable = 4,
    NotUnityGame = 5,
    IoError = 6
}

/// <summary>
/// Parsed Unity engine version, user-friendly display label, and source metadata.
/// </summary>
public sealed record UnityVersionInfo(
    string Raw,
    string DisplayName,
    int Major,
    int Minor,
    int Patch,
    string ReleaseType,
    int ReleaseNumber,
    int? EstimatedReleaseYear,
    UnityVersionSource Source)
{
    public bool IsUnity6OrLater => Major >= 6000;

    public static UnityVersionInfo Unknown { get; } = new(
        Raw: "Unknown",
        DisplayName: "Unknown",
        Major: 0,
        Minor: 0,
        Patch: 0,
        ReleaseType: string.Empty,
        ReleaseNumber: 0,
        EstimatedReleaseYear: null,
        Source: UnityVersionSource.Unknown);
}

/// <summary>
/// Detected scripting backend (IL2CPP with metadata version, or Mono variant).
/// </summary>
public sealed record ScriptingBackendInfo(
    ScriptingBackendKind Kind,
    string VariantLabel,
    int? Il2CppMetadataVersion,
    bool IsIl2CppMetadataEncrypted,
    string? MonoRuntimeDll,
    string? RuntimePath);

/// <summary>
/// Detected text rendering subsystems inside a Unity game.
/// </summary>
public sealed record TextEngineInfo(
    TextEngineKind Kind,
    string SummaryLabel,
    bool HasTextMeshPro,
    bool HasTextCore,
    bool HasUiToolkit,
    bool HasLegacyUi,
    bool HasUnityLocalization,
    IReadOnlyList<string> DetectedAssemblies,
    bool HasNgui = false);

/// <summary>
/// Asset storage layout detected inside the game's _Data folder.
/// </summary>
public sealed record AssetLayoutInfo(
    AssetLayoutKind Kind,
    bool HasGlobalGameManagers,
    bool HasDataUnity3d,
    bool HasAddressables,
    int LooseAssetCount);

/// <summary>
/// Presence and ownership status of a candidate proxy DLL in the game root folder.
/// </summary>
public sealed record ProxyDllStatus(
    string FileName,
    bool Exists,
    bool IsAnyFontUnityProxy);

/// <summary>
/// Existing AnyFontUnity patch state and safe proxy recommendation for the game.
/// </summary>
public sealed record PatchStatusInfo(
    bool IsPatched,
    string? ActiveProxyDll,
    bool HasConfigJson,
    bool HasInspectJson,
    bool HasCoreIl2CppDll,
    bool HasCoreMonoDll,
    string? RecommendedProxyDll,
    IReadOnlyList<string> ThirdPartyProxyDlls,
    IReadOnlyList<ProxyDllStatus> ProxyStatuses);

/// <summary>
/// Complete static fingerprint of a verified Unity game installation.
/// </summary>
public sealed record UnityGameInfo(
    string GameId,
    string DisplayName,
    string? CompanyName,
    string GameDirectory,
    string ExecutablePath,
    string ExecutableName,
    string DataDirectory,
    GameArchitecture Architecture,
    UnityVersionInfo UnityVersion,
    ScriptingBackendInfo Backend,
    TextEngineInfo TextEngine,
    AssetLayoutInfo AssetLayout,
    PatchStatusInfo PatchStatus);

/// <summary>
/// Structured outcome returned by <see cref="UnityGameDetector.Detect"/>.
/// </summary>
public sealed record GameDetectionResult(
    bool IsSuccess,
    DetectionErrorCode ErrorCode,
    string? ErrorMessage,
    string InputPath,
    string? ResolvedPath,
    string? SuggestedExecutablePath,
    IReadOnlyList<string> Warnings,
    UnityGameInfo? GameInfo);
