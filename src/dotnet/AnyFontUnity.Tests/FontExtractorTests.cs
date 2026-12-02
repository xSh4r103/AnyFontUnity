using System.Buffers.Binary;
using System.Reflection;
using System.Text;
using AssetsTools.NET.Extra;
using AnyFontUnity.Core.Detection;
using AnyFontUnity.Core.Extraction;
using Xunit;

namespace AnyFontUnity.Tests;

public sealed class FontExtractorTests
{
    [Fact]
    public void EmbeddedClassPackage_LoadsCleanly()
    {
        using Stream? stream = typeof(StaticFontExtractor).Assembly
            .GetManifestResourceStream("AnyFontUnity.Core.Resources.classdata.tpk");
        Assert.NotNull(stream);

        var manager = new AssetsManager();
        manager.LoadClassPackage(stream!);
        Assert.NotNull(manager.ClassPackage);
        Assert.True(manager.ClassPackage.TpkTypeTree.Versions.Count > 0);
        manager.UnloadAll(true);
    }

    [Theory]
    [InlineData(new byte[] { 0x00, 0x01, 0x00, 0x00, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, ".ttf")]
    [InlineData(new byte[] { (byte)'t', (byte)'r', (byte)'u', (byte)'e', 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, ".ttf")]
    [InlineData(new byte[] { (byte)'O', (byte)'T', (byte)'T', (byte)'O', 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, ".otf")]
    [InlineData(new byte[] { (byte)'t', (byte)'t', (byte)'c', (byte)'f', 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, ".ttc")]
    [InlineData(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 }, null)]
    [InlineData(new byte[] { 0x00, 0x01, 0x00, 0x00 }, null)]
    public void FontFileHelper_DetectsFontSignatures(byte[] bytes, string? expectedExt)
    {
        Assert.Equal(expectedExt, FontFileHelper.DetectFontExtension(bytes));
    }

    [Fact]
    public void FontFileHelper_SanitizesInvalidAndUnicodeFolderNames()
    {
        Assert.Equal("Arial_SDF", FontFileHelper.SanitizeFolderSegment("Arial SDF"));
        Assert.Equal("汉标康熙_Font", FontFileHelper.SanitizeFolderSegment("  汉标康熙:Font*?  "));
        Assert.Equal("unnamed_font", FontFileHelper.SanitizeFolderSegment("   "));
    }

    [Fact]
    public void PngEncoder_WritesValidRgbaPngAndNormalizesSdfChannels()
    {
        // 2x2 RGBA32 buffer
        byte[] rgba =
        [
            200, 10, 20, 128,   0, 0, 0, 0,
            10, 20, 250, 255,   50, 60, 70, 200
        ];

        byte[] png = PngEncoder.EncodeFromUnityRgba(rgba, 2, 2, "Alpha8", out FontAtlasChannelMode mode);
        Assert.Equal(FontAtlasChannelMode.Alpha, mode);

        // PNG signature: 89 50 4E 47 0D 0A 1A 0A
        byte[] expectedSig = [137, 80, 78, 71, 13, 10, 26, 10];
        Assert.Equal(expectedSig, png[..8]);

        // IHDR chunk length = 13, type = "IHDR", width = 2, height = 2
        Assert.Equal(13, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(8, 4)));
        Assert.Equal("IHDR", Encoding.ASCII.GetString(png, 12, 4));
        Assert.Equal(2, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)));
        Assert.Equal(2, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4)));

        // IEND trailer
        Assert.Equal("IEND", Encoding.ASCII.GetString(png, png.Length - 8, 4));

        // R8 single-channel SDF also normalizes onto Alpha
        PngEncoder.EncodeFromUnityRgba(rgba, 2, 2, "R8", out FontAtlasChannelMode r8Mode);
        Assert.Equal(FontAtlasChannelMode.Alpha, r8Mode);

        // RGBA32 preserves Color mode
        PngEncoder.EncodeFromUnityRgba(rgba, 2, 2, "RGBA32", out FontAtlasChannelMode colorMode);
        Assert.Equal(FontAtlasChannelMode.Color, colorMode);
    }

    [Fact]
    public void StaticFontExtractor_LoadsNullForMissingManifest_AndExtractsEmptyGameCleanly()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "AnyFontUnity_ExtractTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            string gameDir = Path.Combine(tempRoot, "Game");
            string dataDir = Path.Combine(gameDir, "EmptyGame_Data");
            string cacheDir = Path.Combine(tempRoot, "cache");
            Directory.CreateDirectory(Path.Combine(dataDir, "Managed"));

            var gameInfo = new UnityGameInfo(
                GameId: "test12345678",
                DisplayName: "EmptyGame",
                CompanyName: "Test",
                GameDirectory: gameDir,
                ExecutablePath: Path.Combine(gameDir, "EmptyGame.exe"),
                ExecutableName: "EmptyGame.exe",
                DataDirectory: dataDir,
                Architecture: GameArchitecture.X64,
                UnityVersion: UnityVersionReader.ParseVersion("2022.3.62f3", UnityVersionSource.GlobalGameManagers),
                Backend: new ScriptingBackendInfo(ScriptingBackendKind.Mono, "MonoBleedingEdge", null, false, "mono-2.0-bdwgc.dll", null),
                TextEngine: new TextEngineInfo(TextEngineKind.TextMeshPro, "TextMeshPro", true, false, false, false, false, []),
                AssetLayout: new AssetLayoutInfo(AssetLayoutKind.LooseAssets, false, false, false, 0),
                PatchStatus: new PatchStatusInfo(false, null, false, false, false, false, "winhttp.dll", [], []));

            Assert.Null(StaticFontExtractor.TryLoadManifest(cacheDir, gameInfo.GameId));

            FontCacheManifest manifest = StaticFontExtractor.ExtractToCache(gameInfo, new FontScanOptions(cacheDir));
            Assert.Equal(gameInfo.GameId, manifest.GameId);
            Assert.Empty(manifest.Fonts);

            FontCacheManifest? reloaded = StaticFontExtractor.TryLoadManifest(cacheDir, gameInfo.GameId);
            Assert.NotNull(reloaded);
            Assert.Equal("EmptyGame", reloaded!.DisplayName);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void TmpBinaryFallbackReader_ParsesUnity6TmpFontAssetLayout()
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

        void WriteAlignedString(string value)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(value);
            bw.Write(utf8.Length);
            bw.Write(utf8);
            int rem = utf8.Length & 3;
            if (rem != 0)
            {
                bw.Write(new byte[4 - rem]);
            }
        }

        // MonoBehaviour prefix: m_GameObject, m_Enabled, m_Script, m_Name
        bw.Write(0); bw.Write(0L);
        bw.Write((byte)1); bw.Write(new byte[3]);
        bw.Write(1); bw.Write(2746L);
        WriteAlignedString("NotoSans-Regular SDF");

        // Unity 6 body: m_Version, m_FaceInfo, m_Material, m_SourceFontFileGUID, m_CreationSettings...
        WriteAlignedString("1.1.0");
        bw.Write(0); // m_FaceIndex
        WriteAlignedString("Noto Sans");
        WriteAlignedString("Regular");
        bw.Write(90.0f);
        bw.Write(0.86f);
        bw.Write(1000); // m_UnitsPerEM
        for (int i = 0; i < 15; i++) bw.Write(10.0f + i);

        bw.Write(0); bw.Write(3132L); // m_Material
        WriteAlignedString("815a4d9dd8fa87c4f94cde923903dbc6");

        // m_CreationSettings
        WriteAlignedString("NotoSans-Regular");
        WriteAlignedString("815a4d9dd8fa87c4f94cde923903dbc6");
        for (int i = 0; i < 9; i++) bw.Write(i);
        WriteAlignedString(string.Empty);
        WriteAlignedString(string.Empty);
        WriteAlignedString(string.Empty);
        bw.Write(0); bw.Write(0f); bw.Write(4165);
        bw.Write((byte)1); bw.Write(new byte[3]);

        bw.Write(0); bw.Write(2088L); // m_SourceFontFile
        WriteAlignedString(string.Empty); // m_SourceFontFilePath
        bw.Write(1); // Dynamic
        bw.Write((byte)0); bw.Write(new byte[3]); // InternalDynamicOS

        // 1 glyph (52-byte stride) + 1 character (16 bytes) + 1 atlas texture + trailing props (3 flags)
        bw.Write(1);
        bw.Write(65u);
        for (int i = 0; i < 5; i++) bw.Write(12.0f);
        bw.Write(10); bw.Write(20); bw.Write(12); bw.Write(12);
        bw.Write(1.0f);
        bw.Write(0);
        bw.Write(0); // m_ClassDefinitionType

        bw.Write(1);
        bw.Write((byte)1); bw.Write(new byte[3]); // m_ElementType (align4)
        bw.Write(65u); bw.Write(65u); bw.Write(1.0f);

        bw.Write(1);
        bw.Write(0); bw.Write(4096L); // m_AtlasTextures[0]
        bw.Write(0); // m_AtlasTextureIndex
        bw.Write((byte)0); bw.Write(new byte[3]);
        bw.Write((byte)1); bw.Write(new byte[3]);
        bw.Write((byte)1); bw.Write(new byte[3]);
        bw.Write(1024); bw.Write(1024); bw.Write(9); bw.Write(4165);
        bw.Flush();

        ParsedTmpFallback? parsed = TmpBinaryFallbackReader.TryParseBytes(ms.ToArray(), bigPathId: true, unityVersion: "6000.3.20f1");
        Assert.NotNull(parsed);
        Assert.Equal("NotoSans-Regular SDF", parsed!.Name);
        Assert.Equal(3132L, parsed.MaterialPathId);
        Assert.Equal(2088L, parsed.SourceFontPathId);
        Assert.Equal("Dynamic", parsed.PopulationMode);
        Assert.NotNull(parsed.FaceInfo);
        Assert.Equal("Noto Sans", parsed.FaceInfo!.FamilyName);
        Assert.Single(parsed.Glyphs);
        Assert.Single(parsed.Characters);
        Assert.Single(parsed.AtlasTextures);
        Assert.Equal(4096L, parsed.AtlasTextures[0].PathId);
        Assert.Equal(1024, parsed.AtlasWidth);
    }
}
