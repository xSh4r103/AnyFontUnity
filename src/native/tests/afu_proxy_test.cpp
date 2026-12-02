#include <windows.h>
#include <winver.h>
#include <nlohmann/json.hpp>
#include <cstdio>
#include <cwctype>
#include <string>
#include <vector>

#include "afu_common.h"
#include "afu_utf8.h"

namespace {

std::string ReadLogFileUtf8(const std::wstring& path) {
    HANDLE hFile = CreateFileW(
        path.c_str(),
        GENERIC_READ,
        FILE_SHARE_READ | FILE_SHARE_WRITE,
        nullptr,
        OPEN_EXISTING,
        FILE_ATTRIBUTE_NORMAL,
        nullptr);
    if (hFile == INVALID_HANDLE_VALUE) {
        return {};
    }

    LARGE_INTEGER sz{};
    if (!GetFileSizeEx(hFile, &sz) || sz.QuadPart <= 0 || sz.QuadPart > 1024 * 1024) {
        CloseHandle(hFile);
        return {};
    }

    std::string buf(static_cast<size_t>(sz.QuadPart), '\0');
    DWORD readNow = 0;
    ReadFile(hFile, buf.data(), static_cast<DWORD>(buf.size()), &readNow, nullptr);
    buf.resize(readNow);
    CloseHandle(hFile);
    return buf;
}

bool EndsWithIgnoreCaseWide(const std::wstring& str, const wchar_t* suffix) {
    size_t sLen = wcslen(suffix);
    if (str.size() < sLen) {
        return false;
    }
    return _wcsicmp(str.c_str() + (str.size() - sLen), suffix) == 0;
}

} // namespace

