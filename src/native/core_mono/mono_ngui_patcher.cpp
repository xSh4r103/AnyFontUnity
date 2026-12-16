#include "mono_ngui_patcher.h"
#include "mono_font_factory.h"
#include "afu_utf8.h"

#include <algorithm>
#include <cmath>
#include <cstdio>

namespace afu::mono {

namespace {

thread_local bool t_inNguiPatcher = false;

struct ScopedNguiPatcherGuard {
    bool entered = false;
    ScopedNguiPatcherGuard() {
        if (!t_inNguiPatcher) {
            t_inNguiPatcher = true;
            entered = true;
        }
    }
    ~ScopedNguiPatcherGuard() {
        if (entered) {
            t_inNguiPatcher = false;
        }
    }
};

} // namespace

bool MonoNguiPatcher::IsInPatcherCallback() {
    return t_inNguiPatcher;
}

void MonoNguiPatcher::Initialize(
    const MonoApi* api,
    const ResolvedMonoUnityMembers* members,
    afu::Logger* logger,
    const afu::RuntimeConfig* config,
    std::wstring gameDirW) {
    api_ = api;
    members_ = members;
    logger_ = logger;
    config_ = config;
    gameDirW_ = std::move(gameDirW);

    bool hasNguiTypes = members_ != nullptr &&
                        members_->klassUiLabel != nullptr &&
                        (members_->nguiFont.klass != nullptr || members_->nguiFontSO.klass != nullptr);

    enabled_ = (api_ != nullptr && hasNguiTypes && config_ != nullptr &&
                members_->klassFont != nullptr &&
                afu::EqualsIgnoreCaseAscii(config_->mode, "patch") &&
                config_->global_options.enable_legacy_ui);

    std::lock_guard<std::mutex> lock(mutex_);
    ourCreatedFonts_.clear();
    patchedUiFonts_.clear();
    skippedUiFonts_.clear();
    pathToUnityFont_.clear();
    origUnityFontToReplacement_.clear();
    origUnityFontToScale_.clear();
    skippedUnityFonts_.clear();
    calibratedLabels_.clear();
}

bool MonoNguiPatcher::IsOurFont(void* unityFontObj) {
    if (!unityFontObj) return false;
    std::lock_guard<std::mutex> lock(mutex_);
    return ourCreatedFonts_.find(unityFontObj) != ourCreatedFonts_.end();
}

const ResolvedMonoUnityMembers::NguiFontClassMembers* MonoNguiPatcher::ResolveNguiClass(void* obj) const {
    if (!api_ || !members_ || !obj) {
        return nullptr;
    }
    if (members_->nguiFont.klass && api_->IsInstanceOf(obj, members_->nguiFont.klass)) {
        return &members_->nguiFont;
    }
    if (members_->nguiFontSO.klass && api_->IsInstanceOf(obj, members_->nguiFontSO.klass)) {
        return &members_->nguiFontSO;
    }
    return nullptr;
}

std::string MonoNguiPatcher::ReadObjectName(void* obj) const {
    if (!api_ || !members_ || !obj || !members_->mObjectGetName) {
        return {};
    }
    void* res = nullptr;
    void* exc = nullptr;
    if (!api_->SafeRuntimeInvoke(members_->mObjectGetName, obj, nullptr, res, exc) || exc || !res) {
        return {};
    }
    return api_->ReadMonoStringUtf8(res);
}

bool MonoNguiPatcher::ResolveRuleForFontName(const std::string& origName, ResolvedNguiRule& outRule) const {
    if (!config_) return false;

    if (const afu::FontMappingEntry* mapping = afu::FindFontMapping(*config_, origName)) {
        if (!mapping->font_file.empty()) {
            outRule.fontFile = mapping->font_file;
            outRule.scale = (mapping->scale > 0.0f) ? mapping->scale : 1.0f;
            outRule.lineHeightScale = (mapping->line_height_scale > 0.0f) ? mapping->line_height_scale : 1.0f;
            outRule.sourceLabel = "mapping(" + mapping->original_name + ")";
            return true;
        }
    }

    if (config_->default_font.enabled && !config_->default_font.font_file.empty()) {
        outRule.fontFile = config_->default_font.font_file;
        outRule.scale = (config_->default_font.scale > 0.0f) ? config_->default_font.scale : 1.0f;
        outRule.lineHeightScale = (config_->default_font.line_height_scale > 0.0f) ? config_->default_font.line_height_scale : 1.0f;
        outRule.sourceLabel = "default_font";
        return true;
    }

    return false;
}

void* MonoNguiPatcher::GetOrCreateUnityDynamicFont(const std::wstring& resolvedPathW, int samplingSize) {
    {
        std::lock_guard<std::mutex> lock(mutex_);
        auto it = pathToUnityFont_.find(resolvedPathW);
        if (it != pathToUnityFont_.end() && it->second != nullptr) {
            return it->second;
        }
    }

    void* created = CreateDynamicUnityFont(*api_, *members_, resolvedPathW, samplingSize, *logger_);
    if (!created) {
        return nullptr;
    }

    std::lock_guard<std::mutex> lock(mutex_);
    ourCreatedFonts_.insert(created);
    pathToUnityFont_[resolvedPathW] = created;
    return created;
}

bool MonoNguiPatcher::PatchNguiFontIfNeeded(void* nguiFontObj, float* outScale, float* outLineHeightScale) {
    if (!enabled_ || !nguiFontObj) {
        return false;
    }

    {
        std::lock_guard<std::mutex> lock(mutex_);
        auto pIt = patchedUiFonts_.find(nguiFontObj);
        if (pIt != patchedUiFonts_.end()) {
            if (outScale) *outScale = pIt->second.first;
            if (outLineHeightScale) *outLineHeightScale = pIt->second.second;
            return true;
        }
        if (skippedUiFonts_.find(nguiFontObj) != skippedUiFonts_.end()) {
            return false;
        }
    }

    const auto* ngm = ResolveNguiClass(nguiFontObj);
    if (!ngm || !ngm->mSetDynamicFont) {
        std::lock_guard<std::mutex> lock(mutex_);
        skippedUiFonts_.insert(nguiFontObj);
        return false;
    }

    std::string origName = ReadObjectName(nguiFontObj);
    if (origName.rfind("[AFU] ", 0) == 0) {
        return false;
    }

    ResolvedNguiRule rule;
    if (!ResolveRuleForFontName(origName, rule)) {
        std::lock_guard<std::mutex> lock(mutex_);
        skippedUiFonts_.insert(nguiFontObj);
        if (logger_) {
            logger_->Debug("NGUI_PATCHER", "No mapping or default_font for NGUI UIFont \"" + origName + "\"; keeping original.");
        }
        return false;
    }

    int32_t origDefaultSize = 24;
    if (ngm->mGetDefaultSize) {
        void* szRes = nullptr;
        void* szExc = nullptr;
        if (api_->SafeRuntimeInvoke(ngm->mGetDefaultSize, nguiFontObj, nullptr, szRes, szExc) && !szExc && szRes) {
            int32_t val = 0;
            if (api_->ReadBoxedInt32(szRes, val) && val > 0) {
                origDefaultSize = val;
            }
        }
    }

    int samplingSize = std::clamp<int>(origDefaultSize, 12, 96);
    std::wstring resolvedPathW = afu::ResolvePathRelativeToBase(gameDirW_, rule.fontFile);
    void* replacementFont = GetOrCreateUnityDynamicFont(resolvedPathW, samplingSize);
    if (!replacementFont) {
        std::lock_guard<std::mutex> lock(mutex_);
        skippedUiFonts_.insert(nguiFontObj);
        return false;
    }

    ScopedNguiPatcherGuard guard;
    if (!guard.entered) {
        return false;
    }

    // Clear bitmap atlas & material first so UIFont.get_material() cleanly resolves mDynamicFont.material.
    if (ngm->mSetAtlas) {
        void* nullArg[1] = {nullptr};
        void* r = nullptr;
        void* e = nullptr;
        api_->SafeRuntimeInvoke(ngm->mSetAtlas, nguiFontObj, nullArg, r, e);
    }
    if (ngm->mSetMaterial) {
        void* nullArg[1] = {nullptr};
        void* r = nullptr;
        void* e = nullptr;
        api_->SafeRuntimeInvoke(ngm->mSetMaterial, nguiFontObj, nullArg, r, e);
    }
    if (ngm->mSetDefaultSize) {
        int32_t sz = origDefaultSize;
        void* szArg[1] = {&sz};
        void* r = nullptr;
        void* e = nullptr;
        api_->SafeRuntimeInvoke(ngm->mSetDefaultSize, nguiFontObj, szArg, r, e);
    }

    void* fontArg[1] = {replacementFont};
    void* setRes = nullptr;
    void* setExc = nullptr;
    if (!api_->SafeRuntimeInvoke(ngm->mSetDynamicFont, nguiFontObj, fontArg, setRes, setExc) || setExc) {
        std::lock_guard<std::mutex> lock(mutex_);
        skippedUiFonts_.insert(nguiFontObj);
        if (logger_) {
            logger_->Warn("NGUI_PATCHER", "UIFont.set_dynamicFont failed for \"" + origName + "\": " + api_->FormatException(setExc));
        }
        return false;
    }

    {
        std::lock_guard<std::mutex> lock(mutex_);
        patchedUiFonts_[nguiFontObj] = {rule.scale, rule.lineHeightScale};
    }

    if (outScale) {
        *outScale = rule.scale;
    }
    if (outLineHeightScale) {
        *outLineHeightScale = rule.lineHeightScale;
    }

    if (logger_) {
        char buf[96]{};
        std::snprintf(buf, sizeof(buf), "size=%d, scale=%.2f, lhScale=%.2f", origDefaultSize, rule.scale, rule.lineHeightScale);
        logger_->Info(
            "NGUI_PATCHER",
            "[NGUI SWAP] \"" + origName + "\" -> \"" + rule.fontFile + "\" (" + rule.sourceLabel + ", " + buf + ")");
    }
    return true;
}

void* MonoNguiPatcher::ResolveReplacementForTrueTypeFont(void* origUnityFont, float* outScale, float* outLineHeightScale) {
    if (!enabled_ || !origUnityFont || IsOurFont(origUnityFont)) {
        return nullptr;
    }

    {
        std::lock_guard<std::mutex> lock(mutex_);
        if (skippedUnityFonts_.find(origUnityFont) != skippedUnityFonts_.end()) {
            return nullptr;
        }
        auto it = origUnityFontToReplacement_.find(origUnityFont);
        if (it != origUnityFontToReplacement_.end()) {
            auto sIt = origUnityFontToScale_.find(origUnityFont);
            if (outScale) {
                *outScale = (sIt != origUnityFontToScale_.end()) ? sIt->second.first : 1.0f;
            }
            if (outLineHeightScale) {
                *outLineHeightScale = (sIt != origUnityFontToScale_.end()) ? sIt->second.second : 1.0f;
            }
            return it->second;
        }
    }

    std::string origName = ReadObjectName(origUnityFont);
    if (origName.rfind("[AFU] ", 0) == 0) {
        return nullptr;
    }

    ResolvedNguiRule rule;
    if (!ResolveRuleForFontName(origName, rule)) {
        std::lock_guard<std::mutex> lock(mutex_);
        skippedUnityFonts_.insert(origUnityFont);
        return nullptr;
    }

    int32_t samplingSize = 24;
    if (members_->mFontGetFontSize) {
        void* r = nullptr;
        void* e = nullptr;
        if (api_->SafeRuntimeInvoke(members_->mFontGetFontSize, origUnityFont, nullptr, r, e) && !e && r) {
            int32_t v = 0;
            if (api_->ReadBoxedInt32(r, v) && v > 0) {
                samplingSize = v;
            }
        }
    }

    std::wstring resolvedPathW = afu::ResolvePathRelativeToBase(gameDirW_, rule.fontFile);
    void* replacement = GetOrCreateUnityDynamicFont(resolvedPathW, samplingSize);
    if (!replacement) {
        std::lock_guard<std::mutex> lock(mutex_);
        skippedUnityFonts_.insert(origUnityFont);
        return nullptr;
    }

    {
        std::lock_guard<std::mutex> lock(mutex_);
        origUnityFontToReplacement_[origUnityFont] = replacement;
        origUnityFontToScale_[origUnityFont] = {rule.scale, rule.lineHeightScale};
    }

    if (outScale) {
        *outScale = rule.scale;
    }
    if (outLineHeightScale) {
        *outLineHeightScale = rule.lineHeightScale;
    }

    if (logger_) {
        logger_->Info(
            "NGUI_PATCHER",
            "[NGUI TTF SWAP] \"" + origName + "\" -> \"" + rule.fontFile + "\" (" + rule.sourceLabel + ")");
    }
    return replacement;
}

void MonoNguiPatcher::CalibrateUiLabelOnce(void* uiLabel, float scale, float lineHeightScale) {
    if (!api_ || !members_ || !uiLabel) {
        return;
    }
    bool needScale = std::fabs(scale - 1.0f) > 0.001f;
    bool needLh = std::fabs(lineHeightScale - 1.0f) > 0.001f;
    if (!needScale && !needLh) {
        return;
    }

    {
        std::lock_guard<std::mutex> lock(mutex_);
        if (!calibratedLabels_.insert(uiLabel).second) {
            return;
        }
    }

    int32_t effectiveFontSize = 20;
    if (members_->mUiLabelGetFontSize) {
        void* r = nullptr;
        void* e = nullptr;
        int32_t curSize = 0;
        if (api_->SafeRuntimeInvoke(members_->mUiLabelGetFontSize, uiLabel, nullptr, r, e) &&
            !e && r && api_->ReadBoxedInt32(r, curSize) && curSize > 0) {
            effectiveFontSize = curSize;
            if (needScale && members_->mUiLabelSetFontSize) {
                int32_t newSize = std::max<int32_t>(4, static_cast<int32_t>(std::lround(static_cast<double>(curSize) * scale)));
                void* args[1] = {&newSize};
                void* sr = nullptr;
                void* se = nullptr;
                if (api_->SafeRuntimeInvoke(members_->mUiLabelSetFontSize, uiLabel, args, sr, se) && !se) {
                    effectiveFontSize = newSize;
                }
            }
        }
    }

    if (needLh && members_->mUiLabelGetSpacingY && members_->mUiLabelSetSpacingY) {
        void* r = nullptr;
        void* e = nullptr;
        int32_t curSpacingY = 0;
        if (api_->SafeRuntimeInvoke(members_->mUiLabelGetSpacingY, uiLabel, nullptr, r, e) &&
            !e && r && api_->ReadBoxedInt32(r, curSpacingY)) {
            int32_t delta = static_cast<int32_t>(std::lround(static_cast<double>(effectiveFontSize) * (lineHeightScale - 1.0)));
            int32_t minSpacing = -(effectiveFontSize / 2);
            int32_t maxSpacing = effectiveFontSize * 2;
            int32_t newSpacing = std::clamp(curSpacingY + delta, minSpacing, maxSpacing);
            void* args[1] = {&newSpacing};
            void* sr = nullptr;
            void* se = nullptr;
            api_->SafeRuntimeInvoke(members_->mUiLabelSetSpacingY, uiLabel, args, sr, se);
        }
    }
}

void MonoNguiPatcher::PatchUiLabel(void* uiLabel, const char* /*hookTag*/) {
    if (!enabled_ || !api_ || !members_ || !uiLabel) {
        return;
    }
    if (t_inNguiPatcher) {
        return;
    }
    if (members_->klassUiLabel && !api_->IsInstanceOf(uiLabel, members_->klassUiLabel)) {
        return;
    }

    void* bitmapFont = nullptr;
    if (members_->mUiLabelGetBitmapFont) {
        void* exc = nullptr;
        if (api_->SafeRuntimeInvoke(members_->mUiLabelGetBitmapFont, uiLabel, nullptr, bitmapFont, exc) && !exc && bitmapFont) {
            float scale = 1.0f;
            float lhScale = 1.0f;
            if (PatchNguiFontIfNeeded(bitmapFont, &scale, &lhScale)) {
                ScopedNguiPatcherGuard guard;
                CalibrateUiLabelOnce(uiLabel, scale, lhScale);
            }
            return;
        }
    }

    if (members_->mUiLabelGetTrueTypeFont && members_->mUiLabelSetTrueTypeFont) {
        void* ttFont = nullptr;
        void* exc = nullptr;
        if (api_->SafeRuntimeInvoke(members_->mUiLabelGetTrueTypeFont, uiLabel, nullptr, ttFont, exc) && !exc && ttFont) {
            if (!IsOurFont(ttFont)) {
                float scale = 1.0f;
                float lhScale = 1.0f;
                if (void* rep = ResolveReplacementForTrueTypeFont(ttFont, &scale, &lhScale)) {
                    ScopedNguiPatcherGuard guard;
                    void* args[1] = {rep};
                    void* sr = nullptr;
                    void* se = nullptr;
                    if (api_->SafeRuntimeInvoke(members_->mUiLabelSetTrueTypeFont, uiLabel, args, sr, se) && !se) {
                        CalibrateUiLabelOnce(uiLabel, scale, lhScale);
                    }
                }
            }
        }
    }
}

} // namespace afu::mono
