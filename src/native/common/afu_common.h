#pragma once

#include <string>

namespace afu {

using AFU_InitializeCore_t = int(__cdecl*)(const wchar_t* gameDir, const wchar_t* configPath);
inline constexpr char kCoreInitExportName[] = "AFU_InitializeCore";

const char* GetBuildVersion();
const char* GetArchName();
std::string BuildSelfCheckJson();

} // namespace afu
