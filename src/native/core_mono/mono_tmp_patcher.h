#pragma once

#include <atomic>
#include <cstdint>
#include <mutex>
#include <string>
#include <unordered_map>
#include <unordered_set>

#include "afu_contracts.h"
#include "afu_logger.h"
#include "mono_api.h"
#include "mono_inspector.h"

namespace afu::mono {

class MonoTmpPatcher {
public:
    void Initialize(
        const MonoApi* api,
        const ResolvedMonoUnityMembers* members,
        afu::Logger* logger,
        const afu::RuntimeConfig* config,
        std::wstring gameDirW);

    bool IsEnabled() const { return enabled_; }
    bool IsOurFont(void* fontAsset);
    bool IsOurMaterial(void* material);
    bool IsSkippedFont(void* fontAsset);

    void PatchTmpSettingsOnce();
    void PatchTmpTextComponent(void* textComponent, bool allowForceMeshUpdate = true, const char* hookTag = "Lifecycle");
    bool EnsurePatchedBeforeRender(void* textComponent, const char* hookTag);
    void FlushMaterialToRenderer(void* textComponent);
    void* ResolveReplacementForSetFont(void* incomingFont);
    void* ResolveReplacementForResourceLoad(void* loadedFontAsset);
    void* ResolveReplacementMaterialForText(void* textComponent, void* incomingMaterial);
    void ApplyMaterialPresetIfNeeded(void* textComponent, void* origSharedMat, void* origFontAsset, void* replacementFont);

    static bool IsInPatcherCallback();

private:
    struct ResolvedFontRule {
        std::string fontFile;
        float scale = 1.0f;
        float lineHeightScale = 1.0f;
        bool reverseFallback = true;
        bool cloneMaterial = true;
        std::string sourceLabel;
    };

    bool ResolveRuleForFontName(const std::string& origName, ResolvedFontRule& outRule) const;
    void* GetOrCreateReplacementForOrigFont(
        void* origFontAsset,
        const afu::GlobalOptionsConfig* optsOverride = nullptr,
        bool forceDisableReverseFallback = false,
        bool useResourceCache = false);
    void PrepopulateFontAssetIfNeeded(void* replacementFont, const std::string& origName);
    float ReadFontAssetPointSize(void* fontAsset) const;
    int32_t ReadFontAssetGlyphCount(void* fontAsset) const;
    void* ReadFontBaseMaterial(void* fontAsset) const;
    std::string ReadObjectName(void* obj) const;
    std::string ReadMaterialShaderName(void* materialObj) const;
    void ApplyScaleToFontAsset(void* fontAsset, float scale, float lineHeightScale) const;
    void AttachReverseFallback(void* customAsset, void* origAsset, const std::string& origName) const;
    void SyncFontWeightTable(void* replacement, void* origFontAsset, const std::string& origName);
    void CopySdfStyleProperties(void* srcMat, void* dstMat) const;
    void* GetOrCreateClonedPresetMaterial(void* origSharedMat, void* replacementFont);
    void LogPatchedComponentDiagnostics(void* textComponent, void* origFont, void* replacementFont, void* origSharedMat, const char* hookTag);

    const MonoApi* api_ = nullptr;
    const ResolvedMonoUnityMembers* members_ = nullptr;
    afu::Logger* logger_ = nullptr;
    const afu::RuntimeConfig* config_ = nullptr;
    std::wstring gameDirW_;
    bool enabled_ = false;

    std::mutex mutex_;
    std::atomic<bool> settingsPatched_{false};
    std::atomic<int> matInterceptLogCount_{0};
    std::atomic<int> renderInterceptLogCount_{0};
    std::atomic<int> bitmapGuardLogCount_{0};
    std::atomic<int> diagComponentLogCount_{0};
    std::unordered_set<void*> ourCreatedFonts_;
    std::unordered_set<void*> ourCreatedMaterials_;
    std::unordered_set<void*> skippedOrigFonts_;
    std::unordered_set<void*> prepopulatedFonts_;
    std::unordered_set<void*> resourceSwappedFonts_;
    std::unordered_map<void*, void*> origToReplacement_;
    std::unordered_map<void*, void*> resourceOrigToReplacement_;
    std::unordered_map<void*, bool> fontCloneMaterialEnabled_;
    std::unordered_map<uint64_t, void*> clonedPresetMaterials_;
};

} // namespace afu::mono
