#pragma once

#include <atomic>
#include <mutex>
#include <string>
#include <unordered_map>
#include <unordered_set>
#include <utility>

#include "afu_contracts.h"
#include "afu_logger.h"
#include "il2cpp_api.h"
#include "il2cpp_inspector.h"

namespace afu::il2cpp {

/// <summary>
/// Runtime NGUI patcher converting matched <c>UIFont</c>/<c>NGUIFont</c> bitmap atlases
/// into Unity dynamic <c>Font</c> instances on IL2CPP titles.
/// </summary>
class Il2CppNguiPatcher {
public:
    void Initialize(
        const Il2CppApi* api,
        const ResolvedUnityMembers* members,
        afu::Logger* logger,
        const afu::RuntimeConfig* config,
        std::wstring gameDirW);

    bool IsEnabled() const { return enabled_; }
    bool IsOurFont(void* unityFontObj);

    void PatchUiLabel(void* uiLabel, const char* hookTag);
    bool PatchNguiFontIfNeeded(void* nguiFontObj, float* outScale = nullptr, float* outLineHeightScale = nullptr);
    void* ResolveReplacementForTrueTypeFont(void* origUnityFont, float* outScale = nullptr, float* outLineHeightScale = nullptr);
    void CalibrateUiLabelOnce(void* uiLabel, float scale, float lineHeightScale);

    static bool IsInPatcherCallback();

private:
    struct ResolvedNguiRule {
        std::string fontFile;
        float scale = 1.0f;
        float lineHeightScale = 1.0f;
        std::string sourceLabel;
    };

    const ResolvedUnityMembers::NguiFontClassMembers* ResolveNguiClass(void* obj) const;
    std::string ReadObjectName(void* obj) const;
    bool ResolveRuleForFontName(const std::string& origName, ResolvedNguiRule& outRule) const;
    void* GetOrCreateUnityDynamicFont(const std::wstring& resolvedPathW, int samplingSize);

    const Il2CppApi* api_ = nullptr;
    const ResolvedUnityMembers* members_ = nullptr;
    afu::Logger* logger_ = nullptr;
    const afu::RuntimeConfig* config_ = nullptr;
    std::wstring gameDirW_;
    bool enabled_ = false;

    std::mutex mutex_;
    std::unordered_set<void*> ourCreatedFonts_;
    std::unordered_map<void*, std::pair<float, float>> patchedUiFonts_;
    std::unordered_set<void*> skippedUiFonts_;
    std::unordered_map<std::wstring, void*> pathToUnityFont_;
    std::unordered_map<void*, void*> origUnityFontToReplacement_;
    std::unordered_map<void*, std::pair<float, float>> origUnityFontToScale_;
    std::unordered_set<void*> skippedUnityFonts_;
    std::unordered_set<void*> calibratedLabels_;
};

} // namespace afu::il2cpp
