using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace AnyFontUnity.Core.Management;

public enum ReleaseRelation
{
    Newer = 0,
    Current = 1,
    Older = 2
}

public sealed record GitHubReleaseEntry(
    string TagName,
    string NormalizedVersion,
    string Name,
    string Body,
    DateTimeOffset? PublishedAtUtc,
    bool IsPreRelease,
    string HtmlUrl,
    string? DownloadZipUrl,
    string? DownloadZipName,
    long? DownloadZipBytes,
    ReleaseRelation Relation);

public sealed record UpdateCheckResult(
    bool Success,
    string CurrentVersion,
    IReadOnlyList<GitHubReleaseEntry> Releases,
    GitHubReleaseEntry? LatestUpdate,
    string? ErrorMessage = null)
{
    public bool HasUpdate => Success && LatestUpdate is not null;
}

/// <summary>
/// Semantic version parser/comparer handling optional <c>v</c> prefixes and dot-separated pre-release labels.
/// </summary>
public readonly struct SemVersion : IComparable<SemVersion>
{
    private SemVersion(int major, int minor, int patch, string[] preReleaseTokens)
    {
        Major = major;
        Minor = minor;
        Patch = patch;
        PreReleaseTokens = preReleaseTokens;
    }

    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    public string[] PreReleaseTokens { get; }
    public bool IsPreRelease => PreReleaseTokens.Length > 0;

    public static bool TryParse(string? raw, out SemVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string s = raw.Trim();
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase))
        {
            s = s[1..].Trim();
        }

        int plusIdx = s.IndexOf('+');
        if (plusIdx >= 0)
        {
            s = s[..plusIdx];
        }

        string[] preParts = [];
        int dashIdx = s.IndexOf('-');
        if (dashIdx >= 0)
        {
            string pre = s[(dashIdx + 1)..];
            s = s[..dashIdx];
            if (!string.IsNullOrWhiteSpace(pre))
            {
                preParts = pre.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            }
        }

        string[] nums = s.Split('.', StringSplitOptions.TrimEntries);
        if (nums.Length is < 2 or > 4)
        {
            return false;
        }

        if (!int.TryParse(nums[0], out int major) || major < 0 ||
            !int.TryParse(nums[1], out int minor) || minor < 0)
        {
            return false;
        }

        int patch = 0;
        if (nums.Length >= 3 && (!int.TryParse(nums[2], out patch) || patch < 0))
        {
            return false;
        }

        version = new SemVersion(major, minor, patch, preParts);
        return true;
    }

    public int CompareTo(SemVersion other)
    {
        int c = Major.CompareTo(other.Major);
        if (c != 0) return c;

        c = Minor.CompareTo(other.Minor);
        if (c != 0) return c;

        c = Patch.CompareTo(other.Patch);
        if (c != 0) return c;

        // Stable release > Pre-release
        if (!IsPreRelease && !other.IsPreRelease) return 0;
        if (!IsPreRelease) return 1;
        if (!other.IsPreRelease) return -1;

        int max = Math.Max(PreReleaseTokens.Length, other.PreReleaseTokens.Length);
        for (int i = 0; i < max; i++)
        {
            if (i >= PreReleaseTokens.Length) return -1;
            if (i >= other.PreReleaseTokens.Length) return 1;

            string a = PreReleaseTokens[i];
            string b = other.PreReleaseTokens[i];
            bool aIsNum = int.TryParse(a, out int aNum);
            bool bIsNum = int.TryParse(b, out int bNum);

            if (aIsNum && bIsNum)
            {
                int nc = aNum.CompareTo(bNum);
                if (nc != 0) return nc;
            }
            else if (aIsNum != bIsNum)
            {
                // SemVer 2.0: numeric identifiers have lower precedence than non-numeric identifiers
                return aIsNum ? -1 : 1;
            }
            else
            {
                int sc = StringComparer.OrdinalIgnoreCase.Compare(a, b);
                if (sc != 0) return sc;
            }
        }

        return 0;
    }

    public override string ToString()
        => IsPreRelease
            ? $"{Major}.{Minor}.{Patch}-{string.Join('.', PreReleaseTokens)}"
            : $"{Major}.{Minor}.{Patch}";
}

