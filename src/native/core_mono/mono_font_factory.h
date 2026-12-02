#pragma once

#include <string>

#include "afu_contracts.h"
#include "afu_logger.h"
#include "mono_api.h"
#include "mono_inspector.h"

namespace afu::mono {

void* CreateDynamicUnityFont(
    const MonoApi& api,
    const ResolvedMonoUnityMembers& members,
    const std::wstring& fontPathW,
    int samplingSize,
    afu::Logger& logger);

void* CreateDynamicTmpFontAsset(
    const MonoApi& api,
    const ResolvedMonoUnityMembers& members,
    const std::wstring& fontPathW,
    const afu::GlobalOptionsConfig& opts,
    afu::Logger& logger,
    void* templateOrigFontAsset = nullptr);

void* CreateDynamicTextCoreFontAsset(
    const MonoApi& api,
    const ResolvedMonoUnityMembers& members,
    const std::wstring& fontPathW,
    const afu::GlobalOptionsConfig& opts,
    afu::Logger& logger);

} // namespace afu::mono
