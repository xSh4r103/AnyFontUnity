using AnyFontUnity.Core.Contracts;
using AnyFontUnity.Core.Extraction;

namespace AnyFontUnity.Core.Management;

public sealed class DefaultFontProfileRule
{
    public bool Enabled { get; set; } = true;
    public string FontPath { get; set; } = string.Empty;
    public string FontDisplayName { get; set; } = string.Empty;
    public float Scale { get; set; } = 1.0f;
    public float LineHeightScale { get; set; } = 1.0f;
}

public sealed class FontMatchRule
{
    public string OriginalName { get; set; } = string.Empty;
    public string NormalizedName { get; set; } = string.Empty;
    public string MatchMode { get; set; } = ContractConstants.MatchModes.Normalized;
    public string FontPath { get; set; } = string.Empty;
    public string FontDisplayName { get; set; } = string.Empty;
    public float Scale { get; set; } = 1.0f;
    public float LineHeightScale { get; set; } = 1.0f;
    public bool ReverseFallback { get; set; } = true;
    public bool CloneMaterialProperties { get; set; } = true;
    public bool Enabled { get; set; } = true;
}

public sealed class TextureMatchRule
{
    public string EntryId { get; set; } = string.Empty;
    public ExtractedTextureKind Kind { get; set; } = ExtractedTextureKind.Texture2D;
    public string Name { get; set; } = string.Empty;
    public string ParentTextureName { get; set; } = string.Empty;
    public string TextureSourceAssetFile { get; set; } = string.Empty;
    public long TexturePathId { get; set; }
    public int TextureWidth { get; set; }
    public int TextureHeight { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public int CropX { get; set; }
    public int CropY { get; set; }
    public int CropWidth { get; set; }
    public int CropHeight { get; set; }
    public int PadLeft { get; set; }
    public int PadRight { get; set; }
    public int PadTop { get; set; }
    public int PadBottom { get; set; }
    public string ReplacementImagePath { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
}

/// <summary>
/// Persisted per-game font &amp; texture matching profile saved under <c>profiles/&lt;GameId&gt;.json</c>.
/// </summary>
public sealed class GameFontProfile
{
    public int SchemaVersion { get; set; } = 1;
    public string GameId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DefaultFontProfileRule DefaultFont { get; set; } = new();
    public List<FontMatchRule> Mappings { get; set; } = [];
    public List<TextureMatchRule> TextureMappings { get; set; } = [];
}
