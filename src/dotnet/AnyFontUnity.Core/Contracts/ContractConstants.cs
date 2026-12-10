namespace AnyFontUnity.Core.Contracts;

public static class ContractConstants
{
    public const int SchemaVersion = 1;
    public const string GameSubdirName = "AnyFontUnity";
    public const string ConfigFileName = "config.json";
    public const string InspectFileName = "inspect.json";
    public const string FontsSubdirName = "fonts";
    public const string TexturesSubdirName = "textures";
    public const string LogsSubdirName = "logs";
    public const string DefaultFontRelativePath = "AnyFontUnity/fonts/default.ttf";

    public static class Modes
    {
        public const string Patch = "patch";
        public const string Inspect = "inspect";
        public const string Disabled = "disabled";
    }

    public static class Backends
    {
        public const string Auto = "auto";
        public const string Il2Cpp = "il2cpp";
        public const string Mono = "mono";
    }

    public static class MatchModes
    {
        public const string Normalized = "normalized";
        public const string ExactCi = "exact_ci";
    }

    public static class LogLevels
    {
        public const string Debug = "debug";
        public const string Info = "info";
        public const string Warn = "warn";
        public const string Error = "error";
    }
}
