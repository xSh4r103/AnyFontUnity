namespace AnyFontUnity.Core;

public static class BuildInfo
{
    public const string Version = "2.0.0-beta.1";
    public const string Milestone = "M0.1";

    public static IReadOnlyList<string> GetExpectedCoreFiles() =>
    [
        "core/proxy/x64/version.dll",
        "core/proxy/x86/version.dll",
        "core/proxy/x64/winhttp.dll",
        "core/proxy/x86/winhttp.dll",
        "core/il2cpp/x64/afu_core_il2cpp.dll",
        "core/il2cpp/x86/afu_core_il2cpp.dll",
        "core/mono/x64/afu_core_mono.dll",
        "core/mono/x86/afu_core_mono.dll"
    ];

    public static IReadOnlyList<string> GetExpectedWorkspaceFolders() =>
    [
        "fonts",
        "cache",
        "profiles",
        "config",
        "logs"
    ];
}
