using AnyFontUnity.Core.Contracts;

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

/// <summary>
/// Persisted per-game font matching profile saved under <c>profiles/&lt;GameId&gt;.json</c>.
/// </summary>
public sealed class GameFontProfile
{
    public int SchemaVersion { get; set; } = 1;
    public string GameId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DefaultFontProfileRule DefaultFont { get; set; } = new();
    public List<FontMatchRule> Mappings { get; set; } = [];
}