/// <summary>
/// Checks GitHub Releases for AnyFontUnity, compares SemVer against the running version,
/// downloads portable release packages, and applies non-destructive in-place updates.
/// </summary>
public static class AppUpdateService
{
    public const string ReleasesApiUrl = "https://api.github.com/repos/xSh4r103/AnyFontUnity/releases?per_page=20";
    public const string ReleasesPageUrl = "https://github.com/xSh4r103/AnyFontUnity/releases";

    private static readonly string[] PreservedPortableFolders =
    [
        "config",
        "cache",
        "profiles",
        "fonts",
        "logs"
    ];

    public static async Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct = default)
    {
        using var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All
        };
        using var http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(12)
        };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("AnyFontUnity", SanitizeHeaderProductVersion(currentVersion)));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

        try
        {
            using HttpResponseMessage response = await http.GetAsync(ReleasesApiUrl, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new UpdateCheckResult(true, currentVersion, [], null);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(
                    Success: false,
                    CurrentVersion: currentVersion,
                    Releases: [],
                    LatestUpdate: null,
                    ErrorMessage: $"HTTP {(int)response.StatusCode} ({response.ReasonPhrase})");
            }

            string json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseReleasesJson(json, currentVersion);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, currentVersion, [], null, ex.Message);
        }
    }

    public static UpdateCheckResult ParseReleasesJson(string json, string currentVersion)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new UpdateCheckResult(true, currentVersion, [], null);
        }

        if (!SemVersion.TryParse(currentVersion, out SemVersion parsedCurrent))
        {
            return new UpdateCheckResult(false, currentVersion, [], null, $"Invalid current version: {currentVersion}");
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return new UpdateCheckResult(false, currentVersion, [], null, "Unexpected GitHub API payload.");
            }

            var parsedList = new List<(SemVersion Version, GitHubReleaseEntry Entry)>();

            foreach (JsonElement item in doc.RootElement.EnumerateArray())
            {
                if (item.TryGetProperty("draft", out JsonElement draftProp) && draftProp.ValueKind == JsonValueKind.True)
                {
                    continue;
                }

                string tag = GetStringProp(item, "tag_name");
                if (!SemVersion.TryParse(tag, out SemVersion entryVersion))
                {
                    continue;
                }

                string name = GetStringProp(item, "name");
                if (string.IsNullOrWhiteSpace(name))
                {
                    name = tag;
                }

                string body = GetStringProp(item, "body").Trim();
                bool isPreRelease = item.TryGetProperty("prerelease", out JsonElement preProp) && preProp.ValueKind == JsonValueKind.True;
                if (!isPreRelease && entryVersion.IsPreRelease)
                {
                    isPreRelease = true;
                }

                DateTimeOffset? publishedAt = null;
                string publishedRaw = GetStringProp(item, "published_at");
                if (!string.IsNullOrWhiteSpace(publishedRaw) && DateTimeOffset.TryParse(publishedRaw, out DateTimeOffset dt))
                {
                    publishedAt = dt;
                }

                string htmlUrl = GetStringProp(item, "html_url");
                if (string.IsNullOrWhiteSpace(htmlUrl))
                {
                    htmlUrl = ReleasesPageUrl;
                }

                (string? zipUrl, string? zipName, long? zipBytes) = PickBestZipAsset(item);

                int cmp = entryVersion.CompareTo(parsedCurrent);
                ReleaseRelation relation = cmp > 0
                    ? ReleaseRelation.Newer
                    : (cmp == 0 ? ReleaseRelation.Current : ReleaseRelation.Older);

                var entry = new GitHubReleaseEntry(
                    TagName: tag,
                    NormalizedVersion: entryVersion.ToString(),
                    Name: name,
                    Body: body,
                    PublishedAtUtc: publishedAt,
                    IsPreRelease: isPreRelease,
                    HtmlUrl: htmlUrl,
                    DownloadZipUrl: zipUrl,
                    DownloadZipName: zipName,
                    DownloadZipBytes: zipBytes,
                    Relation: relation);

                parsedList.Add((entryVersion, entry));
            }

            List<GitHubReleaseEntry> ordered = parsedList
                .OrderByDescending(x => x.Version)
                .Select(x => x.Entry)
                .ToList();

            GitHubReleaseEntry? latestUpdate = ordered.FirstOrDefault(r => r.Relation == ReleaseRelation.Newer);
            return new UpdateCheckResult(true, currentVersion, ordered, latestUpdate);
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, currentVersion, [], null, ex.Message);
        }
    }

    public static async Task<string> DownloadAndExtractUpdateAsync(
        GitHubReleaseEntry release,
        IProgress<double>? progress,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(release);
        if (string.IsNullOrWhiteSpace(release.DownloadZipUrl))
        {
            throw new InvalidOperationException("No downloadable .zip asset is attached to this release.");
        }

        string tempRoot = GetUpdateWorkspaceDirectory();
        if (Directory.Exists(tempRoot))
        {
            Directory.Delete(tempRoot, recursive: true);
        }

        Directory.CreateDirectory(tempRoot);
        string zipPath = Path.Combine(tempRoot, string.IsNullOrWhiteSpace(release.DownloadZipName) ? "update.zip" : release.DownloadZipName);
        string extractDir = Path.Combine(tempRoot, "staged");

        using var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All
        };
        using var http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMinutes(5)
        };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("AnyFontUnity", SanitizeHeaderProductVersion(BuildInfo.Version)));

        using (HttpResponseMessage response = await http.GetAsync(release.DownloadZipUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            long? totalBytes = response.Content.Headers.ContentLength ?? release.DownloadZipBytes;

            await using Stream remoteStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var fileStream = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

            byte[] buffer = new byte[81920];
            long received = 0;
            int bytesRead;
            while ((bytesRead = await remoteStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct).ConfigureAwait(false);
                received += bytesRead;

                if (totalBytes is > 0)
                {
                    double pct = Math.Clamp((double)received / totalBytes.Value * 100.0, 0.0, 99.0);
                    progress?.Report(pct);
                }
            }
        }

        ct.ThrowIfCancellationRequested();
        ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);
        progress?.Report(100.0);

        return FindExtractedPayloadRoot(extractDir);
    }

    public static string FindExtractedPayloadRoot(string extractDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(extractDir);
        string fullRoot = Path.GetFullPath(extractDir);
        if (!Directory.Exists(fullRoot))
        {
            throw new DirectoryNotFoundException($"Extracted directory not found: {fullRoot}");
        }

        if (File.Exists(Path.Combine(fullRoot, "AnyFontUnity.exe")))
        {
            return fullRoot;
        }

        foreach (string subDir in Directory.EnumerateDirectories(fullRoot))
        {
            if (File.Exists(Path.Combine(subDir, "AnyFontUnity.exe")))
            {
                return subDir;
            }
        }

        throw new InvalidDataException("Update package does not contain AnyFontUnity.exe.");
    }

    public static void LaunchPortableUpdaterScript(string stagedPayloadDir, string targetInstallDir, int currentProcessId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stagedPayloadDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetInstallDir);

        string tempRoot = GetUpdateWorkspaceDirectory();
        Directory.CreateDirectory(tempRoot);
        string scriptPath = Path.Combine(tempRoot, "apply_update.ps1");

        string escapedPayload = EscapePsSingleQuotes(Path.GetFullPath(stagedPayloadDir));
        string escapedTarget = EscapePsSingleQuotes(Path.GetFullPath(targetInstallDir));
        string escapedTempRoot = EscapePsSingleQuotes(Path.GetFullPath(tempRoot));
        string preservedArray = string.Join(", ", PreservedPortableFolders.Select(f => $"'{f}'"));

        string script = $$"""
$ErrorActionPreference = 'Stop'
$targetPid = {{currentProcessId}}
$payloadRoot = '{{escapedPayload}}'
$targetDir = '{{escapedTarget}}'
$tempRoot = '{{escapedTempRoot}}'
$preservedDirs = @({{preservedArray}})

# Wait cleanly for AnyFontUnity.exe to release file locks before swapping files.
for ($i = 0; $i -lt 60; $i++) {
    if (-not (Get-Process -Id $targetPid -ErrorAction SilentlyContinue)) { break }
    Start-Sleep -Milliseconds 250
}

Get-ChildItem -Path $payloadRoot -Recurse -File | ForEach-Object {
    $rel = $_.FullName.Substring($payloadRoot.Length).TrimStart('\', '/')
    $firstSeg = ($rel -split '[\\/]', 2)[0]
    if ($preservedDirs -contains $firstSeg.ToLowerInvariant()) {
        return
    }

    $destFile = Join-Path $targetDir $rel
    $destParent = Split-Path $destFile -Parent
    if (-not (Test-Path $destParent)) {
        New-Item -ItemType Directory -Path $destParent -Force | Out-Null
    }

    for ($attempt = 0; $attempt -lt 10; $attempt++) {
        try {
            Copy-Item -Path $_.FullName -Destination $destFile -Force
            break
        }
        catch {
            if ($attempt -ge 9) { throw }
            Start-Sleep -Milliseconds 300
        }
    }
}

$exePath = Join-Path $targetDir 'AnyFontUnity.exe'
if (Test-Path $exePath) {
    Start-Process -FilePath $exePath -WorkingDirectory $targetDir | Out-Null
}

Start-Sleep -Milliseconds 500
try { Remove-Item -Path $tempRoot -Recurse -Force -ErrorAction SilentlyContinue } catch {}
""";

        File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        });
    }

    private static string GetUpdateWorkspaceDirectory()
        => Path.Combine(Path.GetTempPath(), "AnyFontUnity_Update");

    private static (string? Url, string? Name, long? Bytes) PickBestZipAsset(JsonElement releaseItem)
    {
        if (!releaseItem.TryGetProperty("assets", out JsonElement assetsProp) || assetsProp.ValueKind != JsonValueKind.Array)
        {
            return (null, null, null);
        }

        string? fallbackUrl = null;
        string? fallbackName = null;
        long? fallbackBytes = null;

        foreach (JsonElement asset in assetsProp.EnumerateArray())
        {
            string name = GetStringProp(asset, "name");
            string url = GetStringProp(asset, "browser_download_url");
            long? size = asset.TryGetProperty("size", out JsonElement sizeProp) && sizeProp.TryGetInt64(out long s) ? s : null;

            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url) ||
                !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (name.Contains("portable", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("win-x64", StringComparison.OrdinalIgnoreCase))
            {
                return (url, name, size);
            }

            fallbackUrl ??= url;
            fallbackName ??= name;
            fallbackBytes ??= size;
        }

        return (fallbackUrl, fallbackName, fallbackBytes);
    }

    private static string GetStringProp(JsonElement obj, string propName)
        => obj.TryGetProperty(propName, out JsonElement prop) && prop.ValueKind == JsonValueKind.String
            ? (prop.GetString() ?? string.Empty)
            : string.Empty;

    private static string EscapePsSingleQuotes(string value)
        => value.Replace("'", "''", StringComparison.Ordinal);

    private static string SanitizeHeaderProductVersion(string version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return "2.0.0";
        }

        string cleaned = new(version.Where(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_').ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "2.0.0" : cleaned;
    }
}
