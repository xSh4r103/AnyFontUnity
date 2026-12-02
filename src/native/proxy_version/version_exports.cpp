#include <windows.h>

namespace {

using GetFileVersionInfoA_t = BOOL(WINAPI*)(LPCSTR, DWORD, DWORD, LPVOID);
using GetFileVersionInfoByHandle_t = DWORD(WINAPI*)(DWORD, HANDLE, LPVOID*, PDWORD);
using GetFileVersionInfoExA_t = BOOL(WINAPI*)(DWORD, LPCSTR, DWORD, DWORD, LPVOID);
using GetFileVersionInfoExW_t = BOOL(WINAPI*)(DWORD, LPCWSTR, DWORD, DWORD, LPVOID);
using GetFileVersionInfoSizeA_t = DWORD(WINAPI*)(LPCSTR, LPDWORD);
using GetFileVersionInfoSizeExA_t = DWORD(WINAPI*)(DWORD, LPCSTR, LPDWORD);
using GetFileVersionInfoSizeExW_t = DWORD(WINAPI*)(DWORD, LPCWSTR, LPDWORD);
using GetFileVersionInfoSizeW_t = DWORD(WINAPI*)(LPCWSTR, LPDWORD);
using GetFileVersionInfoW_t = BOOL(WINAPI*)(LPCWSTR, DWORD, DWORD, LPVOID);
using VerFindFileA_t = DWORD(WINAPI*)(DWORD, LPCSTR, LPCSTR, LPCSTR, LPSTR, PUINT, LPSTR, PUINT);
using VerFindFileW_t = DWORD(WINAPI*)(DWORD, LPCWSTR, LPCWSTR, LPCWSTR, LPWSTR, PUINT, LPWSTR, PUINT);
using VerInstallFileA_t = DWORD(WINAPI*)(DWORD, LPCSTR, LPCSTR, LPCSTR, LPCSTR, LPCSTR, LPSTR, PUINT);
using VerInstallFileW_t = DWORD(WINAPI*)(DWORD, LPCWSTR, LPCWSTR, LPCWSTR, LPCWSTR, LPCWSTR, LPWSTR, PUINT);
using VerLanguageNameA_t = DWORD(WINAPI*)(DWORD, LPSTR, DWORD);
using VerLanguageNameW_t = DWORD(WINAPI*)(DWORD, LPWSTR, DWORD);
using VerQueryValueA_t = BOOL(WINAPI*)(LPCVOID, LPCSTR, LPVOID*, PUINT);
using VerQueryValueW_t = BOOL(WINAPI*)(LPCVOID, LPCWSTR, LPVOID*, PUINT);

struct SystemVersionApi {
    HMODULE module = nullptr;
    GetFileVersionInfoA_t pGetFileVersionInfoA = nullptr;
    GetFileVersionInfoByHandle_t pGetFileVersionInfoByHandle = nullptr;
    GetFileVersionInfoExA_t pGetFileVersionInfoExA = nullptr;
    GetFileVersionInfoExW_t pGetFileVersionInfoExW = nullptr;
    GetFileVersionInfoSizeA_t pGetFileVersionInfoSizeA = nullptr;
    GetFileVersionInfoSizeExA_t pGetFileVersionInfoSizeExA = nullptr;
    GetFileVersionInfoSizeExW_t pGetFileVersionInfoSizeExW = nullptr;
    GetFileVersionInfoSizeW_t pGetFileVersionInfoSizeW = nullptr;
    GetFileVersionInfoW_t pGetFileVersionInfoW = nullptr;
    VerFindFileA_t pVerFindFileA = nullptr;
    VerFindFileW_t pVerFindFileW = nullptr;
    VerInstallFileA_t pVerInstallFileA = nullptr;
    VerInstallFileW_t pVerInstallFileW = nullptr;
    VerLanguageNameA_t pVerLanguageNameA = nullptr;
    VerLanguageNameW_t pVerLanguageNameW = nullptr;
    VerQueryValueA_t pVerQueryValueA = nullptr;
    VerQueryValueW_t pVerQueryValueW = nullptr;
};

INIT_ONCE g_initOnce = INIT_ONCE_STATIC_INIT;
SystemVersionApi g_api{};

BOOL CALLBACK InitSystemVersionCallback(PINIT_ONCE /*initOnce*/, PVOID /*param*/, PVOID* /*context*/) {
    HMODULE hSelf = nullptr;
    GetModuleHandleExW(
        GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
        reinterpret_cast<LPCWSTR>(&InitSystemVersionCallback),
        &hSelf);

    wchar_t sysDir[MAX_PATH]{};
    UINT len = GetSystemDirectoryW(sysDir, MAX_PATH);
    if (len == 0 || len >= MAX_PATH - 16) {
        return FALSE;
    }

    lstrcatW(sysDir, L"\\version.dll");
    HMODULE hMod = LoadLibraryW(sysDir);
    if (!hMod || hMod == hSelf) {
        return FALSE;
    }

    g_api.module = hMod;
    g_api.pGetFileVersionInfoA = reinterpret_cast<GetFileVersionInfoA_t>(GetProcAddress(hMod, "GetFileVersionInfoA"));
    g_api.pGetFileVersionInfoByHandle = reinterpret_cast<GetFileVersionInfoByHandle_t>(GetProcAddress(hMod, "GetFileVersionInfoByHandle"));
    g_api.pGetFileVersionInfoExA = reinterpret_cast<GetFileVersionInfoExA_t>(GetProcAddress(hMod, "GetFileVersionInfoExA"));
    g_api.pGetFileVersionInfoExW = reinterpret_cast<GetFileVersionInfoExW_t>(GetProcAddress(hMod, "GetFileVersionInfoExW"));
    g_api.pGetFileVersionInfoSizeA = reinterpret_cast<GetFileVersionInfoSizeA_t>(GetProcAddress(hMod, "GetFileVersionInfoSizeA"));
    g_api.pGetFileVersionInfoSizeExA = reinterpret_cast<GetFileVersionInfoSizeExA_t>(GetProcAddress(hMod, "GetFileVersionInfoSizeExA"));
    g_api.pGetFileVersionInfoSizeExW = reinterpret_cast<GetFileVersionInfoSizeExW_t>(GetProcAddress(hMod, "GetFileVersionInfoSizeExW"));
    g_api.pGetFileVersionInfoSizeW = reinterpret_cast<GetFileVersionInfoSizeW_t>(GetProcAddress(hMod, "GetFileVersionInfoSizeW"));
    g_api.pGetFileVersionInfoW = reinterpret_cast<GetFileVersionInfoW_t>(GetProcAddress(hMod, "GetFileVersionInfoW"));
    g_api.pVerFindFileA = reinterpret_cast<VerFindFileA_t>(GetProcAddress(hMod, "VerFindFileA"));
    g_api.pVerFindFileW = reinterpret_cast<VerFindFileW_t>(GetProcAddress(hMod, "VerFindFileW"));
    g_api.pVerInstallFileA = reinterpret_cast<VerInstallFileA_t>(GetProcAddress(hMod, "VerInstallFileA"));
    g_api.pVerInstallFileW = reinterpret_cast<VerInstallFileW_t>(GetProcAddress(hMod, "VerInstallFileW"));
    g_api.pVerLanguageNameA = reinterpret_cast<VerLanguageNameA_t>(GetProcAddress(hMod, "VerLanguageNameA"));
    g_api.pVerLanguageNameW = reinterpret_cast<VerLanguageNameW_t>(GetProcAddress(hMod, "VerLanguageNameW"));
    g_api.pVerQueryValueA = reinterpret_cast<VerQueryValueA_t>(GetProcAddress(hMod, "VerQueryValueA"));
    g_api.pVerQueryValueW = reinterpret_cast<VerQueryValueW_t>(GetProcAddress(hMod, "VerQueryValueW"));
    return TRUE;
}

const SystemVersionApi& EnsureSystemApi() {
    InitOnceExecuteOnce(&g_initOnce, InitSystemVersionCallback, nullptr, nullptr);
    return g_api;
}

} // namespace

