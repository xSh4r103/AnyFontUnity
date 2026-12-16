using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace AnyFontUnity.Core.Extraction;

/// <summary>
/// Rasterized text line generated from a cached Unity TMP/TextCore <c>atlas.png</c> + <c>metrics.json</c>.
/// </summary>
public sealed record RenderedAtlasText(
    int Width,
    int Height,
    byte[] RgbaPixels,
    float BaselineY,
    float CapTopY,
    int RenderedGlyphCount,
    int MissingGlyphCount);

/// <summary>
/// Selected preview string matched to the actual glyphs available in a game font asset.
/// </summary>
public sealed record PreviewSampleSelection(
    string SampleText,
    bool IsAutoSampled,
    bool IsIconOnlyFont);

/// <summary>
/// Pure-.NET PNG decoder and text line compositor that renders a preview string directly
/// from extracted Unity font atlas textures and glyph metrics without OS font fallback.
/// </summary>
public static class AtlasTextComposer
{
    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];

    // 5x7 crisp bitmap for '?' rendered in amber whenever a glyph is absent from the atlas.
    private static readonly string[] QuestionMark5x7 =
    [
        "01110",
        "10001",
        "00001",
        "00110",
        "00100",
        "00000",
        "00100"
    ];

    private static readonly string[] PreferredPreviewPhrases =
    [
        "New Game",
        "NEW GAME",
        "new game",
        "新游戏",
        "新遊戲",
        "ニューゲーム",
        "새 게임",
        "Trò chơi mới",
        "Новая игра",
        "GAME 0123",
        "ABC 123",
        "0123456789"
    ];

    private sealed record GlyphLayoutItem(
        bool IsWhitespace,
        bool IsMissing,
        FontGlyphEntry? Glyph,
        float PenX,
        float TotalScale,
        float AdvanceWidth);

    /// <summary>
    /// Decodes a standard PNG (8/1/2/4/16-bit, ColorType 0/2/3/4/6, optional Adam7 interlace and tRNS)
    /// into tightly packed 8-bit RGBA32 bytes.
    /// </summary>
    public static bool TryDecodeRgbaPng(byte[] pngBytes, out int width, out int height, out byte[] rgbaPixels)
    {
        width = 0;
        height = 0;
        rgbaPixels = [];

        if (pngBytes is null || pngBytes.Length < 33 || !pngBytes.AsSpan(0, 8).SequenceEqual(PngSignature))
        {
            return false;
        }

        int offset = 8;
        bool hasIhdr = false;
        byte bitDepth = 0;
        byte colorType = 0;
        byte interlace = 0;
        byte[]? paletteRgb = null;
        byte[]? transparencyChunk = null;
        using var idatBuffer = new MemoryStream();

        while (offset + 12 <= pngBytes.Length)
        {
            uint chunkLength = BinaryPrimitives.ReadUInt32BigEndian(pngBytes.AsSpan(offset, 4));
            ReadOnlySpan<byte> chunkType = pngBytes.AsSpan(offset + 4, 4);
            int dataOffset = offset + 8;

            if (chunkLength > (uint)(pngBytes.Length - dataOffset - 4))
            {
                return false;
            }

            ReadOnlySpan<byte> chunkData = pngBytes.AsSpan(dataOffset, (int)chunkLength);

            if (chunkType.SequenceEqual("IHDR"u8))
            {
                if (chunkLength != 13)
                {
                    return false;
                }

                width = BinaryPrimitives.ReadInt32BigEndian(chunkData[..4]);
                height = BinaryPrimitives.ReadInt32BigEndian(chunkData.Slice(4, 4));
                bitDepth = chunkData[8];
                colorType = chunkData[9];
                byte compression = chunkData[10];
                byte filterMethod = chunkData[11];
                interlace = chunkData[12];

                if (width <= 0 || height <= 0 || width > 16384 || height > 16384 ||
                    compression != 0 || filterMethod != 0 || interlace is not (0 or 1))
                {
                    return false;
                }

                bool validCombo = colorType switch
                {
                    0 => bitDepth is 1 or 2 or 4 or 8 or 16,
                    2 => bitDepth is 8 or 16,
                    3 => bitDepth is 1 or 2 or 4 or 8,
                    4 => bitDepth is 8 or 16,
                    6 => bitDepth is 8 or 16,
                    _ => false
                };

                if (!validCombo)
                {
                    return false;
                }

                hasIhdr = true;
            }
            else if (chunkType.SequenceEqual("PLTE"u8))
            {
                paletteRgb = chunkData.ToArray();
            }
            else if (chunkType.SequenceEqual("tRNS"u8))
            {
                transparencyChunk = chunkData.ToArray();
            }
            else if (chunkType.SequenceEqual("IDAT"u8))
            {
                idatBuffer.Write(chunkData);
            }
            else if (chunkType.SequenceEqual("IEND"u8))
            {
                break;
            }

            offset = dataOffset + (int)chunkLength + 4;
        }

        if (!hasIhdr || idatBuffer.Length == 0)
        {
            return false;
        }

        if (colorType == 3 && (paletteRgb is null || paletteRgb.Length < 3 || paletteRgb.Length % 3 != 0))
        {
            return false;
        }

        int channels = colorType switch
        {
            0 => 1,
            2 => 3,
            3 => 1,
            4 => 2,
            6 => 4,
            _ => 0
        };

        int bitsPerPixel = channels * bitDepth;
        int filterStep = Math.Max(1, (bitsPerPixel + 7) / 8);

        (int x0, int y0, int xStep, int yStep)[] passes = interlace == 0
            ? [(0, 0, 1, 1)]
            : [
                (0, 0, 8, 8),
                (4, 0, 8, 8),
                (0, 4, 4, 8),
                (2, 0, 4, 4),
                (0, 2, 2, 4),
                (1, 0, 2, 2),
                (0, 1, 1, 2)
              ];

        long expectedDecompressedLength = 0;
        foreach ((int x0, int y0, int xStep, int yStep) pass in passes)
        {
            int passW = width > pass.x0 ? (width - pass.x0 + pass.xStep - 1) / pass.xStep : 0;
            int passH = height > pass.y0 ? (height - pass.y0 + pass.yStep - 1) / pass.yStep : 0;
            if (passW > 0 && passH > 0)
            {
                long passStride = ((long)passW * bitsPerPixel + 7) / 8;
                expectedDecompressedLength += (long)passH * (passStride + 1);
            }
        }

        if (expectedDecompressedLength <= 0 || expectedDecompressedLength > 512L * 1024 * 1024)
        {
            return false;
        }

        byte[] rawData = new byte[expectedDecompressedLength];
        try
        {
            idatBuffer.Position = 0;
            using var zlib = new ZLibStream(idatBuffer, CompressionMode.Decompress);
            int totalRead = 0;
            while (totalRead < rawData.Length)
            {
                int read = zlib.Read(rawData, totalRead, rawData.Length - totalRead);
                if (read == 0)
                {
                    break;
                }

                totalRead += read;
            }

            if (totalRead < rawData.Length)
            {
                return false;
            }
        }
        catch
        {
            return false;
        }

        rgbaPixels = new byte[checked(width * height * 4)];
        int rawOffset = 0;

        foreach ((int x0, int y0, int xStep, int yStep) pass in passes)
        {
            int passW = width > pass.x0 ? (width - pass.x0 + pass.xStep - 1) / pass.xStep : 0;
            int passH = height > pass.y0 ? (height - pass.y0 + pass.yStep - 1) / pass.yStep : 0;
            if (passW <= 0 || passH <= 0)
            {
                continue;
            }

            int scanlineStride = (passW * bitsPerPixel + 7) / 8;
            byte[] prevRow = new byte[scanlineStride];
            byte[] curRow = new byte[scanlineStride];

            for (int py = 0; py < passH; py++)
            {
                byte filterType = rawData[rawOffset++];
                ReadOnlySpan<byte> srcRow = rawData.AsSpan(rawOffset, scanlineStride);
                rawOffset += scanlineStride;

                for (int x = 0; x < scanlineStride; x++)
                {
                    byte raw = srcRow[x];
                    byte a = x >= filterStep ? curRow[x - filterStep] : (byte)0;
                    byte b = prevRow[x];
                    byte c = x >= filterStep ? prevRow[x - filterStep] : (byte)0;

                    curRow[x] = filterType switch
                    {
                        0 => raw,
                        1 => unchecked((byte)(raw + a)),
                        2 => unchecked((byte)(raw + b)),
                        3 => unchecked((byte)(raw + ((a + b) >> 1))),
                        4 => unchecked((byte)(raw + PaethPredictor(a, b, c))),
                        _ => raw
                    };
                }

                Buffer.BlockCopy(curRow, 0, prevRow, 0, scanlineStride);
                int imgY = pass.y0 + py * pass.yStep;

                for (int px = 0; px < passW; px++)
                {
                    int imgX = pass.x0 + px * pass.xStep;
                    int dst = (imgY * width + imgX) * 4;
                    DecodePngPixelToRgba32(
                        curRow,
                        px,
                        colorType,
                        bitDepth,
                        paletteRgb,
                        transparencyChunk,
                        rgbaPixels.AsSpan(dst, 4));
                }
            }
        }

        return true;
    }

    private static void DecodePngPixelToRgba32(
        ReadOnlySpan<byte> rowBytes,
        int pixelIndex,
        byte colorType,
        byte bitDepth,
        byte[]? paletteRgb,
        byte[]? tRns,
        Span<byte> dstRgba)
    {
        switch (colorType)
        {
            case 0: // Grayscale (1/2/4/8/16-bit + optional 2-byte tRNS key)
            {
                ushort rawGray = ReadSample(rowBytes, pixelIndex, bitDepth);
                byte g = ScaleSampleToByte(rawGray, bitDepth);
                bool transparent = tRns is { Length: >= 2 } &&
                                   BinaryPrimitives.ReadUInt16BigEndian(tRns) == rawGray;
                dstRgba[0] = g;
                dstRgba[1] = g;
                dstRgba[2] = g;
                dstRgba[3] = transparent ? (byte)0 : (byte)255;
                break;
            }
            case 2: // RGB (8/16-bit + optional 6-byte tRNS key)
            {
                if (bitDepth == 16)
                {
                    int off = pixelIndex * 6;
                    ushort r16 = BinaryPrimitives.ReadUInt16BigEndian(rowBytes.Slice(off, 2));
                    ushort g16 = BinaryPrimitives.ReadUInt16BigEndian(rowBytes.Slice(off + 2, 2));
                    ushort b16 = BinaryPrimitives.ReadUInt16BigEndian(rowBytes.Slice(off + 4, 2));
                    bool transparent = tRns is { Length: >= 6 } &&
                                       BinaryPrimitives.ReadUInt16BigEndian(tRns.AsSpan(0, 2)) == r16 &&
                                       BinaryPrimitives.ReadUInt16BigEndian(tRns.AsSpan(2, 2)) == g16 &&
                                       BinaryPrimitives.ReadUInt16BigEndian(tRns.AsSpan(4, 2)) == b16;
                    dstRgba[0] = (byte)(r16 >> 8);
                    dstRgba[1] = (byte)(g16 >> 8);
                    dstRgba[2] = (byte)(b16 >> 8);
                    dstRgba[3] = transparent ? (byte)0 : (byte)255;
                }
                else
                {
                    int off = pixelIndex * 3;
                    byte r = rowBytes[off];
                    byte g = rowBytes[off + 1];
                    byte b = rowBytes[off + 2];
                    bool transparent = tRns is { Length: >= 6 } &&
                                       tRns[1] == r && tRns[3] == g && tRns[5] == b;
                    dstRgba[0] = r;
                    dstRgba[1] = g;
                    dstRgba[2] = b;
                    dstRgba[3] = transparent ? (byte)0 : (byte)255;
                }
                break;
            }
            case 3: // Indexed palette (1/2/4/8-bit + optional tRNS alpha table)
            {
                int palIndex = ReadSample(rowBytes, pixelIndex, bitDepth);
                int palOffset = palIndex * 3;
                if (paletteRgb is not null && palOffset + 2 < paletteRgb.Length)
                {
                    dstRgba[0] = paletteRgb[palOffset];
                    dstRgba[1] = paletteRgb[palOffset + 1];
                    dstRgba[2] = paletteRgb[palOffset + 2];
                }
                else
                {
                    dstRgba[0] = 0;
                    dstRgba[1] = 0;
                    dstRgba[2] = 0;
                }

                dstRgba[3] = tRns is not null && palIndex < tRns.Length ? tRns[palIndex] : (byte)255;
                break;
            }
            case 4: // Grayscale + Alpha (8/16-bit)
            {
                if (bitDepth == 16)
                {
                    int off = pixelIndex * 4;
                    byte g = rowBytes[off];
                    dstRgba[0] = g;
                    dstRgba[1] = g;
                    dstRgba[2] = g;
                    dstRgba[3] = rowBytes[off + 2];
                }
                else
                {
                    int off = pixelIndex * 2;
                    byte g = rowBytes[off];
                    dstRgba[0] = g;
                    dstRgba[1] = g;
                    dstRgba[2] = g;
                    dstRgba[3] = rowBytes[off + 1];
                }
                break;
            }
            case 6: // RGBA (8/16-bit)
            {
                if (bitDepth == 16)
                {
                    int off = pixelIndex * 8;
                    dstRgba[0] = rowBytes[off];
                    dstRgba[1] = rowBytes[off + 2];
                    dstRgba[2] = rowBytes[off + 4];
                    dstRgba[3] = rowBytes[off + 6];
                }
                else
                {
                    int off = pixelIndex * 4;
                    dstRgba[0] = rowBytes[off];
                    dstRgba[1] = rowBytes[off + 1];
                    dstRgba[2] = rowBytes[off + 2];
                    dstRgba[3] = rowBytes[off + 3];
                }
                break;
            }
        }
    }

    private static ushort ReadSample(ReadOnlySpan<byte> rowBytes, int pixelIndex, byte bitDepth)
    {
        if (bitDepth == 8)
        {
            return rowBytes[pixelIndex];
        }

        if (bitDepth == 16)
        {
            return BinaryPrimitives.ReadUInt16BigEndian(rowBytes.Slice(pixelIndex * 2, 2));
        }

        int bitOffset = pixelIndex * bitDepth;
        int byteIdx = bitOffset >> 3;
        int shift = 8 - bitDepth - (bitOffset & 7);
        int mask = (1 << bitDepth) - 1;
        return (ushort)((rowBytes[byteIdx] >> shift) & mask);
    }

    private static byte ScaleSampleToByte(ushort sample, byte bitDepth) => bitDepth switch
    {
        1 => sample == 0 ? (byte)0 : (byte)255,
        2 => (byte)(sample * 85),
        4 => (byte)(sample * 17),
        8 => (byte)sample,
        16 => (byte)(sample >> 8),
        _ => (byte)sample
    };

    /// <summary>
    /// Renders a single-line preview of <paramref name="text"/> directly from the cached atlas image and metrics.
    /// Missing glyphs are drawn cleanly as highlighted <c>?</c> markers instead of using system fallback fonts.
    /// </summary>
    public static RenderedAtlasText? Compose(
        string atlasPngPath,
        ExtractedFontMetrics metrics,
        string text,
        float targetPixelHeight = 46f)
    {
        if (string.IsNullOrWhiteSpace(atlasPngPath) || !File.Exists(atlasPngPath) || metrics is null)
        {
            return null;
        }

        byte[] pngBytes;
        try
        {
            pngBytes = File.ReadAllBytes(atlasPngPath);
        }
        catch
        {
            return null;
        }

        if (!TryDecodeRgbaPng(pngBytes, out int atlasW, out int atlasH, out byte[] atlasRgba))
        {
            return null;
        }

        return ComposeFromDecodedRgba(atlasRgba, atlasW, atlasH, metrics, text, targetPixelHeight);
    }

    /// <summary>
    /// Overload accepting an already-decoded top-down RGBA32 atlas buffer for instant keystroke re-rendering.
    /// </summary>
    public static RenderedAtlasText ComposeFromDecodedRgba(
        byte[] atlasRgba,
        int atlasW,
        int atlasH,
        ExtractedFontMetrics metrics,
        string text,
        float targetPixelHeight = 46f)
    {
        ArgumentNullException.ThrowIfNull(atlasRgba);
        ArgumentNullException.ThrowIfNull(metrics);

        var charByUnicode = new Dictionary<uint, FontCharacterEntry>(metrics.Characters.Count);
        foreach (FontCharacterEntry ch in metrics.Characters)
        {
            charByUnicode.TryAdd(ch.Unicode, ch);
        }

        var glyphByIndex = new Dictionary<uint, FontGlyphEntry>(metrics.Glyphs.Count);
        foreach (FontGlyphEntry g in metrics.Glyphs)
        {
            glyphByIndex.TryAdd(g.Index, g);
        }

        FontFaceMetrics? face = metrics.FaceInfo;
        float pointSize = face is not null && face.PointSize > 1f ? face.PointSize : 36f;
        float ascent = face is not null && face.AscentLine > 0f ? face.AscentLine : pointSize * 0.85f;
        float descent = face is not null && face.DescentLine < 0f ? face.DescentLine : -pointSize * 0.22f;
        float capLine = face is not null && face.CapLine > 0f ? face.CapLine : ascent * 0.82f;
        float baseline = face?.Baseline ?? 0f;

        float scaleFactor = targetPixelHeight / Math.Max(1f, pointSize);
        float marginX = 16f;
        float marginY = 14f;

        float spaceAdvanceFallback = pointSize * 0.30f;
        if (charByUnicode.TryGetValue(' ', out FontCharacterEntry? spaceChar) &&
            glyphByIndex.TryGetValue(spaceChar.GlyphIndex, out FontGlyphEntry? spaceGlyph) &&
            spaceGlyph.Metrics.HorizontalAdvance > 0f)
        {
            spaceAdvanceFallback = spaceGlyph.Metrics.HorizontalAdvance *
                                   NormalizeScale(spaceChar.Scale) *
                                   NormalizeScale(spaceGlyph.Scale);
        }

        var items = new List<GlyphLayoutItem>();
        float penX = marginX;
        float minLeft = marginX;
        float maxRight = marginX;
        int renderedCount = 0;
        int missingCount = 0;

        string safeText = string.IsNullOrEmpty(text) ? " " : text;

        foreach (Rune rune in safeText.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune))
            {
                float adv = spaceAdvanceFallback * scaleFactor;
                items.Add(new GlyphLayoutItem(true, false, null, penX, scaleFactor, adv));
                penX += adv;
                maxRight = Math.Max(maxRight, penX);
                continue;
            }

            if (charByUnicode.TryGetValue((uint)rune.Value, out FontCharacterEntry? chEntry) &&
                glyphByIndex.TryGetValue(chEntry.GlyphIndex, out FontGlyphEntry? glyph) &&
                glyph.Rect.Width > 0 && glyph.Rect.Height > 0 &&
                glyph.AtlasIndex == 0)
            {
                float itemScale = scaleFactor * NormalizeScale(chEntry.Scale) * NormalizeScale(glyph.Scale);
                float adv = glyph.Metrics.HorizontalAdvance > 0f
                    ? glyph.Metrics.HorizontalAdvance * itemScale
                    : glyph.Rect.Width * itemScale;
                float padX = Math.Max(0f, (glyph.Rect.Width - glyph.Metrics.Width) * 0.5f);
                float left = penX + (glyph.Metrics.HorizontalBearingX - padX) * itemScale;
                float right = left + glyph.Rect.Width * itemScale;

                minLeft = Math.Min(minLeft, left);
                maxRight = Math.Max(maxRight, Math.Max(right, penX + adv));

                items.Add(new GlyphLayoutItem(false, false, glyph, penX, itemScale, adv));
                penX += adv;
                renderedCount++;
            }
            else
            {
                float adv = pointSize * 0.58f * scaleFactor;
                maxRight = Math.Max(maxRight, penX + adv);
                items.Add(new GlyphLayoutItem(false, true, null, penX, scaleFactor, adv));
                penX += adv;
                missingCount++;
            }
        }

        float shiftX = minLeft < marginX ? marginX - minLeft : 0f;
        int canvasWidth = Math.Clamp((int)Math.Ceiling(maxRight + shiftX + marginX), 48, 2400);

        float baselineY = marginY + (ascent - baseline) * scaleFactor;
        float capTopY = baselineY - (capLine - baseline) * scaleFactor;
        float bottomY = baselineY + (baseline - descent) * scaleFactor;
        int canvasHeight = Math.Clamp((int)Math.Ceiling(bottomY + marginY), 32, 600);

        byte[] outputRgba = new byte[checked(canvasWidth * canvasHeight * 4)];
        bool isColorBitmap = metrics.AtlasInfo.ChannelMode == FontAtlasChannelMode.Color;
        bool isNguiColorBitmap = isColorBitmap && metrics.FontKind == ExtractedFontKind.NguiFont;
        bool isSdf = IsSdfAtlas(metrics);
        bool sampleAlphaChannel = metrics.AtlasInfo.ChannelMode == FontAtlasChannelMode.Alpha || HasVaryingAlpha(atlasRgba);

        foreach (GlyphLayoutItem item in items)
        {
            if (item.IsWhitespace)
            {
                continue;
            }

            if (item.IsMissing)
            {
                DrawMissingQuestionMark(
                    outputRgba,
                    canvasWidth,
                    canvasHeight,
                    item.PenX + shiftX,
                    baselineY,
                    capLine > 0f ? (capLine - baseline) * scaleFactor : targetPixelHeight * 0.72f,
                    item.AdvanceWidth);
                continue;
            }

            FontGlyphEntry glyph = item.Glyph!;
            FontGlyphRect rect = glyph.Rect;

            int srcLeftX = Math.Clamp(rect.X, 0, atlasW - 1);
            int srcTopY = Math.Clamp(atlasH - (rect.Y + rect.Height), 0, atlasH - 1);
            int srcMaxX = Math.Clamp(rect.X + rect.Width - 1, 0, atlasW - 1);
            int srcMaxY = Math.Clamp(atlasH - rect.Y - 1, 0, atlasH - 1);

            float padX = Math.Max(0f, (rect.Width - glyph.Metrics.Width) * 0.5f);
            float padY = Math.Max(0f, (rect.Height - glyph.Metrics.Height) * 0.5f);

            float dstX = item.PenX + shiftX + (glyph.Metrics.HorizontalBearingX - padX) * item.TotalScale;
            float dstY = baselineY - (glyph.Metrics.HorizontalBearingY + padY) * item.TotalScale;
            float dstW = rect.Width * item.TotalScale;
            float dstH = rect.Height * item.TotalScale;

            int x0 = Math.Max(0, (int)Math.Floor(dstX));
            int y0 = Math.Max(0, (int)Math.Floor(dstY));
            int x1 = Math.Min(canvasWidth - 1, (int)Math.Ceiling(dstX + dstW));
            int y1 = Math.Min(canvasHeight - 1, (int)Math.Ceiling(dstY + dstH));

            if (dstW <= 0.1f || dstH <= 0.1f || x1 < x0 || y1 < y0)
            {
                continue;
            }

            for (int py = y0; py <= y1; py++)
            {
                float v = (py + 0.5f - dstY) / dstH;
                if (v < 0f || v > 1f)
                {
                    continue;
                }

                float srcY = srcTopY + v * rect.Height - 0.5f;

                for (int px = x0; px <= x1; px++)
                {
                    float u = (px + 0.5f - dstX) / dstW;
                    if (u < 0f || u > 1f)
                    {
                        continue;
                    }

                    float srcX = srcLeftX + u * rect.Width - 0.5f;

                    SampleBilinear(
                        atlasRgba,
                        atlasW,
                        srcX,
                        srcY,
                        srcLeftX,
                        srcTopY,
                        srcMaxX,
                        srcMaxY,
                        out float sr,
                        out float sg,
                        out float sb,
                        out float sa);

                    if (isNguiColorBitmap)
                    {
                        BlendOutlineSafePixel(outputRgba, canvasWidth, px, py, sr, sg, sb, sa);
                    }
                    else if (isColorBitmap)
                    {
                        BlendPixel(outputRgba, canvasWidth, px, py, sr, sg, sb, sa);
                    }
                    else
                    {
                        float coverage = sampleAlphaChannel ? sa : sr;
                        if (isSdf)
                        {
                            float t = Math.Clamp((coverage - 0.44f) / 0.12f, 0f, 1f);
                            coverage = t * t * (3f - 2f * t);
                        }

                        if (coverage > 0.005f)
                        {
                            BlendPixel(outputRgba, canvasWidth, px, py, 1f, 1f, 1f, coverage);
                        }
                    }
                }
            }
        }

        return new RenderedAtlasText(
            canvasWidth,
            canvasHeight,
            outputRgba,
            baselineY,
            Math.Clamp(capTopY, 2f, baselineY - 2f),
            renderedCount,
            missingCount);
    }

    /// <summary>
    /// Selects a representative preview string from glyphs that actually exist in an extracted TMP/TextCore atlas.
    /// Avoids noisy '?' placeholders for all-caps, CJK-subset, and PUA controller-icon fonts.
    /// </summary>
    public static PreviewSampleSelection PickBestPreviewSample(ExtractedFontMetrics metrics)
    {
        ArgumentNullException.ThrowIfNull(metrics);

        var glyphByIndex = new Dictionary<uint, FontGlyphEntry>(metrics.Glyphs.Count);
        foreach (FontGlyphEntry g in metrics.Glyphs)
        {
            glyphByIndex.TryAdd(g.Index, g);
        }

        var ordered = new List<int>(metrics.Characters.Count);
        var set = new HashSet<int>(metrics.Characters.Count);
        foreach (FontCharacterEntry ch in metrics.Characters)
        {
            if (glyphByIndex.TryGetValue(ch.GlyphIndex, out FontGlyphEntry? glyph) &&
                glyph.Rect.Width > 0 && glyph.Rect.Height > 0 &&
                glyph.AtlasIndex == 0 &&
                set.Add((int)ch.Unicode))
            {
                ordered.Add((int)ch.Unicode);
            }
        }

        return PickBestPreviewSample(ordered, set, metrics.OriginalName);
    }

    /// <summary>
    /// Selects a representative preview string from a set of Unicode codepoints supported by a font file.
    /// </summary>
    public static PreviewSampleSelection PickBestPreviewSample(
        IReadOnlyCollection<int> supportedCodepoints,
        string? fontName = null)
    {
        ArgumentNullException.ThrowIfNull(supportedCodepoints);

        if (supportedCodepoints.Count == 0)
        {
            return new PreviewSampleSelection("New Game", false, false);
        }

        var set = new HashSet<int>(supportedCodepoints);
        var ordered = set.ToList();
        ordered.Sort();
        return PickBestPreviewSample(ordered, set, fontName);
    }

    private static PreviewSampleSelection PickBestPreviewSample(
        IReadOnlyList<int> orderedCodepoints,
        HashSet<int> codepointSet,
        string? fontName)
    {
        if (orderedCodepoints.Count == 0)
        {
            return new PreviewSampleSelection("New Game", false, false);
        }

        for (int i = 0; i < PreferredPreviewPhrases.Length; i++)
        {
            string candidate = PreferredPreviewPhrases[i];
            if (HasAllRunes(candidate, codepointSet))
            {
                return new PreviewSampleSelection(candidate, IsAutoSampled: i > 0, IsIconOnlyFont: false);
            }
        }

        int visibleCount = 0;
        int puaCount = 0;
        int asciiLetterCount = 0;
        var priorityA = new List<Rune>(8);
        var priorityB = new List<Rune>(8);
        var priorityC = new List<Rune>(8);

        foreach (int cp in orderedCodepoints)
        {
            if (cp < 0x21 || !Rune.TryCreate(cp, out Rune rune) || Rune.IsControl(rune) || Rune.IsWhiteSpace(rune))
            {
                continue;
            }

            visibleCount++;
            if (IsPrivateUseCodepoint(cp))
            {
                puaCount++;
            }
            else if ((cp >= 'A' && cp <= 'Z') || (cp >= 'a' && cp <= 'z'))
            {
                asciiLetterCount++;
            }

            if (cp is >= 0x2E80 and <= 0xD7AF)
            {
                if (priorityA.Count < 8)
                {
                    priorityA.Add(rune);
                }
            }
            else if (Rune.IsLetter(rune))
            {
                if (priorityB.Count < 8)
                {
                    priorityB.Add(rune);
                }
            }
            else
            {
                if (priorityC.Count < 8)
                {
                    priorityC.Add(rune);
                }
            }
        }

        bool isIconOnly = (puaCount > 0 && asciiLetterCount == 0 && puaCount * 2 >= visibleCount) ||
                          (asciiLetterCount == 0 && !string.IsNullOrEmpty(fontName) &&
                           fontName.Contains("Icon", StringComparison.OrdinalIgnoreCase));

        var selected = new List<Rune>(8);
        void AppendUpTo8(List<Rune> bucket)
        {
            foreach (Rune r in bucket)
            {
                if (selected.Count >= 8)
                {
                    break;
                }

                selected.Add(r);
            }
        }

        if (isIconOnly)
        {
            AppendUpTo8(priorityC);
            AppendUpTo8(priorityA);
            AppendUpTo8(priorityB);
        }
        else
        {
            AppendUpTo8(priorityA);
            AppendUpTo8(priorityB);
            AppendUpTo8(priorityC);
        }

        if (selected.Count == 0)
        {
            return new PreviewSampleSelection("New Game", false, isIconOnly);
        }

        var sb = new StringBuilder(selected.Count * 2);
        for (int i = 0; i < selected.Count; i++)
        {
            if (isIconOnly && i > 0)
            {
                sb.Append(' ');
            }

            sb.Append(selected[i].ToString());
        }

        return new PreviewSampleSelection(sb.ToString(), IsAutoSampled: true, IsIconOnlyFont: isIconOnly);
    }

    private static bool HasAllRunes(string text, HashSet<int> codepointSet)
    {
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune))
            {
                continue;
            }

            if (!codepointSet.Contains(rune.Value))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsPrivateUseCodepoint(int cp) =>
        cp is (>= 0xE000 and <= 0xF8FF) or (>= 0xF0000 and <= 0xFFFFD) or (>= 0x100000 and <= 0x10FFFD);

    private static bool IsSdfAtlas(ExtractedFontMetrics metrics)
    {
        if (metrics.AtlasInfo.ChannelMode == FontAtlasChannelMode.Color)
        {
            return false;
        }

        if (metrics.AtlasInfo.RenderMode > 0)
        {
            return (metrics.AtlasInfo.RenderMode & 0x0060) != 0;
        }

        return metrics.AtlasInfo.Padding >= 3 ||
               metrics.OriginalName.Contains("SDF", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasVaryingAlpha(byte[] rgba)
    {
        for (int i = 3; i < rgba.Length; i += 4)
        {
            if (rgba[i] < 250)
            {
                return true;
            }
        }

        return false;
    }

    private static float NormalizeScale(float s) => s > 0.01f ? s : 1.0f;

    private static byte PaethPredictor(byte a, byte b, byte c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a);
        int pb = Math.Abs(p - b);
        int pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc)
        {
            return a;
        }

        return pb <= pc ? b : c;
    }

    private static void SampleBilinear(
        byte[] rgba,
        int width,
        float x,
        float y,
        int minX,
        int minY,
        int maxX,
        int maxY,
        out float r,
        out float g,
        out float b,
        out float a)
    {
        int x0 = Math.Clamp((int)Math.Floor(x), minX, maxX);
        int y0 = Math.Clamp((int)Math.Floor(y), minY, maxY);
        int x1 = Math.Clamp(x0 + 1, minX, maxX);
        int y1 = Math.Clamp(y0 + 1, minY, maxY);

        float fx = Math.Clamp(x - x0, 0f, 1f);
        float fy = Math.Clamp(y - y0, 0f, 1f);

        int i00 = (y0 * width + x0) * 4;
        int i10 = (y0 * width + x1) * 4;
        int i01 = (y1 * width + x0) * 4;
        int i11 = (y1 * width + x1) * 4;

        float w00 = (1f - fx) * (1f - fy);
        float w10 = fx * (1f - fy);
        float w01 = (1f - fx) * fy;
        float w11 = fx * fy;

        const float inv255 = 1f / 255f;
        r = (rgba[i00] * w00 + rgba[i10] * w10 + rgba[i01] * w01 + rgba[i11] * w11) * inv255;
        g = (rgba[i00 + 1] * w00 + rgba[i10 + 1] * w10 + rgba[i01 + 1] * w01 + rgba[i11 + 1] * w11) * inv255;
        b = (rgba[i00 + 2] * w00 + rgba[i10 + 2] * w10 + rgba[i01 + 2] * w01 + rgba[i11 + 2] * w11) * inv255;
        a = (rgba[i00 + 3] * w00 + rgba[i10 + 3] * w10 + rgba[i01 + 3] * w01 + rgba[i11 + 3] * w11) * inv255;
    }

    private static void BlendPixel(byte[] dstRgba, int width, int x, int y, float sr, float sg, float sb, float sa)
    {
        if (sa <= 0.002f)
        {
            return;
        }

        int idx = (y * width + x) * 4;
        float da = dstRgba[idx + 3] / 255f;
        float dr = dstRgba[idx] / 255f;
        float dg = dstRgba[idx + 1] / 255f;
        float db = dstRgba[idx + 2] / 255f;

        float outA = sa + da * (1f - sa);
        if (outA <= 0.001f)
        {
            return;
        }

        float outR = (sr * sa + dr * da * (1f - sa)) / outA;
        float outG = (sg * sa + dg * da * (1f - sa)) / outA;
        float outB = (sb * sa + db * da * (1f - sa)) / outA;

        dstRgba[idx] = (byte)Math.Clamp((int)Math.Round(outR * 255f), 0, 255);
        dstRgba[idx + 1] = (byte)Math.Clamp((int)Math.Round(outG * 255f), 0, 255);
        dstRgba[idx + 2] = (byte)Math.Clamp((int)Math.Round(outB * 255f), 0, 255);
        dstRgba[idx + 3] = (byte)Math.Clamp((int)Math.Round(outA * 255f), 0, 255);
    }

    private static void BlendOutlineSafePixel(byte[] dstRgba, int width, int x, int y, float sr, float sg, float sb, float sa)
    {
        if (sa <= 0.002f)
        {
            return;
        }

        int idx = (y * width + x) * 4;
        float da = dstRgba[idx + 3] / 255f;
        if (da <= 0.002f)
        {
            dstRgba[idx] = (byte)Math.Clamp((int)Math.Round(sr * 255f), 0, 255);
            dstRgba[idx + 1] = (byte)Math.Clamp((int)Math.Round(sg * 255f), 0, 255);
            dstRgba[idx + 2] = (byte)Math.Clamp((int)Math.Round(sb * 255f), 0, 255);
            dstRgba[idx + 3] = (byte)Math.Clamp((int)Math.Round(sa * 255f), 0, 255);
            return;
        }

        float dr = dstRgba[idx] / 255f;
        float dg = dstRgba[idx + 1] / 255f;
        float db = dstRgba[idx + 2] / 255f;

        float outA = sa + da * (1f - sa);
        if (outA <= 0.001f)
        {
            return;
        }

        float outRPm = Math.Max(sr * sa, dr * da);
        float outGPm = Math.Max(sg * sa, dg * da);
        float outBPm = Math.Max(sb * sa, db * da);

        dstRgba[idx] = (byte)Math.Clamp((int)Math.Round((outRPm / outA) * 255f), 0, 255);
        dstRgba[idx + 1] = (byte)Math.Clamp((int)Math.Round((outGPm / outA) * 255f), 0, 255);
        dstRgba[idx + 2] = (byte)Math.Clamp((int)Math.Round((outBPm / outA) * 255f), 0, 255);
        dstRgba[idx + 3] = (byte)Math.Clamp((int)Math.Round(outA * 255f), 0, 255);
    }

    private static void DrawMissingQuestionMark(
        byte[] dstRgba,
        int canvasW,
        int canvasH,
        float penX,
        float baselineY,
        float capHeight,
        float advanceWidth)
    {
        float glyphH = Math.Max(14f, capHeight);
        float cellSize = Math.Max(2f, glyphH / 7f);
        float glyphW = cellSize * 5f;
        float startX = penX + Math.Max(1f, (advanceWidth - glyphW) * 0.5f);
        float startY = baselineY - glyphH;

        // Amber (#FBBF24) marker for missing glyph clarity.
        const float r = 251f / 255f;
        const float g = 191f / 255f;
        const float b = 36f / 255f;

        for (int row = 0; row < 7; row++)
        {
            string pattern = QuestionMark5x7[row];
            for (int col = 0; col < 5; col++)
            {
                if (pattern[col] != '1')
                {
                    continue;
                }

                int px0 = Math.Max(0, (int)Math.Floor(startX + col * cellSize));
                int py0 = Math.Max(0, (int)Math.Floor(startY + row * cellSize));
                int px1 = Math.Min(canvasW - 1, (int)Math.Ceiling(startX + (col + 1) * cellSize) - 1);
                int py1 = Math.Min(canvasH - 1, (int)Math.Ceiling(startY + (row + 1) * cellSize) - 1);

                for (int py = py0; py <= py1; py++)
                {
                    for (int px = px0; px <= px1; px++)
                    {
                        BlendPixel(dstRgba, canvasW, px, py, r, g, b, 1f);
                    }
                }
            }
        }
    }
}
