using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace AnyFontUnity.Core.Detection;

/// <summary>
/// Extracts Unity engine version and estimated release year across serialized asset headers,
/// packed UnityFS bundles (data.unity3d), and PE file version info.
/// </summary>
public static partial class UnityVersionReader
{
    private const int HeaderReadLimit = 256;

    [GeneratedRegex(@"(?<major>\d+)\.(?<minor>\d+)\.(?<patch>\d+)(?<type>[abfp])(?<num>\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex FullUnityVersionRegex();

    [GeneratedRegex(@"(?<major>\d+)\.(?<minor>\d+)\.(?<patch>\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex ShortUnityVersionRegex();

    /// <summary>
    /// Detects the Unity version using a 4-tier fallback chain covering loose assets, packed UnityFS bundles, and PE metadata.
    /// </summary>
    public static UnityVersionInfo DetectVersion(string gameDir, string dataDir, string exePath)
    {
        (string FileName, UnityVersionSource Source)[] serializedCandidates =
        [
            (Path.Combine(dataDir, "globalgamemanagers"), UnityVersionSource.GlobalGameManagers),
            (Path.Combine(dataDir, "mainData"), UnityVersionSource.MainData),
            (Path.Combine(dataDir, "level0"), UnityVersionSource.Level0)
        ];

        foreach (var (filePath, source) in serializedCandidates)
        {
            if (TryReadFromSerializedFile(filePath, out string? raw) && raw is not null)
            {
                return ParseVersion(raw, source);
            }
        }

        string dataUnity3dPath = Path.Combine(dataDir, "data.unity3d");
        if (TryReadFromUnityBundle(dataUnity3dPath, out string? bundleRaw) && bundleRaw is not null)
        {
            return ParseVersion(bundleRaw, UnityVersionSource.DataUnity3d);
        }

        string unityPlayerPath = Path.Combine(gameDir, "UnityPlayer.dll");
        if (TryReadFromFileVersionInfo(unityPlayerPath, out string? playerRaw) && playerRaw is not null)
        {
            return ParseVersion(playerRaw, UnityVersionSource.UnityPlayerDll);
        }

        if (TryReadFromFileVersionInfo(exePath, out string? exeRaw) && exeRaw is not null)
        {
            return ParseVersion(exeRaw, UnityVersionSource.ExecutableFileVersion);
        }

        return UnityVersionInfo.Unknown;
    }

    internal static bool TryReadFromSerializedFile(string filePath, out string? version)
    {
        version = null;
        if (!File.Exists(filePath))
        {
            return false;
        }

        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return TryReadFromSerializedFile(stream, out version);
        }
        catch
        {
            return false;
        }
    }

    internal static bool TryReadFromSerializedFile(Stream stream, out string? version)
    {
        version = null;
        if (!stream.CanRead || !stream.CanSeek)
        {
            return false;
        }

        stream.Position = 0;
        byte[] buffer = new byte[Math.Min(HeaderReadLimit, (int)Math.Min(stream.Length, HeaderReadLimit))];
        int read = stream.Read(buffer, 0, buffer.Length);
        if (read < 24)
        {
            return false;
        }

        // SerializedFile formatVersion sits at offset 8 (big-endian uint32).
        uint formatVersion = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(8, 4));
        int stringOffset;
        if (formatVersion >= 22 && formatVersion <= 100)
        {
            stringOffset = 48; // Unity 2020+ SerializedFile large-file header
        }
        else if (formatVersion >= 9 && formatVersion < 22)
        {
            stringOffset = 20; // Unity 3.5..2019 SerializedFile header
        }
        else
        {
            return false;
        }

        if (stringOffset >= read)
        {
            return false;
        }

        string candidate = ReadNullTerminatedAscii(buffer.AsSpan(stringOffset, read - stringOffset));
        Match match = FullUnityVersionRegex().Match(candidate);
        if (!match.Success)
        {
            return false;
        }

        version = match.Value;
        return true;
    }

    internal static bool TryReadFromUnityBundle(string filePath, out string? version)
    {
        version = null;
        if (!File.Exists(filePath))
        {
            return false;
        }

        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return TryReadFromUnityBundle(stream, out version);
        }
        catch
        {
            return false;
        }
    }

    internal static bool TryReadFromUnityBundle(Stream stream, out string? version)
    {
        version = null;
        if (!stream.CanRead || !stream.CanSeek)
        {
            return false;
        }

        stream.Position = 0;
        byte[] buffer = new byte[Math.Min(HeaderReadLimit, (int)Math.Min(stream.Length, HeaderReadLimit))];
        int read = stream.Read(buffer, 0, buffer.Length);
        if (read < 20)
        {
            return false;
        }

        ReadOnlySpan<byte> span = buffer.AsSpan(0, read);
        int pos = 0;
        string signature = ReadNullTerminatedAscii(span, ref pos);
        if (signature is not ("UnityFS" or "UnityWeb" or "UnityRaw"))
        {
            return false;
        }

        if (pos + 4 > read)
        {
            return false;
        }

        pos += 4; // skip uint32 bundle formatVersion
        string playerVersion = ReadNullTerminatedAscii(span, ref pos);
        string engineVersion = pos < read ? ReadNullTerminatedAscii(span, ref pos) : string.Empty;

        Match match = FullUnityVersionRegex().Match(engineVersion);
        if (!match.Success)
        {
            match = FullUnityVersionRegex().Match(playerVersion);
        }

        if (!match.Success)
        {
            return false;
        }

        version = match.Value;
        return true;
    }

    internal static bool TryReadFromFileVersionInfo(string filePath, out string? version)
    {
        version = null;
        if (!File.Exists(filePath))
        {
            return false;
        }

        try
        {
            FileVersionInfo fvi = FileVersionInfo.GetVersionInfo(filePath);
            string[] candidates = [fvi.ProductVersion ?? string.Empty, fvi.FileVersion ?? string.Empty];
            foreach (string candidate in candidates)
            {
                Match full = FullUnityVersionRegex().Match(candidate);
                if (full.Success)
                {
                    version = full.Value;
                    return true;
                }
            }

            foreach (string candidate in candidates)
            {
                Match shortMatch = ShortUnityVersionRegex().Match(candidate);
                if (shortMatch.Success && int.TryParse(shortMatch.Groups["major"].Value, out int major) &&
                    (major == 5 || (major >= 2017 && major <= 2035) || major >= 6000))
                {
                    version = shortMatch.Value;
                    return true;
                }
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Parses a Unity version string such as <c>6000.3.24f1</c> or <c>2020.3.49f1</c> into structured metadata.
    /// </summary>
    public static UnityVersionInfo ParseVersion(string rawVersion, UnityVersionSource source)
    {
        if (string.IsNullOrWhiteSpace(rawVersion))
        {
            return UnityVersionInfo.Unknown;
        }

        Match fullMatch = FullUnityVersionRegex().Match(rawVersion);
        int major;
        int minor;
        int patch;
        string releaseType = string.Empty;
        int releaseNum = 0;
        string normalizedRaw;

        if (fullMatch.Success)
        {
            major = int.Parse(fullMatch.Groups["major"].Value);
            minor = int.Parse(fullMatch.Groups["minor"].Value);
            patch = int.Parse(fullMatch.Groups["patch"].Value);
            releaseType = fullMatch.Groups["type"].Value;
            releaseNum = int.Parse(fullMatch.Groups["num"].Value);
            normalizedRaw = fullMatch.Value;
        }
        else
        {
            Match shortMatch = ShortUnityVersionRegex().Match(rawVersion);
            if (!shortMatch.Success)
            {
                return UnityVersionInfo.Unknown with { Raw = rawVersion.Trim(), DisplayName = rawVersion.Trim(), Source = source };
            }

            major = int.Parse(shortMatch.Groups["major"].Value);
            minor = int.Parse(shortMatch.Groups["minor"].Value);
            patch = int.Parse(shortMatch.Groups["patch"].Value);
            normalizedRaw = shortMatch.Value;
        }

        (string displayName, int? estimatedYear) = FormatDisplayAndYear(normalizedRaw, major, minor);

        return new UnityVersionInfo(
            Raw: normalizedRaw,
            DisplayName: displayName,
            Major: major,
            Minor: minor,
            Patch: patch,
            ReleaseType: releaseType,
            ReleaseNumber: releaseNum,
            EstimatedReleaseYear: estimatedYear,
            Source: source);
    }

    private static (string DisplayName, int? EstimatedYear) FormatDisplayAndYear(string raw, int major, int minor)
    {
        if (major == 6000)
        {
            int year = minor switch
            {
                0 => 2024,
                <= 3 => 2025,
                _ => 2026
            };
            return ($"Unity 6.{minor} ({raw})", year);
        }

        if (major > 6000)
        {
            return ($"Unity {major / 1000}.{minor} ({raw})", 2026);
        }

        if (major is >= 2017 and <= 2035)
        {
            return ($"Unity {raw}", major);
        }

        if (major == 5)
        {
            int year = minor switch
            {
                <= 2 => 2015,
                <= 4 => 2016,
                _ => 2017
            };
            return ($"Unity {raw}", year);
        }

        if (major == 4)
        {
            int year = minor switch
            {
                <= 2 => 2012,
                <= 5 => 2013,
                _ => 2014
            };
            return ($"Unity {raw}", year);
        }

        return ($"Unity {raw}", null);
    }

    private static string ReadNullTerminatedAscii(ReadOnlySpan<byte> span)
    {
        int nul = span.IndexOf((byte)0);
        ReadOnlySpan<byte> slice = nul >= 0 ? span[..nul] : span;
        return Encoding.ASCII.GetString(slice);
    }

    private static string ReadNullTerminatedAscii(ReadOnlySpan<byte> span, ref int position)
    {
        if (position >= span.Length)
        {
            return string.Empty;
        }

        ReadOnlySpan<byte> remaining = span[position..];
        int nul = remaining.IndexOf((byte)0);
        if (nul < 0)
        {
            position = span.Length;
            return Encoding.ASCII.GetString(remaining);
        }

        position += nul + 1;
        return Encoding.ASCII.GetString(remaining[..nul]);
    }
}
