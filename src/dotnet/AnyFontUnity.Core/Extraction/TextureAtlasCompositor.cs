using System.Buffers.Binary;

namespace AnyFontUnity.Core.Extraction;

public sealed record SubSpritePatchInput(
    int Width,
    int Height,
    int CropX,
    int CropY,
    int CropWidth,
    int CropHeight,
    int PadLeft,
    int PadTop,
    byte[] ReplacementPngBytes);

/// <summary>
/// Pure-.NET image manipulation helpers for flipping Unity bottom-up textures,
/// extracting sub-sprite regions into padded PNGs, and compositing modified sub-sprites
/// back onto their owning base texture atlas.
/// </summary>
public static class TextureAtlasCompositor
{
    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];

    /// <summary>
    /// Converts Unity bottom-up RGBA32 pixels into top-down RGBA32 pixels without mutating the input array.
    /// </summary>
    public static byte[] FlipVerticalRgba(ReadOnlySpan<byte> bottomUpRgba, int width, int height)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));

        int stride = checked(width * 4);
        long expected = (long)stride * height;
        if (bottomUpRgba.Length < expected)
        {
            throw new ArgumentException($"Buffer length ({bottomUpRgba.Length}) is smaller than {width}x{height}x4 ({expected}).", nameof(bottomUpRgba));
        }

        byte[] topDown = new byte[expected];
        for (int y = 0; y < height; y++)
        {
            int srcRow = (height - 1 - y) * stride;
            int dstRow = y * stride;
            bottomUpRgba.Slice(srcRow, stride).CopyTo(topDown.AsSpan(dstRow, stride));
        }

        return topDown;
    }

    /// <summary>
    /// Extracts either a full base <c>Texture2D</c> or a padded/cropped sub-sprite from a top-down RGBA32 buffer as PNG bytes.
    /// </summary>
    public static byte[] ExtractEntryPng(
        ReadOnlySpan<byte> baseTopDownRgba,
        int texW,
        int texH,
        ExtractedTextureEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (texW <= 0) throw new ArgumentOutOfRangeException(nameof(texW));
        if (texH <= 0) throw new ArgumentOutOfRangeException(nameof(texH));

        int srcStride = checked(texW * 4);
        long minSrcLen = (long)srcStride * texH;
        if (baseTopDownRgba.Length < minSrcLen)
        {
            throw new ArgumentException("Base texture buffer is smaller than expected dimensions.", nameof(baseTopDownRgba));
        }

        if (entry.Kind == ExtractedTextureKind.Texture2D)
        {
            return PngEncoder.EncodeRgba(baseTopDownRgba[..(int)minSrcLen], texW, texH, flipVertical: false);
        }

        int outW = Math.Max(1, entry.Width);
        int outH = Math.Max(1, entry.Height);
        byte[] spriteRgba = new byte[checked(outW * outH * 4)];
        int dstStride = checked(outW * 4);

        CopyRegionClamped(
            baseTopDownRgba,
            texW,
            texH,
            srcX: entry.CropX,
            srcY: entry.CropY,
            copyW: Math.Max(0, entry.CropWidth),
            copyH: Math.Max(0, entry.CropHeight),
            dstRgba: spriteRgba,
            dstW: outW,
            dstH: outH,
            dstX: entry.PadLeft,
            dstY: entry.PadTop);

        return PngEncoder.EncodeRgba(spriteRgba, outW, outH, flipVertical: false);
    }

    /// <summary>
    /// Composites one or more modified sub-sprite PNGs onto a top-down base texture atlas buffer
    /// and encodes the resulting atlas as top-down RGBA PNG bytes.
    /// </summary>
    public static byte[] CompositeSubSpritesOntoBase(
        ReadOnlySpan<byte> baseTopDownRgba,
        int texW,
        int texH,
        IReadOnlyList<SubSpritePatchInput> patches)
    {
        ArgumentNullException.ThrowIfNull(patches);
        if (texW <= 0) throw new ArgumentOutOfRangeException(nameof(texW));
        if (texH <= 0) throw new ArgumentOutOfRangeException(nameof(texH));

        int atlasByteCount = checked(texW * texH * 4);
        if (baseTopDownRgba.Length < atlasByteCount)
        {
            throw new ArgumentException("Base texture buffer is smaller than expected dimensions.", nameof(baseTopDownRgba));
        }

        byte[] output = new byte[atlasByteCount];
        baseTopDownRgba[..atlasByteCount].CopyTo(output);

        foreach (SubSpritePatchInput patch in patches)
        {
            if (patch.CropWidth <= 0 || patch.CropHeight <= 0 || patch.ReplacementPngBytes is not { Length: > 0 })
            {
                continue;
            }

            if (!AtlasTextComposer.TryDecodeRgbaPng(patch.ReplacementPngBytes, out int repW, out int repH, out byte[] repRgba))
            {
                throw new InvalidDataException($"Failed to decode replacement PNG for sub-sprite at ({patch.CropX}, {patch.CropY}).");
            }

            // Clear the previous sub-sprite footprint so transparent borders don't leave ghost pixels.
            ClearRegionClamped(output, texW, texH, patch.CropX, patch.CropY, patch.CropWidth, patch.CropHeight);

            int targetCanvasW = Math.Max(1, patch.Width);
            int targetCanvasH = Math.Max(1, patch.Height);

            if (repW == targetCanvasW && repH == targetCanvasH)
            {
                CopyRegionClamped(
                    repRgba,
                    repW,
                    repH,
                    srcX: patch.PadLeft,
                    srcY: patch.PadTop,
                    copyW: patch.CropWidth,
                    copyH: patch.CropHeight,
                    dstRgba: output,
                    dstW: texW,
                    dstH: texH,
                    dstX: patch.CropX,
                    dstY: patch.CropY);
            }
            else if (repW == patch.CropWidth && repH == patch.CropHeight)
            {
                CopyRegionClamped(
                    repRgba,
                    repW,
                    repH,
                    srcX: 0,
                    srcY: 0,
                    copyW: patch.CropWidth,
                    copyH: patch.CropHeight,
                    dstRgba: output,
                    dstW: texW,
                    dstH: texH,
                    dstX: patch.CropX,
                    dstY: patch.CropY);
            }
            else
            {
                byte[] resampled = ResampleBilinear(repRgba, repW, repH, targetCanvasW, targetCanvasH);
                CopyRegionClamped(
                    resampled,
                    targetCanvasW,
                    targetCanvasH,
                    srcX: patch.PadLeft,
                    srcY: patch.PadTop,
                    copyW: patch.CropWidth,
                    copyH: patch.CropHeight,
                    dstRgba: output,
                    dstW: texW,
                    dstH: texH,
                    dstX: patch.CropX,
                    dstY: patch.CropY);
            }
        }

        return PngEncoder.EncodeRgba(output, texW, texH, flipVertical: false);
    }

    /// <summary>
    /// Fast header-only PNG dimension reader (reads only the 24-byte PNG signature + IHDR).
    /// </summary>
    public static bool TryReadPngDimensions(string pngFilePath, out int width, out int height)
    {
        width = 0;
        height = 0;

        if (string.IsNullOrWhiteSpace(pngFilePath) || !File.Exists(pngFilePath))
        {
            return false;
        }

        try
        {
            Span<byte> header = stackalloc byte[24];
            using FileStream fs = File.OpenRead(pngFilePath);
            int read = fs.Read(header);
            if (read < 24 || !header[..8].SequenceEqual(PngSignature) || !header.Slice(12, 4).SequenceEqual("IHDR"u8))
            {
                return false;
            }

            width = BinaryPrimitives.ReadInt32BigEndian(header.Slice(16, 4));
            height = BinaryPrimitives.ReadInt32BigEndian(header.Slice(20, 4));
            return width > 0 && height > 0 && width <= 16384 && height <= 16384;
        }
        catch
        {
            return false;
        }
    }

    private static void ClearRegionClamped(byte[] buffer, int bufW, int bufH, int x, int y, int w, int h)
    {
        int x0 = Math.Clamp(x, 0, bufW);
        int y0 = Math.Clamp(y, 0, bufH);
        int x1 = Math.Clamp(x + w, 0, bufW);
        int y1 = Math.Clamp(y + h, 0, bufH);
        int spanBytes = (x1 - x0) * 4;
        if (spanBytes <= 0 || y1 <= y0)
        {
            return;
        }

        int stride = bufW * 4;
        for (int row = y0; row < y1; row++)
        {
            buffer.AsSpan(row * stride + x0 * 4, spanBytes).Clear();
        }
    }

    private static void CopyRegionClamped(
        ReadOnlySpan<byte> srcRgba,
        int srcW,
        int srcH,
        int srcX,
        int srcY,
        int copyW,
        int copyH,
        byte[] dstRgba,
        int dstW,
        int dstH,
        int dstX,
        int dstY)
    {
        if (copyW <= 0 || copyH <= 0)
        {
            return;
        }

        int adjLeft = 0;
        if (srcX < 0) adjLeft = Math.Max(adjLeft, -srcX);
        if (dstX < 0) adjLeft = Math.Max(adjLeft, -dstX);

        int adjTop = 0;
        if (srcY < 0) adjTop = Math.Max(adjTop, -srcY);
        if (dstY < 0) adjTop = Math.Max(adjTop, -dstY);

        int actualSrcX = srcX + adjLeft;
        int actualDstX = dstX + adjLeft;
        int actualSrcY = srcY + adjTop;
        int actualDstY = dstY + adjTop;

        int maxCopyW = Math.Min(copyW - adjLeft, Math.Min(srcW - actualSrcX, dstW - actualDstX));
        int maxCopyH = Math.Min(copyH - adjTop, Math.Min(srcH - actualSrcY, dstH - actualDstY));
        if (maxCopyW <= 0 || maxCopyH <= 0)
        {
            return;
        }

        int srcStride = srcW * 4;
        int dstStride = dstW * 4;
        int rowBytes = maxCopyW * 4;

        for (int r = 0; r < maxCopyH; r++)
        {
            srcRgba.Slice((actualSrcY + r) * srcStride + actualSrcX * 4, rowBytes)
                .CopyTo(dstRgba.AsSpan((actualDstY + r) * dstStride + actualDstX * 4, rowBytes));
        }
    }

    private static byte[] ResampleBilinear(byte[] src, int srcW, int srcH, int dstW, int dstH)
    {
        byte[] dst = new byte[checked(dstW * dstH * 4)];
        int maxSrcX = srcW - 1;
        int maxSrcY = srcH - 1;

        for (int y = 0; y < dstH; y++)
        {
            float sy = ((y + 0.5f) / dstH) * srcH - 0.5f;
            int y0 = Math.Clamp((int)MathF.Floor(sy), 0, maxSrcY);
            int y1 = Math.Clamp(y0 + 1, 0, maxSrcY);
            float fy = Math.Clamp(sy - y0, 0f, 1f);

            for (int x = 0; x < dstW; x++)
            {
                float sx = ((x + 0.5f) / dstW) * srcW - 0.5f;
                int x0 = Math.Clamp((int)MathF.Floor(sx), 0, maxSrcX);
                int x1 = Math.Clamp(x0 + 1, 0, maxSrcX);
                float fx = Math.Clamp(sx - x0, 0f, 1f);

                int i00 = (y0 * srcW + x0) * 4;
                int i10 = (y0 * srcW + x1) * 4;
                int i01 = (y1 * srcW + x0) * 4;
                int i11 = (y1 * srcW + x1) * 4;

                float w00 = (1f - fx) * (1f - fy);
                float w10 = fx * (1f - fy);
                float w01 = (1f - fx) * fy;
                float w11 = fx * fy;

                float a00 = src[i00 + 3] / 255f;
                float a10 = src[i10 + 3] / 255f;
                float a01 = src[i01 + 3] / 255f;
                float a11 = src[i11 + 3] / 255f;

                float outA = a00 * w00 + a10 * w10 + a01 * w01 + a11 * w11;
                int dstIdx = (y * dstW + x) * 4;

                if (outA <= 0.001f)
                {
                    dst[dstIdx] = 0;
                    dst[dstIdx + 1] = 0;
                    dst[dstIdx + 2] = 0;
                    dst[dstIdx + 3] = 0;
                    continue;
                }

                float pr = src[i00] * a00 * w00 + src[i10] * a10 * w10 + src[i01] * a01 * w01 + src[i11] * a11 * w11;
                float pg = src[i00 + 1] * a00 * w00 + src[i10 + 1] * a10 * w10 + src[i01 + 1] * a01 * w01 + src[i11 + 1] * a11 * w11;
                float pb = src[i00 + 2] * a00 * w00 + src[i10 + 2] * a10 * w10 + src[i01 + 2] * a01 * w01 + src[i11 + 2] * a11 * w11;

                dst[dstIdx] = (byte)Math.Clamp((int)MathF.Round(pr / outA), 0, 255);
                dst[dstIdx + 1] = (byte)Math.Clamp((int)MathF.Round(pg / outA), 0, 255);
                dst[dstIdx + 2] = (byte)Math.Clamp((int)MathF.Round(pb / outA), 0, 255);
                dst[dstIdx + 3] = (byte)Math.Clamp((int)MathF.Round(outA * 255f), 0, 255);
            }
        }

        return dst;
    }
}
