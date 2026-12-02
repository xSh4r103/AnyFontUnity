#pragma once

#include <mutex>
#include <string>
#include <unordered_map>
#include <unordered_set>

#include "afu_contracts.h"
#include "afu_logger.h"
#include "il2cpp_api.h"
#include "il2cpp_inspector.h"

namespace afu::il2cpp {

class Il2CppTextCorePatcher {
public:
    void Initialize(
        const Il2CppApi* api,
        const ResolvedUnityMembers* members,
        afu::Logger* logger,
        const afu::RuntimeConfig* config,
        std::wstring gameDirW);

    bool IsEnabled() const { return enabled_; }
    bool IsOurFont(void* fontAsset);

    // Branch A: Primary Swap 100% for Unity 6 UI Toolkit (TextUtilities.GetFontAsset)
    void* ResolveReplacementForUitkFontAsset(void* origFontAsset);

    // Branch B: Fallback attachment for non-UI-Toolkit TextCore FontAssets (ReadFontAssetDefinition)
    void OnTextCoreFontAssetLoaded(void* origFontAsset);

    static bool IsInPatcherCallback();

private:
    struct ResolvedTextCoreRule {
        std::string fontFile;
        float scale = 1.0f;
        float lineHeightScale = 1.0f;
        bool reverseFallback = true;
        std::string sourceLabel;
    };

    std::string ReadObjectName(void* obj) const;
    std::string ReadSourceFontFileName(void* fontAsset) const;
    std::string ReadFaceInfoFamilyName(void* fontAsset) const;
    bool ResolveRuleForFontAsset(void* fontAsset, const std::string& origName, ResolvedTextCoreRule& outRule, std::string& outDisplayName) const;
    bool ResolveRuleForFontName(const std::string& origName, ResolvedTextCoreRule& outRule) const;
    void ApplyScaleToTextCoreFontAsset(void* fontAsset, float scale, float lineHeightScale) const;
    void* EnsureFallbackList(void* fontAsset) const;
    bool AttachFallbackEntry(void* targetAsset, void* entryAsset, bool insertFirst) const;
    void RemoveFallbackEntry(void* targetAsset, void* entryAsset) const;
    void SyncFontWeightTable(void* replacement, void* origFontAsset, const std::string& origName);

    const Il2CppApi* api_ = nullptr;
    const ResolvedUnityMembers* members_ = nullptr;
    afu::Logger* logger_ = nullptr;
    const afu::RuntimeConfig* config_ = nullptr;
    std::wstring gameDirW_;
    bool enabled_ = false;

    std::mutex mutex_;
    std::unordered_set<void*> ourCreatedFonts_;
    std::unordered_set<void*> skippedOrigFonts_;
    std::unordered_set<void*> processedOrigFonts_;
    std::unordered_map<void*, void*> origToReplacement_;
    std::unordered_map<std::wstring, void*> cacheByRuleKey_;
};

} // namespace afu::il2cpp
