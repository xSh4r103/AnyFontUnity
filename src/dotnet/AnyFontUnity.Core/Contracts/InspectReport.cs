using System.Text.Json.Serialization;

namespace AnyFontUnity.Core.Contracts;

public sealed class InspectReport
{
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; set; } = ContractConstants.SchemaVersion;

    [JsonPropertyName("process_name")]
    public string ProcessName { get; set; } = string.Empty;

    [JsonPropertyName("backend")]
    public string Backend { get; set; } = string.Empty;

    [JsonPropertyName("arch")]
    public string Arch { get; set; } = string.Empty;

    [JsonPropertyName("detected_fonts")]
    public List<DetectedRuntimeFont> DetectedFonts { get; set; } = [];
}

public sealed class DetectedRuntimeFont
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("normalized_name")]
    public string NormalizedName { get; set; } = string.Empty;

    [JsonPropertyName("engine")]
    public string Engine { get; set; } = "tmp";

    [JsonPropertyName("atlas_mode")]
    public string AtlasMode { get; set; } = "unknown";

    [JsonPropertyName("point_size")]
    public float PointSize { get; set; }

    [JsonPropertyName("scale")]
    public float Scale { get; set; } = 1.0f;

    [JsonPropertyName("line_height")]
    public float LineHeight { get; set; }

    [JsonPropertyName("glyph_count")]
    public int GlyphCount { get; set; }

    [JsonPropertyName("material_shader")]
    public string MaterialShader { get; set; } = string.Empty;
}
