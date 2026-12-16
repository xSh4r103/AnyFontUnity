#include "afu_virtual_os_fonts.h"

#include <windows.h>

#include <MinHook.h>

#include <algorithm>
#include <atomic>
#include <cstdio>
#include <cstring>
#include <cwchar>
#include <mutex>
#include <unordered_map>
#include <unordered_set>
#include <vector>

#include "afu_utf8.h"

namespace afu {

namespace {

constexpr wchar_t kVirtualPrefixW[] = L"__AFU_FONT_";
constexpr wchar_t kVirtualPrefixLowerW[] = L"__afu_font_";

struct VirtualFontEntry {
    std::wstring virtualNameW;
    std::wstring virtualNameLowerW;
    std::wstring extLowerW;
    std::wstring realPathW;
    std::wstring realPathLowerW;
    WIN32_FILE_ATTRIBUTE_DATA attrData{};
};

struct ActiveFindState {
    size_t nextIndex = 0;
    std::wstring requiredExtLowerW; // Empty matches all extensions
};

std::mutex g_mutex;
std::vector<VirtualFontEntry> g_entries;
std::unordered_map<std::wstring, size_t> g_byVirtualNameLower;
std::unordered_set<std::wstring> g_registeredRealPathsLower;
std::unordered_map<HANDLE, ActiveFindState> g_activeFindHandles;

std::atomic<bool> g_hasVirtualFonts{false};
std::atomic<bool> g_hooksInstalled{false};
std::atomic<Logger*> g_vfsLogger{nullptr};
std::atomic<bool> g_loggedDirScan{false};
std::atomic<bool> g_loggedFileRedirect{false};

thread_local bool t_inVirtualFontHook = false;

using FindFirstFileW_t = HANDLE(WINAPI*)(LPCWSTR lpFileName, LPWIN32_FIND_DATAW lpFindFileData);
using FindFirstFileExW_t = HANDLE(WINAPI*)(
    LPCWSTR lpFileName,
    FINDEX_INFO_LEVELS fInfoLevelId,
    LPVOID lpFindFileData,
    FINDEX_SEARCH_OPS fSearchOp,
    LPVOID lpSearchFilter,
    DWORD dwAdditionalFlags);
using FindNextFileW_t = BOOL(WINAPI*)(HANDLE hFindFile, LPWIN32_FIND_DATAW lpFindFileData);
using FindClose_t = BOOL(WINAPI*)(HANDLE hFindFile);
using CreateFileW_t = HANDLE(WINAPI*)(
    LPCWSTR lpFileName,
    DWORD dwDesiredAccess,
    DWORD dwShareMode,
    LPSECURITY_ATTRIBUTES lpSecurityAttributes,
    DWORD dwCreationDisposition,
    DWORD dwFlagsAndAttributes,
    HANDLE hTemplateFile);
using GetFileAttributesW_t = DWORD(WINAPI*)(LPCWSTR lpFileName);
using GetFileAttributesExW_t = BOOL(WINAPI*)(
    LPCWSTR lpFileName,
    GET_FILEEX_INFO_LEVELS fInfoLevelId,
    LPVOID lpFileInformation);

using FindFirstFileA_t = HANDLE(WINAPI*)(LPCSTR lpFileName, LPWIN32_FIND_DATAA lpFindFileData);
using FindFirstFileExA_t = HANDLE(WINAPI*)(
    LPCSTR lpFileName,
    FINDEX_INFO_LEVELS fInfoLevelId,
    LPVOID lpFindFileData,
    FINDEX_SEARCH_OPS fSearchOp,
    LPVOID lpSearchFilter,
    DWORD dwAdditionalFlags);
using FindNextFileA_t = BOOL(WINAPI*)(HANDLE hFindFile, LPWIN32_FIND_DATAA lpFindFileData);
using CreateFileA_t = HANDLE(WINAPI*)(
    LPCSTR lpFileName,
    DWORD dwDesiredAccess,
    DWORD dwShareMode,
    LPSECURITY_ATTRIBUTES lpSecurityAttributes,
    DWORD dwCreationDisposition,
    DWORD dwFlagsAndAttributes,
    HANDLE hTemplateFile);
using GetFileAttributesA_t = DWORD(WINAPI*)(LPCSTR lpFileName);
using GetFileAttributesExA_t = BOOL(WINAPI*)(
    LPCSTR lpFileName,
    GET_FILEEX_INFO_LEVELS fInfoLevelId,
    LPVOID lpFileInformation);

FindFirstFileW_t oFindFirstFileW = nullptr;
FindFirstFileExW_t oFindFirstFileExW = nullptr;
FindNextFileW_t oFindNextFileW = nullptr;
FindClose_t oFindClose = nullptr;
CreateFileW_t oCreateFileW = nullptr;
GetFileAttributesW_t oGetFileAttributesW = nullptr;
GetFileAttributesExW_t oGetFileAttributesExW = nullptr;

FindFirstFileA_t oFindFirstFileA = nullptr;
FindFirstFileExA_t oFindFirstFileExA = nullptr;
FindNextFileA_t oFindNextFileA = nullptr;
CreateFileA_t oCreateFileA = nullptr;
GetFileAttributesA_t oGetFileAttributesA = nullptr;
GetFileAttributesExA_t oGetFileAttributesExA = nullptr;

void* g_targetFindFirstFileW = nullptr;
void* g_targetFindFirstFileExW = nullptr;
void* g_targetFindNextFileW = nullptr;
void* g_targetFindClose = nullptr;
void* g_targetCreateFileW = nullptr;
void* g_targetGetFileAttributesW = nullptr;
void* g_targetGetFileAttributesExW = nullptr;

void* g_targetFindFirstFileA = nullptr;
void* g_targetFindFirstFileExA = nullptr;
void* g_targetFindNextFileA = nullptr;
void* g_targetCreateFileA = nullptr;
void* g_targetGetFileAttributesA = nullptr;
void* g_targetGetFileAttributesExA = nullptr;

class HookReentrancyGuard {
public:
    HookReentrancyGuard() : prev_(t_inVirtualFontHook) { t_inVirtualFontHook = true; }
    ~HookReentrancyGuard() { t_inVirtualFontHook = prev_; }
private:
    bool prev_;
};

std::wstring ToLowerAsciiW(const std::wstring& s) {
    std::wstring out = s;
    for (wchar_t& ch : out) {
        if (ch >= L'A' && ch <= L'Z') {
            ch = static_cast<wchar_t>(ch - L'A' + L'a');
        }
    }
    return out;
}

std::wstring NormalizeSlashesAndLowerW(const wchar_t* s) {
    if (!s) {
        return {};
    }
    std::wstring out;
    size_t len = std::wcslen(s);
    out.reserve(len);
    for (size_t i = 0; i < len; ++i) {
        wchar_t ch = s[i];
        if (ch == L'/') {
            ch = L'\\';
        } else if (ch >= L'A' && ch <= L'Z') {
            ch = static_cast<wchar_t>(ch - L'A' + L'a');
        }
        out.push_back(ch);
    }
    return out;
}

std::wstring ExtractExtensionLowerW(const std::wstring& filename) {
    size_t dot = filename.rfind(L'.');
    if (dot == std::wstring::npos) {
        return {};
    }
    return ToLowerAsciiW(filename.substr(dot));
}

bool IsSupportedFontExtLowerW(const std::wstring& extLower) {
    return extLower == L".ttf" || extLower == L".otf" || extLower == L".ttc";
}

std::wstring BuildSanitizedVirtualFilename(size_t index, const std::wstring& realPathW) {
    size_t slash = realPathW.find_last_of(L"\\/");
    std::wstring base = (slash != std::wstring::npos) ? realPathW.substr(slash + 1) : realPathW;

    std::wstring ext = ExtractExtensionLowerW(base);
    std::wstring stem = (!ext.empty() && base.size() > ext.size())
                            ? base.substr(0, base.size() - ext.size())
                            : base;

    std::wstring safeStem;
    safeStem.reserve(stem.size());
    for (wchar_t ch : stem) {
        if ((ch >= L'a' && ch <= L'z') ||
            (ch >= L'A' && ch <= L'Z') ||
            (ch >= L'0' && ch <= L'9') ||
            ch == L'-' || ch == L'_') {
            safeStem.push_back(ch);
        } else if (ch == L' ' || ch == L'.') {
            safeStem.push_back(L'_');
        }
        if (safeStem.size() >= 64) {
            break;
        }
    }
    if (safeStem.empty()) {
        safeStem = L"font";
    }

    wchar_t idxBuf[16]{};
    std::swprintf(idxBuf, sizeof(idxBuf) / sizeof(wchar_t), L"%02zu_", index);
    std::wstring full = std::wstring(kVirtualPrefixW) + idxBuf + safeStem + ext;
    if (full.size() > 120) {
        full = full.substr(0, 120 - ext.size()) + ext;
    }
    return full;
}

bool IsWindowsFontsWildcardQuery(const wchar_t* lpFileName, std::wstring& outRequiredExtLower) {
    outRequiredExtLower.clear();
    if (!lpFileName || lpFileName[0] == L'\0') {
        return false;
    }

    std::wstring norm = NormalizeSlashesAndLowerW(lpFileName);
    size_t lastSlash = norm.rfind(L'\\');
    if (lastSlash == std::wstring::npos || lastSlash == 0) {
        return false;
    }

    std::wstring filePart = norm.substr(lastSlash + 1);
    if (filePart == L"*" || filePart == L"*.*") {
        outRequiredExtLower.clear();
    } else if (filePart == L"*.ttf") {
        outRequiredExtLower = L".ttf";
    } else if (filePart == L"*.otf") {
        outRequiredExtLower = L".otf";
    } else if (filePart == L"*.ttc") {
        outRequiredExtLower = L".ttc";
    } else {
        return false;
    }

    std::wstring dirPart = norm.substr(0, lastSlash);
    while (!dirPart.empty() && dirPart.back() == L'\\') {
        dirPart.pop_back();
    }

    static constexpr wchar_t kSuffix[] = L"\\windows\\fonts";
    constexpr size_t kSuffixLen = (sizeof(kSuffix) / sizeof(wchar_t)) - 1;
    if (dirPart.size() < kSuffixLen) {
        return false;
    }
    return dirPart.compare(dirPart.size() - kSuffixLen, kSuffixLen, kSuffix) == 0;
}

bool TryResolveVirtualFontEntry(const wchar_t* lpFileName, VirtualFontEntry& outEntry) {
    if (!lpFileName || !g_hasVirtualFonts.load(std::memory_order_acquire)) {
        return false;
    }

    // Fast path: 99.999% of Win32 file calls do not contain "__AFU_FONT_".
    if (!std::wcsstr(lpFileName, kVirtualPrefixW) && !std::wcsstr(lpFileName, kVirtualPrefixLowerW)) {
        return false;
    }

    const wchar_t* slashA = std::wcsrchr(lpFileName, L'\\');
    const wchar_t* slashB = std::wcsrchr(lpFileName, L'/');
    const wchar_t* base = lpFileName;
    if (slashA && (!slashB || slashA > slashB)) {
        base = slashA + 1;
    } else if (slashB) {
        base = slashB + 1;
    }

    std::wstring baseLower = ToLowerAsciiW(base);
    if (baseLower.rfind(kVirtualPrefixLowerW, 0) != 0) {
        return false;
    }

    std::lock_guard<std::mutex> lock(g_mutex);
    auto it = g_byVirtualNameLower.find(baseLower);
    if (it == g_byVirtualNameLower.end()) {
        return false;
    }
    outEntry = g_entries[it->second];
    return true;
}

std::wstring AnsiToWide(const char* s) {
    if (!s || s[0] == '\0') {
        return {};
    }
    int len = MultiByteToWideChar(CP_ACP, 0, s, -1, nullptr, 0);
    if (len <= 1) {
        return {};
    }
    std::wstring out(static_cast<size_t>(len - 1), L'\0');
    MultiByteToWideChar(CP_ACP, 0, s, -1, out.data(), len);
    return out;
}

bool TryResolveVirtualFontEntryA(const char* lpFileName, VirtualFontEntry& outEntry) {
    if (!lpFileName || !g_hasVirtualFonts.load(std::memory_order_acquire)) {
        return false;
    }
    if (!std::strstr(lpFileName, "__AFU_FONT_") && !std::strstr(lpFileName, "__afu_font_")) {
        return false;
    }
    std::wstring widePath = AnsiToWide(lpFileName);
    if (widePath.empty()) {
        return false;
    }
    return TryResolveVirtualFontEntry(widePath.c_str(), outEntry);
}

void LogDirScanOnce(const char* apiName, const wchar_t* queryW) {
    if (!g_loggedDirScan.exchange(true, std::memory_order_acq_rel)) {
        if (Logger* log = g_vfsLogger.load(std::memory_order_acquire)) {
            log->Info(
                "VFS_FONTS",
                std::string("Intercepted C:\\Windows\\Fonts directory scan via ") + apiName +
                    " (\"" + (queryW ? WideToUtf8(queryW) : "") + "\").");
        }
    }
}

void LogFileRedirectOnce(const char* apiName, const VirtualFontEntry& entry) {
    if (!g_loggedFileRedirect.exchange(true, std::memory_order_acq_rel)) {
        if (Logger* log = g_vfsLogger.load(std::memory_order_acquire)) {
            log->Info(
                "VFS_FONTS",
                std::string("Redirected virtual OS font open via ") + apiName +
                    ": \"" + WideToUtf8(entry.virtualNameW) + "\" -> \"" + WideToUtf8(entry.realPathW) + "\".");
        }
    }
}

void PopulateFindDataFromEntry(const VirtualFontEntry& entry, WIN32_FIND_DATAW* lpFindFileData) {
    if (!lpFindFileData) {
        return;
    }
    std::memset(lpFindFileData, 0, sizeof(WIN32_FIND_DATAW));
    lpFindFileData->dwFileAttributes = FILE_ATTRIBUTE_NORMAL;
    lpFindFileData->ftCreationTime = entry.attrData.ftCreationTime;
    lpFindFileData->ftLastAccessTime = entry.attrData.ftLastAccessTime;
    lpFindFileData->ftLastWriteTime = entry.attrData.ftLastWriteTime;
    lpFindFileData->nFileSizeHigh = entry.attrData.nFileSizeHigh;
    lpFindFileData->nFileSizeLow = entry.attrData.nFileSizeLow;
    wcsncpy_s(lpFindFileData->cFileName, MAX_PATH, entry.virtualNameW.c_str(), _TRUNCATE);
    lpFindFileData->cAlternateFileName[0] = L'\0';
}

void PopulateFindDataFromEntryA(const VirtualFontEntry& entry, WIN32_FIND_DATAA* lpFindFileData) {
    if (!lpFindFileData) {
        return;
    }
    std::memset(lpFindFileData, 0, sizeof(WIN32_FIND_DATAA));
    lpFindFileData->dwFileAttributes = FILE_ATTRIBUTE_NORMAL;
    lpFindFileData->ftCreationTime = entry.attrData.ftCreationTime;
    lpFindFileData->ftLastAccessTime = entry.attrData.ftLastAccessTime;
    lpFindFileData->ftLastWriteTime = entry.attrData.ftLastWriteTime;
    lpFindFileData->nFileSizeHigh = entry.attrData.nFileSizeHigh;
    lpFindFileData->nFileSizeLow = entry.attrData.nFileSizeLow;
    int written = WideCharToMultiByte(
        CP_ACP,
        0,
        entry.virtualNameW.c_str(),
        -1,
        lpFindFileData->cFileName,
        MAX_PATH,
        nullptr,
        nullptr);
    if (written <= 0) {
        lpFindFileData->cFileName[0] = '\0';
    }
    lpFindFileData->cFileName[MAX_PATH - 1] = '\0';
    lpFindFileData->cAlternateFileName[0] = '\0';
}

bool TryPopNextVirtualFontForHandle(HANDLE hFindFile, VirtualFontEntry& outEntry) {
    if (hFindFile == INVALID_HANDLE_VALUE || hFindFile == nullptr) {
        return false;
    }
    std::lock_guard<std::mutex> lock(g_mutex);
    auto it = g_activeFindHandles.find(hFindFile);
    if (it == g_activeFindHandles.end()) {
        return false;
    }
    while (it->second.nextIndex < g_entries.size()) {
        const VirtualFontEntry& candidate = g_entries[it->second.nextIndex];
        ++it->second.nextIndex;
        if (it->second.requiredExtLowerW.empty() ||
            candidate.extLowerW == it->second.requiredExtLowerW) {
            outEntry = candidate;
            return true;
        }
    }
    g_activeFindHandles.erase(it);
    return false;
}

HANDLE WINAPI hkFindFirstFileW(LPCWSTR lpFileName, LPWIN32_FIND_DATAW lpFindFileData) {
    if (t_inVirtualFontHook || !g_hasVirtualFonts.load(std::memory_order_acquire)) {
        return oFindFirstFileW(lpFileName, lpFindFileData);
    }

    HookReentrancyGuard guard;
    HANDLE h = oFindFirstFileW(lpFileName, lpFindFileData);
    if (h != INVALID_HANDLE_VALUE) {
        std::wstring reqExt;
        if (IsWindowsFontsWildcardQuery(lpFileName, reqExt)) {
            LogDirScanOnce("FindFirstFileW", lpFileName);
            std::lock_guard<std::mutex> lock(g_mutex);
            g_activeFindHandles[h] = ActiveFindState{0, std::move(reqExt)};
        }
    }
    return h;
}

HANDLE WINAPI hkFindFirstFileExW(
    LPCWSTR lpFileName,
    FINDEX_INFO_LEVELS fInfoLevelId,
    LPVOID lpFindFileData,
    FINDEX_SEARCH_OPS fSearchOp,
    LPVOID lpSearchFilter,
    DWORD dwAdditionalFlags) {
    if (t_inVirtualFontHook || !g_hasVirtualFonts.load(std::memory_order_acquire)) {
        return oFindFirstFileExW(lpFileName, fInfoLevelId, lpFindFileData, fSearchOp, lpSearchFilter, dwAdditionalFlags);
    }

    HookReentrancyGuard guard;
    HANDLE h = oFindFirstFileExW(lpFileName, fInfoLevelId, lpFindFileData, fSearchOp, lpSearchFilter, dwAdditionalFlags);
    if (h != INVALID_HANDLE_VALUE && (fInfoLevelId == FindExInfoStandard || fInfoLevelId == FindExInfoBasic)) {
        std::wstring reqExt;
        if (IsWindowsFontsWildcardQuery(lpFileName, reqExt)) {
            LogDirScanOnce("FindFirstFileExW", lpFileName);
            std::lock_guard<std::mutex> lock(g_mutex);
            g_activeFindHandles[h] = ActiveFindState{0, std::move(reqExt)};
        }
    }
    return h;
}

BOOL WINAPI hkFindNextFileW(HANDLE hFindFile, LPWIN32_FIND_DATAW lpFindFileData) {
    if (t_inVirtualFontHook || !g_hasVirtualFonts.load(std::memory_order_acquire)) {
        return oFindNextFileW(hFindFile, lpFindFileData);
    }

    HookReentrancyGuard guard;
    if (oFindNextFileW(hFindFile, lpFindFileData)) {
        return TRUE;
    }

    DWORD origErr = GetLastError();
    if (!lpFindFileData || hFindFile == INVALID_HANDLE_VALUE || hFindFile == nullptr) {
        SetLastError(origErr);
        return FALSE;
    }

    VirtualFontEntry matchedEntry;
    if (TryPopNextVirtualFontForHandle(hFindFile, matchedEntry)) {
        PopulateFindDataFromEntry(matchedEntry, lpFindFileData);
        SetLastError(ERROR_SUCCESS);
        return TRUE;
    }

    SetLastError(ERROR_NO_MORE_FILES);
    return FALSE;
}

HANDLE WINAPI hkFindFirstFileA(LPCSTR lpFileName, LPWIN32_FIND_DATAA lpFindFileData) {
    if (t_inVirtualFontHook || !g_hasVirtualFonts.load(std::memory_order_acquire)) {
        return oFindFirstFileA(lpFileName, lpFindFileData);
    }

    HookReentrancyGuard guard;
    HANDLE h = oFindFirstFileA(lpFileName, lpFindFileData);
    if (h != INVALID_HANDLE_VALUE && lpFileName) {
        std::wstring wideQuery = AnsiToWide(lpFileName);
        std::wstring reqExt;
        if (IsWindowsFontsWildcardQuery(wideQuery.c_str(), reqExt)) {
            LogDirScanOnce("FindFirstFileA", wideQuery.c_str());
            std::lock_guard<std::mutex> lock(g_mutex);
            g_activeFindHandles[h] = ActiveFindState{0, std::move(reqExt)};
        }
    }
    return h;
}

HANDLE WINAPI hkFindFirstFileExA(
    LPCSTR lpFileName,
    FINDEX_INFO_LEVELS fInfoLevelId,
    LPVOID lpFindFileData,
    FINDEX_SEARCH_OPS fSearchOp,
    LPVOID lpSearchFilter,
    DWORD dwAdditionalFlags) {
    if (t_inVirtualFontHook || !g_hasVirtualFonts.load(std::memory_order_acquire)) {
        return oFindFirstFileExA(lpFileName, fInfoLevelId, lpFindFileData, fSearchOp, lpSearchFilter, dwAdditionalFlags);
    }

    HookReentrancyGuard guard;
    HANDLE h = oFindFirstFileExA(lpFileName, fInfoLevelId, lpFindFileData, fSearchOp, lpSearchFilter, dwAdditionalFlags);
    if (h != INVALID_HANDLE_VALUE && lpFileName && (fInfoLevelId == FindExInfoStandard || fInfoLevelId == FindExInfoBasic)) {
        std::wstring wideQuery = AnsiToWide(lpFileName);
        std::wstring reqExt;
        if (IsWindowsFontsWildcardQuery(wideQuery.c_str(), reqExt)) {
            LogDirScanOnce("FindFirstFileExA", wideQuery.c_str());
            std::lock_guard<std::mutex> lock(g_mutex);
            g_activeFindHandles[h] = ActiveFindState{0, std::move(reqExt)};
        }
    }
    return h;
}

BOOL WINAPI hkFindNextFileA(HANDLE hFindFile, LPWIN32_FIND_DATAA lpFindFileData) {
    if (t_inVirtualFontHook || !g_hasVirtualFonts.load(std::memory_order_acquire)) {
        return oFindNextFileA(hFindFile, lpFindFileData);
    }

    HookReentrancyGuard guard;
    if (oFindNextFileA(hFindFile, lpFindFileData)) {
        return TRUE;
    }

    DWORD origErr = GetLastError();
    if (!lpFindFileData || hFindFile == INVALID_HANDLE_VALUE || hFindFile == nullptr) {
        SetLastError(origErr);
        return FALSE;
    }

    VirtualFontEntry matchedEntry;
    if (TryPopNextVirtualFontForHandle(hFindFile, matchedEntry)) {
        PopulateFindDataFromEntryA(matchedEntry, lpFindFileData);
        SetLastError(ERROR_SUCCESS);
        return TRUE;
    }

    SetLastError(ERROR_NO_MORE_FILES);
    return FALSE;
}

BOOL WINAPI hkFindClose(HANDLE hFindFile) {
    if (!t_inVirtualFontHook && g_hasVirtualFonts.load(std::memory_order_acquire) &&
        hFindFile != INVALID_HANDLE_VALUE && hFindFile != nullptr) {
        std::lock_guard<std::mutex> lock(g_mutex);
        g_activeFindHandles.erase(hFindFile);
    }
    return oFindClose(hFindFile);
}

HANDLE WINAPI hkCreateFileW(
    LPCWSTR lpFileName,
    DWORD dwDesiredAccess,
    DWORD dwShareMode,
    LPSECURITY_ATTRIBUTES lpSecurityAttributes,
    DWORD dwCreationDisposition,
    DWORD dwFlagsAndAttributes,
    HANDLE hTemplateFile) {
    if (!t_inVirtualFontHook) {
        VirtualFontEntry entry;
        if (TryResolveVirtualFontEntry(lpFileName, entry)) {
            LogFileRedirectOnce("CreateFileW", entry);
            HookReentrancyGuard guard;
            return oCreateFileW(
                entry.realPathW.c_str(),
                dwDesiredAccess,
                dwShareMode,
                lpSecurityAttributes,
                dwCreationDisposition,
                dwFlagsAndAttributes,
                hTemplateFile);
        }
    }
    return oCreateFileW(
        lpFileName,
        dwDesiredAccess,
        dwShareMode,
        lpSecurityAttributes,
        dwCreationDisposition,
        dwFlagsAndAttributes,
        hTemplateFile);
}

HANDLE WINAPI hkCreateFileA(
    LPCSTR lpFileName,
    DWORD dwDesiredAccess,
    DWORD dwShareMode,
    LPSECURITY_ATTRIBUTES lpSecurityAttributes,
    DWORD dwCreationDisposition,
    DWORD dwFlagsAndAttributes,
    HANDLE hTemplateFile) {
    if (!t_inVirtualFontHook) {
        VirtualFontEntry entry;
        if (TryResolveVirtualFontEntryA(lpFileName, entry)) {
            LogFileRedirectOnce("CreateFileA", entry);
            HookReentrancyGuard guard;
            CreateFileW_t createW = oCreateFileW ? oCreateFileW : &CreateFileW;
            return createW(
                entry.realPathW.c_str(),
                dwDesiredAccess,
                dwShareMode,
                lpSecurityAttributes,
                dwCreationDisposition,
                dwFlagsAndAttributes,
                hTemplateFile);
        }
    }
    return oCreateFileA(
        lpFileName,
        dwDesiredAccess,
        dwShareMode,
        lpSecurityAttributes,
        dwCreationDisposition,
        dwFlagsAndAttributes,
        hTemplateFile);
}

DWORD WINAPI hkGetFileAttributesW(LPCWSTR lpFileName) {
    if (!t_inVirtualFontHook) {
        VirtualFontEntry entry;
        if (TryResolveVirtualFontEntry(lpFileName, entry)) {
            HookReentrancyGuard guard;
            return oGetFileAttributesW(entry.realPathW.c_str());
        }
    }
    return oGetFileAttributesW(lpFileName);
}

DWORD WINAPI hkGetFileAttributesA(LPCSTR lpFileName) {
    if (!t_inVirtualFontHook) {
        VirtualFontEntry entry;
        if (TryResolveVirtualFontEntryA(lpFileName, entry)) {
            HookReentrancyGuard guard;
            GetFileAttributesW_t attrW = oGetFileAttributesW ? oGetFileAttributesW : &GetFileAttributesW;
            return attrW(entry.realPathW.c_str());
        }
    }
    return oGetFileAttributesA(lpFileName);
}

BOOL WINAPI hkGetFileAttributesExW(
    LPCWSTR lpFileName,
    GET_FILEEX_INFO_LEVELS fInfoLevelId,
    LPVOID lpFileInformation) {
    if (!t_inVirtualFontHook) {
        VirtualFontEntry entry;
        if (TryResolveVirtualFontEntry(lpFileName, entry)) {
            HookReentrancyGuard guard;
            return oGetFileAttributesExW(entry.realPathW.c_str(), fInfoLevelId, lpFileInformation);
        }
    }
    return oGetFileAttributesExW(lpFileName, fInfoLevelId, lpFileInformation);
}

BOOL WINAPI hkGetFileAttributesExA(
    LPCSTR lpFileName,
    GET_FILEEX_INFO_LEVELS fInfoLevelId,
    LPVOID lpFileInformation) {
    if (!t_inVirtualFontHook) {
        VirtualFontEntry entry;
        if (TryResolveVirtualFontEntryA(lpFileName, entry)) {
            HookReentrancyGuard guard;
            GetFileAttributesExW_t attrExW = oGetFileAttributesExW ? oGetFileAttributesExW : &GetFileAttributesExW;
            return attrExW(entry.realPathW.c_str(), fInfoLevelId, lpFileInformation);
        }
    }
    return oGetFileAttributesExA(lpFileName, fInfoLevelId, lpFileInformation);
}

std::wstring CanonicalizeExistingFilePath(const std::wstring& pathW) {
    wchar_t fullBuf[MAX_PATH * 4]{};
    DWORD n = GetFullPathNameW(pathW.c_str(), static_cast<DWORD>(sizeof(fullBuf) / sizeof(wchar_t)), fullBuf, nullptr);
    if (n > 0 && n < (sizeof(fullBuf) / sizeof(wchar_t))) {
        return std::wstring(fullBuf, n);
    }
    return pathW;
}

} // namespace

bool RegisterVirtualOsFontFile(const std::wstring& realPathW, std::wstring* outVirtualName) {
    if (outVirtualName) {
        outVirtualName->clear();
    }
    if (realPathW.empty()) {
        return false;
    }

    std::wstring fullPathW = CanonicalizeExistingFilePath(realPathW);
    WIN32_FILE_ATTRIBUTE_DATA attr{};
    if (!GetFileAttributesExW(fullPathW.c_str(), GetFileExInfoStandard, &attr)) {
        return false;
    }
    if ((attr.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0) {
        return false;
    }

    std::wstring lowerPathW = NormalizeSlashesAndLowerW(fullPathW.c_str());
    std::lock_guard<std::mutex> lock(g_mutex);
    if (g_registeredRealPathsLower.find(lowerPathW) != g_registeredRealPathsLower.end()) {
        for (const VirtualFontEntry& existing : g_entries) {
            if (existing.realPathLowerW == lowerPathW) {
                if (outVirtualName) {
                    *outVirtualName = existing.virtualNameW;
                }
                return true;
            }
        }
        return true;
    }

    size_t idx = g_entries.size();
    VirtualFontEntry entry;
    entry.virtualNameW = BuildSanitizedVirtualFilename(idx, fullPathW);
    entry.virtualNameLowerW = ToLowerAsciiW(entry.virtualNameW);
    entry.extLowerW = ExtractExtensionLowerW(fullPathW);
    entry.realPathW = fullPathW;
    entry.realPathLowerW = lowerPathW;
    entry.attrData = attr;

    g_byVirtualNameLower[entry.virtualNameLowerW] = idx;
    g_registeredRealPathsLower.insert(lowerPathW);
    g_entries.push_back(entry);
    g_hasVirtualFonts.store(true, std::memory_order_release);

    if (outVirtualName) {
        *outVirtualName = entry.virtualNameW;
    }
    return true;
}

size_t RegisterVirtualOsFontsFromGame(
    const std::wstring& gameDirW,
    const RuntimeConfig& config,
    Logger* logger) {
    size_t addedNow = 0;

    if (!gameDirW.empty()) {
        std::wstring fontsDir = gameDirW;
        if (fontsDir.back() != L'\\' && fontsDir.back() != L'/') {
            fontsDir.push_back(L'\\');
        }
        fontsDir += kGameSubdirNameW;
        fontsDir += L"\\fonts";

        std::wstring searchPattern = fontsDir + L"\\*";
        WIN32_FIND_DATAW fd{};
        HANDLE hFind = FindFirstFileW(searchPattern.c_str(), &fd);
        if (hFind != INVALID_HANDLE_VALUE) {
            do {
                if ((fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0) {
                    continue;
                }
                std::wstring extLower = ExtractExtensionLowerW(fd.cFileName);
                if (!IsSupportedFontExtLowerW(extLower)) {
                    continue;
                }
                std::wstring fullPath = fontsDir + L"\\" + fd.cFileName;
                size_t before = GetVirtualOsFontCount();
                if (RegisterVirtualOsFontFile(fullPath, nullptr) && GetVirtualOsFontCount() > before) {
                    ++addedNow;
                }
            } while (FindNextFileW(hFind, &fd));
            FindClose(hFind);
        }

        if (config.default_font.enabled && !config.default_font.font_file.empty()) {
            std::wstring resolved = ResolvePathRelativeToBase(gameDirW, config.default_font.font_file);
            std::wstring extLower = ExtractExtensionLowerW(resolved);
            if (IsSupportedFontExtLowerW(extLower)) {
                size_t before = GetVirtualOsFontCount();
                if (RegisterVirtualOsFontFile(resolved, nullptr) && GetVirtualOsFontCount() > before) {
                    ++addedNow;
                }
            }
        }

        for (const FontMappingEntry& entry : config.font_mappings) {
            if (!entry.enabled || entry.font_file.empty()) {
                continue;
            }
            std::wstring resolved = ResolvePathRelativeToBase(gameDirW, entry.font_file);
            std::wstring extLower = ExtractExtensionLowerW(resolved);
            if (IsSupportedFontExtLowerW(extLower)) {
                size_t before = GetVirtualOsFontCount();
                if (RegisterVirtualOsFontFile(resolved, nullptr) && GetVirtualOsFontCount() > before) {
                    ++addedNow;
                }
            }
        }
    }

    size_t totalCount = GetVirtualOsFontCount();
    if (logger && totalCount > 0) {
        logger->Info(
            "VFS_FONTS",
            "Registered " + std::to_string(totalCount) + " Virtual OS font(s) (+" +
                std::to_string(addedNow) + " new) for C:\\Windows\\Fonts virtualization.");
    }
    return totalCount;
}

bool InstallVirtualOsFontHooks(Logger* logger) {
    g_vfsLogger.store(logger, std::memory_order_release);
    bool expected = false;
    if (!g_hooksInstalled.compare_exchange_strong(expected, true)) {
        return true;
    }

    g_loggedDirScan.store(false, std::memory_order_release);
    g_loggedFileRedirect.store(false, std::memory_order_release);

    MH_STATUS mhInit = MH_Initialize();
    if (mhInit != MH_OK && mhInit != MH_ERROR_ALREADY_INITIALIZED) {
        g_hooksInstalled.store(false);
        if (logger) {
            logger->Warn("VFS_FONTS", std::string("MH_Initialize failed: ") + MH_StatusToString(mhInit));
        }
        return false;
    }

    HMODULE hTarget = GetModuleHandleW(L"kernelbase.dll");
    const char* moduleLabel = "kernelbase.dll";
    if (!hTarget) {
        hTarget = GetModuleHandleW(L"kernel32.dll");
        moduleLabel = "kernel32.dll";
    }
    if (!hTarget) {
        g_hooksInstalled.store(false);
        if (logger) {
            logger->Warn("VFS_FONTS", "Neither kernelbase.dll nor kernel32.dll is loaded.");
        }
        return false;
    }

    auto resolveAndHook = [&](const char* procName, void* detour, void** original, void** targetOut) -> bool {
        void* addr = reinterpret_cast<void*>(GetProcAddress(hTarget, procName));
        if (!addr && hTarget != GetModuleHandleW(L"kernel32.dll")) {
            if (HMODULE hK32 = GetModuleHandleW(L"kernel32.dll")) {
                addr = reinterpret_cast<void*>(GetProcAddress(hK32, procName));
            }
        }
        if (!addr) {
            if (logger) {
                logger->Warn("VFS_FONTS", std::string("Proc not found: ") + procName);
            }
            return false;
        }
        MH_STATUS st = MH_CreateHook(addr, detour, original);
        if (st != MH_OK && st != MH_ERROR_ALREADY_CREATED) {
            if (logger) {
                logger->Warn("VFS_FONTS", std::string("MH_CreateHook(") + procName + ") failed: " + MH_StatusToString(st));
            }
            return false;
        }
        st = MH_EnableHook(addr);
        if (st != MH_OK && st != MH_ERROR_ENABLED) {
            if (logger) {
                logger->Warn("VFS_FONTS", std::string("MH_EnableHook(") + procName + ") failed: " + MH_StatusToString(st));
            }
            return false;
        }
        *targetOut = addr;
        return true;
    };

    int wideHooked = 0;
    if (resolveAndHook("FindFirstFileW", reinterpret_cast<void*>(&hkFindFirstFileW), reinterpret_cast<void**>(&oFindFirstFileW), &g_targetFindFirstFileW)) ++wideHooked;
    if (resolveAndHook("FindFirstFileExW", reinterpret_cast<void*>(&hkFindFirstFileExW), reinterpret_cast<void**>(&oFindFirstFileExW), &g_targetFindFirstFileExW)) ++wideHooked;
    if (resolveAndHook("FindNextFileW", reinterpret_cast<void*>(&hkFindNextFileW), reinterpret_cast<void**>(&oFindNextFileW), &g_targetFindNextFileW)) ++wideHooked;
    if (resolveAndHook("FindClose", reinterpret_cast<void*>(&hkFindClose), reinterpret_cast<void**>(&oFindClose), &g_targetFindClose)) ++wideHooked;
    if (resolveAndHook("CreateFileW", reinterpret_cast<void*>(&hkCreateFileW), reinterpret_cast<void**>(&oCreateFileW), &g_targetCreateFileW)) ++wideHooked;
    if (resolveAndHook("GetFileAttributesW", reinterpret_cast<void*>(&hkGetFileAttributesW), reinterpret_cast<void**>(&oGetFileAttributesW), &g_targetGetFileAttributesW)) ++wideHooked;
    if (resolveAndHook("GetFileAttributesExW", reinterpret_cast<void*>(&hkGetFileAttributesExW), reinterpret_cast<void**>(&oGetFileAttributesExW), &g_targetGetFileAttributesExW)) ++wideHooked;

    int ansiHooked = 0;
    if (resolveAndHook("FindFirstFileA", reinterpret_cast<void*>(&hkFindFirstFileA), reinterpret_cast<void**>(&oFindFirstFileA), &g_targetFindFirstFileA)) ++ansiHooked;
    if (resolveAndHook("FindFirstFileExA", reinterpret_cast<void*>(&hkFindFirstFileExA), reinterpret_cast<void**>(&oFindFirstFileExA), &g_targetFindFirstFileExA)) ++ansiHooked;
    if (resolveAndHook("FindNextFileA", reinterpret_cast<void*>(&hkFindNextFileA), reinterpret_cast<void**>(&oFindNextFileA), &g_targetFindNextFileA)) ++ansiHooked;
    bool ansiCreateOk = resolveAndHook("CreateFileA", reinterpret_cast<void*>(&hkCreateFileA), reinterpret_cast<void**>(&oCreateFileA), &g_targetCreateFileA);
    if (ansiCreateOk) ++ansiHooked;
    if (resolveAndHook("GetFileAttributesA", reinterpret_cast<void*>(&hkGetFileAttributesA), reinterpret_cast<void**>(&oGetFileAttributesA), &g_targetGetFileAttributesA)) ++ansiHooked;
    if (resolveAndHook("GetFileAttributesExA", reinterpret_cast<void*>(&hkGetFileAttributesExA), reinterpret_cast<void**>(&oGetFileAttributesExA), &g_targetGetFileAttributesExA)) ++ansiHooked;

    int hooked = wideHooked + ansiHooked;
    if (logger) {
        logger->Info("VFS_FONTS", std::string("Installed ") + std::to_string(hooked) + "/13 Virtual OS Font hooks (W+A) on " + moduleLabel + ".");
    }
    return hooked == 13 || (wideHooked == 7 && ansiCreateOk);
}

void UninstallVirtualOsFontHooks() {
    g_hasVirtualFonts.store(false, std::memory_order_release);
    g_vfsLogger.store(nullptr, std::memory_order_release);
    g_loggedDirScan.store(false, std::memory_order_release);
    g_loggedFileRedirect.store(false, std::memory_order_release);

    void* targets[13] = {
        g_targetFindFirstFileW,
        g_targetFindFirstFileExW,
        g_targetFindNextFileW,
        g_targetFindClose,
        g_targetCreateFileW,
        g_targetGetFileAttributesW,
        g_targetGetFileAttributesExW,
        g_targetFindFirstFileA,
        g_targetFindFirstFileExA,
        g_targetFindNextFileA,
        g_targetCreateFileA,
        g_targetGetFileAttributesA,
        g_targetGetFileAttributesExA
    };
    for (void* t : targets) {
        if (t) {
            MH_DisableHook(t);
            MH_RemoveHook(t);
        }
    }

    g_targetFindFirstFileW = nullptr;
    g_targetFindFirstFileExW = nullptr;
    g_targetFindNextFileW = nullptr;
    g_targetFindClose = nullptr;
    g_targetCreateFileW = nullptr;
    g_targetGetFileAttributesW = nullptr;
    g_targetGetFileAttributesExW = nullptr;

    g_targetFindFirstFileA = nullptr;
    g_targetFindFirstFileExA = nullptr;
    g_targetFindNextFileA = nullptr;
    g_targetCreateFileA = nullptr;
    g_targetGetFileAttributesA = nullptr;
    g_targetGetFileAttributesExA = nullptr;

    oFindFirstFileW = nullptr;
    oFindFirstFileExW = nullptr;
    oFindNextFileW = nullptr;
    oFindClose = nullptr;
    oCreateFileW = nullptr;
    oGetFileAttributesW = nullptr;
    oGetFileAttributesExW = nullptr;

    oFindFirstFileA = nullptr;
    oFindFirstFileExA = nullptr;
    oFindNextFileA = nullptr;
    oCreateFileA = nullptr;
    oGetFileAttributesA = nullptr;
    oGetFileAttributesExA = nullptr;

    {
        std::lock_guard<std::mutex> lock(g_mutex);
        g_entries.clear();
        g_byVirtualNameLower.clear();
        g_registeredRealPathsLower.clear();
        g_activeFindHandles.clear();
    }

    g_hooksInstalled.store(false);
}

size_t GetVirtualOsFontCount() {
    std::lock_guard<std::mutex> lock(g_mutex);
    return g_entries.size();
}

} // namespace afu
