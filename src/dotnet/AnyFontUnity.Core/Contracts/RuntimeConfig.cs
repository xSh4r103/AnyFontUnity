using System.Text.Json.Serialization;

namespace AnyFontUnity.Core.Contracts;

public sealed class RuntimeConfig
{
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; set; } = ContractConstants.SchemaVersion;

    [JsonPropertyName("mode")]
    public string Mode { get; set; } = ContractConstants.Modes.Patch;

    [JsonPropertyName("game_info")]
    public GameInfoConfig GameInfo { get; set; } = new();

    [JsonPropertyName("logging")]
    public LoggingConfig Logging { get; set; } = new();

    [JsonPropertyName("global_options")]
    public GlobalOptionsConfig GlobalOptions { get; set; } = new();

    [JsonPropertyName("default_font")]
    public DefaultFontConfig DefaultFont { get; set; } = new();

    [JsonPropertyName("font_mappings")]
    public List<FontMappingEntry> FontMappings { get; set; } = [];

    [JsonPropertyName("texture_mappings")]
    public List<TextureMappingEntry> TextureMappings { get; set; } = [];
}

public sealed class GameInfoConfig
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("unity_version")]
    public string UnityVersion { get; set; } = string.Empty;

    [JsonPropertyName("backend")]
    public string Backend { get; set; } = ContractConstants.Backends.Auto;

    [JsonPropertyName("arch")]
    public string Arch { get; set; } = "x64";

    [JsonPropertyName("text_engine")]
    public string TextEngine { get; set; } = "auto";
}

public sealed class LoggingConfig
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    [JsonPropertyName("level")]
    public string Level { get; set; } = ContractConstants.LogLevels.Info;
}

public sealed class GlobalOptionsConfig
{
    [JsonPropertyName("reverse_fallback")]
    public bool ReverseFallback { get; set; } = true;

    [JsonPropertyName("clone_material_properties")]
    public bool CloneMaterialProperties { get; set; } = true;

    [JsonPropertyName("enable_tmp")]
    public bool EnableTmp { get; set; } = true;

    [JsonPropertyName("enable_textcore")]
    public bool EnableTextCore { get; set; } = true;

    [JsonPropertyName("enable_legacy_ui")]
    public bool EnableLegacyUi { get; set; } = true;

    [JsonPropertyName("tmp_sampling_size")]
    public int TmpSamplingSize { get; set; } = 90;

    [JsonPropertyName("tmp_padding")]
    public int TmpPadding { get; set; } = 9;

    [JsonPropertyName("tmp_atlas_width")]
    public int TmpAtlasWidth { get; set; } = 1024;

    [JsonPropertyName("tmp_atlas_height")]
    public int TmpAtlasHeight { get; set; } = 1024;
}

public sealed class DefaultFontConfig
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    [JsonPropertyName("font_file")]
    public string FontFile { get; set; } = ContractConstants.DefaultFontRelativePath;

    [JsonPropertyName("scale")]
    public float Scale { get; set; } = 1.0f;

    [JsonPropertyName("line_height_scale")]
    public float LineHeightScale { get; set; } = 1.0f;
}

public sealed class FontMappingEntry
{
    [JsonPropertyName("original_name")]
    public string OriginalName { get; set; } = string.Empty;

    [JsonPropertyName("match_mode")]
    public string MatchMode { get; set; } = ContractConstants.MatchModes.Normalized;

    [JsonPropertyName("font_file")]
    public string FontFile { get; set; } = string.Empty;

    [JsonPropertyName("scale")]
    public float Scale { get; set; } = 1.0f;

    [JsonPropertyName("line_height_scale")]
    public float LineHeightScale { get; set; } = 1.0f;

    [JsonPropertyName("reverse_fallback")]
    public bool ReverseFallback { get; set; } = true;

    [JsonPropertyName("clone_material_properties")]
    public bool CloneMaterialProperties { get; set; } = true;

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;
}

public sealed class TextureMappingEntry
{
    [JsonPropertyName("texture_name")]
    public string TextureName { get; set; } = string.Empty;

    [JsonPropertyName("orig_width")]
    public int OrigWidth { get; set; }

    [JsonPropertyName("orig_height")]
    public int OrigHeight { get; set; }

    [JsonPropertyName("image_file")]
    public string ImageFile { get; set; } = string.Empty;

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;
}
