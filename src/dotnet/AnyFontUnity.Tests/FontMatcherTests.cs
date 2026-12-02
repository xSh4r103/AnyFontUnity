using System.Text.Json;
using AnyFontUnity.Core.Contracts;
using AnyFontUnity.Core.Extraction;
using AnyFontUnity.Core.Fonts;
using AnyFontUnity.Core.Management;
using Xunit;

namespace AnyFontUnity.Tests;

public sealed class FontMatcherTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"afu_matcher_tests_{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
            catch
            {
                // Ignore transient file locks during test cleanup.
            }
        }
    }

    [Fact]
    public void AtlasTextComposer_DecodesPngAndComposesText_WithMissingGlyphDetection()
    {
        Directory.CreateDirectory(_tempRoot);

        const int atlasW = 128;
        const int atlasH = 128;
        byte[] atlasRgba = new byte[atlasW * atlasH * 4];

        // Paint shaped letter-like strokes inside glyph rects (leaving transparent corners alpha = 0!)
        // so a solid-white-rectangle bug (e.g. Math.Max(sa, sr) == 1.0f) cannot pass.
        PaintLStrokeBottomLeft(atlasRgba, atlasW, atlasH, 10, 20, 20, 30, alpha: 255);
        PaintLStrokeBottomLeft(atlasRgba, atlasW, atlasH, 40, 20, 18, 22, alpha: 255);

        byte[] encodedPng = PngEncoder.EncodeFromUnityRgba(atlasRgba, atlasW, atlasH, "Alpha8", out FontAtlasChannelMode channelMode);
        Assert.Equal(FontAtlasChannelMode.Alpha, channelMode);

        string atlasPath = Path.Combine(_tempRoot, "atlas.png");
        File.WriteAllBytes(atlasPath, encodedPng);

        var metrics = new ExtractedFontMetrics(
            OriginalName: "TestSDF",
            NormalizedName: "testsdf",
            FontKind: ExtractedFontKind.TextMeshPro,
            Version: "1.1.0",
            FaceInfo: new FontFaceMetrics("TestFamily", "Regular", 36f, 1f, 40f, 32f, 26f, 18f, 0f, -8f, 0f, 0f, -4f, 2f, 20f),
            AtlasInfo: new FontAtlasInfo(atlasW, atlasH, 2, 4169, "Alpha8", FontAtlasChannelMode.Alpha, "Static"),
            Glyphs:
            [
                new FontGlyphEntry(10, new FontGlyphMetrics(18f, 28f, 1f, 27f, 22f), new FontGlyphRect(10, 20, 20, 30), 1f, 0),
                new FontGlyphEntry(11, new FontGlyphMetrics(16f, 20f, 1f, 19f, 19f), new FontGlyphRect(40, 20, 18, 22), 1f, 0)
            ],
            Characters:
            [
                new FontCharacterEntry('N', 10, 1f),
                new FontCharacterEntry('e', 11, 1f)
            ]);

        RenderedAtlasText? rendered = AtlasTextComposer.Compose(atlasPath, metrics, "Ne?", 44f);
        Assert.NotNull(rendered);
        Assert.Equal(2, rendered!.RenderedGlyphCount);
        Assert.Equal(1, rendered.MissingGlyphCount);
        Assert.True(rendered.Width > 48);
        Assert.True(rendered.Height > 32);
        Assert.True(rendered.BaselineY > rendered.CapTopY);

        int opaqueCount = 0;
        int transparentCount = 0;
        for (int i = 0; i < rendered.RgbaPixels.Length; i += 4)
        {
            if (rendered.RgbaPixels[i + 3] > 200)
            {
                opaqueCount++;
            }
            else if (rendered.RgbaPixels[i + 3] == 0)
            {
                transparentCount++;
            }
        }

        Assert.True(opaqueCount > 10, "Expected crisp opaque stroke pixels.");
        Assert.True(transparentCount > opaqueCount, "Expected transparent background around glyph strokes (not solid rectangles).");
    }

    [Fact]
    public void AtlasTextComposer_RendersRasterBitmapAtlas_WithoutSdfClipping()
    {
        const int atlasW = 64;
        const int atlasH = 64;
        byte[] atlasRgba = new byte[atlasW * atlasH * 4];

        // Fill top-down RGBA atlas directly (as decoded from PNG encoded by PngEncoder for Alpha8: RGB=255, A=100)
        // A raster font (RenderMode = 4122) must preserve anti-aliased alpha=100 instead of clipping at SDF 0.44 threshold.
        for (int py = 20; py < 40; py++)
        {
            for (int px = 10; px < 22; px++)
            {
                int idx = (py * atlasW + px) * 4;
                atlasRgba[idx] = 255;
                atlasRgba[idx + 1] = 255;
                atlasRgba[idx + 2] = 255;
                atlasRgba[idx + 3] = 100;
            }
        }

        var metrics = new ExtractedFontMetrics(
            OriginalName: "editundo",
            NormalizedName: "editundo",
            FontKind: ExtractedFontKind.TextMeshPro,
            Version: "1.1.0",
            FaceInfo: new FontFaceMetrics("Edit Undo BRK", "Regular", 14f, 1f, 12.5f, 10.2f, 9f, 9f, 0f, -2f, 0f, 0f, 0f, 0f, 7f),
            AtlasInfo: new FontAtlasInfo(atlasW, atlasH, 2, 4122, "Alpha8", FontAtlasChannelMode.Alpha, "Static"),
            Glyphs:
            [
                new FontGlyphEntry(1, new FontGlyphMetrics(12f, 20f, 0f, 20f, 14f), new FontGlyphRect(10, 24, 12, 20), 1f, 0)
            ],
            Characters:
            [
                new FontCharacterEntry('A', 1, 1f)
            ]);

        RenderedAtlasText rendered = AtlasTextComposer.ComposeFromDecodedRgba(atlasRgba, atlasW, atlasH, metrics, "A", 30f);
        Assert.Equal(1, rendered.RenderedGlyphCount);
        Assert.Equal(0, rendered.MissingGlyphCount);

        bool hasPartialAlpha = Enumerable.Range(0, rendered.RgbaPixels.Length / 4)
            .Any(i => rendered.RgbaPixels[i * 4 + 3] is >= 60 and <= 150);
        Assert.True(hasPartialAlpha, "Raster bitmap atlas (RenderMode 4122) should preserve soft alpha without SDF threshold clipping.");
    }

    [Fact]
    public void AtlasTextComposer_PickBestPreviewSample_HandlesFullAscii_AllCaps_CjkSubset_AndIconFonts()
    {
        // 1. Full ASCII font -> keeps exact "New Game" (not auto-sampled)
        var fullAscii = "New Game abcdefghijklmnopqrstuvwxyz".Select(c => (int)c).ToArray();
        PreviewSampleSelection s1 = AtlasTextComposer.PickBestPreviewSample(fullAscii, "Arial");
        Assert.Equal("New Game", s1.SampleText);
        Assert.False(s1.IsAutoSampled);
        Assert.False(s1.IsIconOnlyFont);

        // 2. All-Caps font (like editundo) -> auto-samples "NEW GAME"
        var allCaps = "NEW GAMEXYZ0123".Select(c => (int)c).ToArray();
        PreviewSampleSelection s2 = AtlasTextComposer.PickBestPreviewSample(allCaps, "editundo");
        Assert.Equal("NEW GAME", s2.SampleText);
        Assert.True(s2.IsAutoSampled);
        Assert.False(s2.IsIconOnlyFont);

        // 3. CJK subset font (like Noto_SC without 'w','G','m') -> picks actual CJK glyphs
        var cjkSubset = new[] { (int)'N', (int)'e', (int)'a', 0x4E2D, 0x6587, 0x6E38, 0x620F };
        PreviewSampleSelection s3 = AtlasTextComposer.PickBestPreviewSample(cjkSubset, "Noto_SC");
        Assert.True(s3.IsAutoSampled);
        Assert.False(s3.IsIconOnlyFont);
        Assert.Contains("\u4E2D", s3.SampleText);
        Assert.Contains("\u6E38", s3.SampleText);

        // 4. Controller icon PUA font (like InputIcons_Generic_Font SDF)
        var iconCodepoints = new[] { 0xE900, 0xE901, 0xE902, 0xE903 };
        PreviewSampleSelection s4 = AtlasTextComposer.PickBestPreviewSample(iconCodepoints, "InputIcons_Generic_Font SDF");
        Assert.True(s4.IsAutoSampled);
        Assert.True(s4.IsIconOnlyFont);
        Assert.Contains("\uE900", s4.SampleText);
        Assert.Contains("\uE903", s4.SampleText);
    }

    [Fact]
    public void TmpBinaryFallbackReader_ParsesLegacyTmp10Layout_AndConvertsTopDownRectY()
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);

        static void WriteAlignedStr(BinaryWriter w, string s)
        {
            byte[] utf8 = System.Text.Encoding.UTF8.GetBytes(s);
            w.Write(utf8.Length);
            w.Write(utf8);
            int pad = (4 - (utf8.Length % 4)) % 4;
            for (int i = 0; i < pad; i++) w.Write((byte)0);
        }

        // Standard MonoBehaviour prefix (bigPathId = true)
        bw.Write(0); bw.Write(0L); // m_GameObject
        bw.Write((byte)1); bw.Write((byte)0); bw.Write((byte)0); bw.Write((byte)0); // m_Enabled + Align4
        bw.Write(0); bw.Write(292L); // m_Script
        WriteAlignedStr(bw, "LegacyTest SDF"); // m_Name

        // TMP_Asset header
        bw.Write(12345); // m_HashCode
        bw.Write(0); bw.Write(2L); // material
        bw.Write(67890); // materialHashCode

        // TMP 1.0 body
        bw.Write(1); // fontAssetType = SDF
        WriteAlignedStr(bw, "LegacyTest");
        bw.Write(48.0f); // PointSize
        bw.Write(1.0f);  // Scale
        bw.Write(2);     // CharacterCount
        bw.Write(52.0f); // LineHeight
        bw.Write(0.0f);  // Baseline
        bw.Write(40.0f); // Ascender
        bw.Write(36.0f); // CapHeight
        bw.Write(-10.0f);// Descender
        bw.Write(18.0f); // CenterLine
        bw.Write(40.0f); // SuperscriptOffset
        bw.Write(-8.0f); // SubscriptOffset
        bw.Write(0.5f);  // SubSize
        bw.Write(-6.0f); // Underline
        bw.Write(2.0f);  // UnderlineThickness
        bw.Write(16.0f); // strikethrough
        bw.Write(2.0f);  // strikethroughThickness
        bw.Write(48.0f); // TabWidth
        bw.Write(5.0f);  // Padding
        bw.Write(512.0f);// AtlasWidth
        bw.Write(512.0f);// AtlasHeight
        bw.Write(0); bw.Write(13L); // atlas PPtr

        bw.Write(2); // glyph count
        // Glyph 1 ('N'): top-down y = 40, h = 60 on 512 atlas -> bottom-up Y = 512 - 40 - 60 = 412
        bw.Write((int)'N');
        bw.Write(10f); bw.Write(40f); bw.Write(30f); bw.Write(60f);
        bw.Write(0f); bw.Write(36f); bw.Write(32f); bw.Write(1f);

        // Dummy glyph (space) out of bounds: y = 520 on 512 atlas -> clamped to 0x0
        bw.Write((int)' ');
        bw.Write(0f); bw.Write(520f); bw.Write(10f); bw.Write(20f);
        bw.Write(0f); bw.Write(0f); bw.Write(16f); bw.Write(1f);

        ParsedTmpFallback? parsed = TmpBinaryFallbackReader.TryParseBytes(ms.ToArray(), bigPathId: true, unityVersion: "2018.4.0f1");
        Assert.NotNull(parsed);
        Assert.Equal("LegacyTest SDF", parsed!.Name);
        Assert.Equal("1.0.0", parsed.Version);
        Assert.Equal(512, parsed.AtlasWidth);
        Assert.Equal(512, parsed.AtlasHeight);
        Assert.Single(parsed.AtlasTextures);
        Assert.Equal(13L, parsed.AtlasTextures[0].PathId);
        Assert.Equal(2, parsed.Glyphs.Count);
        Assert.Equal(412, parsed.Glyphs[0].Rect.Y);
        Assert.Equal(30, parsed.Glyphs[0].Rect.Width);
        Assert.Equal(60, parsed.Glyphs[0].Rect.Height);
        Assert.Equal(0, parsed.Glyphs[1].Rect.Width);
        Assert.Equal(0, parsed.Glyphs[1].Rect.Height);
    }

    [Fact]
    public void FontLibraryService_ScansPortableAndImportsValidTtf_RejectsInvalidFile()
    {
        string? systemTtf = FindAnySystemTrueTypeFont();
        Assert.False(string.IsNullOrWhiteSpace(systemTtf), "Expected at least one .ttf in Windows Fonts for SFNT verification.");

        string fontsRoot = Path.Combine(_tempRoot, "fonts");
        string starterDir = fontsRoot;
        string packDir = Path.Combine(fontsRoot, "packs", "latin-vn-ru");
        Directory.CreateDirectory(starterDir);
        Directory.CreateDirectory(packDir);

        string starterFont = Path.Combine(starterDir, "StarterSample.ttf");
        string packFont = Path.Combine(packDir, "PackSample.ttf");
        File.Copy(systemTtf!, starterFont, overwrite: true);
        File.Copy(systemTtf!, packFont, overwrite: true);

        string displayName = FontLibraryService.ReadFontDisplayName(starterFont);
        Assert.False(string.IsNullOrWhiteSpace(displayName));

        var service = new FontLibraryService(fontsRoot, includeWindowsFonts: false);
        IReadOnlyList<LibraryFontItem> scanned = service.ScanLibrary();

        Assert.Equal(2, scanned.Count);
        Assert.Contains(scanned, f => f.Source == FontSourceKind.PortableStarter && f.RelativePortablePath == "fonts/StarterSample.ttf");
        Assert.Contains(scanned, f => f.Source == FontSourceKind.LanguagePack && f.PackId == "latin-vn-ru" && f.RelativePortablePath == "fonts/packs/latin-vn-ru/PackSample.ttf");

        string externalCopy = Path.Combine(_tempRoot, "UserCustomDrop.ttf");
        File.Copy(systemTtf!, externalCopy, overwrite: true);
        LibraryFontItem imported = service.ImportCustomFont(externalCopy);
        Assert.Equal(FontSourceKind.Custom, imported.Source);
        Assert.StartsWith("fonts/custom/", imported.RelativePortablePath);
        Assert.True(File.Exists(imported.FilePath));

        string fakeFont = Path.Combine(_tempRoot, "not_really_a_font.ttf");
        File.WriteAllText(fakeFont, "THIS IS PLAIN TEXT NOT AN SFNT FONT");
        Assert.Throws<InvalidDataException>(() => service.ImportCustomFont(fakeFont));
    }

    [Fact]
    public void FontPackService_DefinesEightBalancedInternationalPacks_WithValidHttpsUrls()
    {
        var packService = new FontPackService();
        IReadOnlyList<FontPackDefinition> packs = packService.GetPacks();

        Assert.Equal(8, packs.Count);
        string[] expectedIds =
        [
            "latin-vn-ru",
            "rpg-fantasy",
            "pixel-retro",
            "scifi-tech",
            "handwritten-horror",
            "chinese",
            "japanese",
            "korean"
        ];
        foreach (string id in expectedIds)
        {
            FontPackDefinition? def = packs.FirstOrDefault(p => p.PackId == id);
            Assert.NotNull(def);
            Assert.True(def!.Fonts.Count >= 5, $"Pack '{id}' should contain at least 5 font styles.");
            Assert.All(def.Fonts, f => Assert.StartsWith("https://", f.DownloadUrl, StringComparison.OrdinalIgnoreCase));
        }

        string fontsRoot = Path.Combine(_tempRoot, "pack_fonts");
        Directory.CreateDirectory(fontsRoot);

        IReadOnlyList<FontPackStatus> emptyStatuses = packService.GetPackStatuses(fontsRoot);
        Assert.All(emptyStatuses, s =>
        {
            Assert.Equal(0, s.InstalledCount);
            Assert.False(s.IsInstalled);
        });

        // Simulate complete installation of the first pack
        FontPackDefinition latinPack = packs.First(p => p.PackId == "latin-vn-ru");
        string latinDir = Path.Combine(fontsRoot, "packs", latinPack.PackId);
        Directory.CreateDirectory(latinDir);
        byte[] dummyBytes = new byte[2048];
        foreach (FontPackFileSpec f in latinPack.Fonts)
        {
            File.WriteAllBytes(Path.Combine(latinDir, f.FileName), dummyBytes);
        }

        IReadOnlyList<FontPackStatus> afterStatuses = packService.GetPackStatuses(fontsRoot);
        FontPackStatus latinStatus = afterStatuses.First(s => s.Definition.PackId == "latin-vn-ru");
        Assert.True(latinStatus.IsInstalled);
        Assert.Equal(latinPack.Fonts.Count, latinStatus.InstalledCount);

        packService.DeletePack("latin-vn-ru", fontsRoot);
        Assert.False(Directory.Exists(latinDir));
    }

    [Fact]
    public void GameFontProfileStore_RoundTripsProfile_WithPortableRelativePaths()
    {
        string portableRoot = Path.Combine(_tempRoot, "portable");
        string profilesDir = Path.Combine(portableRoot, "profiles");
        string portableFontPath = Path.Combine(portableRoot, "fonts", "custom", "NotoSans.ttf");
        string externalFontPath = Path.GetFullPath(Path.Combine(_tempRoot, "external", "SystemArial.ttf"));

        var store = new GameFontProfileStore(profilesDir, portableRoot);
        var profile = new GameFontProfile
        {
            GameId = "game_abc_123",
            DisplayName = "Sample Unity Game",
            DefaultFont = new DefaultFontProfileRule
            {
                Enabled = true,
                FontPath = portableFontPath,
                FontDisplayName = "Noto Sans",
                Scale = 1.15f,
                LineHeightScale = 1.05f
            },
            Mappings =
            [
                new FontMatchRule
                {
                    OriginalName = "LiberationSans SDF",
                    NormalizedName = "liberationsans",
                    MatchMode = ContractConstants.MatchModes.Normalized,
                    FontPath = portableFontPath,
                    FontDisplayName = "Noto Sans",
                    Scale = 0.92f,
                    LineHeightScale = 1.10f,
                    ReverseFallback = true,
                    CloneMaterialProperties = true,
                    Enabled = true
                },
                new FontMatchRule
                {
                    OriginalName = "TitleFont SDF",
                    NormalizedName = "titlefont",
                    MatchMode = ContractConstants.MatchModes.Normalized,
                    FontPath = externalFontPath,
                    FontDisplayName = "System Arial",
                    Scale = 1.25f,
                    LineHeightScale = 0.95f,
                    ReverseFallback = false,
                    CloneMaterialProperties = false,
                    Enabled = true
                }
            ]
        };

        store.Save(profile);
        string savedPath = store.GetProfilePath("game_abc_123");
        Assert.True(File.Exists(savedPath));

        string rawJson = File.ReadAllText(savedPath);
        Assert.Contains("fonts/custom/NotoSans.ttf", rawJson);
        Assert.DoesNotContain(portableRoot.Replace("\\", "\\\\"), rawJson, StringComparison.OrdinalIgnoreCase);

        GameFontProfile? loaded = store.Load("game_abc_123");
        Assert.NotNull(loaded);
        Assert.Equal("Sample Unity Game", loaded!.DisplayName);
        Assert.Equal(Path.GetFullPath(portableFontPath), loaded.DefaultFont.FontPath);
        Assert.Equal(1.15f, loaded.DefaultFont.Scale, 2);
        Assert.Equal(2, loaded.Mappings.Count);
        Assert.Equal(Path.GetFullPath(portableFontPath), loaded.Mappings[0].FontPath);
        Assert.Equal(0.92f, loaded.Mappings[0].Scale, 2);
        Assert.Equal(externalFontPath, loaded.Mappings[1].FontPath);
        Assert.False(loaded.Mappings[1].ReverseFallback);

        Assert.True(store.Delete("game_abc_123"));
        Assert.False(File.Exists(savedPath));
    }

    private static void PaintLStrokeBottomLeft(byte[] rgba, int width, int height, int x, int y, int w, int h, byte alpha)
    {
        for (int dy = 0; dy < h; dy++)
        {
            for (int dx = 0; dx < w; dx++)
            {
                // Leave top-right quadrant transparent to verify glyph contour fidelity
                if (dx >= 5 && dy >= 5)
                {
                    continue;
                }

                int px = x + dx;
                int py = y + dy;
                if (px < 0 || px >= width || py < 0 || py >= height)
                {
                    continue;
                }

                int idx = (py * width + px) * 4;
                rgba[idx] = 255;
                rgba[idx + 1] = 255;
                rgba[idx + 2] = 255;
                rgba[idx + 3] = alpha;
            }
        }
    }

    private static string? FindAnySystemTrueTypeFont()
    {
        string winFonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        if (string.IsNullOrWhiteSpace(winFonts) || !Directory.Exists(winFonts))
        {
            return null;
        }

        string[] preferred = ["segoeui.ttf", "arial.ttf", "tahoma.ttf", "consola.ttf"];
        foreach (string candidate in preferred)
        {
            string full = Path.Combine(winFonts, candidate);
            if (File.Exists(full))
            {
                return full;
            }
        }

        return Directory.EnumerateFiles(winFonts, "*.ttf", SearchOption.TopDirectoryOnly).FirstOrDefault();
    }
}
