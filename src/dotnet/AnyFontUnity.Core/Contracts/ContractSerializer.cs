using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace AnyFontUnity.Core.Contracts;

public static class ContractSerializer
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static string SerializeConfig(RuntimeConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return JsonSerializer.Serialize(config, JsonOptions);
    }

    public static RuntimeConfig DeserializeConfig(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        return JsonSerializer.Deserialize<RuntimeConfig>(json, JsonOptions)
               ?? throw new InvalidDataException("Deserialized RuntimeConfig was null.");
    }

    public static void WriteConfigAtomic(string filePath, RuntimeConfig config)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(config);

        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tmpPath = filePath + ".tmp";
        File.WriteAllText(tmpPath, SerializeConfig(config), Utf8NoBom);
        File.Move(tmpPath, filePath, overwrite: true);
    }

    public static RuntimeConfig ReadConfig(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        return DeserializeConfig(File.ReadAllText(filePath, Utf8NoBom));
    }

    public static string SerializeInspectReport(InspectReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return JsonSerializer.Serialize(report, JsonOptions);
    }

    public static InspectReport DeserializeInspectReport(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        return JsonSerializer.Deserialize<InspectReport>(json, JsonOptions)
               ?? throw new InvalidDataException("Deserialized InspectReport was null.");
    }

    public static InspectReport ReadInspectReport(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        return DeserializeInspectReport(File.ReadAllText(filePath, Utf8NoBom));
    }

    public static IReadOnlyList<string> ValidateConfig(RuntimeConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var errors = new List<string>();

        if (config.SchemaVersion != ContractConstants.SchemaVersion)
        {
            errors.Add($"Unsupported schema_version: {config.SchemaVersion} (expected {ContractConstants.SchemaVersion}).");
        }

        if (config.Mode is not (ContractConstants.Modes.Patch or ContractConstants.Modes.Inspect or ContractConstants.Modes.Disabled))
        {
            errors.Add($"Invalid mode '{config.Mode}'.");
        }

        if (config.DefaultFont.Enabled)
        {
            if (string.IsNullOrWhiteSpace(config.DefaultFont.FontFile))
            {
                errors.Add("default_font.font_file is required when default_font.enabled is true.");
            }
            if (config.DefaultFont.Scale is < 0.1f or > 5.0f)
            {
                errors.Add($"default_font.scale ({config.DefaultFont.Scale}) must be in [0.1, 5.0].");
            }
            if (config.DefaultFont.LineHeightScale is < 0.25f or > 4.0f)
            {
                errors.Add($"default_font.line_height_scale ({config.DefaultFont.LineHeightScale}) must be in [0.25, 4.0].");
            }
        }

        for (int i = 0; i < config.FontMappings.Count; i++)
        {
            var entry = config.FontMappings[i];
            if (!entry.Enabled)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(entry.OriginalName))
            {
                errors.Add($"font_mappings[{i}].original_name is required.");
            }
            if (string.IsNullOrWhiteSpace(entry.FontFile))
            {
                errors.Add($"font_mappings[{i}].font_file is required when mapping is enabled.");
            }
            if (entry.MatchMode is not (ContractConstants.MatchModes.Normalized or ContractConstants.MatchModes.ExactCi))
            {
                errors.Add($"font_mappings[{i}].match_mode '{entry.MatchMode}' is invalid.");
            }
            if (entry.Scale is < 0.1f or > 5.0f)
            {
                errors.Add($"font_mappings[{i}].scale ({entry.Scale}) must be in [0.1, 5.0].");
            }
            if (entry.LineHeightScale is < 0.25f or > 4.0f)
            {
                errors.Add($"font_mappings[{i}].line_height_scale ({entry.LineHeightScale}) must be in [0.25, 4.0].");
            }
        }

        if (config.TextureMappings is not null)
        {
            for (int i = 0; i < config.TextureMappings.Count; i++)
            {
                TextureMappingEntry tex = config.TextureMappings[i];
                if (!tex.Enabled)
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(tex.TextureName))
                {
                    errors.Add($"texture_mappings[{i}].texture_name is required.");
                }

                if (string.IsNullOrWhiteSpace(tex.ImageFile))
                {
                    errors.Add($"texture_mappings[{i}].image_file is required when mapping is enabled.");
                }

                if (tex.OrigWidth < 0 || tex.OrigHeight < 0)
                {
                    errors.Add($"texture_mappings[{i}] dimensions must be non-negative.");
                }
            }
        }

        return errors;
    }
}
