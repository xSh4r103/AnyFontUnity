#include "afu_utf8.h"

#include <windows.h>
#include <cstdint>
#include <unordered_set>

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

namespace {

void AppendUtf8Codepoint(std::string& out, uint32_t cp, std::unordered_set<uint32_t>& seen) {
    if (!seen.insert(cp).second) {
        return;
    }
    if (cp <= 0x7Fu) {
        out.push_back(static_cast<char>(cp));
    } else if (cp <= 0x7FFu) {
        out.push_back(static_cast<char>(0xC0u | ((cp >> 6) & 0x1Fu)));
        out.push_back(static_cast<char>(0x80u | (cp & 0x3Fu)));
    } else if (cp <= 0xFFFFu) {
        out.push_back(static_cast<char>(0xE0u | ((cp >> 12) & 0x0Fu)));
        out.push_back(static_cast<char>(0x80u | ((cp >> 6) & 0x3Fu)));
        out.push_back(static_cast<char>(0x80u | (cp & 0x3Fu)));
    } else if (cp <= 0x10FFFFu) {
        out.push_back(static_cast<char>(0xF0u | ((cp >> 18) & 0x07u)));
        out.push_back(static_cast<char>(0x80u | ((cp >> 12) & 0x3Fu)));
        out.push_back(static_cast<char>(0x80u | ((cp >> 6) & 0x3Fu)));
        out.push_back(static_cast<char>(0x80u | (cp & 0x3Fu)));
    }
}

void AppendUtf8Range(std::string& out, uint32_t startCp, uint32_t endCp, std::unordered_set<uint32_t>& seen) {
    for (uint32_t cp = startCp; cp <= endCp; ++cp) {
        AppendUtf8Codepoint(out, cp, seen);
    }
}

} // namespace

std::string BuildDefaultPrepopulateCharsetUtf8() {
    std::string out;
    out.reserve(1024);
    std::unordered_set<uint32_t> seen;
    seen.reserve(512);

    // 1. Printable ASCII
    AppendUtf8Range(out, 0x0020u, 0x007Eu, seen);

    // 2. Cyrillic + Ukrainian Ґ/ґ
    AppendUtf8Range(out, 0x0400u, 0x045Fu, seen);
    AppendUtf8Codepoint(out, 0x0490u, seen);
    AppendUtf8Codepoint(out, 0x0491u, seen);

    // 3. Common typographic punctuation
    static constexpr uint32_t kPunctuation[] = {
        0x2013u, 0x2014u, 0x2018u, 0x2019u, 0x201Au, 0x201Cu, 0x201Du, 0x201Eu,
        0x2022u, 0x2026u, 0x2030u, 0x2039u, 0x203Au, 0x20ACu, 0x2116u, 0x2122u
    };
    for (uint32_t cp : kPunctuation) {
        AppendUtf8Codepoint(out, cp, seen);
    }

    // 4. Vietnamese extensions (above Latin-1)
    static constexpr uint32_t kVietnameseExt[] = {
        0x0102u, 0x0103u, 0x0110u, 0x0111u, 0x0128u, 0x0129u,
        0x0168u, 0x0169u, 0x01A0u, 0x01A1u, 0x01AFu, 0x01B0u
    };
    for (uint32_t cp : kVietnameseExt) {
        AppendUtf8Codepoint(out, cp, seen);
    }
    AppendUtf8Range(out, 0x1EA0u, 0x1EF9u, seen);

    // 5. Latin-1 Supplement
    AppendUtf8Range(out, 0x00A0u, 0x00FFu, seen);

    return out;
}

} // namespace afu
