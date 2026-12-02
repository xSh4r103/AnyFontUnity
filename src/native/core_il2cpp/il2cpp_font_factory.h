#pragma once

#include <string>

#include "afu_contracts.h"
#include "afu_logger.h"
#include "il2cpp_api.h"
#include "il2cpp_inspector.h"

namespace afu::il2cpp {

void* CreateDynamicUnityFont(
    const Il2CppApi& api,
    const ResolvedUnityMembers& members,
    const std::wstring& fontPathW,
    int samplingSize,
    afu::Logger& logger);

void* CreateDynamicTmpFontAsset(
    const Il2CppApi& api,
    const ResolvedUnityMembers& members,
    const std::wstring& fontPathW,
    const afu::GlobalOptionsConfig& opts,
    afu::Logger& logger,
    void* templateOrigFontAsset = nullptr);

void* CreateDynamicTextCoreFontAsset(
    const Il2CppApi& api,
    const ResolvedUnityMembers& members,
    const std::wstring& fontPathW,
    const afu::GlobalOptionsConfig& opts,
    afu::Logger& logger);

} // namespace afu::il2cpp
