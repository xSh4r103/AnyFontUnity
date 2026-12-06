using AnyFontUnity.Core.Extraction;
using Xunit;

namespace AnyFontUnity.Tests;

public sealed class AtlasTextComposerTests
{
    [Fact]
    public void ComposeFromDecodedRgba_ExactScale_SamplesTexelCentersWithoutBlur()
    {
        const int atlasW = 4;
        const int atlasH = 4;
        byte[] atlas = new byte[atlasW * atlasH * 4];

        // 4x4 glyph at (0,0) top-down: alternating columns 255 and 0 alpha/color
        for (int y = 0; y < atlasH; y++)
        {
            for (int x = 0; x < atlasW; x++)
            {
                int idx = (y * atlasW + x) * 4;
                byte v = (x % 2 == 0) ? (byte)255 : (byte)0;
                atlas[idx] = v;
                atlas[idx + 1] = v;
                atlas[idx + 2] = v;
                atlas[idx + 3] = v;
            }
        }

        var metrics = new ExtractedFontMetrics(
            OriginalName: "SharpGrid",
            NormalizedName: "sharpgrid",
            FontKind: ExtractedFontKind.NguiFont,
            Version: "NGUI",
            FaceInfo: new FontFaceMetrics("SharpGrid", "Regular", 10f, 1f, 12f, 8f, 4f, 3f, 0f, -2f, 0f, 0f, -1f, 1f, 4f),
            AtlasInfo: new FontAtlasInfo(atlasW, atlasH, 0, 4122, "RGBA32", FontAtlasChannelMode.Color, "NGUI Bitmap"),
            Glyphs:
            [
                new FontGlyphEntry('A', new FontGlyphMetrics(4f, 4f, 0f, 4f, 4f), new FontGlyphRect(0, 0, 4, 4), 1f, 0)
            ],
            Characters:
            [
                new FontCharacterEntry('A', 'A', 1f)
            ]);

        RenderedAtlasText rendered = AtlasTextComposer.ComposeFromDecodedRgba(
            atlas,
            atlasW,
            atlasH,
            metrics,
            "A",
            targetPixelHeight: 10f);

        // Locate non-zero column alphas on a row inside the rendered glyph
        var rowAlphas = new List<byte>();
        for (int y = 0; y < rendered.Height; y++)
        {
            var alphas = new List<byte>();
            for (int x = 0; x < rendered.Width; x++)
            {
                byte a = rendered.RgbaPixels[(y * rendered.Width + x) * 4 + 3];
                if (a > 0)
                {
                    alphas.Add(a);
                }
            }

            if (alphas.Count > 0)
            {
                rowAlphas = alphas;
                break;
            }
        }

        // Only crisp 255 columns should appear (0-alpha columns remain untouched), with no 128 blurred texels.
        Assert.Equal(2, rowAlphas.Count);
        Assert.All(rowAlphas, a => Assert.Equal(255, a));
    }

    [Fact]
    public void ComposeFromDecodedRgba_NguiOutlinedOverlap_PreservesWhiteFillUnderNeighborOutline()
    {
        // Two 3x3 glyphs side by side in a 6x3 atlas:
        // 'A' (0..2) = solid opaque white fill
        // 'B' (3..5) = solid opaque black outline
        const int atlasW = 6;
        const int atlasH = 3;
        byte[] atlas = new byte[atlasW * atlasH * 4];

        for (int y = 0; y < atlasH; y++)
        {
            for (int x = 0; x < atlasW; x++)
            {
                int idx = (y * atlasW + x) * 4;
                if (x < 3)
                {
                    atlas[idx] = 255;
                    atlas[idx + 1] = 255;
                    atlas[idx + 2] = 255;
                    atlas[idx + 3] = 255;
                }
                else
                {
                    atlas[idx] = 0;
                    atlas[idx + 1] = 0;
                    atlas[idx + 2] = 0;
                    atlas[idx + 3] = 255;
                }
            }
        }

        // 'A' has advance=1 and 'B' has bearingX=0 so 'B' (3px black) overlaps columns 1..2 of 'A' (3px white).
        var metrics = new ExtractedFontMetrics(
            OriginalName: "OutlinedNgui",
            NormalizedName: "outlinedngui",
            FontKind: ExtractedFontKind.NguiFont,
            Version: "NGUI",
            FaceInfo: new FontFaceMetrics("OutlinedNgui", "Regular", 10f, 1f, 12f, 8f, 3f, 2f, 0f, -2f, 0f, 0f, -1f, 1f, 4f),
            AtlasInfo: new FontAtlasInfo(atlasW, atlasH, 1, 4122, "RGBA32", FontAtlasChannelMode.Color, "NGUI Bitmap"),
            Glyphs:
            [
                new FontGlyphEntry('A', new FontGlyphMetrics(3f, 3f, 0f, 3f, 1f), new FontGlyphRect(0, 0, 3, 3), 1f, 0),
                new FontGlyphEntry('B', new FontGlyphMetrics(3f, 3f, 0f, 3f, 3f), new FontGlyphRect(3, 0, 3, 3), 1f, 0)
            ],
            Characters:
            [
                new FontCharacterEntry('A', 'A', 1f),
                new FontCharacterEntry('B', 'B', 1f)
            ]);

        RenderedAtlasText rendered = AtlasTextComposer.ComposeFromDecodedRgba(
            atlas,
            atlasW,
            atlasH,
            metrics,
            "AB",
            targetPixelHeight: 10f);

        int whitePixels = 0;
        int blackOpaquePixels = 0;
        for (int i = 0; i < rendered.RgbaPixels.Length; i += 4)
        {
            byte a = rendered.RgbaPixels[i + 3];
            if (a == 0)
            {
                continue;
            }

            if (rendered.RgbaPixels[i] == 255 && rendered.RgbaPixels[i + 1] == 255 && rendered.RgbaPixels[i + 2] == 255)
            {
                whitePixels++;
            }
            else if (rendered.RgbaPixels[i] == 0 && rendered.RgbaPixels[i + 1] == 0 && rendered.RgbaPixels[i + 2] == 0)
            {
                blackOpaquePixels++;
            }
        }

        // All 3x3=9 white pixels from 'A' stay white despite 'B' black outline overlapping columns 1..2;
        // column 3 (3 pixels) remains black from 'B' alone.
        Assert.Equal(9, whitePixels);
        Assert.Equal(3, blackOpaquePixels);
    }
}
