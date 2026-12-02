using System.Buffers.Binary;
using System.Text;
using AssetsTools.NET;

namespace AnyFontUnity.Core.Extraction;

internal sealed record ParsedTmpFallback(
    string Name,
    string Version,
    int MaterialFileId,
    long MaterialPathId,
    int SourceFontFileId,
    long SourceFontPathId,
    string PopulationMode,
    FontFaceMetrics? FaceInfo,
    IReadOnlyList<FontGlyphEntry> Glyphs,
    IReadOnlyList<FontCharacterEntry> Characters,
    IReadOnlyList<(int FileId, long PathId)> AtlasTextures,
    int AtlasWidth,
    int AtlasHeight,
    int AtlasPadding,
    int AtlasRenderMode);

/// <summary>
/// Binary fallback parser for stripped IL2CPP <c>TMP_FontAsset</c> and <c>UnityEngine.TextCore.Text.FontAsset</c>
/// MonoBehaviours when neither embedded TypeTree nor Managed DLLs are present.
/// </summary>
internal static class TmpBinaryFallbackReader
{
    public static ParsedTmpFallback? TryParse(AssetsFile afile, AssetFileInfo monoInfo)
    {
        if (monoInfo.ByteSize < 32 || monoInfo.ByteSize > 32 * 1024 * 1024)
        {
            return null;
        }

        long absOffset = monoInfo.GetAbsoluteByteOffset(afile);
        if (absOffset < 0)
        {
            return null;
        }

        byte[] raw = new byte[monoInfo.ByteSize];
        lock (afile.Reader)
        {
            afile.Reader.Position = absOffset;
            int read = afile.Reader.Read(raw, 0, raw.Length);
            if (read < 32)
            {
                return null;
            }
        }

        return TryParseBytes(raw, afile.Header.Version >= 14, afile.Metadata.UnityVersion);
    }

