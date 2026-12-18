#pragma once

#include <string>

namespace afu {

std::wstring Utf8ToWide(const std::string& utf8);
std::string WideToUtf8(const std::wstring& wide);
std::wstring ResolvePathRelativeToBase(const std::wstring& baseDir, const std::string& utf8Path);
std::wstring GetParentDirectory(const std::wstring& path);
bool EnsureDirectoryTree(const std::wstring& dirPath);
std::string BuildDefaultPrepopulateCharsetUtf8();

} // namespace afu
