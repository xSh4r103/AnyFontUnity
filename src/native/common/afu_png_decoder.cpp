#include "afu_png_decoder.h"

#include <windows.h>
#include <objbase.h>
#include <wincodec.h>
#include <cstdio>
#include <cstring>

namespace afu {

namespace {

template <typename T>
void SafeReleaseCom(T*& ptr) {
    if (ptr) {
        ptr->Release();
        ptr = nullptr;
    }
}

std::string FormatHr(HRESULT hr) {
    char buf[24]{};
    std::snprintf(buf, sizeof(buf), "0x%08lX", static_cast<unsigned long>(hr));
    return std::string(buf);
}

} // namespace

bool ReadBinaryFileBytes(const std::wstring& filePath, std::vector<uint8_t>& outBytes, std::string& outError) {
    outBytes.clear();
    outError.clear();

    if (filePath.empty()) {
        outError = "Empty file path";
        return false;
    }

    HANDLE hFile = CreateFileW(
        filePath.c_str(),
        GENERIC_READ,
        FILE_SHARE_READ | FILE_SHARE_WRITE,
        nullptr,
        OPEN_EXISTING,
        FILE_ATTRIBUTE_NORMAL,
        nullptr);
    if (hFile == INVALID_HANDLE_VALUE) {
        outError = "CreateFileW failed (Win32 error " + std::to_string(GetLastError()) + ")";
        return false;
    }

    LARGE_INTEGER fileSize{};
    if (!GetFileSizeEx(hFile, &fileSize) || fileSize.QuadPart <= 0 || fileSize.QuadPart > 64LL * 1024 * 1024) {
        CloseHandle(hFile);
        outError = "Invalid or oversized file";
        return false;
    }

    std::vector<uint8_t> buf(static_cast<size_t>(fileSize.QuadPart));
    size_t totalRead = 0;
    while (totalRead < buf.size()) {
        DWORD toRead = static_cast<DWORD>(buf.size() - totalRead);
        DWORD readNow = 0;
        if (!ReadFile(hFile, buf.data() + totalRead, toRead, &readNow, nullptr) || readNow == 0) {
            CloseHandle(hFile);
            outError = "ReadFile failed before EOF";
            return false;
        }
        totalRead += readNow;
    }

    CloseHandle(hFile);
    outBytes = std::move(buf);
    return true;
}

bool DecodePngToUnityBottomUpRgba32(
    const uint8_t* pngData,
    size_t pngSize,
    std::vector<uint8_t>& outRgbaBottomUp,
    int& outWidth,
    int& outHeight,
    std::string& outError) {
    outRgbaBottomUp.clear();
    outWidth = 0;
    outHeight = 0;
    outError.clear();

    if (!pngData || pngSize < 24 || pngSize > 64ULL * 1024 * 1024) {
        outError = "Invalid PNG buffer size";
        return false;
    }

    HRESULT hrCom = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    bool shouldUninit = (hrCom == S_OK || hrCom == S_FALSE);
    if (FAILED(hrCom) && hrCom != RPC_E_CHANGED_MODE) {
        outError = "CoInitializeEx failed: " + FormatHr(hrCom);
        return false;
    }

    IWICImagingFactory* factory = nullptr;
    IWICStream* stream = nullptr;
    IWICBitmapDecoder* decoder = nullptr;
    IWICBitmapFrameDecode* frame = nullptr;
    IWICFormatConverter* converter = nullptr;
    bool success = false;

    HRESULT hr = CoCreateInstance(
        CLSID_WICImagingFactory,
        nullptr,
        CLSCTX_INPROC_SERVER,
        IID_PPV_ARGS(&factory));
    if (FAILED(hr) || !factory) {
        outError = "WIC factory creation failed: " + FormatHr(hr);
        goto cleanup;
    }

    hr = factory->CreateStream(&stream);
    if (FAILED(hr) || !stream) {
        outError = "WIC CreateStream failed: " + FormatHr(hr);
        goto cleanup;
    }

    hr = stream->InitializeFromMemory(const_cast<BYTE*>(pngData), static_cast<DWORD>(pngSize));
    if (FAILED(hr)) {
        outError = "WIC InitializeFromMemory failed: " + FormatHr(hr);
        goto cleanup;
    }

    hr = factory->CreateDecoderFromStream(
        stream,
        &GUID_VendorMicrosoft,
        WICDecodeMetadataCacheOnDemand,
        &decoder);
    if (FAILED(hr) || !decoder) {
        outError = "WIC CreateDecoderFromStream failed: " + FormatHr(hr);
        goto cleanup;
    }

    hr = decoder->GetFrame(0, &frame);
    if (FAILED(hr) || !frame) {
        outError = "WIC GetFrame(0) failed: " + FormatHr(hr);
        goto cleanup;
    }

    {
        UINT w = 0;
        UINT h = 0;
        hr = frame->GetSize(&w, &h);
        if (FAILED(hr) || w == 0 || h == 0 || w > 16384 || h > 16384) {
            outError = "Invalid decoded image dimensions";
            goto cleanup;
        }

        hr = factory->CreateFormatConverter(&converter);
        if (FAILED(hr) || !converter) {
            outError = "WIC CreateFormatConverter failed: " + FormatHr(hr);
            goto cleanup;
        }

        hr = converter->Initialize(
            frame,
            GUID_WICPixelFormat32bppRGBA,
            WICBitmapDitherTypeNone,
            nullptr,
            0.0,
            WICBitmapPaletteTypeCustom);
        if (FAILED(hr)) {
            outError = "WIC converter Initialize(RGBA32) failed: " + FormatHr(hr);
            goto cleanup;
        }

        const size_t stride = static_cast<size_t>(w) * 4;
        const size_t totalBytes = stride * static_cast<size_t>(h);
        std::vector<uint8_t> topDown(totalBytes);

        hr = converter->CopyPixels(
            nullptr,
            static_cast<UINT>(stride),
            static_cast<UINT>(totalBytes),
            topDown.data());
        if (FAILED(hr)) {
            outError = "WIC CopyPixels failed: " + FormatHr(hr);
            goto cleanup;
        }

        outRgbaBottomUp.resize(totalBytes);
        for (UINT y = 0; y < h; ++y) {
            const uint8_t* srcRow = topDown.data() + static_cast<size_t>(h - 1 - y) * stride;
            uint8_t* dstRow = outRgbaBottomUp.data() + static_cast<size_t>(y) * stride;
            std::memcpy(dstRow, srcRow, stride);
        }

        outWidth = static_cast<int>(w);
        outHeight = static_cast<int>(h);
        success = true;
    }

cleanup:
    SafeReleaseCom(converter);
    SafeReleaseCom(frame);
    SafeReleaseCom(decoder);
    SafeReleaseCom(stream);
    SafeReleaseCom(factory);
    if (shouldUninit) {
        CoUninitialize();
    }
    return success;
}

} // namespace afu