    internal static ParsedTmpFallback? TryParseBytes(ReadOnlySpan<byte> raw, bool bigPathId, string unityVersion)
    {
        if (raw.Length < 32)
        {
            return null;
        }

        var reader = new UnityBinReader(raw.ToArray(), bigPathId);

        try
        {
            // MonoBehaviour standard prefix: m_GameObject, m_Enabled, m_Script, m_Name
            if (!reader.TryReadPPtr(out _, out _)) return null;
            if (!reader.TryReadByte(out _)) return null;
            reader.Align4();
            if (!reader.TryReadPPtr(out _, out _)) return null;
            if (!reader.TryReadAlignedString(out string name, maxLen: 512)) return null;

            int afterNamePos = reader.Position;
            if (ShouldTryUnity6Layout(unityVersion, reader))
            {
                if (TryParseUnity6Layout(ref reader, name, out ParsedTmpFallback? u6Result) && u6Result is not null)
                {
                    return u6Result;
                }

                reader.Position = afterNamePos;
            }

            // Pre-Unity-6 inherited TMP_Asset / TextAsset prefix: m_HashCode, material, materialHashCode
            if (!reader.TryReadInt32(out _)) return null;
            if (!reader.TryReadPPtr(out int matFileId, out long matPathId)) return null;
            if (!reader.TryReadInt32(out _)) return null;

            string version = string.Empty;
            int srcFontFileId = 0;
            long srcFontPathId = 0;
            string popMode = "Static";
            FontFaceMetrics? faceInfo = null;
            List<FontGlyphEntry> glyphs = [];
            List<FontCharacterEntry> chars = [];
            List<(int, long)> atlases = [];
            int atlasWidth = 0;
            int atlasHeight = 0;
            int atlasPadding = 0;
            int atlasRenderMode = 0;

            int afterHeaderPos = reader.Position;
            try
            {
                if (TryParseBody(
                        ref reader,
                        out version,
                        out srcFontFileId,
                        out srcFontPathId,
                        out popMode,
                        out faceInfo,
                        out glyphs,
                        out chars,
                        out atlases,
                        out atlasWidth,
                        out atlasHeight,
                        out atlasPadding,
                        out atlasRenderMode))
                {
                    return new ParsedTmpFallback(
                        Name: name,
                        Version: version,
                        MaterialFileId: matFileId,
                        MaterialPathId: matPathId,
                        SourceFontFileId: srcFontFileId,
                        SourceFontPathId: srcFontPathId,
                        PopulationMode: popMode,
                        FaceInfo: faceInfo,
                        Glyphs: glyphs,
                        Characters: chars,
                        AtlasTextures: atlases,
                        AtlasWidth: atlasWidth,
                        AtlasHeight: atlasHeight,
                        AtlasPadding: atlasPadding,
                        AtlasRenderMode: atlasRenderMode);
                }
            }
            catch
            {
                // Continue to legacy TMP 1.0 binary fallback.
            }

            reader.Position = afterHeaderPos;
            try
            {
                if (TryParseLegacyTmp10Body(
                        ref reader,
                        out version,
                        out popMode,
                        out faceInfo,
                        out glyphs,
                        out chars,
                        out atlases,
                        out atlasWidth,
                        out atlasHeight,
                        out atlasPadding,
                        out atlasRenderMode))
                {
                    return new ParsedTmpFallback(
                        Name: name,
                        Version: version,
                        MaterialFileId: matFileId,
                        MaterialPathId: matPathId,
                        SourceFontFileId: 0,
                        SourceFontPathId: 0,
                        PopulationMode: popMode,
                        FaceInfo: faceInfo,
                        Glyphs: glyphs,
                        Characters: chars,
                        AtlasTextures: atlases,
                        AtlasWidth: atlasWidth,
                        AtlasHeight: atlasHeight,
                        AtlasPadding: atlasPadding,
                        AtlasRenderMode: atlasRenderMode);
                }
            }
            catch
            {
                // Preserve material pointer even if body structure differs.
            }

            reader.Position = afterHeaderPos;
            // Best-effort probe for m_Version + m_SourceFontFileGUID + m_SourceFontFile in case body failed mid-way.
            if (reader.TryReadAlignedString(out string fallbackVer, maxLen: 32) &&
                reader.TryReadAlignedString(out _, maxLen: 64) &&
                reader.TryReadPPtr(out int sfFileId, out long sfPathId))
            {
                version = fallbackVer;
                srcFontFileId = sfFileId;
                srcFontPathId = sfPathId;
            }

            return new ParsedTmpFallback(
                Name: name,
                Version: version,
                MaterialFileId: matFileId,
                MaterialPathId: matPathId,
                SourceFontFileId: srcFontFileId,
                SourceFontPathId: srcFontPathId,
                PopulationMode: popMode,
                FaceInfo: faceInfo,
                Glyphs: glyphs,
                Characters: chars,
                AtlasTextures: atlases,
                AtlasWidth: atlasWidth,
                AtlasHeight: atlasHeight,
                AtlasPadding: atlasPadding,
                AtlasRenderMode: atlasRenderMode);
        }
        catch
        {
            return null;
        }
    }

    private static bool ShouldTryUnity6Layout(string unityVersion, UnityBinReader reader)
    {
        if (unityVersion.StartsWith("6000.", StringComparison.Ordinal))
        {
            return true;
        }

        // Fallback heuristic when version is stripped/unknown: m_Version ("1.1.0" or short ASCII) followed directly by m_FaceInfo.
        var probe = reader;
        return probe.TryReadAlignedString(out string verCandidate, maxLen: 32)
               && (verCandidate.Length == 0 || IsPlausibleFontString(verCandidate))
               && TryReadFaceInfo(ref probe, out _);
    }

