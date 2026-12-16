using System.Text.Json;
using System.Text.Json.Serialization;
using AnyFontUnity.Core.Extraction;

namespace AnyFontUnity.Core.Management;

/// <summary>
/// Atomic JSON store for <see cref="GameFontProfile"/> under <c>profiles/&lt;GameId&gt;.json</c>,
/// automatically keeping portable font paths relative so moving the AnyFontUnity folder never breaks profiles.
/// </summary>
public sealed class GameFontProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new JsonStringEnumConverter() }
    };

    public GameFontProfileStore(string profilesDirectory, string portableRootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profilesDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(portableRootDirectory);

        ProfilesDirectory = Path.GetFullPath(profilesDirectory);
        PortableRootDirectory = Path.GetFullPath(portableRootDirectory);
    }

    public string ProfilesDirectory { get; }
    public string PortableRootDirectory { get; }

    public string GetProfilePath(string gameId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        string safeId = FontFileHelper.SanitizeFolderSegment(gameId);
        return Path.Combine(ProfilesDirectory, $"{safeId}.json");
    }

    public GameFontProfile? Load(string gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId))
        {
            return null;
        }

        string path = GetProfilePath(gameId);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            string json = File.ReadAllText(path);
            GameFontProfile? profile = JsonSerializer.Deserialize<GameFontProfile>(json, JsonOptions);
            if (profile is null)
            {
                return null;
            }

            if (profile.DefaultFont is not null)
            {
                profile.DefaultFont.FontPath = ResolveFontPath(profile.DefaultFont.FontPath);
            }
            else
            {
                profile.DefaultFont = new DefaultFontProfileRule();
            }

            profile.Mappings ??= [];
            foreach (FontMatchRule rule in profile.Mappings)
            {
                rule.FontPath = ResolveFontPath(rule.FontPath);
            }

            profile.TextureMappings ??= [];
            foreach (TextureMatchRule texRule in profile.TextureMappings)
            {
                texRule.ReplacementImagePath = ResolveFontPath(texRule.ReplacementImagePath);
            }

            return profile;
        }
        catch
        {
            return null;
        }
    }

    public void Save(GameFontProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.GameId);

        Directory.CreateDirectory(ProfilesDirectory);

        var serializable = new GameFontProfile
        {
            SchemaVersion = profile.SchemaVersion > 0 ? profile.SchemaVersion : 1,
            GameId = profile.GameId,
            DisplayName = profile.DisplayName,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
            DefaultFont = new DefaultFontProfileRule
            {
                Enabled = profile.DefaultFont.Enabled,
                FontPath = ToStorableFontPath(profile.DefaultFont.FontPath),
                FontDisplayName = profile.DefaultFont.FontDisplayName,
                Scale = ClampScale(profile.DefaultFont.Scale),
                LineHeightScale = ClampLineHeight(profile.DefaultFont.LineHeightScale)
            },
            Mappings = profile.Mappings
                .Where(m => !string.IsNullOrWhiteSpace(m.FontPath) || !m.Enabled)
                .Select(m => new FontMatchRule
                {
                    OriginalName = m.OriginalName,
                    NormalizedName = m.NormalizedName,
                    MatchMode = m.MatchMode,
                    FontPath = ToStorableFontPath(m.FontPath),
                    FontDisplayName = m.FontDisplayName,
                    Scale = ClampScale(m.Scale),
                    LineHeightScale = ClampLineHeight(m.LineHeightScale),
                    ReverseFallback = m.ReverseFallback,
                    CloneMaterialProperties = m.CloneMaterialProperties,
                    Enabled = m.Enabled
                })
                .ToList(),
            TextureMappings = (profile.TextureMappings ?? [])
                .Where(t => !string.IsNullOrWhiteSpace(t.ReplacementImagePath) || !t.Enabled)
                .Select(t => new TextureMatchRule
                {
                    EntryId = t.EntryId,
                    Kind = t.Kind,
                    Name = t.Name,
                    ParentTextureName = t.ParentTextureName,
                    TextureSourceAssetFile = t.TextureSourceAssetFile,
                    TexturePathId = t.TexturePathId,
                    TextureWidth = t.TextureWidth,
                    TextureHeight = t.TextureHeight,
                    Width = t.Width,
                    Height = t.Height,
                    CropX = t.CropX,
                    CropY = t.CropY,
                    CropWidth = t.CropWidth,
                    CropHeight = t.CropHeight,
                    PadLeft = t.PadLeft,
                    PadRight = t.PadRight,
                    PadTop = t.PadTop,
                    PadBottom = t.PadBottom,
                    ReplacementImagePath = ToStorableFontPath(t.ReplacementImagePath),
                    Enabled = t.Enabled
                })
                .ToList()
        };

        string targetPath = GetProfilePath(profile.GameId);
        string tempPath = targetPath + ".tmp";
        string json = JsonSerializer.Serialize(serializable, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, targetPath, overwrite: true);
    }

    public bool Delete(string gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId))
        {
            return false;
        }

        string path = GetProfilePath(gameId);
        if (!File.Exists(path))
        {
            return false;
        }

        File.Delete(path);
        return true;
    }

    public string ToStorableFontPath(string? fullOrRelativePath)
    {
        if (string.IsNullOrWhiteSpace(fullOrRelativePath))
        {
            return string.Empty;
        }

        try
        {
            string normalizedInput = Path.IsPathRooted(fullOrRelativePath)
                ? Path.GetFullPath(fullOrRelativePath)
                : Path.GetFullPath(Path.Combine(PortableRootDirectory, fullOrRelativePath));

            string rootWithSep = PortableRootDirectory.EndsWith(Path.DirectorySeparatorChar)
                ? PortableRootDirectory
                : PortableRootDirectory + Path.DirectorySeparatorChar;

            if (normalizedInput.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            {
                return normalizedInput[rootWithSep.Length..].Replace('\\', '/');
            }

            return normalizedInput;
        }
        catch
        {
            return fullOrRelativePath;
        }
    }

    public string ResolveFontPath(string? storedPath)
    {
        if (string.IsNullOrWhiteSpace(storedPath))
        {
            return string.Empty;
        }

        try
        {
            if (Path.IsPathRooted(storedPath))
            {
                return Path.GetFullPath(storedPath);
            }

            string normalizedRel = storedPath.Replace('/', Path.DirectorySeparatorChar)
                .TrimStart(Path.DirectorySeparatorChar);
            return Path.GetFullPath(Path.Combine(PortableRootDirectory, normalizedRel));
        }
        catch
        {
            return storedPath;
        }
    }

    private static float ClampScale(float value) => Math.Clamp(value, 0.25f, 3.0f);
    private static float ClampLineHeight(float value) => Math.Clamp(value, 0.35f, 2.5f);
}
