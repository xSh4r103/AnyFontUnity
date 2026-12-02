#pragma once

#include <cstdint>
#include <string>
#include <vector>

namespace afu {

struct BakedSdfGlyph {
    int32_t unicode = 0;
    float x = 0.0f;
    float y = 0.0f;
    float width = 0.0f;
    float height = 0.0f;
    float xOffset = 0.0f;
    float yOffset = 0.0f;
    float xAdvance = 0.0f;
};

struct BakedSdfAtlas {
    int32_t atlasWidth = 1024;
    int32_t atlasHeight = 1024;
    int32_t padding = 5;
    float pointSize = 44.0f;
    float lineHeight = 50.0f;
    float ascender = 40.0f;
    float descender = -10.0f;
    float capHeight = 32.0f;
    float tabWidth = 24.0f;
    std::string familyName;
    std::vector<BakedSdfGlyph> glyphs;
    std::vector<uint8_t> rgbaPngBytes;
    uint8_t minSdfValue = 255;
    uint8_t maxSdfValue = 0;
};

/// Rasterizes all supported Latin + Vietnamese Unicode glyphs from <paramref name="fontPathW"/>
/// using Win32 GDI outline rasterization, computes an exact 2D Signed Distance Field atlas,
/// and encodes it as a valid RGBA32 PNG ready for Unity ImageConversion.LoadImage.
bool BakeTrueTypeSdfAtlas(
    const std::wstring& fontPathW,
    int32_t targetAtlasWidth,
    int32_t targetAtlasHeight,
    int32_t preferredPadding,
    BakedSdfAtlas& outAtlas,
    std::string& outError);

} // namespace afu