    private static bool TryParseUnity6Layout(
        ref UnityBinReader reader,
        string name,
        out ParsedTmpFallback? result)
    {
        result = null;
        if (!reader.TryReadAlignedString(out string version, maxLen: 32)) return false;
        if (!TryReadFaceInfo(ref reader, out FontFaceMetrics? faceInfo)) return false;
        if (!reader.TryReadPPtr(out int matFileId, out long matPathId)) return false;

        int srcFontFileId = 0;
        long srcFontPathId = 0;
        string popMode = "Static";
        List<FontGlyphEntry> glyphs = [];
        List<FontCharacterEntry> chars = [];
        List<(int, long)> atlases = [];
        int atlasWidth = 0;
        int atlasHeight = 0;
        int atlasPadding = 0;
        int atlasRenderMode = 0;

        try
        {
            if (reader.TryReadAlignedString(out string guid, maxLen: 64) &&
                (guid.Length == 0 || guid.All(Uri.IsHexDigit)) &&
                TrySkipCreationSettings(ref reader) &&
                reader.TryReadPPtr(out srcFontFileId, out srcFontPathId) &&
                reader.TryReadAlignedString(out _, maxLen: 1024) && // m_SourceFontFilePath
                reader.TryReadInt32(out int popModeRaw) &&
                popModeRaw is >= 0 and <= 10)
            {
                popMode = FormatPopulationMode(popModeRaw);

                // InternalDynamicOS (UInt8, align=true)
                if (reader.TryReadByte(out _))
                {
                    reader.Align4();
                    TryReadGlyphAndCharacterAndAtlasTables(
                        ref reader,
                        out glyphs,
                        out chars,
                        out atlases,
                        out atlasWidth,
                        out atlasHeight,
                        out atlasPadding,
                        out atlasRenderMode);
                }
            }
        }
        catch
        {
            // Keep extracted Name, FaceInfo, Material, and SourceFontFile even if trailing fields shift.
        }

        result = new ParsedTmpFallback(
            Name: name,
            Version: version,
            MaterialFileId: matFileId,
            MaterialPathId: matPathId,
            SourceFontFileId: srcFontFileId,
            SourceFontPathId: srcFontPathId,
            PopulationMode: popMode,
            FaceInfo: faceInfo,
            Glyphs: glyphs,
            Characters: chars,
            AtlasTextures: atlases,
            AtlasWidth: atlasWidth,
            AtlasHeight: atlasHeight,
            AtlasPadding: atlasPadding,
            AtlasRenderMode: atlasRenderMode);
        return true;
    }

    private static bool TrySkipCreationSettings(ref UnityBinReader reader)
    {
        if (!reader.TryReadAlignedString(out _, maxLen: 512)) return false; // sourceFontFileName
        if (!reader.TryReadAlignedString(out _, maxLen: 64)) return false;  // sourceFontFileGUID
        for (int i = 0; i < 9; i++)
        {
            if (!reader.TryReadInt32(out _)) return false; // faceIndex..characterSetSelectionMode
        }

        if (!reader.TryReadAlignedString(out _, maxLen: 65536)) return false; // characterSequence
        if (!reader.TryReadAlignedString(out _, maxLen: 64)) return false;    // referencedFontAssetGUID
        if (!reader.TryReadAlignedString(out _, maxLen: 64)) return false;    // referencedTextAssetGUID
        if (!reader.TryReadInt32(out _)) return false;                        // fontStyle
        if (!reader.TryReadSingle(out _)) return false;                       // fontStyleModifier
        if (!reader.TryReadInt32(out _)) return false;                        // renderMode
        if (!reader.TryReadByte(out _)) return false;                         // includeFontFeatures
        reader.Align4();
        return true;
    }

    private static string FormatPopulationMode(int raw) => raw switch
    {
        0 => "Static",
        1 => "Dynamic",
        2 => "DynamicOS",
        _ => $"Mode({raw})"
    };