extern "C" {

BOOL WINAPI GetFileVersionInfoA(LPCSTR lptstrFilename, DWORD dwHandle, DWORD dwLen, LPVOID lpData) {
    const auto& api = EnsureSystemApi();
    return api.pGetFileVersionInfoA ? api.pGetFileVersionInfoA(lptstrFilename, dwHandle, dwLen, lpData) : FALSE;
}

DWORD WINAPI GetFileVersionInfoByHandle(DWORD dwFlags, HANDLE hFile, LPVOID* lplpData, PDWORD pdwLen) {
    const auto& api = EnsureSystemApi();
    return api.pGetFileVersionInfoByHandle ? api.pGetFileVersionInfoByHandle(dwFlags, hFile, lplpData, pdwLen) : 0;
}

BOOL WINAPI GetFileVersionInfoExA(DWORD dwFlags, LPCSTR lpwstrFilename, DWORD dwHandle, DWORD dwLen, LPVOID lpData) {
    const auto& api = EnsureSystemApi();
    return api.pGetFileVersionInfoExA ? api.pGetFileVersionInfoExA(dwFlags, lpwstrFilename, dwHandle, dwLen, lpData) : FALSE;
}

BOOL WINAPI GetFileVersionInfoExW(DWORD dwFlags, LPCWSTR lpwstrFilename, DWORD dwHandle, DWORD dwLen, LPVOID lpData) {
    const auto& api = EnsureSystemApi();
    return api.pGetFileVersionInfoExW ? api.pGetFileVersionInfoExW(dwFlags, lpwstrFilename, dwHandle, dwLen, lpData) : FALSE;
}

DWORD WINAPI GetFileVersionInfoSizeA(LPCSTR lptstrFilename, LPDWORD lpdwHandle) {
    const auto& api = EnsureSystemApi();
    return api.pGetFileVersionInfoSizeA ? api.pGetFileVersionInfoSizeA(lptstrFilename, lpdwHandle) : 0;
}

DWORD WINAPI GetFileVersionInfoSizeExA(DWORD dwFlags, LPCSTR lpwstrFilename, LPDWORD lpdwHandle) {
    const auto& api = EnsureSystemApi();
    return api.pGetFileVersionInfoSizeExA ? api.pGetFileVersionInfoSizeExA(dwFlags, lpwstrFilename, lpdwHandle) : 0;
}

DWORD WINAPI GetFileVersionInfoSizeExW(DWORD dwFlags, LPCWSTR lpwstrFilename, LPDWORD lpdwHandle) {
    const auto& api = EnsureSystemApi();
    return api.pGetFileVersionInfoSizeExW ? api.pGetFileVersionInfoSizeExW(dwFlags, lpwstrFilename, lpdwHandle) : 0;
}

DWORD WINAPI GetFileVersionInfoSizeW(LPCWSTR lptstrFilename, LPDWORD lpdwHandle) {
    const auto& api = EnsureSystemApi();
    return api.pGetFileVersionInfoSizeW ? api.pGetFileVersionInfoSizeW(lptstrFilename, lpdwHandle) : 0;
}

BOOL WINAPI GetFileVersionInfoW(LPCWSTR lptstrFilename, DWORD dwHandle, DWORD dwLen, LPVOID lpData) {
    const auto& api = EnsureSystemApi();
    return api.pGetFileVersionInfoW ? api.pGetFileVersionInfoW(lptstrFilename, dwHandle, dwLen, lpData) : FALSE;
}

DWORD WINAPI VerFindFileA(DWORD uFlags, LPCSTR szFileName, LPCSTR szWinDir, LPCSTR szAppDir, LPSTR szCurDir, PUINT puCurDirLen, LPSTR szDestDir, PUINT puDestDirLen) {
    const auto& api = EnsureSystemApi();
    return api.pVerFindFileA ? api.pVerFindFileA(uFlags, szFileName, szWinDir, szAppDir, szCurDir, puCurDirLen, szDestDir, puDestDirLen) : 0;
}

DWORD WINAPI VerFindFileW(DWORD uFlags, LPCWSTR szFileName, LPCWSTR szWinDir, LPCWSTR szAppDir, LPWSTR szCurDir, PUINT puCurDirLen, LPWSTR szDestDir, PUINT puDestDirLen) {
    const auto& api = EnsureSystemApi();
    return api.pVerFindFileW ? api.pVerFindFileW(uFlags, szFileName, szWinDir, szAppDir, szCurDir, puCurDirLen, szDestDir, puDestDirLen) : 0;
}

DWORD WINAPI VerInstallFileA(DWORD uFlags, LPCSTR szSrcFileName, LPCSTR szDestFileName, LPCSTR szSrcDir, LPCSTR szDestDir, LPCSTR szCurDir, LPSTR szTmpFile, PUINT puTmpFileLen) {
    const auto& api = EnsureSystemApi();
    return api.pVerInstallFileA ? api.pVerInstallFileA(uFlags, szSrcFileName, szDestFileName, szSrcDir, szDestDir, szCurDir, szTmpFile, puTmpFileLen) : 0;
}

DWORD WINAPI VerInstallFileW(DWORD uFlags, LPCWSTR szSrcFileName, LPCWSTR szDestFileName, LPCWSTR szSrcDir, LPCWSTR szDestDir, LPCWSTR szCurDir, LPWSTR szTmpFile, PUINT puTmpFileLen) {
    const auto& api = EnsureSystemApi();
    return api.pVerInstallFileW ? api.pVerInstallFileW(uFlags, szSrcFileName, szDestFileName, szSrcDir, szDestDir, szCurDir, szTmpFile, puTmpFileLen) : 0;
}

DWORD WINAPI VerLanguageNameA(DWORD wLang, LPSTR szLang, DWORD cchLang) {
    const auto& api = EnsureSystemApi();
    return api.pVerLanguageNameA ? api.pVerLanguageNameA(wLang, szLang, cchLang) : 0;
}

DWORD WINAPI VerLanguageNameW(DWORD wLang, LPWSTR szLang, DWORD cchLang) {
    const auto& api = EnsureSystemApi();
    return api.pVerLanguageNameW ? api.pVerLanguageNameW(wLang, szLang, cchLang) : 0;
}

BOOL WINAPI VerQueryValueA(LPCVOID pBlock, LPCSTR lpSubBlock, LPVOID* lplpBuffer, PUINT puLen) {
    const auto& api = EnsureSystemApi();
    return api.pVerQueryValueA ? api.pVerQueryValueA(pBlock, lpSubBlock, lplpBuffer, puLen) : FALSE;
}

BOOL WINAPI VerQueryValueW(LPCVOID pBlock, LPCWSTR lpSubBlock, LPVOID* lplpBuffer, PUINT puLen) {
    const auto& api = EnsureSystemApi();
    return api.pVerQueryValueW ? api.pVerQueryValueW(pBlock, lpSubBlock, lplpBuffer, puLen) : FALSE;
}

} // extern "C"
