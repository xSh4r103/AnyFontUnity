using System.Text.Json;
using AnyFontUnity.Core.Detection;

namespace AnyFontUnity.Core.Management;

/// <summary>
/// Persisted library record for a Unity game managed by the UI.
/// </summary>
public sealed record GameLibraryEntry(
    string GameId,
    string DisplayName,
    string? CompanyName,
    string GameDirectory,
    string ExecutablePath,
    DateTimeOffset AddedAtUtc,
    DateTimeOffset LastScannedAtUtc);

/// <summary>
/// Serialized root document for <c>config/games.json</c>.
/// </summary>
public sealed record GameLibraryDocument(
    int SchemaVersion,
    IReadOnlyList<GameLibraryEntry> Games);

/// <summary>
/// Loads and atomically saves the user's Unity game library in <c>config/games.json</c>.
/// </summary>
public sealed class GameLibraryStore
{
    public const string GamesFileName = "games.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public GameLibraryStore(string configDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configDirectory);
        ConfigDirectory = Path.GetFullPath(configDirectory);
        GamesPath = Path.Combine(ConfigDirectory, GamesFileName);
    }

    public string ConfigDirectory { get; }
    public string GamesPath { get; }

    public IReadOnlyList<GameLibraryEntry> LoadAll()
    {
        if (!File.Exists(GamesPath))
        {
            return [];
        }

        try
        {
            string json = File.ReadAllText(GamesPath);
            GameLibraryDocument? doc = JsonSerializer.Deserialize<GameLibraryDocument>(json, JsonOptions);
            if (doc?.Games is null)
            {
                return [];
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var clean = new List<GameLibraryEntry>(doc.Games.Count);
            foreach (GameLibraryEntry entry in doc.Games)
            {
                if (string.IsNullOrWhiteSpace(entry.GameId) || string.IsNullOrWhiteSpace(entry.ExecutablePath))
                {
                    continue;
                }

                string normalizedExe = NormalizePathSafe(entry.ExecutablePath);
                if (!seen.Add(normalizedExe))
                {
                    continue;
                }

                clean.Add(entry with
                {
                    ExecutablePath = normalizedExe,
                    GameDirectory = string.IsNullOrWhiteSpace(entry.GameDirectory)
                        ? (Path.GetDirectoryName(normalizedExe) ?? string.Empty)
                        : NormalizePathSafe(entry.GameDirectory)
                });
            }

            return clean;
        }
        catch
        {
            return [];
        }
    }

    public void SaveAll(IEnumerable<GameLibraryEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        Directory.CreateDirectory(ConfigDirectory);

        var deduped = new List<GameLibraryEntry>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (GameLibraryEntry entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.GameId) || string.IsNullOrWhiteSpace(entry.ExecutablePath))
            {
                continue;
            }

            string normalizedExe = NormalizePathSafe(entry.ExecutablePath);
            if (!seenIds.Add(entry.GameId) || !seenPaths.Add(normalizedExe))
            {
                continue;
            }

            deduped.Add(entry);
        }

        var doc = new GameLibraryDocument(SchemaVersion: 1, Games: deduped);
        string json = JsonSerializer.Serialize(doc, JsonOptions);
        AppSettingsStore.WriteAtomicUtf8(GamesPath, json);
    }

    /// <summary>
    /// Adds a detected game or updates its metadata while preserving <see cref="GameLibraryEntry.AddedAtUtc"/>.
    /// </summary>
    public (GameLibraryEntry Entry, bool WasAdded) Upsert(UnityGameInfo gameInfo, DateTimeOffset? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(gameInfo);
        DateTimeOffset timestamp = nowUtc ?? DateTimeOffset.UtcNow;
        string normalizedExe = NormalizePathSafe(gameInfo.ExecutablePath);
        string normalizedDir = NormalizePathSafe(gameInfo.GameDirectory);

        var list = LoadAll().ToList();
        int existingIdx = list.FindIndex(e =>
            string.Equals(e.GameId, gameInfo.GameId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(NormalizePathSafe(e.ExecutablePath), normalizedExe, StringComparison.OrdinalIgnoreCase));

        GameLibraryEntry entry;
        bool wasAdded;

        if (existingIdx >= 0)
        {
            GameLibraryEntry previous = list[existingIdx];
            entry = new GameLibraryEntry(
                GameId: gameInfo.GameId,
                DisplayName: gameInfo.DisplayName,
                CompanyName: gameInfo.CompanyName,
                GameDirectory: normalizedDir,
                ExecutablePath: normalizedExe,
                AddedAtUtc: previous.AddedAtUtc,
                LastScannedAtUtc: timestamp);
            list[existingIdx] = entry;
            wasAdded = false;
        }
        else
        {
            entry = new GameLibraryEntry(
                GameId: gameInfo.GameId,
                DisplayName: gameInfo.DisplayName,
                CompanyName: gameInfo.CompanyName,
                GameDirectory: normalizedDir,
                ExecutablePath: normalizedExe,
                AddedAtUtc: timestamp,
                LastScannedAtUtc: timestamp);
            list.Add(entry);
            wasAdded = true;
        }

        SaveAll(list);
        return (entry, wasAdded);
    }

    public bool Remove(string gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId))
        {
            return false;
        }

        var list = LoadAll().ToList();
        int removed = list.RemoveAll(e => string.Equals(e.GameId, gameId, StringComparison.OrdinalIgnoreCase));
        if (removed == 0)
        {
            return false;
        }

        SaveAll(list);
        return true;
    }

    private static string NormalizePathSafe(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch
        {
            return path;
        }
    }
}