    private static bool TryParseBody(
        ref UnityBinReader reader,
        out string version,
        out int srcFontFileId,
        out long srcFontPathId,
        out string popMode,
        out FontFaceMetrics? faceInfo,
        out List<FontGlyphEntry> glyphs,
        out List<FontCharacterEntry> chars,
        out List<(int, long)> atlases,
        out int atlasWidth,
        out int atlasHeight,
        out int atlasPadding,
        out int atlasRenderMode)
    {
        version = string.Empty;
        srcFontFileId = 0;
        srcFontPathId = 0;
        popMode = "Static";
        faceInfo = null;
        glyphs = [];
        chars = [];
        atlases = [];
        atlasWidth = 0;
        atlasHeight = 0;
        atlasPadding = 0;
        atlasRenderMode = 0;

        if (!reader.TryReadAlignedString(out version, maxLen: 32)) return false;
        if (!reader.TryReadAlignedString(out string guid, maxLen: 64)) return false;
        if (guid.Length > 0 && !guid.All(Uri.IsHexDigit)) return false;
        if (!reader.TryReadPPtr(out srcFontFileId, out srcFontPathId)) return false;
        if (!reader.TryReadInt32(out int popModeRaw) || popModeRaw < 0 || popModeRaw > 10) return false;

        popMode = FormatPopulationMode(popModeRaw);

        if (!TryReadFaceInfo(ref reader, out faceInfo)) return false;

        return TryReadGlyphAndCharacterAndAtlasTables(
            ref reader,
            out glyphs,
            out chars,
            out atlases,
            out atlasWidth,
            out atlasHeight,
            out atlasPadding,
            out atlasRenderMode);
    }

    internal static FontGlyphRect ConvertLegacyTmp10Rect(float x, float y, float w, float h, int atlasHeight)
    {
        int rectX = (int)MathF.Round(x);
        int rectW = (int)MathF.Round(w);
        int rectH = (int)MathF.Round(h);

        if (atlasHeight > 0)
        {
            if (rectW > 0 && rectH > 0 && y >= -1f && y + h <= atlasHeight + 2f)
            {
                int rectY = Math.Max(0, (int)MathF.Round(atlasHeight - y - h));
                return new FontGlyphRect(rectX, rectY, rectW, rectH);
            }

            return new FontGlyphRect(rectX, 0, 0, 0);
        }

        return new FontGlyphRect(rectX, (int)MathF.Round(y), rectW, rectH);
    }

