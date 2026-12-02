using System.Net.Http;
using AnyFontUnity.Core.Extraction;

namespace AnyFontUnity.Core.Fonts;

public sealed record FontPackFileSpec(
    string FileName,
    string DisplayName,
    string StyleTag,
    string DownloadUrl,
    long ApproxSizeKb);

public sealed record FontPackDefinition(
    string PackId,
    string TitleKey,
    string DescriptionKey,
    IReadOnlyList<string> LanguageCodes,
    IReadOnlyList<FontPackFileSpec> Fonts);

public sealed record FontPackStatus(
    FontPackDefinition Definition,
    int InstalledCount,
    int TotalCount,
    long InstalledBytes)
{
    public bool IsInstalled => TotalCount > 0 && InstalledCount >= TotalCount;
    public bool IsPartiallyInstalled => InstalledCount > 0 && InstalledCount < TotalCount;
    public long TotalApproxSizeKb => Definition.Fonts.Sum(f => f.ApproxSizeKb);
}

public sealed record FontPackDownloadProgress(
    string PackId,
    string CurrentFontName,
    int CompletedFiles,
    int TotalFiles,
    double Fraction);

/// <summary>
/// Manages balanced 1-click OFL Language Font Packs downloaded directly into portable
/// <c>fonts/packs/&lt;packId&gt;/</c> without modifying Windows system fonts.
/// </summary>
public sealed class FontPackService
{
    private static readonly HttpClient SharedHttpClient = new()
    {
        Timeout = TimeSpan.FromMinutes(3)
    };

