using System.Buffers.Binary;

namespace AnyFontUnity.Core.Detection;

/// <summary>
/// Pure binary PE COFF header parser for detecting x64, x86, and ARM64 executables/DLLs without loading them.
/// </summary>
public static class PeArchitectureReader
{
    private const ushort DosSignature = 0x5A4D;      // "MZ"
    private const uint PeSignature = 0x00004550;     // "PE\0\0"
    private const ushort MachineI386 = 0x014C;
    private const ushort MachineAmd64 = 0x8664;
    private const ushort MachineArm64 = 0xAA64;
    private const int MinimumDosHeaderLength = 0x40;
    private const int PeHeaderOffsetField = 0x3C;

    /// <summary>
    /// Reads the target CPU architecture from a PE file on disk. Returns <see cref="GameArchitecture.Unknown"/> on error.
    /// </summary>
    public static GameArchitecture ReadArchitecture(string peFilePath)
    {
        if (string.IsNullOrWhiteSpace(peFilePath) || !File.Exists(peFilePath))
        {
            return GameArchitecture.Unknown;
        }

        try
        {
            using var stream = new FileStream(
                peFilePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            return ReadArchitecture(stream);
        }
        catch
        {
            return GameArchitecture.Unknown;
        }
    }

    /// <summary>
    /// Reads the target CPU architecture from a seekable PE stream. Returns <see cref="GameArchitecture.Unknown"/> on invalid data.
    /// </summary>
    public static GameArchitecture ReadArchitecture(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        if (!stream.CanRead || !stream.CanSeek || stream.Length < MinimumDosHeaderLength)
        {
            return GameArchitecture.Unknown;
        }

        Span<byte> dosHeader = stackalloc byte[MinimumDosHeaderLength];
        stream.Position = 0;
        if (stream.Read(dosHeader) < MinimumDosHeaderLength)
        {
            return GameArchitecture.Unknown;
        }

        ushort mz = BinaryPrimitives.ReadUInt16LittleEndian(dosHeader[..2]);
        if (mz != DosSignature)
        {
            return GameArchitecture.Unknown;
        }

        int peOffset = BinaryPrimitives.ReadInt32LittleEndian(dosHeader.Slice(PeHeaderOffsetField, 4));
        if (peOffset < MinimumDosHeaderLength || (long)peOffset + 6 > stream.Length)
        {
            return GameArchitecture.Unknown;
        }

        Span<byte> peHeader = stackalloc byte[6];
        stream.Position = peOffset;
        if (stream.Read(peHeader) < 6)
        {
            return GameArchitecture.Unknown;
        }

        uint peMagic = BinaryPrimitives.ReadUInt32LittleEndian(peHeader[..4]);
        if (peMagic != PeSignature)
        {
            return GameArchitecture.Unknown;
        }

        ushort machine = BinaryPrimitives.ReadUInt16LittleEndian(peHeader.Slice(4, 2));
        return machine switch
        {
            MachineAmd64 => GameArchitecture.X64,
            MachineI386 => GameArchitecture.X86,
            MachineArm64 => GameArchitecture.Arm64,
            _ => GameArchitecture.Unknown
        };
    }
}
