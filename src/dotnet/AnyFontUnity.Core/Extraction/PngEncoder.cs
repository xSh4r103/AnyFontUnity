using System.Buffers.Binary;
using System.IO.Compression;

namespace AnyFontUnity.Core.Extraction;

/// <summary>
/// Minimal pure-.NET RGBA PNG encoder using standard <see cref="ZLibStream"/> without external imaging libraries.
/// </summary>
public static class PngEncoder
{
    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <summary>
    /// Encodes tightly packed RGBA32 pixel bytes into a valid PNG image buffer.
    /// </summary>
    public static byte[] EncodeRgba(ReadOnlySpan<byte> rgbaPixels, int width, int height, bool flipVertical = false)
    {
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height));
        }

        long expectedLength = (long)width * height * 4;
        if (rgbaPixels.Length < expectedLength)
        {
            throw new ArgumentException($"Pixel buffer length ({rgbaPixels.Length}) is smaller than {width}x{height}x4 ({expectedLength}).", nameof(rgbaPixels));
        }

        int stride = width * 4;
        byte[] compressedIdat;
        using (var idatStream = new MemoryStream())
        {
            using (var zlib = new ZLibStream(idatStream, CompressionLevel.Fastest, leaveOpen: true))
            {
                byte[] rowBuffer = new byte[stride + 1];
                rowBuffer[0] = 0; // Filter type 0 (None)

                for (int y = 0; y < height; y++)
                {
                    int srcRow = flipVertical ? height - 1 - y : y;
                    rgbaPixels.Slice(srcRow * stride, stride).CopyTo(rowBuffer.AsSpan(1));
                    zlib.Write(rowBuffer, 0, rowBuffer.Length);
                }
            }

            compressedIdat = idatStream.ToArray();
        }

        using var png = new MemoryStream(64 + compressedIdat.Length);
        png.Write(PngSignature);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr[..4], width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.Slice(4, 4), height);
        ihdr[8] = 8;  // Bit depth
        ihdr[9] = 6;  // Color type 6: RGBA
        ihdr[10] = 0; // Compression
        ihdr[11] = 0; // Filter
        ihdr[12] = 0; // Interlace: none

        WriteChunk(png, "IHDR"u8, ihdr);
        WriteChunk(png, "IDAT"u8, compressedIdat);
        WriteChunk(png, "IEND"u8, ReadOnlySpan<byte>.Empty);

        return png.ToArray();
    }

    /// <summary>
    /// Converts decoded Unity RGBA32 texture pixels (bottom-up) into a top-down previewable RGBA PNG
    /// and normalizes single-channel SDF formats (Alpha8 / R8 / BC4) onto visible white + Alpha.
    /// </summary>
    public static byte[] EncodeFromUnityRgba(
        ReadOnlySpan<byte> rgbaPixels,
        int width,
        int height,
        string textureFormatName,
        out FontAtlasChannelMode channelMode)
    {
        int pixelCount = width * height;
        if (rgbaPixels.Length < pixelCount * 4)
        {
            throw new ArgumentException("Decoded texture buffer is smaller than expected RGBA32 size.", nameof(rgbaPixels));
        }

        bool isAlphaOnly = textureFormatName.Equals("Alpha8", StringComparison.OrdinalIgnoreCase);
        bool isRedSingleChannel =
            textureFormatName.Equals("R8", StringComparison.OrdinalIgnoreCase)
            || textureFormatName.Equals("RHalf", StringComparison.OrdinalIgnoreCase)
            || textureFormatName.Equals("RFloat", StringComparison.OrdinalIgnoreCase)
            || textureFormatName.Equals("R16", StringComparison.OrdinalIgnoreCase)
            || textureFormatName.Equals("BC4", StringComparison.OrdinalIgnoreCase)
            || textureFormatName.Equals("EAC_R", StringComparison.OrdinalIgnoreCase);

        if (!isAlphaOnly && !isRedSingleChannel)
        {
            channelMode = FontAtlasChannelMode.Color;
            return EncodeRgba(rgbaPixels, width, height, flipVertical: true);
        }

        channelMode = FontAtlasChannelMode.Alpha;
        byte[] normalized = new byte[pixelCount * 4];
        for (int i = 0; i < pixelCount; i++)
        {
            int offset = i * 4;
            byte alpha = isAlphaOnly ? rgbaPixels[offset + 3] : rgbaPixels[offset];
            normalized[offset] = 255;
            normalized[offset + 1] = 255;
            normalized[offset + 2] = 255;
            normalized[offset + 3] = alpha;
        }

        return EncodeRgba(normalized, width, height, flipVertical: true);
    }

    private static void WriteChunk(Stream stream, ReadOnlySpan<byte> chunkType, ReadOnlySpan<byte> data)
    {
        Span<byte> lenBytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(lenBytes, data.Length);
        stream.Write(lenBytes);
        stream.Write(chunkType);
        if (!data.IsEmpty)
        {
            stream.Write(data);
        }

        uint crc = 0xFFFFFFFFu;
        crc = UpdateCrc(crc, chunkType);
        crc = UpdateCrc(crc, data);
        crc ^= 0xFFFFFFFFu;

        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        stream.Write(crcBytes);
    }

    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (byte b in bytes)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        uint[] table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }
}