    private static bool TryParseLegacyTmp10Body(
        ref UnityBinReader reader,
        out string version,
        out string popMode,
        out FontFaceMetrics? faceInfo,
        out List<FontGlyphEntry> glyphs,
        out List<FontCharacterEntry> chars,
        out List<(int, long)> atlases,
        out int atlasWidth,
        out int atlasHeight,
        out int atlasPadding,
        out int atlasRenderMode)
    {
        version = string.Empty;
        popMode = "Static";
        faceInfo = null;
        glyphs = [];
        chars = [];
        atlases = [];
        atlasWidth = 0;
        atlasHeight = 0;
        atlasPadding = 0;
        atlasRenderMode = 0;

        if (!reader.TryReadInt32(out int fontAssetType) || fontAssetType < 0 || fontAssetType > 5) return false;
        if (!reader.TryReadAlignedString(out string familyName, maxLen: 256)) return false;
        if (!reader.TryReadSingle(out float pointSize)) return false;
        if (!reader.TryReadSingle(out float scale)) return false;
        if (!reader.TryReadInt32(out int characterCount) || characterCount < 0 || characterCount > 100_000) return false;
        if (!reader.TryReadSingle(out float lineHeight)) return false;
        if (!reader.TryReadSingle(out float baseline)) return false;
        if (!reader.TryReadSingle(out float ascender)) return false;
        if (!reader.TryReadSingle(out float capHeight)) return false;
        if (!reader.TryReadSingle(out float descender)) return false;
        if (!reader.TryReadSingle(out float centerLine)) return false;
        if (!reader.TryReadSingle(out float superscriptOffset)) return false;
        if (!reader.TryReadSingle(out float subscriptOffset)) return false;
        if (!reader.TryReadSingle(out _)) return false; // SubSize
        if (!reader.TryReadSingle(out float underline)) return false;
        if (!reader.TryReadSingle(out float underlineThickness)) return false;
        if (!reader.TryReadSingle(out _)) return false; // strikethrough
        if (!reader.TryReadSingle(out _)) return false; // strikethroughThickness
        if (!reader.TryReadSingle(out float tabWidth)) return false;
        if (!reader.TryReadSingle(out float padding)) return false;
        if (!reader.TryReadSingle(out float atlasWidthF)) return false;
        if (!reader.TryReadSingle(out float atlasHeightF)) return false;

        if (!float.IsFinite(pointSize) || pointSize <= 0f || pointSize > 1000f) return false;
        if (!float.IsFinite(atlasWidthF) || atlasWidthF < 32f || atlasWidthF > 16384f) return false;
        if (!float.IsFinite(atlasHeightF) || atlasHeightF < 32f || atlasHeightF > 16384f) return false;

        if (!reader.TryReadPPtr(out int atlasFileId, out long atlasPathId)) return false;
        if (!reader.TryReadInt32(out int glyphCount) || glyphCount <= 0 || glyphCount > 65536) return false;
        if ((long)reader.Position + (long)glyphCount * 36L > reader.Length) return false;

        atlasWidth = (int)MathF.Round(atlasWidthF);
        atlasHeight = (int)MathF.Round(atlasHeightF);
        atlasPadding = (int)MathF.Round(padding);
        atlasRenderMode = fontAssetType == 1 ? 4134 : 0;
        version = "1.0.0";
        popMode = "Static";

        if (atlasPathId != 0)
        {
            atlases.Add((atlasFileId, atlasPathId));
        }

        faceInfo = new FontFaceMetrics(
            FamilyName: familyName,
            StyleName: string.Empty,
            PointSize: pointSize,
            Scale: scale > 0f ? scale : 1f,
            LineHeight: lineHeight,
            AscentLine: ascender,
            CapLine: capHeight,
            MeanLine: centerLine,
            Baseline: baseline,
            DescentLine: descender,
            SuperscriptOffset: superscriptOffset,
            SubscriptOffset: subscriptOffset,
            UnderlineOffset: underline,
            UnderlineThickness: underlineThickness,
            TabWidth: tabWidth);

        glyphs = new List<FontGlyphEntry>(glyphCount);
        chars = new List<FontCharacterEntry>(glyphCount);
        for (int i = 0; i < glyphCount; i++)
        {
            if (!reader.TryReadUInt32(out uint id)) return false;
            if (!reader.TryReadSingle(out float gx)) return false;
            if (!reader.TryReadSingle(out float gy)) return false;
            if (!reader.TryReadSingle(out float gw)) return false;
            if (!reader.TryReadSingle(out float gh)) return false;
            if (!reader.TryReadSingle(out float xOff)) return false;
            if (!reader.TryReadSingle(out float yOff)) return false;
            if (!reader.TryReadSingle(out float xAdv)) return false;
            if (!reader.TryReadSingle(out float gScale)) return false;

            float normScale = gScale > 0.01f ? gScale : 1f;
            glyphs.Add(new FontGlyphEntry(
                Index: id,
                Metrics: new FontGlyphMetrics(gw, gh, xOff, yOff, xAdv),
                Rect: ConvertLegacyTmp10Rect(gx, gy, gw, gh, atlasHeight),
                Scale: normScale,
                AtlasIndex: 0));
            chars.Add(new FontCharacterEntry(id, id, normScale));
        }

        return true;
    }