    private static readonly IReadOnlyList<FontPackDefinition> PackDefinitions =
    [
        new(
            PackId: "latin-vn-ru",
            TitleKey: "FontPacks.Pack.LatinVnRu.Title",
            DescriptionKey: "FontPacks.Pack.LatinVnRu.Desc",
            LanguageCodes: ["en", "vi", "ru"],
            Fonts:
            [
                new("NotoSans[wdth,wght].ttf", "Noto Sans", "Sans", "https://raw.githubusercontent.com/google/fonts/main/ofl/notosans/NotoSans%5Bwdth%2Cwght%5D.ttf", 2001),
                new("NotoSerif[wdth,wght].ttf", "Noto Serif", "Serif", "https://raw.githubusercontent.com/google/fonts/main/ofl/notoserif/NotoSerif%5Bwdth%2Cwght%5D.ttf", 1843),
                new("BeVietnamPro-Regular.ttf", "Be Vietnam Pro", "UI Sans", "https://raw.githubusercontent.com/google/fonts/main/ofl/bevietnampro/BeVietnamPro-Regular.ttf", 130),
                new("PressStart2P-Regular.ttf", "Press Start 2P", "Pixel", "https://raw.githubusercontent.com/google/fonts/main/ofl/pressstart2p/PressStart2P-Regular.ttf", 115),
                new("Caveat[wght].ttf", "Caveat", "Handwritten", "https://raw.githubusercontent.com/google/fonts/main/ofl/caveat/Caveat%5Bwght%5D.ttf", 394),
                new("JetBrainsMono[wght].ttf", "JetBrains Mono", "Mono", "https://raw.githubusercontent.com/google/fonts/main/ofl/jetbrainsmono/JetBrainsMono%5Bwght%5D.ttf", 183)
            ]),

        new(
            PackId: "rpg-fantasy",
            TitleKey: "FontPacks.Pack.RpgFantasy.Title",
            DescriptionKey: "FontPacks.Pack.RpgFantasy.Desc",
            LanguageCodes: ["en", "vi", "ru"],
            Fonts:
            [
                new("CormorantGaramond[wght].ttf", "Cormorant Garamond", "Fantasy Serif", "https://raw.githubusercontent.com/google/fonts/main/ofl/cormorantgaramond/CormorantGaramond%5Bwght%5D.ttf", 1168),
                new("PlayfairDisplay[wght].ttf", "Playfair Display", "Title Serif", "https://raw.githubusercontent.com/google/fonts/main/ofl/playfairdisplay/PlayfairDisplay%5Bwght%5D.ttf", 294),
                new("Spectral-Regular.ttf", "Spectral", "Book Serif", "https://raw.githubusercontent.com/google/fonts/main/ofl/spectral/Spectral-Regular.ttf", 255),
                new("EBGaramond[wght].ttf", "EB Garamond", "Classic Serif", "https://raw.githubusercontent.com/google/fonts/main/ofl/ebgaramond/EBGaramond%5Bwght%5D.ttf", 831),
                new("Lora[wght].ttf", "Lora", "RPG Serif", "https://raw.githubusercontent.com/google/fonts/main/ofl/lora/Lora%5Bwght%5D.ttf", 207),
                new("Cinzel[wght].ttf", "Cinzel", "Engraved Display", "https://raw.githubusercontent.com/google/fonts/main/ofl/cinzel/Cinzel%5Bwght%5D.ttf", 123)
            ]),

        new(
            PackId: "pixel-retro",
            TitleKey: "FontPacks.Pack.PixelRetro.Title",
            DescriptionKey: "FontPacks.Pack.PixelRetro.Desc",
            LanguageCodes: ["en", "vi", "ru"],
            Fonts:
            [
                new("PressStart2P-Regular.ttf", "Press Start 2P", "Pixel", "https://raw.githubusercontent.com/google/fonts/main/ofl/pressstart2p/PressStart2P-Regular.ttf", 115),
                new("VT323-Regular.ttf", "VT323", "CRT Mono", "https://raw.githubusercontent.com/google/fonts/main/ofl/vt323/VT323-Regular.ttf", 150),
                new("PixelifySans[wght].ttf", "Pixelify Sans", "Modern Pixel", "https://raw.githubusercontent.com/google/fonts/main/ofl/pixelifysans/PixelifySans%5Bwght%5D.ttf", 77),
                new("Silkscreen-Regular.ttf", "Silkscreen", "Small Pixel", "https://raw.githubusercontent.com/google/fonts/main/ofl/silkscreen/Silkscreen-Regular.ttf", 31),
                new("Handjet[ELGR,ELSH,wght].ttf", "Handjet", "Dot Pixel", "https://raw.githubusercontent.com/google/fonts/main/ofl/handjet/Handjet%5BELGR%2CELSH%2Cwght%5D.ttf", 277)
            ]),

        new(
            PackId: "scifi-tech",
            TitleKey: "FontPacks.Pack.SciFiTech.Title",
            DescriptionKey: "FontPacks.Pack.SciFiTech.Desc",
            LanguageCodes: ["en", "vi", "ru"],
            Fonts:
            [
                new("ChakraPetch-Regular.ttf", "Chakra Petch", "Mecha UI", "https://raw.githubusercontent.com/google/fonts/main/ofl/chakrapetch/ChakraPetch-Regular.ttf", 77),
                new("Exo2[wght].ttf", "Exo 2", "Sci-Fi Sans", "https://raw.githubusercontent.com/google/fonts/main/ofl/exo2/Exo2%5Bwght%5D.ttf", 297),
                new("SpaceGrotesk[wght].ttf", "Space Grotesk", "Clean Tech", "https://raw.githubusercontent.com/google/fonts/main/ofl/spacegrotesk/SpaceGrotesk%5Bwght%5D.ttf", 133),
                new("Oxanium[wght].ttf", "Oxanium", "Futuristic", "https://raw.githubusercontent.com/google/fonts/main/ofl/oxanium/Oxanium%5Bwght%5D.ttf", 43),
                new("Jura[wght].ttf", "Jura", "HUD Tech", "https://raw.githubusercontent.com/google/fonts/main/ofl/jura/Jura%5Bwght%5D.ttf", 252),
                new("Orbitron[wght].ttf", "Orbitron", "Display Sci-Fi", "https://raw.githubusercontent.com/google/fonts/main/ofl/orbitron/Orbitron%5Bwght%5D.ttf", 38)
            ]),

        new(
            PackId: "handwritten-horror",
            TitleKey: "FontPacks.Pack.HandwrittenHorror.Title",
            DescriptionKey: "FontPacks.Pack.HandwrittenHorror.Desc",
            LanguageCodes: ["en", "vi", "ru"],
            Fonts:
            [
                new("PatrickHand-Regular.ttf", "Patrick Hand", "Handwritten", "https://raw.githubusercontent.com/google/fonts/main/ofl/patrickhand/PatrickHand-Regular.ttf", 210),
                new("Pangolin-Regular.ttf", "Pangolin", "Sketch Comic", "https://raw.githubusercontent.com/google/fonts/main/ofl/pangolin/Pangolin-Regular.ttf", 580),
                new("AmaticSC-Regular.ttf", "Amatic SC", "Indie Tall", "https://raw.githubusercontent.com/google/fonts/main/ofl/amaticsc/AmaticSC-Regular.ttf", 148),
                new("BalsamiqSans-Regular.ttf", "Balsamiq Sans", "Casual Comic", "https://raw.githubusercontent.com/google/fonts/main/ofl/balsamiqsans/BalsamiqSans-Regular.ttf", 398),
                new("Creepster-Regular.ttf", "Creepster", "Horror Display", "https://raw.githubusercontent.com/google/fonts/main/ofl/creepster/Creepster-Regular.ttf", 61),
                new("MarckScript-Regular.ttf", "Marck Script", "Diary Script", "https://raw.githubusercontent.com/google/fonts/main/ofl/marckscript/MarckScript-Regular.ttf", 82)
            ]),

        new(
            PackId: "chinese",
            TitleKey: "FontPacks.Pack.Chinese.Title",
            DescriptionKey: "FontPacks.Pack.Chinese.Desc",
            LanguageCodes: ["zh-CN"],
            Fonts:
            [
                new("NotoSansSC[wght].ttf", "Noto Sans SC", "Sans", "https://raw.githubusercontent.com/google/fonts/main/ofl/notosanssc/NotoSansSC%5Bwght%5D.ttf", 17356),
                new("NotoSerifSC[wght].ttf", "Noto Serif SC", "Serif", "https://raw.githubusercontent.com/google/fonts/main/ofl/notoserifsc/NotoSerifSC%5Bwght%5D.ttf", 24537),
                new("ZCOOLKuaiLe-Regular.ttf", "ZCOOL KuaiLe", "Display", "https://raw.githubusercontent.com/google/fonts/main/ofl/zcoolkuaile/ZCOOLKuaiLe-Regular.ttf", 1479),
                new("ZCOOLXiaoWei-Regular.ttf", "ZCOOL XiaoWei", "Serif Display", "https://raw.githubusercontent.com/google/fonts/main/ofl/zcoolxiaowei/ZCOOLXiaoWei-Regular.ttf", 6166),
                new("MaShanZheng-Regular.ttf", "Ma Shan Zheng", "Calligraphy", "https://raw.githubusercontent.com/google/fonts/main/ofl/mashanzheng/MaShanZheng-Regular.ttf", 5721),
                new("ZCOOLQingKeHuangYou-Regular.ttf", "ZCOOL QingKe HuangYou", "UI Rounded", "https://raw.githubusercontent.com/google/fonts/main/ofl/zcoolqingkehuangyou/ZCOOLQingKeHuangYou-Regular.ttf", 8133),
                new("LiuJianMaoCao-Regular.ttf", "Liu Jian Mao Cao", "Brush Script", "https://raw.githubusercontent.com/google/fonts/main/ofl/liujianmaocao/LiuJianMaoCao-Regular.ttf", 4836)
            ]),

        new(
            PackId: "japanese",
            TitleKey: "FontPacks.Pack.Japanese.Title",
            DescriptionKey: "FontPacks.Pack.Japanese.Desc",
            LanguageCodes: ["ja"],
            Fonts:
            [
                new("NotoSansJP[wght].ttf", "Noto Sans JP", "Sans", "https://raw.githubusercontent.com/google/fonts/main/ofl/notosansjp/NotoSansJP%5Bwght%5D.ttf", 9365),
                new("NotoSerifJP[wght].ttf", "Noto Serif JP", "Serif", "https://raw.githubusercontent.com/google/fonts/main/ofl/notoserifjp/NotoSerifJP%5Bwght%5D.ttf", 13256),
                new("DotGothic16-Regular.ttf", "DotGothic16", "Pixel", "https://raw.githubusercontent.com/google/fonts/main/ofl/dotgothic16/DotGothic16-Regular.ttf", 2021),
                new("YuseiMagic-Regular.ttf", "Yusei Magic", "Handwritten", "https://raw.githubusercontent.com/google/fonts/main/ofl/yuseimagic/YuseiMagic-Regular.ttf", 3061),
                new("DelaGothicOne-Regular.ttf", "Dela Gothic One", "Bold Display", "https://raw.githubusercontent.com/google/fonts/main/ofl/delagothicone/DelaGothicOne-Regular.ttf", 2450),
                new("MPLUSRounded1c-Regular.ttf", "M PLUS Rounded 1c", "Rounded UI", "https://raw.githubusercontent.com/google/fonts/main/ofl/mplusrounded1c/MPLUSRounded1c-Regular.ttf", 3310),
                new("ReggaeOne-Regular.ttf", "Reggae One", "Game Title", "https://raw.githubusercontent.com/google/fonts/main/ofl/reggaeone/ReggaeOne-Regular.ttf", 2103)
            ]),

        new(
            PackId: "korean",
            TitleKey: "FontPacks.Pack.Korean.Title",
            DescriptionKey: "FontPacks.Pack.Korean.Desc",
            LanguageCodes: ["ko"],
            Fonts:
            [
                new("NotoSansKR[wght].ttf", "Noto Sans KR", "Sans", "https://raw.githubusercontent.com/google/fonts/main/ofl/notosanskr/NotoSansKR%5Bwght%5D.ttf", 10170),
                new("NotoSerifKR[wght].ttf", "Noto Serif KR", "Serif", "https://raw.githubusercontent.com/google/fonts/main/ofl/notoserifkr/NotoSerifKR%5Bwght%5D.ttf", 23238),
                new("GowunBatang-Regular.ttf", "Gowun Batang", "Book Serif", "https://raw.githubusercontent.com/google/fonts/main/ofl/gowunbatang/GowunBatang-Regular.ttf", 8236),
                new("SingleDay-Regular.ttf", "Single Day", "Handwritten", "https://raw.githubusercontent.com/google/fonts/main/ofl/singleday/SingleDay-Regular.ttf", 797),
                new("BlackHanSans-Regular.ttf", "Black Han Sans", "Bold Display", "https://raw.githubusercontent.com/google/fonts/main/ofl/blackhansans/BlackHanSans-Regular.ttf", 975),
                new("Jua-Regular.ttf", "Jua", "Rounded UI", "https://raw.githubusercontent.com/google/fonts/main/ofl/jua/Jua-Regular.ttf", 2070),
                new("NanumPenScript-Regular.ttf", "Nanum Pen Script", "Pen Script", "https://raw.githubusercontent.com/google/fonts/main/ofl/nanumpenscript/NanumPenScript-Regular.ttf", 3127)
            ])
    ];

