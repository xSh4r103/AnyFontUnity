#include "afu_sdf_baker.h"

#include <windows.h>

#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <fstream>
#include <unordered_set>
#include <vector>

#include "afu_utf8.h"

namespace afu {

namespace {

uint16_t ReadBE16(const uint8_t* p) {
    return static_cast<uint16_t>((static_cast<uint16_t>(p[0]) << 8) | p[1]);
}

uint32_t ReadBE32(const uint8_t* p) {
    return (static_cast<uint32_t>(p[0]) << 24) |
           (static_cast<uint32_t>(p[1]) << 16) |
           (static_cast<uint32_t>(p[2]) << 8) |
           static_cast<uint32_t>(p[3]);
}

void WriteBE32(std::vector<uint8_t>& out, uint32_t v) {
    out.push_back(static_cast<uint8_t>((v >> 24) & 0xFF));
    out.push_back(static_cast<uint8_t>((v >> 16) & 0xFF));
    out.push_back(static_cast<uint8_t>((v >> 8) & 0xFF));
    out.push_back(static_cast<uint8_t>(v & 0xFF));
}

void WriteLE16(std::vector<uint8_t>& out, uint16_t v) {
    out.push_back(static_cast<uint8_t>(v & 0xFF));
    out.push_back(static_cast<uint8_t>((v >> 8) & 0xFF));
}

uint32_t ComputeCrc32(const uint8_t* data, size_t len) {
    static const auto kTable = []() {
        std::array<uint32_t, 256> t{};
        for (uint32_t i = 0; i < 256; ++i) {
            uint32_t c = i;
            for (int k = 0; k < 8; ++k) {
                c = (c & 1u) ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
            }
            t[i] = c;
        }
        return t;
    }();

    uint32_t crc = 0xFFFFFFFFu;
    for (size_t i = 0; i < len; ++i) {
        crc = kTable[(crc ^ data[i]) & 0xFFu] ^ (crc >> 8);
    }
    return crc ^ 0xFFFFFFFFu;
}

uint32_t ComputeAdler32(const uint8_t* data, size_t len) {
    constexpr uint32_t kMod = 65521u;
    uint32_t s1 = 1u;
    uint32_t s2 = 0u;
    for (size_t i = 0; i < len; ++i) {
        s1 = (s1 + data[i]) % kMod;
        s2 = (s2 + s1) % kMod;
    }
    return (s2 << 16) | s1;
}

void AppendPngChunk(std::vector<uint8_t>& out, const char tag[4], const uint8_t* payload, size_t payloadLen) {
    WriteBE32(out, static_cast<uint32_t>(payloadLen));
    size_t crcStart = out.size();
    out.push_back(static_cast<uint8_t>(tag[0]));
    out.push_back(static_cast<uint8_t>(tag[1]));
    out.push_back(static_cast<uint8_t>(tag[2]));
    out.push_back(static_cast<uint8_t>(tag[3]));
    if (payloadLen > 0 && payload) {
        out.insert(out.end(), payload, payload + payloadLen);
    }
    uint32_t crc = ComputeCrc32(out.data() + crcStart, 4 + payloadLen);
    WriteBE32(out, crc);
}

std::vector<uint8_t> EncodeAlphaToRgbaPng(int32_t width, int32_t height, const std::vector<uint8_t>& alphaTopDown) {
    const size_t rowStride = 1 + static_cast<size_t>(width) * 4;
    const size_t rawSize = rowStride * static_cast<size_t>(height);
    std::vector<uint8_t> raw(rawSize, 0);

    for (int32_t y = 0; y < height; ++y) {
        uint8_t* dstRow = raw.data() + static_cast<size_t>(y) * rowStride;
        dstRow[0] = 0; // PNG filter: None
        const uint8_t* srcRow = alphaTopDown.data() + static_cast<size_t>(y) * static_cast<size_t>(width);
        uint8_t* px = dstRow + 1;
        for (int32_t x = 0; x < width; ++x) {
            px[0] = 255;
            px[1] = 255;
            px[2] = 255;
            px[3] = srcRow[x];
            px += 4;
        }
    }

    // Build zlib stream with uncompressed stored DEFLATE blocks (no external zlib needed).
    std::vector<uint8_t> zlibData;
    zlibData.reserve(rawSize + (rawSize / 65535 + 1) * 5 + 8);
    zlibData.push_back(0x78); // CM=8 (DEFLATE), CINFO=7 (32K window)
    zlibData.push_back(0x01); // FLEVEL=0, FDICT=0, FCHECK (0x7801 % 31 == 0)

    size_t offset = 0;
    while (offset < rawSize) {
        size_t remain = rawSize - offset;
        uint16_t blockLen = static_cast<uint16_t>(std::min<size_t>(remain, 65535u));
        bool isFinal = (offset + blockLen >= rawSize);
        zlibData.push_back(isFinal ? 0x01 : 0x00);
        WriteLE16(zlibData, blockLen);
        WriteLE16(zlibData, static_cast<uint16_t>(~blockLen));
        zlibData.insert(zlibData.end(), raw.data() + offset, raw.data() + offset + blockLen);
        offset += blockLen;
    }
    WriteBE32(zlibData, ComputeAdler32(raw.data(), raw.size()));

    std::vector<uint8_t> png;
    png.reserve(zlibData.size() + 64);
    static constexpr uint8_t kSig[8] = {137, 80, 78, 71, 13, 10, 26, 10};
    png.insert(png.end(), kSig, kSig + 8);

    std::vector<uint8_t> ihdr;
    ihdr.reserve(13);
    WriteBE32(ihdr, static_cast<uint32_t>(width));
    WriteBE32(ihdr, static_cast<uint32_t>(height));
    ihdr.push_back(8); // bit depth
    ihdr.push_back(6); // RGBA
    ihdr.push_back(0); // compression method
    ihdr.push_back(0); // filter method
    ihdr.push_back(0); // interlace method
    AppendPngChunk(png, "IHDR", ihdr.data(), ihdr.size());
    AppendPngChunk(png, "IDAT", zlibData.data(), zlibData.size());
    AppendPngChunk(png, "IEND", nullptr, 0);
    return png;
}

std::string ExtractFontFamilyFromSfnt(const std::wstring& filePath) {
    std::ifstream ifs(filePath, std::ios::binary | std::ios::ate);
    if (ifs.is_open()) {
        std::streamsize sz = ifs.tellg();
        if (sz >= 12 && sz <= 64 * 1024 * 1024) {
            std::vector<uint8_t> data(static_cast<size_t>(sz));
            ifs.seekg(0);
            if (ifs.read(reinterpret_cast<char*>(data.data()), sz)) {
                uint16_t numTables = ReadBE16(data.data() + 4);
                if (12ULL + static_cast<size_t>(numTables) * 16ULL <= data.size()) {
                    uint32_t nameOffset = 0;
                    uint32_t nameLength = 0;
                    for (uint16_t i = 0; i < numTables; ++i) {
                        const uint8_t* rec = data.data() + 12 + static_cast<size_t>(i) * 16;
                        if (ReadBE32(rec) == 0x6E616D65u) {
                            nameOffset = ReadBE32(rec + 8);
                            nameLength = ReadBE32(rec + 12);
                            break;
                        }
                    }

                    if (nameOffset > 0 && static_cast<uint64_t>(nameOffset) + 6ULL <= data.size()) {
                        const uint8_t* nameTbl = data.data() + nameOffset;
                        size_t maxTbl = std::min<size_t>(data.size() - nameOffset, nameLength);
                        if (maxTbl >= 6) {
                            uint16_t count = ReadBE16(nameTbl + 2);
                            uint16_t stringOffset = ReadBE16(nameTbl + 4);
                            if (6ULL + static_cast<size_t>(count) * 12ULL <= maxTbl) {
                                std::string best1;
                                std::string best16;
                                std::string best4;
                                std::string mac1;
                                for (uint16_t i = 0; i < count; ++i) {
                                    const uint8_t* entry = nameTbl + 6 + static_cast<size_t>(i) * 12;
                                    uint16_t platformId = ReadBE16(entry + 0);
                                    uint16_t nameId = ReadBE16(entry + 6);
                                    uint16_t len = ReadBE16(entry + 8);
                                    uint16_t off = ReadBE16(entry + 10);
                                    if (len == 0 || (nameId != 1 && nameId != 16 && nameId != 4)) continue;
                                    uint64_t absStart = static_cast<uint64_t>(stringOffset) + off;
                                    if (absStart + len > maxTbl) continue;

                                    const uint8_t* strBytes = nameTbl + absStart;
                                    if (platformId == 3 || platformId == 0) {
                                        std::wstring ws;
                                        ws.reserve(len / 2);
                                        for (size_t j = 0; j + 1 < len; j += 2) {
                                            ws.push_back(static_cast<wchar_t>((static_cast<uint16_t>(strBytes[j]) << 8) | strBytes[j + 1]));
                                        }
                                        std::string utf8 = WideToUtf8(ws);
                                        if (!utf8.empty()) {
                                            if (nameId == 1 && best1.empty()) best1 = std::move(utf8);
                                            else if (nameId == 16 && best16.empty()) best16 = std::move(utf8);
                                            else if (nameId == 4 && best4.empty()) best4 = std::move(utf8);
                                        }
                                    } else if (platformId == 1 && nameId == 1 && mac1.empty()) {
                                        mac1.assign(reinterpret_cast<const char*>(strBytes), len);
                                    }
                                }
                                if (!best1.empty()) return best1;
                                if (!best16.empty()) return best16;
                                if (!best4.empty()) return best4;
                                if (!mac1.empty()) return mac1;
                            }
                        }
                    }
                }
            }
        }
    }

    size_t slash = filePath.find_last_of(L"\\/");
    std::wstring base = (slash != std::wstring::npos) ? filePath.substr(slash + 1) : filePath;
    size_t dot = base.rfind(L'.');
    if (dot != std::wstring::npos) {
        base = base.substr(0, dot);
    }
    return WideToUtf8(base);
}

std::vector<int32_t> BuildTargetCodepoints() {
    std::vector<int32_t> cps;
    std::unordered_set<int32_t> seen;
    auto push = [&](int32_t cp) {
        if (seen.insert(cp).second) {
            cps.push_back(cp);
        }
    };

    for (int32_t c = 0x0020; c <= 0x007E; ++c) push(c);
    for (int32_t c = 0x00A0; c <= 0x00FF; ++c) push(c);

    // Vietnamese extended Latin + full precomposed Vietnamese block
    push(0x0102); push(0x0103); // Ă ă
    push(0x0110); push(0x0111); // Đ đ
    push(0x0128); push(0x0129); // Ĩ ĩ
    push(0x0168); push(0x0169); // Ũ ũ
    push(0x01A0); push(0x01A1); // Ơ ơ
    push(0x01AF); push(0x01B0); // Ư ư
    for (int32_t c = 0x1EA0; c <= 0x1EF9; ++c) push(c);

    // Common UI typography & currency symbols
    push(0x2013); push(0x2014);
    push(0x2018); push(0x2019);
    push(0x201C); push(0x201D);
    push(0x2022); push(0x2026);
    push(0x20AB); push(0x20AC);
    push(0x2122);

    // Cyrillic block (Russian, Ukrainian, Belarusian, Serbian)
    for (int32_t c = 0x0400; c <= 0x045F; ++c) push(c);
    push(0x0490); push(0x0491);

    // Common VN/CJK fullwidth quotes & punctuation
    for (int32_t c = 0x3000; c <= 0x3002; ++c) push(c);
    for (int32_t c = 0x3008; c <= 0x3011; ++c) push(c);
    push(0xFF01); push(0xFF0C); push(0xFF0E);
    push(0xFF1A); push(0xFF1B); push(0xFF1F);
    return cps;
}

// 1D exact Squared Euclidean Distance Transform (Felzenszwalb-Huttenlocher)
void Edt1D(const float* f, int n, float* d, std::vector<int>& v, std::vector<float>& z) {
    constexpr float kInf = 1e18f;
    if (n <= 0) return;
    v.resize(static_cast<size_t>(n));
    z.resize(static_cast<size_t>(n) + 1);

    int k = 0;
    v[0] = 0;
    z[0] = -kInf;
    z[1] = kInf;

    for (int q = 1; q < n; ++q) {
        float s = 0.0f;
        while (true) {
            int vk = v[static_cast<size_t>(k)];
            float denom = 2.0f * static_cast<float>(q - vk);
            s = ((f[q] + static_cast<float>(q * q)) - (f[vk] + static_cast<float>(vk * vk))) / denom;
            if (s <= z[static_cast<size_t>(k)] && k > 0) {
                --k;
            } else {
                break;
            }
        }
        ++k;
        v[static_cast<size_t>(k)] = q;
        z[static_cast<size_t>(k)] = s;
        z[static_cast<size_t>(k) + 1] = kInf;
    }

    k = 0;
    for (int q = 0; q < n; ++q) {
        while (z[static_cast<size_t>(k) + 1] < static_cast<float>(q)) {
            ++k;
        }
        int vk = v[static_cast<size_t>(k)];
        float diff = static_cast<float>(q - vk);
        d[q] = diff * diff + f[vk];
    }
}

void ComputeEdt2D(int w, int h, std::vector<float>& grid) {
    int maxDim = std::max(w, h);
    std::vector<float> lineIn(static_cast<size_t>(maxDim));
    std::vector<float> lineOut(static_cast<size_t>(maxDim));
    std::vector<int> v;
    std::vector<float> z;

    for (int x = 0; x < w; ++x) {
        for (int y = 0; y < h; ++y) {
            lineIn[static_cast<size_t>(y)] = grid[static_cast<size_t>(y) * w + x];
        }
        Edt1D(lineIn.data(), h, lineOut.data(), v, z);
        for (int y = 0; y < h; ++y) {
            grid[static_cast<size_t>(y) * w + x] = lineOut[static_cast<size_t>(y)];
        }
    }

    for (int y = 0; y < h; ++y) {
        float* row = grid.data() + static_cast<size_t>(y) * w;
        Edt1D(row, w, lineOut.data(), v, z);
        std::memcpy(row, lineOut.data(), static_cast<size_t>(w) * sizeof(float));
    }
}

struct RasterizedGlyphTemp {
    int32_t unicode = 0;
    uint32_t blackBoxX = 0;
    uint32_t blackBoxY = 0;
    int32_t originX = 0;
    int32_t originY = 0;
    int32_t advanceX = 0;
    uint32_t stride = 0;
    std::vector<uint8_t> gray0To64;
    int32_t packedX = 0;
    int32_t packedY = 0;
};

} // namespace

bool BakeTrueTypeSdfAtlas(
    const std::wstring& fontPathW,
    int32_t targetAtlasWidth,
    int32_t targetAtlasHeight,
    int32_t preferredPadding,
    BakedSdfAtlas& outAtlas,
    std::string& outError) {
    outError.clear();
    if (fontPathW.empty()) {
        outError = "Font path is empty.";
        return false;
    }

    DWORD attrs = GetFileAttributesW(fontPathW.c_str());
    if (attrs == INVALID_FILE_ATTRIBUTES || (attrs & FILE_ATTRIBUTE_DIRECTORY) != 0) {
        outError = "Font file does not exist: " + WideToUtf8(fontPathW);
        return false;
    }

    AddFontResourceExW(fontPathW.c_str(), FR_PRIVATE, nullptr);
    std::string familyName = ExtractFontFamilyFromSfnt(fontPathW);
    std::wstring familyW = Utf8ToWide(familyName);

    int32_t atlasW = std::clamp(targetAtlasWidth, 256, 2048);
    int32_t atlasH = std::clamp(targetAtlasHeight, 256, 2048);
    int32_t basePad = std::clamp(preferredPadding, 4, 7);

    HDC hdc = CreateCompatibleDC(nullptr);
    if (!hdc) {
        outError = "CreateCompatibleDC failed.";
        return false;
    }

    std::vector<int32_t> targetCodepoints = BuildTargetCodepoints();
    static constexpr MAT2 kIdentityMat = {{0, 1}, {0, 0}, {0, 0}, {0, 1}};

    struct AtlasAttempt {
        int32_t w;
        int32_t h;
        bool fallbackHighRes;
    };
    std::vector<AtlasAttempt> atlasAttempts = {{atlasW, atlasH, false}};
    if (atlasW < 2048 || atlasH < 2048) {
        atlasAttempts.push_back({2048, 2048, true});
    }

    bool bakedOk = false;
    int32_t finalAttemptW = atlasW;
    int32_t finalAttemptH = atlasH;
    for (const AtlasAttempt& attempt : atlasAttempts) {
        finalAttemptW = attempt.w;
        finalAttemptH = attempt.h;
        static constexpr int32_t kPrimaryPx[] = {44, 36, 30, 24};
        static constexpr int32_t kFallbackPx[] = {36, 30, 24};
        const int32_t* pxList = attempt.fallbackHighRes ? kFallbackPx : kPrimaryPx;
        const size_t pxCount = attempt.fallbackHighRes ? std::size(kFallbackPx) : std::size(kPrimaryPx);

        for (size_t pi = 0; pi < pxCount; ++pi) {
            int32_t samplePx = pxList[pi];
            int32_t tryW = attempt.w;
            int32_t tryH = attempt.h;
            int32_t pad = basePad;
            if (samplePx <= 30 && pad > 4) {
                pad = 4;
            }

        HFONT hFont = CreateFontW(
            -samplePx,
            0,
            0,
            0,
            FW_NORMAL,
            FALSE,
            FALSE,
            FALSE,
            DEFAULT_CHARSET,
            OUT_TT_ONLY_PRECIS,
            CLIP_DEFAULT_PRECIS,
            ANTIALIASED_QUALITY,
            DEFAULT_PITCH | FF_DONTCARE,
            familyW.c_str());
        if (!hFont) {
            continue;
        }

        HGDIOBJ prevObj = SelectObject(hdc, hFont);
        TEXTMETRICW tm{};
        GetTextMetricsW(hdc, &tm);

        float ascender = static_cast<float>(tm.tmAscent);
        float descender = -static_cast<float>(tm.tmDescent);
        float lineHeight = static_cast<float>(tm.tmHeight + tm.tmExternalLeading);
        if (lineHeight < ascender - descender) {
            lineHeight = ascender - descender;
        }
        float capHeight = ascender * 0.72f;

        std::vector<uint8_t> otmBuf(sizeof(OUTLINETEXTMETRICW) + 512, 0);
        auto* otm = reinterpret_cast<OUTLINETEXTMETRICW*>(otmBuf.data());
        otm->otmSize = static_cast<UINT>(otmBuf.size());
        if (GetOutlineTextMetricsW(hdc, static_cast<UINT>(otmBuf.size()), otm) != 0) {
            if (otm->otmEMSquare > 0 && otm->otmsCapEmHeight > 0) {
                float scaledCap = static_cast<float>(otm->otmsCapEmHeight) * static_cast<float>(samplePx) / static_cast<float>(otm->otmEMSquare);
                if (scaledCap > 1.0f && scaledCap <= ascender * 1.15f) {
                    capHeight = scaledCap;
                }
            }
        }

        std::vector<RasterizedGlyphTemp> temps;
        temps.reserve(targetCodepoints.size());

        for (int32_t cp : targetCodepoints) {
            if (cp > 0xFFFF) continue;
            wchar_t wch = static_cast<wchar_t>(cp);
            WORD gIdx = 0;
            if (cp != 0x0020) {
                DWORD res = GetGlyphIndicesW(hdc, &wch, 1, &gIdx, GGI_MARK_NONEXISTING_GLYPHS);
                if (res == GDI_ERROR || gIdx == 0xFFFF) {
                    continue;
                }
            }

            GLYPHMETRICS gm{};
            DWORD bufLen = GetGlyphOutlineW(hdc, static_cast<UINT>(cp), GGO_GRAY8_BITMAP, &gm, 0, nullptr, &kIdentityMat);

            RasterizedGlyphTemp temp;
            temp.unicode = cp;

            if (bufLen == GDI_ERROR || bufLen == 0 || gm.gmBlackBoxX == 0 || gm.gmBlackBoxY == 0) {
                GLYPHMETRICS metricsOnly{};
                DWORD mRes = GetGlyphOutlineW(hdc, static_cast<UINT>(cp), GGO_METRICS, &metricsOnly, 0, nullptr, &kIdentityMat);
                if (mRes == GDI_ERROR) {
                    if (cp != 0x0020) continue;
                    temp.advanceX = std::max(4, samplePx / 4);
                } else {
                    temp.advanceX = metricsOnly.gmCellIncX;
                }
                temps.push_back(std::move(temp));
                continue;
            }

            temp.gray0To64.resize(bufLen);
            DWORD got = GetGlyphOutlineW(hdc, static_cast<UINT>(cp), GGO_GRAY8_BITMAP, &gm, bufLen, temp.gray0To64.data(), &kIdentityMat);
            if (got == GDI_ERROR) {
                continue;
            }

            temp.blackBoxX = gm.gmBlackBoxX;
            temp.blackBoxY = gm.gmBlackBoxY;
            temp.originX = gm.gmptGlyphOrigin.x;
            temp.originY = gm.gmptGlyphOrigin.y;
            temp.advanceX = gm.gmCellIncX;
            temp.stride = (gm.gmBlackBoxX + 3u) & ~3u;
            temps.push_back(std::move(temp));
        }

        SelectObject(hdc, prevObj);
        DeleteObject(hFont);

        if (temps.empty()) {
            continue;
        }

        // Shelf-pack padded glyph boxes into atlasW x atlasH (1px gutter between cells)
        int32_t curX = 1;
        int32_t curY = 1;
        int32_t shelfH = 0;
        bool fitsAtlas = true;

        for (RasterizedGlyphTemp& g : temps) {
            if (g.blackBoxX == 0 || g.blackBoxY == 0) {
                continue;
            }
            int32_t cellW = static_cast<int32_t>(g.blackBoxX) + 2 * pad;
            int32_t cellH = static_cast<int32_t>(g.blackBoxY) + 2 * pad;
            if (cellW + 2 > tryW) {
                fitsAtlas = false;
                break;
            }
            if (curX + cellW + 1 > tryW) {
                curX = 1;
                curY += shelfH + 1;
                shelfH = 0;
            }
            if (curY + cellH + 1 > tryH) {
                fitsAtlas = false;
                break;
            }
            g.packedX = curX;
            g.packedY = curY;
            curX += cellW + 1;
            if (cellH > shelfH) {
                shelfH = cellH;
            }
        }

        if (!fitsAtlas) {
            continue;
        }

        std::vector<uint8_t> alphaAtlas(static_cast<size_t>(tryW) * static_cast<size_t>(tryH), 0);
        std::vector<BakedSdfGlyph> bakedGlyphs;
        bakedGlyphs.reserve(temps.size());
        uint8_t minVal = 255;
        uint8_t maxVal = 0;
        float tabWidth = static_cast<float>(samplePx);

        constexpr float kInf = 1e18f;
        std::vector<float> gridOut;
        std::vector<float> gridIn;

        for (const RasterizedGlyphTemp& g : temps) {
            if (g.unicode == 0x0020 && g.advanceX > 0) {
                tabWidth = static_cast<float>(g.advanceX) * 4.0f;
            }
            if (g.blackBoxX == 0 || g.blackBoxY == 0) {
                BakedSdfGlyph bg;
                bg.unicode = g.unicode;
                bg.xAdvance = static_cast<float>(g.advanceX);
                bakedGlyphs.push_back(bg);
                continue;
            }

            const int bw = static_cast<int>(g.blackBoxX);
            const int bh = static_cast<int>(g.blackBoxY);
            const int cellW = bw + 2 * pad;
            const int cellH = bh + 2 * pad;
            const size_t cellPixels = static_cast<size_t>(cellW) * static_cast<size_t>(cellH);

            gridOut.assign(cellPixels, kInf);
            gridIn.assign(cellPixels, kInf);

            for (int y = 0; y < cellH; ++y) {
                int gy = y - pad;
                for (int x = 0; x < cellW; ++x) {
                    int gx = x - pad;
                    uint8_t cov = 0;
                    if (gx >= 0 && gx < bw && gy >= 0 && gy < bh) {
                        cov = g.gray0To64[static_cast<size_t>(gy) * g.stride + static_cast<size_t>(gx)];
                    }
                    size_t idx = static_cast<size_t>(y) * cellW + static_cast<size_t>(x);
                    if (cov >= 32) {
                        gridOut[idx] = 0.0f;
                    } else {
                        gridIn[idx] = 0.0f;
                    }
                }
            }

            ComputeEdt2D(cellW, cellH, gridOut);
            ComputeEdt2D(cellW, cellH, gridIn);

            const float padF = static_cast<float>(pad);
            for (int y = 0; y < cellH; ++y) {
                int gy = y - pad;
                uint8_t* dstRow = alphaAtlas.data() + static_cast<size_t>(g.packedY + y) * tryW + g.packedX;
                for (int x = 0; x < cellW; ++x) {
                    int gx = x - pad;
                    uint8_t cov = 0;
                    if (gx >= 0 && gx < bw && gy >= 0 && gy < bh) {
                        cov = g.gray0To64[static_cast<size_t>(gy) * g.stride + static_cast<size_t>(gx)];
                    }
                    size_t idx = static_cast<size_t>(y) * cellW + static_cast<size_t>(x);

                    float signedDist = 0.0f;
                    if (cov > 0 && cov < 64) {
                        signedDist = 0.5f - (static_cast<float>(cov) / 64.0f);
                    } else if (cov >= 64) {
                        float dIn = std::sqrt(gridIn[idx]);
                        signedDist = -(std::max(0.5f, dIn) - 0.5f);
                    } else {
                        float dOut = std::sqrt(gridOut[idx]);
                        signedDist = std::max(0.5f, dOut) - 0.5f;
                    }

                    long q = std::lround(128.0f - (signedDist / padF) * 127.0f);
                    uint8_t sdf = static_cast<uint8_t>(std::clamp<long>(q, 0L, 255L));
                    dstRow[x] = sdf;
                    if (sdf < minVal) minVal = sdf;
                    if (sdf > maxVal) maxVal = sdf;
                }
            }

            BakedSdfGlyph bg;
            bg.unicode = g.unicode;
            bg.x = static_cast<float>(g.packedX + pad);
            bg.y = static_cast<float>(g.packedY + pad);
            bg.width = static_cast<float>(bw);
            bg.height = static_cast<float>(bh);
            bg.xOffset = static_cast<float>(g.originX);
            bg.yOffset = static_cast<float>(g.originY);
            bg.xAdvance = static_cast<float>(g.advanceX);
            bakedGlyphs.push_back(bg);
        }

        outAtlas.atlasWidth = tryW;
        outAtlas.atlasHeight = tryH;
        outAtlas.padding = pad;
        outAtlas.pointSize = static_cast<float>(samplePx);
        outAtlas.lineHeight = lineHeight;
        outAtlas.ascender = ascender;
        outAtlas.descender = descender;
        outAtlas.capHeight = capHeight;
        outAtlas.tabWidth = tabWidth;
        outAtlas.familyName = familyName;
        outAtlas.glyphs = std::move(bakedGlyphs);
        outAtlas.minSdfValue = minVal;
        outAtlas.maxSdfValue = maxVal;
        outAtlas.rgbaPngBytes = EncodeAlphaToRgbaPng(tryW, tryH, alphaAtlas);
        bakedOk = !outAtlas.glyphs.empty() && !outAtlas.rgbaPngBytes.empty();
        if (bakedOk) {
            break;
        }
        }
        if (bakedOk) {
            break;
        }
    }

    DeleteDC(hdc);

    if (!bakedOk) {
        outError = "Failed to rasterize or pack SDF atlas within " + std::to_string(finalAttemptW) + "x" + std::to_string(finalAttemptH);
        return false;
    }
    return true;
}

} // namespace afu
