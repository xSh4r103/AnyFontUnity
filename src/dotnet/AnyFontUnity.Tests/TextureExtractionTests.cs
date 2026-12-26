using System.Buffers.Binary;
using System.IO.Compression;
using AnyFontUnity.Core.Contracts;
using AnyFontUnity.Core.Detection;
using AnyFontUnity.Core.Extraction;
using AnyFontUnity.Core.Management;
using Xunit;

namespace AnyFontUnity.Tests;

public sealed class TextureExtractionTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"afu_tex_tests_{Guid.NewGuid():N}");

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
                // Ignore transient cleanup locks.
            }
        }
    }

    [Fact]
    public void TryDecodeRgbaPng_IndexedPaletteWithTransparency_DecodesCorrectly()
    {
        // Build a 2x1 ColorType=3 (Indexed Palette) PNG:
        // Index 0 -> RGBA(255, 0, 0, 128), Index 1 -> RGBA(0, 255, 0, 255)
        byte[] indexedPng = BuildMinimalIndexedPng(
            width: 2,
            height: 1,
            paletteRgb: [255, 0, 0, 0, 255, 0],
            trnsAlphas: [128],
            indices: [0, 1]);

        bool ok = AtlasTextComposer.TryDecodeRgbaPng(indexedPng, out int w, out int h, out byte[] rgba);
        Assert.True(ok);
        Assert.Equal(2, w);
        Assert.Equal(1, h);
        Assert.Equal(8, rgba.Length);
        Assert.Equal([255, 0, 0, 128, 0, 255, 0, 255], rgba);
    }

    [Fact]
    public void ExtractEntryPng_And_CompositeSubSpritesOntoBase_RoundTripsExactAndResizedSprites()
    {
        // Create an 8x8 top-down RGBA atlas: background solid blue (0, 0, 255, 255).
        // Sub-sprite occupies CropX=2, CropY=2, CropWidth=4, CropHeight=2 inside an uncropped 6x4 padded frame (PadLeft=1, PadTop=1).
        const int atlasW = 8;
        const int atlasH = 8;
        byte[] topDownAtlas = new byte[atlasW * atlasH * 4];
        for (int i = 0; i < atlasW * atlasH; i++)
        {
            topDownAtlas[i * 4 + 2] = 255;
            topDownAtlas[i * 4 + 3] = 255;
        }

        // Paint original sprite region green (0, 255, 0, 255)
        for (int y = 2; y < 4; y++)
        {
            for (int x = 2; x < 6; x++)
            {
                int idx = (y * atlasW + x) * 4;
                topDownAtlas[idx] = 0;
                topDownAtlas[idx + 1] = 255;
                topDownAtlas[idx + 2] = 0;
                topDownAtlas[idx + 3] = 255;
            }
        }

        var spriteEntry = new ExtractedTextureEntry(
            Id: "sp_00001_btn_new",
            Name: "btn_new",
            ParentTextureName: "UIAtlasTex",
            Kind: ExtractedTextureKind.NguiSprite,
            SourceAssetFile: "resources.assets",
            TextureSourceAssetFile: "resources.assets",
            TexturePathId: 100,
            TextureWidth: atlasW,
            TextureHeight: atlasH,
            TextureFormat: "RGBA32",
            Width: 6,
            Height: 4,
            CropX: 2,
            CropY: 2,
            CropWidth: 4,
            CropHeight: 2,
            PadLeft: 1,
            PadRight: 1,
            PadTop: 1,
            PadBottom: 1,
            ChildSpriteCount: 0,
            IsUiCandidate: true);

        byte[] extractedPng = TextureAtlasCompositor.ExtractEntryPng(topDownAtlas, atlasW, atlasH, spriteEntry);
        Assert.True(AtlasTextComposer.TryDecodeRgbaPng(extractedPng, out int ew, out int eh, out byte[] extractedRgba));
        Assert.Equal(6, ew);
        Assert.Equal(4, eh);
        // Padding at (0,0) should be transparent; interior pixel at (1,1) should be green.
        Assert.Equal(0, extractedRgba[3]);
        int insideIdx = (1 * 6 + 1) * 4;
        Assert.Equal(0, extractedRgba[insideIdx]);
        Assert.Equal(255, extractedRgba[insideIdx + 1]);
        Assert.Equal(255, extractedRgba[insideIdx + 3]);

        // Replace interior pixels of extracted sprite with solid red (255, 0, 0, 255)
        byte[] replacementRgba = (byte[])extractedRgba.Clone();
        for (int y = 1; y <= 2; y++)
        {
            for (int x = 1; x <= 4; x++)
            {
                int idx = (y * 6 + x) * 4;
                replacementRgba[idx] = 255;
                replacementRgba[idx + 1] = 0;
                replacementRgba[idx + 2] = 0;
                replacementRgba[idx + 3] = 255;
            }
        }
        byte[] replacementPng = PngEncoder.EncodeRgba(replacementRgba, 6, 4, flipVertical: false);

        byte[] mergedPng = TextureAtlasCompositor.CompositeSubSpritesOntoBase(
            topDownAtlas,
            atlasW,
            atlasH,
            [
                new SubSpritePatchInput(
                    spriteEntry.Width,
                    spriteEntry.Height,
                    spriteEntry.CropX,
                    spriteEntry.CropY,
                    spriteEntry.CropWidth,
                    spriteEntry.CropHeight,
                    spriteEntry.PadLeft,
                    spriteEntry.PadTop,
                    replacementPng)
            ]);

        Assert.True(AtlasTextComposer.TryDecodeRgbaPng(mergedPng, out int mw, out int mh, out byte[] mergedRgba));
        Assert.Equal(atlasW, mw);
        Assert.Equal(atlasH, mh);

        // Pixel inside sprite rect (3, 2) must now be red; pixel outside at (0, 0) must still be blue.
        int insideMerged = (2 * atlasW + 3) * 4;
        Assert.Equal([255, 0, 0, 255], mergedRgba[insideMerged..(insideMerged + 4)]);
        Assert.Equal([0, 0, 255, 255], mergedRgba[0..4]);

        // Also verify bilinear resampling path when user supplies a 2x-larger 12x8 PNG:
        byte[] doubleRgba = new byte[12 * 8 * 4];
        for (int i = 0; i < 12 * 8; i++)
        {
            doubleRgba[i * 4] = 255;
            doubleRgba[i * 4 + 1] = 255;
            doubleRgba[i * 4 + 2] = 0;
            doubleRgba[i * 4 + 3] = 255;
        }
        byte[] doublePng = PngEncoder.EncodeRgba(doubleRgba, 12, 8, flipVertical: false);
        byte[] resampledMerged = TextureAtlasCompositor.CompositeSubSpritesOntoBase(
            topDownAtlas,
            atlasW,
            atlasH,
            [new SubSpritePatchInput(6, 4, 2, 2, 4, 2, 1, 1, doublePng)]);
        Assert.True(AtlasTextComposer.TryDecodeRgbaPng(resampledMerged, out _, out _, out byte[] resRgba));
        Assert.Equal([255, 255, 0, 255], resRgba[insideMerged..(insideMerged + 4)]);
        Assert.Equal([0, 0, 255, 255], resRgba[0..4]);
    }

    [Fact]
    public void ProfileStore_And_PatchDeployment_SupportTextureOnlyAndCleanup()
    {
        Directory.CreateDirectory(_tempRoot);
        string portableRoot = Path.Combine(_tempRoot, "portable");
        string profilesDir = Path.Combine(portableRoot, "profiles");
        string customTexDir = Path.Combine(portableRoot, "textures");
        Directory.CreateDirectory(customTexDir);

        byte[] dummyRgba = new byte[8 * 8 * 4];
        for (int i = 0; i < dummyRgba.Length; i += 4)
        {
            dummyRgba[i] = 200;
            dummyRgba[i + 3] = 255;
        }
        string repPngPath = Path.Combine(customTexDir, "MenuLogo.png");
        File.WriteAllBytes(repPngPath, PngEncoder.EncodeRgba(dummyRgba, 8, 8, flipVertical: false));

        string coreRoot = CreateFakeCoreBinaries();
        string gameDir = CreateFakeUnityGame("TextureOnlyGame", is64Bit: true, isIl2Cpp: false, out string exePath);
        UnityGameInfo gameInfo = UnityGameDetector.Detect(exePath).GameInfo!;

        var store = new GameFontProfileStore(profilesDir, portableRoot);
        var profile = new GameFontProfile
        {
            GameId = gameInfo.GameId,
            DisplayName = gameInfo.DisplayName,
            DefaultFont = new DefaultFontProfileRule { Enabled = false },
            Mappings = [],
            TextureMappings =
            [
                new TextureMatchRule
                {
                    EntryId = "tex_00001_menulogo",
                    Kind = ExtractedTextureKind.Texture2D,
                    Name = "MenuLogo",
                    ParentTextureName = "MenuLogo",
                    TextureWidth = 8,
                    TextureHeight = 8,
                    Width = 8,
                    Height = 8,
                    ReplacementImagePath = repPngPath,
                    Enabled = true
                }
            ]
        };

        store.Save(profile);
        GameFontProfile? reloaded = store.Load(gameInfo.GameId);
        Assert.NotNull(reloaded);
        Assert.Single(reloaded!.TextureMappings);
        Assert.Equal(Path.GetFullPath(repPngPath), reloaded.TextureMappings[0].ReplacementImagePath);

        var options = new PatchDeploymentOptions(coreRoot);
        PatchDeploymentPreview preview = PatchDeploymentService.PreviewDeployment(gameInfo, reloaded, options);
        Assert.True(preview.CanDeploy);
        Assert.False(preview.HasDefaultFont);
        Assert.Equal(1, preview.ActiveTextureMappingsCount);

        PatchDeploymentResult deployRes = PatchDeploymentService.DeployPatch(gameInfo, reloaded, options, _ => false);
        Assert.True(deployRes.Success);
        Assert.Equal(0, deployRes.CopiedFontCount);
        Assert.Equal(1, deployRes.CopiedTextureCount);

        string deployedTex = Path.Combine(gameDir, ContractConstants.GameSubdirName, ContractConstants.TexturesSubdirName, "MenuLogo.png");
        Assert.True(File.Exists(deployedTex));
        Assert.True(TextureAtlasCompositor.TryReadPngDimensions(deployedTex, out int pw, out int ph));
        Assert.Equal(8, pw);
        Assert.Equal(8, ph);

        RuntimeConfig cfg = ContractSerializer.ReadConfig(deployRes.DeployedConfigPath!);
        Assert.Empty(ContractSerializer.ValidateConfig(cfg));
        Assert.False(cfg.DefaultFont.Enabled);
        Assert.Single(cfg.TextureMappings);
        Assert.Equal("MenuLogo", cfg.TextureMappings[0].TextureName);
        Assert.Equal(8, cfg.TextureMappings[0].OrigWidth);
        Assert.Equal(8, cfg.TextureMappings[0].OrigHeight);
        Assert.Equal("AnyFontUnity/textures/MenuLogo.png", cfg.TextureMappings[0].ImageFile);

        // Now add a stale file in textures/ and remove texture mapping via font-only re-deploy
        string fontPath = Path.Combine(portableRoot, "fonts", "Test.ttf");
        Directory.CreateDirectory(Path.GetDirectoryName(fontPath)!);
        File.WriteAllBytes(fontPath, [0x00, 0x01, 0x00, 0x00, 1, 2, 3, 4]);
        var fontOnly = new GameFontProfile
        {
            GameId = gameInfo.GameId,
            DisplayName = gameInfo.DisplayName,
            DefaultFont = new DefaultFontProfileRule { Enabled = true, FontPath = fontPath, FontDisplayName = "Test" },
            Mappings = [],
            TextureMappings = []
        };
        PatchDeploymentResult redeploy = PatchDeploymentService.DeployPatch(gameInfo, fontOnly, options, _ => false);
        Assert.True(redeploy.Success);
        Assert.Equal(0, redeploy.CopiedTextureCount);
        Assert.False(File.Exists(deployedTex));
    }

    [Fact]
    public void HasUnityBundleSignature_IdentifiesBundlesAndRejectsPngs()
    {
        Directory.CreateDirectory(_tempRoot);
        string fsPath = Path.Combine(_tempRoot, "ui_data.unity3d");
        string rawPath = Path.Combine(_tempRoot, "legacy.assets");
        string pngPath = Path.Combine(_tempRoot, "icon.png");

        File.WriteAllBytes(fsPath, "UnityFS\0\0\0\0\0"u8.ToArray());
        File.WriteAllBytes(rawPath, "UnityRaw\0\0\0\0"u8.ToArray());
        File.WriteAllBytes(pngPath, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00]);

        Assert.True(StaticTextureExtractor.HasUnityBundleSignature(fsPath));
        Assert.True(StaticTextureExtractor.HasUnityBundleSignature(rawPath));
        Assert.False(StaticTextureExtractor.HasUnityBundleSignature(pngPath));
    }

    [Fact]
    public void DeployPatch_TextureOnly_PreservesExistingDeployedFontsAndConfig()
    {
        string gameDir = CreateFakeUnityGame("TexPreserveFontGame", is64Bit: true, isIl2Cpp: false, out string exePath);
        string coreRoot = CreateFakeCoreBinaries();
        UnityGameInfo gameInfo = UnityGameDetector.Detect(exePath).GameInfo!;

        string portableRoot = Path.Combine(_tempRoot, "portable_preserve");
        string fontPath = Path.Combine(portableRoot, "fonts", "CustomFont.ttf");
        Directory.CreateDirectory(Path.GetDirectoryName(fontPath)!);
        File.WriteAllBytes(fontPath, [0x00, 0x01, 0x00, 0x00, 1, 2, 3, 4]);

        var options = new PatchDeploymentOptions(coreRoot);
        var fontProfile = new GameFontProfile
        {
            GameId = gameInfo.GameId,
            DisplayName = gameInfo.DisplayName,
            DefaultFont = new DefaultFontProfileRule
            {
                Enabled = true,
                FontPath = fontPath,
                FontDisplayName = "CustomFont",
                Scale = 1.0f,
                LineHeightScale = 0.40f
            },
            Mappings =
            [
                new FontMatchRule
                {
                    OriginalName = "SYHT",
                    NormalizedName = "syht",
                    FontPath = fontPath,
                    FontDisplayName = "CustomFont",
                    Scale = 0.90f,
                    LineHeightScale = 0.40f,
                    Enabled = true
                }
            ]
        };

        PatchDeploymentResult fontDeploy = PatchDeploymentService.DeployPatch(gameInfo, fontProfile, options, _ => false);
        Assert.True(fontDeploy.Success);

        string texSrc = Path.Combine(portableRoot, "edits", "btn_sys.png");
        Directory.CreateDirectory(Path.GetDirectoryName(texSrc)!);
        byte[] repPixels = new byte[4 * 4 * 4];
        repPixels[0] = 11; repPixels[1] = 22; repPixels[2] = 33; repPixels[3] = 255;
        File.WriteAllBytes(texSrc, PngEncoder.EncodeRgba(repPixels, 4, 4, flipVertical: false));

        var texOnlyProfile = new GameFontProfile
        {
            GameId = gameInfo.GameId,
            DisplayName = gameInfo.DisplayName,
            DefaultFont = new DefaultFontProfileRule { Enabled = false },
            Mappings = [],
            TextureMappings =
            [
                new TextureMatchRule
                {
                    EntryId = "tex_00001_sys",
                    Kind = ExtractedTextureKind.Texture2D,
                    Name = "Local_Menu 2nd_System_eng",
                    ParentTextureName = "Local_Menu 2nd_System_eng",
                    TextureWidth = 4,
                    TextureHeight = 4,
                    Width = 4,
                    Height = 4,
                    CropWidth = 4,
                    CropHeight = 4,
                    ReplacementImagePath = texSrc,
                    Enabled = true
                }
            ]
        };

        PatchDeploymentPreview preview = PatchDeploymentService.PreviewDeployment(gameInfo, texOnlyProfile, options);
        Assert.True(preview.CanDeploy);
        Assert.Equal(2, preview.PreservedExistingFontRulesCount);

        PatchDeploymentResult texDeploy = PatchDeploymentService.DeployPatch(gameInfo, texOnlyProfile, options, _ => false);
        Assert.True(texDeploy.Success);

        string deployedFont = Path.Combine(gameDir, ContractConstants.GameSubdirName, ContractConstants.FontsSubdirName, "CustomFont.ttf");
        Assert.True(File.Exists(deployedFont), "Existing deployed font file must not be deleted on texture-only deploy.");

        RuntimeConfig mergedCfg = ContractSerializer.ReadConfig(texDeploy.DeployedConfigPath!);
        Assert.True(mergedCfg.DefaultFont.Enabled);
        Assert.Equal(0.40f, mergedCfg.DefaultFont.LineHeightScale, 3);
        Assert.Single(mergedCfg.FontMappings);
        Assert.Equal("SYHT", mergedCfg.FontMappings[0].OriginalName);
        Assert.Equal(0.40f, mergedCfg.FontMappings[0].LineHeightScale, 3);
        Assert.Single(mergedCfg.TextureMappings);
        Assert.Equal("Local_Menu 2nd_System_eng", mergedCfg.TextureMappings[0].TextureName);
    }

    [Fact]
    public void DeployPatch_WholeTexture_NormalizesChunksAndPreservesPixels()
    {
        string gameDir = CreateFakeUnityGame("TexNormalizeGame", is64Bit: true, isIl2Cpp: false, out string exePath);
        string coreRoot = CreateFakeCoreBinaries();
        UnityGameInfo gameInfo = UnityGameDetector.Detect(exePath).GameInfo!;

        byte[] clean = PngEncoder.EncodeRgba(
            [200, 10, 20, 255, 30, 40, 250, 128, 0, 0, 0, 0, 255, 255, 255, 255],
            2,
            2,
            flipVertical: false);

        // Inject a pHYs chunk right after IHDR (like Xara Designer Pro exports)
        byte[] physData = [0, 0, 0x0E, 0xC3, 0, 0, 0x0E, 0xC3, 1];
        using var withPhysMs = new MemoryStream();
        withPhysMs.Write(clean, 0, 33); // PNG sig + IHDR
        WriteTestChunk(withPhysMs, "pHYs"u8, physData);
        withPhysMs.Write(clean, 33, clean.Length - 33);

        string srcPng = Path.Combine(_tempRoot, "xara_like.png");
        File.WriteAllBytes(srcPng, withPhysMs.ToArray());

        var profile = new GameFontProfile
        {
            GameId = gameInfo.GameId,
            DisplayName = gameInfo.DisplayName,
            DefaultFont = new DefaultFontProfileRule { Enabled = false },
            Mappings = [],
            TextureMappings =
            [
                new TextureMatchRule
                {
                    EntryId = "tex_xara",
                    Kind = ExtractedTextureKind.Texture2D,
                    Name = "XaraBtn",
                    ParentTextureName = "XaraBtn",
                    TextureWidth = 2,
                    TextureHeight = 2,
                    Width = 2,
                    Height = 2,
                    CropWidth = 2,
                    CropHeight = 2,
                    ReplacementImagePath = srcPng,
                    Enabled = true
                }
            ]
        };

        PatchDeploymentResult res = PatchDeploymentService.DeployPatch(gameInfo, profile, new PatchDeploymentOptions(coreRoot), _ => false);
        Assert.True(res.Success);

        string deployedPng = Path.Combine(gameDir, ContractConstants.GameSubdirName, ContractConstants.TexturesSubdirName, "XaraBtn.png");
        byte[] deployedBytes = File.ReadAllBytes(deployedPng);
        Assert.False(System.Text.Encoding.ASCII.GetString(deployedBytes).Contains("pHYs", StringComparison.Ordinal));
        Assert.True(AtlasTextComposer.TryDecodeRgbaPng(deployedBytes, out int w, out int h, out byte[] rgba));
        Assert.Equal(2, w);
        Assert.Equal(2, h);
        Assert.Equal(200, rgba[0]);
        Assert.Equal(128, rgba[7]);
        Assert.Equal(0, rgba[11]);
    }

    [Fact]
    public void AtlasTextComposer_TryDecodeRgbaPng_Supports16BitRgbTrnsAnd4BitPalette()
    {
        // 1) 16-bit RGBA (2x1)
        byte[] raw16 =
        [
            0, // Filter None
            0xAB, 0x00, 0xCD, 0x00, 0xEF, 0x00, 0x80, 0x00,
            0x12, 0x34, 0x56, 0x78, 0x9A, 0xBC, 0xFF, 0xFF
        ];
        byte[] png16 = BuildCustomPng(2, 1, bitDepth: 16, colorType: 6, raw16);
        Assert.True(AtlasTextComposer.TryDecodeRgbaPng(png16, out int w16, out int h16, out byte[] out16));
        Assert.Equal(2, w16);
        Assert.Equal(1, h16);
        Assert.Equal((byte)0xAB, out16[0]);
        Assert.Equal((byte)0xCD, out16[1]);
        Assert.Equal((byte)0xEF, out16[2]);
        Assert.Equal((byte)0x80, out16[3]);
        Assert.Equal((byte)0x12, out16[4]);

        // 2) 4-bit indexed palette (2x1): index 0 = transparent via tRNS, index 1 = red
        byte[] raw4 = [0, 0x01]; // nibble 0 (idx 0), nibble 1 (idx 1)
        byte[] png4 = BuildCustomPng(
            2,
            1,
            bitDepth: 4,
            colorType: 3,
            raw4,
            paletteRgb: [0, 0, 0, 220, 30, 40],
            trnsData: [0, 255]);
        Assert.True(AtlasTextComposer.TryDecodeRgbaPng(png4, out int w4, out int h4, out byte[] out4));
        Assert.Equal(2, w4);
        Assert.Equal(1, h4);
        Assert.Equal(0, out4[3]);
        Assert.Equal(220, out4[4]);
        Assert.Equal(30, out4[5]);
        Assert.Equal(40, out4[6]);
        Assert.Equal(255, out4[7]);
    }

    private static byte[] BuildCustomPng(
        int width,
        int height,
        byte bitDepth,
        byte colorType,
        byte[] rawFilteredScanlines,
        byte[]? paletteRgb = null,
        byte[]? trnsData = null)
    {
        using var idatMs = new MemoryStream();
        using (var zlib = new ZLibStream(idatMs, CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(rawFilteredScanlines, 0, rawFilteredScanlines.Length);
        }

        using var png = new MemoryStream();
        png.Write([137, 80, 78, 71, 13, 10, 26, 10]);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr[..4], width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.Slice(4, 4), height);
        ihdr[8] = bitDepth;
        ihdr[9] = colorType;
        ihdr[10] = 0;
        ihdr[11] = 0;
        ihdr[12] = 0;

        WriteTestChunk(png, "IHDR"u8, ihdr);
        if (paletteRgb is not null) WriteTestChunk(png, "PLTE"u8, paletteRgb);
        if (trnsData is not null) WriteTestChunk(png, "tRNS"u8, trnsData);
        WriteTestChunk(png, "IDAT"u8, idatMs.ToArray());
        WriteTestChunk(png, "IEND"u8, ReadOnlySpan<byte>.Empty);
        return png.ToArray();
    }

    private string CreateFakeCoreBinaries()
    {
        string coreRoot = Path.Combine(_tempRoot, "core");
        string[] relPaths =
        [
            "proxy/x64/winhttp.dll",
            "proxy/x64/version.dll",
            "mono/x64/afu_core_mono.dll"
        ];

        foreach (string rel in relPaths)
        {
            string full = Path.Combine(coreRoot, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, [0x4D, 0x5A, 0x90, 0x00, 0x41, 0x46, 0x55]);
        }

        return coreRoot;
    }

    private string CreateFakeUnityGame(string name, bool is64Bit, bool isIl2Cpp, out string exePath)
    {
        string gameDir = Path.Combine(_tempRoot, name);
        string dataDir = Path.Combine(gameDir, $"{name}_Data");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(Path.Combine(gameDir, "MonoBleedingEdge", "EmbedRuntime"));
        File.WriteAllBytes(Path.Combine(gameDir, "MonoBleedingEdge", "EmbedRuntime", "mono-2.0-bdwgc.dll"), [1, 2]);
        File.WriteAllBytes(Path.Combine(dataDir, "globalgamemanagers"), new byte[128]);

        exePath = Path.Combine(gameDir, $"{name}.exe");
        byte[] pe = new byte[512];
        pe[0] = (byte)'M';
        pe[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(pe.AsSpan(0x3C, 4), 0x80);
        pe[0x80] = (byte)'P';
        pe[0x81] = (byte)'E';
        BinaryPrimitives.WriteUInt16LittleEndian(pe.AsSpan(0x84, 2), is64Bit ? (ushort)0x8664 : (ushort)0x014C);
        File.WriteAllBytes(exePath, pe);
        File.WriteAllBytes(Path.Combine(gameDir, isIl2Cpp ? "GameAssembly.dll" : "UnityPlayer.dll"), [0x4D, 0x5A]);
        return gameDir;
    }

    private static byte[] BuildMinimalIndexedPng(int width, int height, byte[] paletteRgb, byte[] trnsAlphas, byte[] indices)
    {
        using var idatMs = new MemoryStream();
        using (var zlib = new ZLibStream(idatMs, CompressionLevel.Fastest, leaveOpen: true))
        {
            for (int y = 0; y < height; y++)
            {
                zlib.WriteByte(0); // Filter None
                zlib.Write(indices, y * width, width);
            }
        }

        using var png = new MemoryStream();
        png.Write([137, 80, 78, 71, 13, 10, 26, 10]);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr[..4], width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.Slice(4, 4), height);
        ihdr[8] = 8; // BitDepth
        ihdr[9] = 3; // Indexed
        ihdr[10] = 0;
        ihdr[11] = 0;
        ihdr[12] = 0;

        WriteTestChunk(png, "IHDR"u8, ihdr);
        WriteTestChunk(png, "PLTE"u8, paletteRgb);
        WriteTestChunk(png, "tRNS"u8, trnsAlphas);
        WriteTestChunk(png, "IDAT"u8, idatMs.ToArray());
        WriteTestChunk(png, "IEND"u8, ReadOnlySpan<byte>.Empty);
        return png.ToArray();
    }

    private static void WriteTestChunk(Stream s, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        s.Write(len);
        s.Write(type);
        s.Write(data);
        Span<byte> crc = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crc, 0); // TryDecodeRgbaPng does not enforce CRC
        s.Write(crc);
    }

    [Fact]
    public void TextureSearchMatcher_MatchesUnderscoresExportedFilenamesSizesAndTokens()
    {
        var menuButton = new ExtractedTextureEntry(
            Id: "hyzj_btn",
            Name: "Local_Menu 2nd_Build_eng",
            ParentTextureName: "Local_Menu 2nd_Build_eng",
            Kind: ExtractedTextureKind.Texture2D,
            SourceAssetFile: "resources.assets",
            TextureSourceAssetFile: "resources.assets",
            TexturePathId: 100,
            TextureWidth: 94,
            TextureHeight: 94,
            TextureFormat: "ARGB32",
            Width: 94,
            Height: 94,
            CropX: 0,
            CropY: 0,
            CropWidth: 94,
            CropHeight: 94,
            PadLeft: 0,
            PadRight: 0,
            PadTop: 0,
            PadBottom: 0,
            ChildSpriteCount: 1,
            IsUiCandidate: true);

        Assert.True(TextureSearchMatcher.Matches(menuButton, ""));
        Assert.True(TextureSearchMatcher.Matches(menuButton, "_"));
        Assert.True(TextureSearchMatcher.Matches(menuButton, "Local_"));
        Assert.True(TextureSearchMatcher.Matches(menuButton, "Local_Menu_2nd_Build_eng"));
        Assert.True(TextureSearchMatcher.Matches(menuButton, "Local_Menu_2nd_Build_eng.png"));
        Assert.True(TextureSearchMatcher.Matches(menuButton, "local build eng"));
        Assert.True(TextureSearchMatcher.Matches(menuButton, "94x94"));
        Assert.True(TextureSearchMatcher.Matches(menuButton, "94×94"));
        Assert.True(TextureSearchMatcher.Matches(menuButton, "resources.assets"));
        Assert.False(TextureSearchMatcher.Matches(menuButton, "nonexistent_xyz"));

        var plainBg = menuButton with
        {
            Id = "plain_bg",
            Name = "MainMenuBg",
            ParentTextureName = "MainMenuBg"
        };
        Assert.False(TextureSearchMatcher.Matches(plainBg, "_"));
    }

    [Fact]
    public void StaticTextureExtractor_EnumerateAndResolve_ExternalAssetBundles()
    {
        string gameDir = Path.Combine(_tempRoot, "ExtTexGame");
        string dataDir = Path.Combine(gameDir, "ExtTexGame_Data");
        string saDir = Path.Combine(dataDir, "StreamingAssets");
        string bundlesDir = Path.Combine(gameDir, "AssetBundles");
        Directory.CreateDirectory(saDir);
        Directory.CreateDirectory(bundlesDir);

        byte[] unityFsHeader = [.. "UnityFS"u8, 0, 0, 0, 0, 6];
        string ui0 = Path.Combine(bundlesDir, "ui_0");
        string icon0 = Path.Combine(bundlesDir, "image_icon_0");
        string audio = Path.Combine(bundlesDir, "audio");
        string anim0 = Path.Combine(bundlesDir, "animation_0");
        string uiFont = Path.Combine(bundlesDir, "ui_font");
        string sheet = Path.Combine(bundlesDir, "AssetBundleSheet.sheet");
        string dataAsset = Path.Combine(dataDir, "resources.assets");

        File.WriteAllBytes(ui0, unityFsHeader);
        File.WriteAllBytes(icon0, unityFsHeader);
        File.WriteAllBytes(audio, unityFsHeader);
        File.WriteAllBytes(anim0, unityFsHeader);
        File.WriteAllBytes(uiFont, unityFsHeader);
        File.WriteAllBytes(sheet, [1, 2, 3, 4, 5, 6, 7, 8]);
        File.WriteAllBytes(dataAsset, [1, 2, 3, 4]);

        var warnings = new List<string>();
        List<string> found = StaticTextureExtractor.EnumerateTextureCandidateBundles(gameDir, dataDir, warnings);

        Assert.Equal(2, found.Count);
        Assert.Contains(Path.GetFullPath(ui0), found);
        Assert.Contains(Path.GetFullPath(icon0), found);
        Assert.DoesNotContain(found, p => p.EndsWith("audio", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(found, p => p.EndsWith("animation_0", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(found, p => p.EndsWith("ui_font", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(found, p => p.EndsWith(".sheet", StringComparison.OrdinalIgnoreCase));

        var gameInfo = new UnityGameInfo(
            GameId: "ext_tex_test",
            DisplayName: "ExtTexGame",
            CompanyName: null,
            GameDirectory: gameDir,
            ExecutablePath: Path.Combine(gameDir, "ExtTexGame.exe"),
            ExecutableName: "ExtTexGame.exe",
            DataDirectory: dataDir,
            Architecture: GameArchitecture.X64,
            UnityVersion: UnityVersionInfo.Unknown,
            Backend: new ScriptingBackendInfo(ScriptingBackendKind.Mono, "MonoBleedingEdge", null, false, null, null),
            TextEngine: new TextEngineInfo(TextEngineKind.LegacyUi, "Legacy", false, false, false, true, false, []),
            AssetLayout: new AssetLayoutInfo(AssetLayoutKind.LooseAssets, false, false, false, 1),
            PatchStatus: new PatchStatusInfo(false, null, false, false, false, false, "version.dll", [], []));

        Assert.Equal(dataAsset, StaticTextureExtractor.ResolveSourceAssetPath(gameInfo, "resources.assets"));
        Assert.Equal(ui0, StaticTextureExtractor.ResolveSourceAssetPath(gameInfo, "AssetBundles/ui_0"));
        Assert.True(StaticTextureExtractor.IsOversizedCompressedBundle(sheet, 256L * 1024 * 1024));
        Assert.True(StaticTextureExtractor.IsOversizedCompressedBundle(ui0, 256L * 1024 * 1024));
    }
}