    public IReadOnlyList<FontPackDefinition> GetPacks() => PackDefinitions;

    public IReadOnlyList<FontPackStatus> GetPackStatuses(string portableFontsRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(portableFontsRoot);
        string packsRoot = Path.Combine(Path.GetFullPath(portableFontsRoot), "packs");

        var statuses = new List<FontPackStatus>(PackDefinitions.Count);
        foreach (FontPackDefinition def in PackDefinitions)
        {
            string packDir = Path.Combine(packsRoot, def.PackId);
            int installed = 0;
            long bytes = 0;

            foreach (FontPackFileSpec font in def.Fonts)
            {
                string filePath = Path.Combine(packDir, font.FileName);
                if (File.Exists(filePath))
                {
                    var info = new FileInfo(filePath);
                    if (info.Length > 1024)
                    {
                        installed++;
                        bytes += info.Length;
                    }
                }
            }

            statuses.Add(new FontPackStatus(def, installed, def.Fonts.Count, bytes));
        }

        return statuses;
    }

    public async Task DownloadPackAsync(
        string packId,
        string portableFontsRoot,
        IProgress<FontPackDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(portableFontsRoot);
        FontPackDefinition def = PackDefinitions.FirstOrDefault(p => p.PackId.Equals(packId, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"Unknown font pack '{packId}'.", nameof(packId));

        string packDir = Path.Combine(Path.GetFullPath(portableFontsRoot), "packs", def.PackId);
        Directory.CreateDirectory(packDir);

        int total = def.Fonts.Count;
        for (int i = 0; i < total; i++)
        {
            ct.ThrowIfCancellationRequested();
            FontPackFileSpec spec = def.Fonts[i];
            string targetPath = Path.Combine(packDir, spec.FileName);
            string tempPath = targetPath + ".tmp";

            progress?.Report(new FontPackDownloadProgress(def.PackId, spec.DisplayName, i, total, (double)i / total));

            try
            {
                using HttpResponseMessage response = await SharedHttpClient.GetAsync(
                    spec.DownloadUrl,
                    HttpCompletionOption.ResponseHeadersRead,
                    ct);
                response.EnsureSuccessStatusCode();

                await using (Stream netStream = await response.Content.ReadAsStreamAsync(ct))
                await using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    await netStream.CopyToAsync(fs, ct);
                }

                byte[] header = new byte[16];
                using (FileStream verifyStream = File.OpenRead(tempPath))
                {
                    if (verifyStream.Read(header, 0, header.Length) < 16 ||
                        FontFileHelper.DetectFontExtension(header) is not (".ttf" or ".otf"))
                    {
                        throw new InvalidDataException($"Downloaded file '{spec.FileName}' is not a valid SFNT font.");
                    }
                }

                File.Move(tempPath, targetPath, overwrite: true);
            }
            catch
            {
                TryDeleteFile(tempPath);
                throw;
            }

            progress?.Report(new FontPackDownloadProgress(def.PackId, spec.DisplayName, i + 1, total, (double)(i + 1) / total));
        }

        string attributionPath = Path.Combine(packDir, "OFL-INFO.txt");
        string lines = string.Join(
            Environment.NewLine,
            def.Fonts.Select(f => $"- {f.DisplayName} ({f.StyleTag}): {f.DownloadUrl}"));
        File.WriteAllText(
            attributionPath,
            $"AnyFontUnity International Font Pack: {def.PackId}{Environment.NewLine}" +
            $"License: SIL Open Font License (OFL) via Google Fonts{Environment.NewLine}" +
            $"Downloaded: {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss} UTC{Environment.NewLine}{Environment.NewLine}" +
            lines + Environment.NewLine);
    }

    public void DeletePack(string packId, string portableFontsRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packId);
        ArgumentException.ThrowIfNullOrWhiteSpace(portableFontsRoot);

        string safeId = FontFileHelper.SanitizeFolderSegment(packId);
        string packDir = Path.Combine(Path.GetFullPath(portableFontsRoot), "packs", safeId);
        if (Directory.Exists(packDir))
        {
            Directory.Delete(packDir, recursive: true);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore cleanup failure for temp files.
        }
    }
}
