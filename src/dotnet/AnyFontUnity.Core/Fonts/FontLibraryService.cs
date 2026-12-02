using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using AnyFontUnity.Core.Extraction;

namespace AnyFontUnity.Core.Fonts;

/// <summary>
/// Indexes portable starter fonts, downloaded OFL language packs, custom imported fonts,
/// and installed Windows system fonts with real <c>cmap</c> glyph coverage analysis.
/// </summary>
public sealed class FontLibraryService
{
    private readonly bool _includeWindowsFonts;

    public FontLibraryService(string portableFontsRoot, bool includeWindowsFonts = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(portableFontsRoot);
        PortableFontsRoot = Path.GetFullPath(portableFontsRoot);
        CustomFontsDirectory = Path.Combine(PortableFontsRoot, "custom");
        PacksRootDirectory = Path.Combine(PortableFontsRoot, "packs");
        _includeWindowsFonts = includeWindowsFonts;
    }

    public string PortableFontsRoot { get; }
    public string CustomFontsDirectory { get; }
    public string PacksRootDirectory { get; }

    public IReadOnlyList<LibraryFontItem> ScanLibrary(CancellationToken ct = default)
    {
        var results = new List<LibraryFontItem>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Tier A: Top-level portable starter fonts (fonts/*.ttf|otf)
        if (Directory.Exists(PortableFontsRoot))
        {
            ScanDirectory(
                PortableFontsRoot,
                SearchOption.TopDirectoryOnly,
                FontSourceKind.PortableStarter,
                packIdSelector: null,
                seenPaths,
                results,
                ct);
        }

        // Tier B: Downloaded OFL language packs (fonts/packs/<packId>/*.ttf|otf)
        if (Directory.Exists(PacksRootDirectory))
        {
            foreach (string packDir in Directory.EnumerateDirectories(PacksRootDirectory))
            {
                ct.ThrowIfCancellationRequested();
                string packId = Path.GetFileName(packDir);
                ScanDirectory(
                    packDir,
                    SearchOption.AllDirectories,
                    FontSourceKind.LanguagePack,
                    _ => packId,
                    seenPaths,
                    results,
                    ct);
            }
        }

        // Tier C1: Portable custom dropped/imported fonts (fonts/custom/*.ttf|otf)
        if (Directory.Exists(CustomFontsDirectory))
        {
            ScanDirectory(
                CustomFontsDirectory,
                SearchOption.AllDirectories,
                FontSourceKind.Custom,
                packIdSelector: null,
                seenPaths,
                results,
                ct);
        }

        // Tier C2: Windows System & User Fonts
        if (_includeWindowsFonts)
        {
            string winFonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            if (!string.IsNullOrWhiteSpace(winFonts) && Directory.Exists(winFonts))
            {
                ScanDirectory(
                    winFonts,
                    SearchOption.TopDirectoryOnly,
                    FontSourceKind.WindowsSystem,
                    packIdSelector: null,
                    seenPaths,
                    results,
                    ct);
            }

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData))
            {
                string userFonts = Path.Combine(localAppData, "Microsoft", "Windows", "Fonts");
                if (Directory.Exists(userFonts))
                {
                    ScanDirectory(
                        userFonts,
                        SearchOption.TopDirectoryOnly,
                        FontSourceKind.WindowsSystem,
                        packIdSelector: null,
                        seenPaths,
                        results,
                        ct);
                }
            }
        }

        results.Sort((a, b) =>
        {
            int srcCmp = a.Source.CompareTo(b.Source);
            return srcCmp != 0 ? srcCmp : StringComparer.OrdinalIgnoreCase.Compare(a.DisplayName, b.DisplayName);
        });

        return results;
    }

    /// <summary>
    /// Validates an external <c>.ttf</c>/<c>.otf</c> file by SFNT signature and copies it into <c>fonts/custom/</c>.
    /// </summary>
    public LibraryFontItem ImportCustomFont(string sourceFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFilePath);
        string fullSource = Path.GetFullPath(sourceFilePath);
        if (!File.Exists(fullSource))
        {
            throw new FileNotFoundException("Font file not found.", fullSource);
        }

        byte[] header = new byte[16];
        using (FileStream fs = File.OpenRead(fullSource))
        {
            int read = fs.Read(header, 0, header.Length);
            if (read < 16)
            {
                throw new InvalidDataException($"File '{Path.GetFileName(fullSource)}' is too small to be a valid OpenType/TrueType font.");
            }
        }

        string? detectedExt = FontFileHelper.DetectFontExtension(header);
        if (detectedExt is not (".ttf" or ".otf"))
        {
            throw new InvalidDataException($"Unsupported font format in '{Path.GetFileName(fullSource)}'. Only standalone .ttf and .otf files are supported.");
        }

        Directory.CreateDirectory(CustomFontsDirectory);

        string baseName = FontFileHelper.SanitizeFolderSegment(Path.GetFileNameWithoutExtension(fullSource));
        string targetPath = Path.Combine(CustomFontsDirectory, $"{baseName}{detectedExt}");

        int suffix = 2;
        while (File.Exists(targetPath) && !FilesHaveIdenticalBytes(fullSource, targetPath))
        {
            targetPath = Path.Combine(CustomFontsDirectory, $"{baseName}_{suffix}{detectedExt}");
            suffix++;
        }

        if (!File.Exists(targetPath))
        {
            File.Copy(fullSource, targetPath, overwrite: false);
        }

        return BuildItem(targetPath, FontSourceKind.Custom, packId: null);
    }

    /// <summary>
    /// Reads the human-readable font name from the OpenType <c>name</c> table (NameID 4 Full Name, fallback NameID 1 Family).
    /// </summary>
    public static string ReadFontDisplayName(string fontFilePath)
    {
        if (string.IsNullOrWhiteSpace(fontFilePath) || !File.Exists(fontFilePath))
        {
            return string.Empty;
        }

        string fallback = Path.GetFileNameWithoutExtension(fontFilePath);

        try
        {
            byte[] data = File.ReadAllBytes(fontFilePath);
            ReadOnlySpan<byte> span = data;
            if (span.Length < 12)
            {
                return fallback;
            }

            uint sfntVersion = BinaryPrimitives.ReadUInt32BigEndian(span[..4]);
            bool isSfnt = sfntVersion is 0x00010000 or 0x4F54544F or 0x74727565 or 0x74797031;
            if (!isSfnt)
            {
                return fallback;
            }

            ushort numTables = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(4, 2));
            if (12 + numTables * 16 > span.Length)
            {
                return fallback;
            }

            int nameOffset = -1;
            int nameLength = 0;
            for (int i = 0; i < numTables; i++)
            {
                int recOffset = 12 + i * 16;
                uint tag = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(recOffset, 4));
                if (tag == 0x6E616D65) // 'name'
                {
                    uint off = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(recOffset + 8, 4));
                    uint len = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(recOffset + 12, 4));
                    if (off < (uint)span.Length && len >= 6 && off + len <= (uint)span.Length)
                    {
                        nameOffset = (int)off;
                        nameLength = (int)len;
                    }

                    break;
                }
            }

            if (nameOffset < 0)
            {
                return fallback;
            }

            ReadOnlySpan<byte> nameTable = span.Slice(nameOffset, nameLength);
            ushort count = BinaryPrimitives.ReadUInt16BigEndian(nameTable.Slice(2, 2));
            ushort stringOffset = BinaryPrimitives.ReadUInt16BigEndian(nameTable.Slice(4, 2));

            if (6 + count * 12 > nameTable.Length || stringOffset > nameTable.Length)
            {
                return fallback;
            }

            string? bestName = null;
            int bestScore = -1;

            for (int i = 0; i < count; i++)
            {
                int rec = 6 + i * 12;
                ushort platformId = BinaryPrimitives.ReadUInt16BigEndian(nameTable.Slice(rec, 2));
                ushort encodingId = BinaryPrimitives.ReadUInt16BigEndian(nameTable.Slice(rec + 2, 2));
                ushort languageId = BinaryPrimitives.ReadUInt16BigEndian(nameTable.Slice(rec + 4, 2));
                ushort nameId = BinaryPrimitives.ReadUInt16BigEndian(nameTable.Slice(rec + 6, 2));
                ushort length = BinaryPrimitives.ReadUInt16BigEndian(nameTable.Slice(rec + 8, 2));
                ushort offset = BinaryPrimitives.ReadUInt16BigEndian(nameTable.Slice(rec + 10, 2));

                if (nameId is not (1 or 4 or 16))
                {
                    continue;
                }

                int absStrStart = stringOffset + offset;
                if (length == 0 || absStrStart + length > nameTable.Length)
                {
                    continue;
                }

                ReadOnlySpan<byte> rawBytes = nameTable.Slice(absStrStart, length);
                string? decoded = DecodeNameString(platformId, encodingId, rawBytes);
                if (string.IsNullOrWhiteSpace(decoded))
                {
                    continue;
                }

                int score = (nameId == 4 ? 100 : nameId == 16 ? 80 : 60)
                            + (platformId == 3 && encodingId == 1 ? 30 : platformId == 0 ? 20 : 5)
                            + (languageId == 0x0409 ? 10 : 0);

                if (score > bestScore)
                {
                    bestScore = score;
                    bestName = decoded.Trim();
                }
            }

            return !string.IsNullOrWhiteSpace(bestName) ? bestName : fallback;
        }
        catch
        {
            return fallback;
        }
    }

    private void ScanDirectory(
        string directory,
        SearchOption searchOption,
        FontSourceKind sourceKind,
        Func<string, string?>? packIdSelector,
        HashSet<string> seenPaths,
        List<LibraryFontItem> results,
        CancellationToken ct)
    {
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(directory, "*.*", searchOption);
        }
        catch
        {
            return;
        }

        foreach (string file in files)
        {
            ct.ThrowIfCancellationRequested();
            string ext = Path.GetExtension(file);
            if (!ext.Equals(".ttf", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".otf", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string fullPath = Path.GetFullPath(file);
            if (!seenPaths.Add(fullPath))
            {
                continue;
            }

            string? packId = packIdSelector?.Invoke(fullPath);
            results.Add(BuildItem(fullPath, sourceKind, packId));
        }
    }

    private LibraryFontItem BuildItem(string fullPath, FontSourceKind sourceKind, string? packId)
    {
        string displayName = ReadFontDisplayName(fullPath);
        HashSet<int> codepoints = FontCoverageAnalyzer.ReadSupportedCodepointsFromFontFile(fullPath);
        FontCoverageReport coverage = FontCoverageAnalyzer.Analyze(codepoints);

        List<string> supportedLangs = coverage.Languages
            .Where(l => l.Status == LanguageSupportStatus.Supported)
            .Select(l => l.Code)
            .ToList();

        string? relativePortable = ToRelativePortableFontPath(fullPath);
        string id = ComputePathId(fullPath);
        string? styleCategory = InferStyleCategory(Path.GetFileNameWithoutExtension(fullPath), displayName);

        return new LibraryFontItem(
            Id: id,
            DisplayName: displayName,
            FilePath: fullPath,
            RelativePortablePath: relativePortable,
            Source: sourceKind,
            PackId: packId,
            StyleCategory: styleCategory,
            SupportedLanguageCodes: supportedLangs,
            Coverage: coverage);
    }

    private string? ToRelativePortableFontPath(string fullPath)
    {
        string rootWithSep = PortableFontsRoot.EndsWith(Path.DirectorySeparatorChar)
            ? PortableFontsRoot
            : PortableFontsRoot + Path.DirectorySeparatorChar;

        if (!fullPath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string relInsideFonts = fullPath[rootWithSep.Length..].Replace('\\', '/');
        return $"fonts/{relInsideFonts}";
    }

    private static string InferStyleCategory(string fileName, string displayName)
    {
        string combined = $"{fileName} {displayName}";
        if (combined.Contains("Pixel", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("PressStart", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("DotGothic", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("VT323", StringComparison.OrdinalIgnoreCase))
        {
            return "Pixel";
        }

        if (combined.Contains("Mono", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Consola", StringComparison.OrdinalIgnoreCase))
        {
            return "Mono";
        }

        if (combined.Contains("Serif", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Batang", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("XiaoWei", StringComparison.OrdinalIgnoreCase))
        {
            return "Serif";
        }

        if (combined.Contains("Caveat", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Hand", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("SingleDay", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Yusei", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("MaShanZheng", StringComparison.OrdinalIgnoreCase))
        {
            return "Handwritten";
        }

        if (combined.Contains("KuaiLe", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("GothicOne", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("BlackHan", StringComparison.OrdinalIgnoreCase))
        {
            return "Display";
        }

        return "Sans";
    }

    private static string? DecodeNameString(ushort platformId, ushort encodingId, ReadOnlySpan<byte> rawBytes)
    {
        if (platformId == 0 || (platformId == 3 && encodingId is 1 or 10))
        {
            return Encoding.BigEndianUnicode.GetString(rawBytes);
        }

        if (platformId == 1 && encodingId == 0)
        {
            return Encoding.ASCII.GetString(rawBytes);
        }

        return null;
    }

    private static string ComputePathId(string fullPath)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(fullPath.ToLowerInvariant()));
        return Convert.ToHexString(hash[..6]).ToLowerInvariant();
    }

    private static bool FilesHaveIdenticalBytes(string pathA, string pathB)
    {
        try
        {
            var infoA = new FileInfo(pathA);
            var infoB = new FileInfo(pathB);
            if (infoA.Length != infoB.Length)
            {
                return false;
            }

            byte[] hashA = SHA256.HashData(File.ReadAllBytes(pathA));
            byte[] hashB = SHA256.HashData(File.ReadAllBytes(pathB));
            return hashA.AsSpan().SequenceEqual(hashB);
        }
        catch
        {
            return false;
        }
    }
}