    private static bool TryReadGlyphAndCharacterAndAtlasTables(
        ref UnityBinReader reader,
        out List<FontGlyphEntry> glyphs,
        out List<FontCharacterEntry> chars,
        out List<(int, long)> atlases,
        out int atlasWidth,
        out int atlasHeight,
        out int atlasPadding,
        out int atlasRenderMode)
    {
        glyphs = [];
        chars = [];
        atlases = [];
        atlasWidth = 0;
        atlasHeight = 0;
        atlasPadding = 0;
        atlasRenderMode = 0;

        if (!reader.TryReadInt32(out int glyphCount) || glyphCount < 0 || glyphCount > 200_000) return false;

        int glyphsStartPos = reader.Position;
        // Glyph struct is either 48 bytes (<= Unity 2023.1) or 52 bytes (Unity 2023.2+ / Unity 6 adds int32 m_ClassDefinitionType).
        bool strideDetected = false;
        int glyphStride = 48;

        foreach (int candidateStride in new[] { 52, 48 })
        {
            long expectedCharTablePos = (long)glyphsStartPos + (long)glyphCount * candidateStride;
            if (expectedCharTablePos + 4 > reader.Length) continue;

            var probe = reader;
            probe.Position = (int)expectedCharTablePos;
            if (probe.TryReadInt32(out int charCount) && charCount >= 0 && charCount <= 200_000)
            {
                if (charCount == 0 ||
                    (probe.TryReadUInt32(out uint elemType) && (elemType & 0xFFu) == 1 && probe.Position + 12 <= probe.Length))
                {
                    glyphStride = candidateStride;
                    strideDetected = true;
                    break;
                }
            }
        }

        if (!strideDetected)
        {
            return false;
        }

        glyphs = new List<FontGlyphEntry>(glyphCount);
        for (int i = 0; i < glyphCount; i++)
        {
            int entryEnd = reader.Position + glyphStride;
            reader.TryReadUInt32(out uint gIndex);
            reader.TryReadSingle(out float mW);
            reader.TryReadSingle(out float mH);
            reader.TryReadSingle(out float mBx);
            reader.TryReadSingle(out float mBy);
            reader.TryReadSingle(out float mAdv);
            reader.TryReadInt32(out int rX);
            reader.TryReadInt32(out int rY);
            reader.TryReadInt32(out int rW);
            reader.TryReadInt32(out int rH);
            reader.TryReadSingle(out float gScale);
            reader.TryReadInt32(out int atlasIndex);
            reader.Position = entryEnd;

            glyphs.Add(new FontGlyphEntry(
                Index: gIndex,
                Metrics: new FontGlyphMetrics(mW, mH, mBx, mBy, mAdv),
                Rect: new FontGlyphRect(rX, rY, rW, rH),
                Scale: gScale,
                AtlasIndex: atlasIndex));
        }

        if (!reader.TryReadInt32(out int characterCount) || characterCount < 0 || characterCount > 200_000) return false;
        chars = new List<FontCharacterEntry>(characterCount);
        for (int i = 0; i < characterCount; i++)
        {
            if (!reader.TryReadUInt32(out _)) break; // m_ElementType
            if (!reader.TryReadUInt32(out uint unicode)) break;
            if (!reader.TryReadUInt32(out uint glyphIdx)) break;
            if (!reader.TryReadSingle(out float charScale)) break;
            chars.Add(new FontCharacterEntry(unicode, glyphIdx, charScale));
        }

        if (reader.TryReadInt32(out int atlasCount) && atlasCount >= 0 && atlasCount <= 64)
        {
            for (int i = 0; i < atlasCount; i++)
            {
                if (!reader.TryReadPPtr(out int texF, out long texP)) break;
                if (texP != 0)
                {
                    atlases.Add((texF, texP));
                }
            }

            // m_AtlasTextureIndex (int32), followed by 1..3 aligned UInt8 flags, then W/H/Padding/RenderMode.
            int posAfterAtlases = reader.Position;
            foreach (int flagCount in new[] { 3, 2, 1 })
            {
                reader.Position = posAfterAtlases;
                if (TryReadTrailingAtlasProps(ref reader, flagCount, out atlasWidth, out atlasHeight, out atlasPadding, out atlasRenderMode))
                {
                    return true;
                }
            }
        }

        return true;
    }

