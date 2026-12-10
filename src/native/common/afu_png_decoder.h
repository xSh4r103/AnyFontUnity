#pragma once

#include <cstdint>
#include <string>
#include <vector>

namespace afu {

/// Reads an entire binary file from disk using Win32 CreateFileW (up to 64 MiB).
bool ReadBinaryFileBytes(const std::wstring& filePath, std::vector<uint8_t>& outBytes, std::string& outError);

/// Decodes PNG bytes into Unity bottom-up RGBA32 raw pixel data using Windows Imaging Component (WIC).
bool DecodePngToUnityBottomUpRgba32(
    const uint8_t* pngData,
    size_t pngSize,
    std::vector<uint8_t>& outRgbaBottomUp,
    int& outWidth,
    int& outHeight,
    std::string& outError);

} // namespace afu
