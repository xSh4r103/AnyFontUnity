#pragma once

#include <atomic>
#include <mutex>
#include <string>
#include <unordered_map>
#include <unordered_set>

#include "afu_contracts.h"
#include "afu_logger.h"
#include "il2cpp_api.h"
#include "il2cpp_inspector.h"

namespace afu::il2cpp {

class Il2CppLegacyPatcher {
public:
    void Initialize(
        const Il2CppApi* api,
        const ResolvedUnityMembers* members,
        afu::Logger* logger,
        const afu::RuntimeConfig* config,
        std::wstring gameDirW);

    bool IsEnabled() const { return enabled_; }
    bool IsOurFont(void* fontObj);
    bool IsSkippedFont(void* fontObj);

    void PatchUiTextComponent(void* uiText);
    void EnsureUiTextPatchedBeforeRender(void* uiText);
    void EnsureTextMeshPatched(void* textMesh);
    void* ResolveReplacementForUiTextSetFont(void* uiText, void* incomingFont);
    void* ResolveReplacementForTextMeshSetFont(void* textMesh, void* incomingFont);

    static bool IsInPatcherCallback();

private:
    struct ResolvedLegacyRule {
        std::string fontFile;
        float scale = 1.0f;
        float lineHeightScale = 1.0f;
        std::string sourceLabel;
    };

    std::string ReadObjectName(void* obj) const;
    bool ResolveRuleForFontName(const std::string& origName, ResolvedLegacyRule& outRule) const;
    void* GetOrCreateReplacementForOrigFont(void* origFont, ResolvedLegacyRule& outRule);
    void CalibrateUiTextOnce(void* uiText, float scale, float lineHeightScale);
    void CalibrateTextMeshOnce(void* textMesh, float scale, float lineHeightScale);

    const Il2CppApi* api_ = nullptr;
    const ResolvedUnityMembers* members_ = nullptr;
    afu::Logger* logger_ = nullptr;
    const afu::RuntimeConfig* config_ = nullptr;
    std::wstring gameDirW_;
    bool enabled_ = false;

    std::mutex mutex_;
    std::atomic<int> renderInterceptLogCount_{0};
    std::unordered_set<void*> ourCreatedFonts_;
    std::unordered_set<void*> skippedOrigFonts_;
    std::unordered_map<std::wstring, void*> pathToUnityFont_;
    std::unordered_map<void*, void*> origToReplacement_;
    std::unordered_map<void*, ResolvedLegacyRule> origToRule_;
    std::unordered_set<void*> calibratedComponents_;
};

} // namespace afu::il2cpp