    private static bool TryReadFaceInfo(ref UnityBinReader reader, out FontFaceMetrics? faceInfo)
    {
        faceInfo = null;
        int startPos = reader.Position;

        // Unity 2020.2+ prepends int32 m_FaceIndex before m_FamilyName.
        if (!reader.TryPeekInt32(out int val0)) return false;
        bool hasFaceIndex = false;
        if (val0 >= 0 && val0 <= 16)
        {
            var probeNoIdx = reader;
            if (probeNoIdx.TryReadAlignedString(out string famCandidate, 128) && IsPlausibleFontString(famCandidate))
            {
                hasFaceIndex = false;
            }
            else
            {
                var probeWithIdx = reader;
                probeWithIdx.TryReadInt32(out _);
                if (probeWithIdx.TryReadAlignedString(out string fam2, 128) && IsPlausibleFontString(fam2))
                {
                    hasFaceIndex = true;
                }
            }
        }

        if (hasFaceIndex)
        {
            reader.TryReadInt32(out _);
        }

        if (!reader.TryReadAlignedString(out string familyName, 256) ||
            !reader.TryReadAlignedString(out string styleName, 128))
        {
            reader.Position = startPos;
            return false;
        }

        // m_PointSize is int32 in older Unity (< 2021.2) and float32 in Unity >= 2021.2.
        if (!reader.TryReadInt32(out int pointRaw))
        {
            reader.Position = startPos;
            return false;
        }

        float pointSize = pointRaw is > 0 and <= 512
            ? pointRaw
            : BitConverter.Int32BitsToSingle(pointRaw);

        if (float.IsNaN(pointSize) || float.IsInfinity(pointSize) || pointSize < 0 || pointSize > 2048)
        {
            reader.Position = startPos;
            return false;
        }

        if (!reader.TryReadSingle(out float scale)) return false;

        // Unity 2021.2+ inserts int32 m_UnitsPerEM right after m_Scale (typically 0 or 256..4096).
        if (reader.TryPeekInt32(out int unitsCandidate) &&
            (unitsCandidate == 0 || (unitsCandidate >= 128 && unitsCandidate <= 16384)))
        {
            // Check that reading next float yields normal lineHeight > 0 instead of huge exponent.
            var probe = reader;
            probe.TryReadInt32(out _);
            if (probe.TryReadSingle(out float lhProbe) && lhProbe >= 0f && lhProbe <= 4096f)
            {
                reader.TryReadInt32(out _);
            }
        }

        if (!reader.TryReadSingle(out float lineHeight) ||
            !reader.TryReadSingle(out float ascentLine) ||
            !reader.TryReadSingle(out float capLine) ||
            !reader.TryReadSingle(out float meanLine) ||
            !reader.TryReadSingle(out float baseline) ||
            !reader.TryReadSingle(out float descentLine) ||
            !reader.TryReadSingle(out float supOff) ||
            !reader.TryReadSingle(out _) || // supSize
            !reader.TryReadSingle(out float subOff) ||
            !reader.TryReadSingle(out _) || // subSize
            !reader.TryReadSingle(out float undOff) ||
            !reader.TryReadSingle(out float undThick) ||
            !reader.TryReadSingle(out _) || // strikeOff
            !reader.TryReadSingle(out _) || // strikeThick
            !reader.TryReadSingle(out float tabWidth))
        {
            return false;
        }

        faceInfo = new FontFaceMetrics(
            FamilyName: familyName,
            StyleName: styleName,
            PointSize: pointSize,
            Scale: scale,
            LineHeight: lineHeight,
            AscentLine: ascentLine,
            CapLine: capLine,
            MeanLine: meanLine,
            Baseline: baseline,
            DescentLine: descentLine,
            SuperscriptOffset: supOff,
            SubscriptOffset: subOff,
            UnderlineOffset: undOff,
            UnderlineThickness: undThick,
            TabWidth: tabWidth);
        return true;
    }