int wmain(int argc, wchar_t* argv[]) {
    SetConsoleOutputCP(CP_UTF8);

    if (argc < 5) {
        std::fprintf(stderr, "Usage: afu_proxy_test <proxy_dll_path> <probe_file_path> <expected_core_dll_or_NONE> <loader_log_path>\n");
        return 1;
    }

    std::wstring proxyPath = argv[1];
    std::wstring probePath = argv[2];
    std::wstring expectedCore = argv[3];
    std::wstring loaderLogPath = argv[4];

    HMODULE hProxy = LoadLibraryW(proxyPath.c_str());
    if (!hProxy) {
        std::fprintf(stderr, "LoadLibraryW failed for proxy DLL (Win32=%lu)\n", GetLastError());
        return 2;
    }

    nlohmann::json result = {
        {"arch", afu::GetArchName()},
        {"os_forward_ok", false}
    };

    if (EndsWithIgnoreCaseWide(proxyPath, L"winhttp.dll")) {
        using WinHttpCheckPlatform_t = BOOL(WINAPI*)();
        using WinHttpOpen_t = void*(WINAPI*)(LPCWSTR, DWORD, LPCWSTR, LPCWSTR, DWORD);
        using WinHttpCloseHandle_t = BOOL(WINAPI*)(void*);

        auto pCheckPlatform = reinterpret_cast<WinHttpCheckPlatform_t>(GetProcAddress(hProxy, "WinHttpCheckPlatform"));
        auto pOpen = reinterpret_cast<WinHttpOpen_t>(GetProcAddress(hProxy, "WinHttpOpen"));
        auto pClose = reinterpret_cast<WinHttpCloseHandle_t>(GetProcAddress(hProxy, "WinHttpCloseHandle"));

        if (!pCheckPlatform || !pOpen || !pClose) {
            std::fprintf(stderr, "Proxy winhttp.dll missing expected exports.\n");
            return 3;
        }
        if (!pCheckPlatform()) {
            std::fprintf(stderr, "WinHttpCheckPlatform returned FALSE.\n");
            return 4;
        }
        void* hSession = pOpen(L"AFU-Test/1.0", 0, nullptr, nullptr, 0);
        if (!hSession) {
            std::fprintf(stderr, "WinHttpOpen returned null (Win32=%lu).\n", GetLastError());
            return 5;
        }
        if (!pClose(hSession)) {
            std::fprintf(stderr, "WinHttpCloseHandle failed.\n");
            return 6;
        }
        result["os_forward_ok"] = true;
        result["proxy_kind"] = "winhttp";
    } else {
        using GetFileVersionInfoSizeW_t = DWORD(WINAPI*)(LPCWSTR, LPDWORD);
        using GetFileVersionInfoW_t = BOOL(WINAPI*)(LPCWSTR, DWORD, DWORD, LPVOID);
        using VerQueryValueW_t = BOOL(WINAPI*)(LPCVOID, LPCWSTR, LPVOID*, PUINT);

        auto pGetSizeW = reinterpret_cast<GetFileVersionInfoSizeW_t>(GetProcAddress(hProxy, "GetFileVersionInfoSizeW"));
        auto pGetInfoW = reinterpret_cast<GetFileVersionInfoW_t>(GetProcAddress(hProxy, "GetFileVersionInfoW"));
        auto pVerQueryW = reinterpret_cast<VerQueryValueW_t>(GetProcAddress(hProxy, "VerQueryValueW"));

        if (!pGetSizeW || !pGetInfoW || !pVerQueryW) {
            std::fprintf(stderr, "Proxy DLL missing one or more version.dll exports.\n");
            return 3;
        }

        DWORD dummyHandle = 0;
        DWORD verSize = pGetSizeW(probePath.c_str(), &dummyHandle);
        if (verSize == 0) {
            std::fprintf(stderr, "GetFileVersionInfoSizeW returned 0 for probe file.\n");
            return 4;
        }

        std::vector<BYTE> verBuf(verSize);
        if (!pGetInfoW(probePath.c_str(), dummyHandle, verSize, verBuf.data())) {
            std::fprintf(stderr, "GetFileVersionInfoW failed.\n");
            return 5;
        }

        VS_FIXEDFILEINFO* fixedInfo = nullptr;
        UINT fixedLen = 0;
        if (!pVerQueryW(verBuf.data(), L"\\", reinterpret_cast<LPVOID*>(&fixedInfo), &fixedLen) ||
            !fixedInfo || fixedLen < sizeof(VS_FIXEDFILEINFO) || fixedInfo->dwSignature != 0xFEEF04BDu) {
            std::fprintf(stderr, "VerQueryValueW failed or invalid VS_FIXEDFILEINFO.\n");
            return 6;
        }
        result["os_forward_ok"] = true;
        result["proxy_kind"] = "version";
        result["file_version_ms"] = fixedInfo->dwFileVersionMS;
    }

    bool bootstrapFinished = false;
    for (int i = 0; i < 200; ++i) {
        std::string logContent = ReadLogFileUtf8(loaderLogPath);
        if (logContent.find("Proxy bootstrap finished.") != std::string::npos) {
            bootstrapFinished = true;
            break;
        }
        Sleep(25);
    }

    if (!bootstrapFinished) {
        std::fprintf(stderr, "Timed out waiting for loader.log bootstrap completion.\n");
        return 7;
    }

    bool expectNone = (_wcsicmp(expectedCore.c_str(), L"NONE") == 0);
    HMODULE hLoadedCore = expectNone ? nullptr : GetModuleHandleW(expectedCore.c_str());

    if (expectNone) {
        if (GetModuleHandleW(L"afu_core_il2cpp.dll") != nullptr || GetModuleHandleW(L"afu_core_mono.dll") != nullptr) {
            std::fprintf(stderr, "Expected no core DLL loaded, but one is loaded.\n");
            return 8;
        }
    } else if (!hLoadedCore) {
        std::fprintf(stderr, "Expected core DLL '%s' is not loaded.\n", afu::WideToUtf8(expectedCore).c_str());
        return 9;
    }

    result["bootstrap_finished"] = bootstrapFinished;
    result["expected_core"] = afu::WideToUtf8(expectedCore);
    result["core_loaded"] = (hLoadedCore != nullptr);
    std::printf("%s\n", result.dump().c_str());
    return 0;
}
