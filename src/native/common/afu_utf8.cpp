#include "afu_utf8.h"

#include <windows.h>

namespace afu {

std::wstring Utf8ToWide(const std::string& utf8) {
    if (utf8.empty()) {
        return {};
    }
    int len = MultiByteToWideChar(CP_UTF8, 0, utf8.data(), static_cast<int>(utf8.size()), nullptr, 0);
    if (len <= 0) {
        return {};
    }
    std::wstring wide(static_cast<size_t>(len), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, utf8.data(), static_cast<int>(utf8.size()), wide.data(), len);
    return wide;
}

std::string WideToUtf8(const std::wstring& wide) {
    if (wide.empty()) {
        return {};
    }
    int len = WideCharToMultiByte(CP_UTF8, 0, wide.data(), static_cast<int>(wide.size()), nullptr, 0, nullptr, nullptr);
    if (len <= 0) {
        return {};
    }
    std::string utf8(static_cast<size_t>(len), '\0');
    WideCharToMultiByte(CP_UTF8, 0, wide.data(), static_cast<int>(wide.size()), utf8.data(), len, nullptr, nullptr);
    return utf8;
}

std::wstring ResolvePathRelativeToBase(const std::wstring& baseDir, const std::string& utf8Path) {
    std::wstring wide = Utf8ToWide(utf8Path);
    if (wide.empty()) {
        return {};
    }

    for (wchar_t& ch : wide) {
        if (ch == L'/') {
            ch = L'\\';
        }
    }

    bool isDriveAbs = wide.size() >= 2 && wide[1] == L':';
    bool isUncOrRootAbs = wide.size() >= 1 && wide[0] == L'\\';
    if (isDriveAbs || isUncOrRootAbs || baseDir.empty()) {
        return wide;
    }

    std::wstring result = baseDir;
    for (wchar_t& ch : result) {
        if (ch == L'/') {
            ch = L'\\';
        }
    }
    while (!result.empty() && result.back() == L'\\') {
        result.pop_back();
    }
    while (!wide.empty() && wide.front() == L'\\') {
        wide.erase(wide.begin());
    }

    if (result.empty()) {
        return wide;
    }
    return result + L'\\' + wide;
}

std::wstring GetParentDirectory(const std::wstring& path) {
    size_t pos = path.find_last_of(L"\\/");
    if (pos == std::wstring::npos) {
        return {};
    }
    if (pos == 2 && path.size() >= 3 && path[1] == L':') {
        return path.substr(0, 3);
    }
    return path.substr(0, pos);
}

bool EnsureDirectoryTree(const std::wstring& dirPath) {
    if (dirPath.empty()) {
        return true;
    }

    std::wstring normalized = dirPath;
    for (wchar_t& ch : normalized) {
        if (ch == L'/') {
            ch = L'\\';
        }
    }
    while (normalized.size() > 3 && normalized.back() == L'\\') {
        normalized.pop_back();
    }

    DWORD attrs = GetFileAttributesW(normalized.c_str());
    if (attrs != INVALID_FILE_ATTRIBUTES && (attrs & FILE_ATTRIBUTE_DIRECTORY)) {
        return true;
    }

    size_t startIdx = 0;
    if (normalized.size() >= 2 && normalized[1] == L':') {
        startIdx = 3;
    } else if (normalized.size() >= 2 && normalized[0] == L'\\' && normalized[1] == L'\\') {
        size_t shareSep = normalized.find(L'\\', 2);
        if (shareSep != std::wstring::npos) {
            size_t nextSep = normalized.find(L'\\', shareSep + 1);
            startIdx = (nextSep == std::wstring::npos) ? normalized.size() : nextSep + 1;
        }
    }

    for (size_t i = startIdx; i <= normalized.size(); ++i) {
        if (i == normalized.size() || normalized[i] == L'\\') {
            std::wstring sub = normalized.substr(0, i);
            if (!sub.empty()) {
                DWORD subAttrs = GetFileAttributesW(sub.c_str());
                if (subAttrs != INVALID_FILE_ATTRIBUTES && (subAttrs & FILE_ATTRIBUTE_DIRECTORY)) {
                    continue;
                }
                if (!CreateDirectoryW(sub.c_str(), nullptr)) {
                    DWORD err = GetLastError();
                    if (err != ERROR_ALREADY_EXISTS) {
                        return false;
                    }
                }
            }
        }
    }

    return true;
}

} // namespace afu