    private static bool TryReadTrailingAtlasProps(
        ref UnityBinReader reader,
        int flagCount,
        out int w,
        out int h,
        out int pad,
        out int rm)
    {
        w = h = pad = rm = 0;
        if (!reader.TryReadInt32(out _)) return false; // m_AtlasTextureIndex
        for (int i = 0; i < flagCount; i++)
        {
            if (!reader.TryReadByte(out _)) return false;
            reader.Align4();
        }

        int savedPos = reader.Position;
        if (reader.TryReadInt32(out w) && reader.TryReadInt32(out h) &&
            w is >= 0 and <= 8192 && h is >= 0 and <= 8192 &&
            reader.TryReadInt32(out pad) && pad is >= 0 and <= 128 &&
            reader.TryReadInt32(out rm))
        {
            return true;
        }

        reader.Position = savedPos;
        return false;
    }

    private static bool IsPlausibleFontString(string s)
    {
        if (s.Length == 0 || s.Length > 128)
        {
            return false;
        }

        foreach (char c in s)
        {
            if (char.IsControl(c))
            {
                return false;
            }
        }

        return true;
    }

    private struct UnityBinReader(byte[] data, bool bigPathId)
    {
        private readonly byte[] _data = data;
        private readonly bool _bigPathId = bigPathId;
        public int Position { get; set; }
        public readonly int Length => _data.Length;

        public void Align4()
        {
            int rem = Position & 3;
            if (rem != 0)
            {
                Position = Math.Min(_data.Length, Position + (4 - rem));
            }
        }

        public readonly bool TryPeekInt32(out int value)
        {
            if (Position + 4 > _data.Length)
            {
                value = 0;
                return false;
            }

            value = BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(Position, 4));
            return true;
        }

        public bool TryReadByte(out byte value)
        {
            if (Position + 1 > _data.Length)
            {
                value = 0;
                return false;
            }

            value = _data[Position++];
            return true;
        }

        public bool TryReadInt32(out int value)
        {
            if (Position + 4 > _data.Length)
            {
                value = 0;
                return false;
            }

            value = BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(Position, 4));
            Position += 4;
            return true;
        }

        public bool TryReadUInt32(out uint value)
        {
            if (Position + 4 > _data.Length)
            {
                value = 0;
                return false;
            }

            value = BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(Position, 4));
            Position += 4;
            return true;
        }

        public bool TryReadInt64(out long value)
        {
            if (Position + 8 > _data.Length)
            {
                value = 0;
                return false;
            }

            value = BinaryPrimitives.ReadInt64LittleEndian(_data.AsSpan(Position, 8));
            Position += 8;
            return true;
        }

        public bool TryReadSingle(out float value)
        {
            if (!TryReadInt32(out int bits))
            {
                value = 0;
                return false;
            }

            value = BitConverter.Int32BitsToSingle(bits);
            return true;
        }

        public bool TryReadPPtr(out int fileId, out long pathId)
        {
            fileId = 0;
            pathId = 0;
            if (!TryReadInt32(out fileId)) return false;
            if (_bigPathId)
            {
                return TryReadInt64(out pathId);
            }

            if (!TryReadInt32(out int path32)) return false;
            pathId = path32;
            return true;
        }

        public bool TryReadAlignedString(out string value, int maxLen = 4096)
        {
            value = string.Empty;
            if (!TryReadInt32(out int len) || len < 0 || len > maxLen || Position + len > _data.Length)
            {
                return false;
            }

            value = len == 0 ? string.Empty : Encoding.UTF8.GetString(_data, Position, len);
            Position += len;
            Align4();
            return true;
        }
    }
}
