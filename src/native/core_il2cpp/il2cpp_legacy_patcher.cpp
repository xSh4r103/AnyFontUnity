#include "il2cpp_legacy_patcher.h"
#include "il2cpp_font_factory.h"
#include "afu_utf8.h"

#include <algorithm>
#include <cmath>
#include <cstdio>

namespace afu::il2cpp {

namespace {

thread_local bool t_inLegacyPatcher = false;

struct ScopedLegacyPatcherGuard {
    bool entered = false;
    ScopedLegacyPatcherGuard() {
        if (!t_inLegacyPatcher) {
            t_inLegacyPatcher = true;
            entered = true;
        }
    }
    ~ScopedLegacyPatcherGuard() {
        if (entered) {
            t_inLegacyPatcher = false;
        }
    }
};

} // namespace

bool Il2CppLegacyPatcher::IsInPatcherCallback() {
    return t_inLegacyPatcher;
}

void Il2CppLegacyPatcher::Initialize(
    const Il2CppApi* api,
    const ResolvedUnityMembers* members,
    afu::Logger* logger,
    const afu::RuntimeConfig* config,
    std::wstring gameDirW) {
    api_ = api;
    members_ = members;
    logger_ = logger;
    config_ = config;
    gameDirW_ = std::move(gameDirW);
    enabled_ = (api_ != nullptr && members_ != nullptr && config_ != nullptr &&
                members_->klassFont != nullptr &&
                afu::EqualsIgnoreCaseAscii(config_->mode, "patch") &&
                config_->global_options.enable_legacy_ui);

    std::lock_guard<std::mutex> lock(mutex_);
    ourCreatedFonts_.clear();
    skippedOrigFonts_.clear();
    pathToUnityFont_.clear();
    origToReplacement_.clear();
    origToRule_.clear();
    calibratedComponents_.clear();
    renderInterceptLogCount_.store(0);
}

bool Il2CppLegacyPatcher::IsOurFont(void* fontObj) {
    if (!fontObj) return false;
    std::lock_guard<std::mutex> lock(mutex_);
    return ourCreatedFonts_.find(fontObj) != ourCreatedFonts_.end();
}

bool Il2CppLegacyPatcher::IsSkippedFont(void* fontObj) {
    if (!fontObj) return false;
    std::lock_guard<std::mutex> lock(mutex_);
    return skippedOrigFonts_.find(fontObj) != skippedOrigFonts_.end();
}

std::string Il2CppLegacyPatcher::ReadObjectName(void* obj) const {
    if (!api_ || !members_ || !obj || !members_->mObjectGetName) {
        return {};
    }
    void* res = nullptr;
    void* exc = nullptr;
    if (!api_->SafeRuntimeInvoke(members_->mObjectGetName, obj, nullptr, res, exc) || exc || !res) {
        return {};
    }
    return api_->ReadIl2CppStringUtf8(res);
}

bool Il2CppLegacyPatcher::ResolveRuleForFontName(const std::string& origName, ResolvedLegacyRule& outRule) const {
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

void* Il2CppLegacyPatcher::GetOrCreateReplacementForOrigFont(void* origFont, ResolvedLegacyRule& outRule) {
    if (!enabled_ || !origFont) {
        return nullptr;
    }

    {
        std::lock_guard<std::mutex> lock(mutex_);
        if (ourCreatedFonts_.find(origFont) != ourCreatedFonts_.end() ||
            skippedOrigFonts_.find(origFont) != skippedOrigFonts_.end()) {
            return nullptr;
        }
        auto it = origToReplacement_.find(origFont);
        if (it != origToReplacement_.end()) {
            auto rIt = origToRule_.find(origFont);
            if (rIt != origToRule_.end()) {
                outRule = rIt->second;
            }
            return it->second;
        }
    }

    std::string origName = ReadObjectName(origFont);
    if (origName.rfind("[AFU] ", 0) == 0) {
        return nullptr;
    }

    if (!ResolveRuleForFontName(origName, outRule)) {
        std::lock_guard<std::mutex> lock(mutex_);
        skippedOrigFonts_.insert(origFont);
        if (logger_) {
            logger_->Debug("LEGACY_PATCHER", "No mapping or default_font for Legacy font \"" + origName + "\"; keeping original.");
        }
        return nullptr;
    }

    std::wstring resolvedPathW = afu::ResolvePathRelativeToBase(gameDirW_, outRule.fontFile);
    void* cachedFont = nullptr;
    {
        std::lock_guard<std::mutex> lock(mutex_);
        auto pathIt = pathToUnityFont_.find(resolvedPathW);
        if (pathIt != pathToUnityFont_.end()) {
            cachedFont = pathIt->second;
        }
    }

    if (!cachedFont) {
        int samplingSize = 32;
        if (members_->mFontGetFontSize) {
            void* szRes = nullptr;
            void* szExc = nullptr;
            if (api_->SafeRuntimeInvoke(members_->mFontGetFontSize, origFont, nullptr, szRes, szExc) && !szExc && szRes) {
                int32_t origSz = 0;
                if (api_->ReadBoxedInt32(szRes, origSz) && origSz > 0) {
                    samplingSize = origSz;
                }
            }
        }
        cachedFont = CreateDynamicUnityFont(*api_, *members_, resolvedPathW, samplingSize, *logger_);
        if (!cachedFont) {
            std::lock_guard<std::mutex> lock(mutex_);
            skippedOrigFonts_.insert(origFont);
            return nullptr;
        }
    }

    {
        std::lock_guard<std::mutex> lock(mutex_);
        ourCreatedFonts_.insert(cachedFont);
        pathToUnityFont_[resolvedPathW] = cachedFont;
        origToReplacement_[origFont] = cachedFont;
        origToRule_[origFont] = outRule;
    }

    if (logger_) {
        char buf[96]{};
        std::snprintf(buf, sizeof(buf), "scale=%.2f, lhScale=%.2f", outRule.scale, outRule.lineHeightScale);
        logger_->Info(
            "LEGACY_PATCHER",
            "[LEGACY SWAP] \"" + origName + "\" -> \"" + outRule.fontFile + "\" (" + outRule.sourceLabel + ", " + buf + ")");
    }
    return cachedFont;
}

void Il2CppLegacyPatcher::CalibrateUiTextOnce(void* uiText, float scale, float lineHeightScale) {
    if (!api_ || !members_ || !uiText) return;
    if (std::fabs(scale - 1.0f) <= 0.001f && std::fabs(lineHeightScale - 1.0f) <= 0.001f) {
        return;
    }

    {
        std::lock_guard<std::mutex> lock(mutex_);
        if (!calibratedComponents_.insert(uiText).second) {
            return;
        }
    }

    if (std::fabs(scale - 1.0f) > 0.001f) {
        if (members_->mUiTextGetFontSize && members_->mUiTextSetFontSize) {
            void* r = nullptr;
            void* e = nullptr;
            int32_t fontSize = 0;
            if (api_->SafeRuntimeInvoke(members_->mUiTextGetFontSize, uiText, nullptr, r, e) &&
                !e && r && api_->ReadBoxedInt32(r, fontSize) && fontSize > 0) {
                int32_t newSize = std::max<int32_t>(1, static_cast<int32_t>(std::lround(static_cast<double>(fontSize) * scale)));
                void* setArgs[1] = {&newSize};
                void* sr = nullptr;
                void* se = nullptr;
                api_->SafeRuntimeInvoke(members_->mUiTextSetFontSize, uiText, setArgs, sr, se);
            }
        }

        if (members_->mUiTextGetResizeBestFit) {
            void* bfRes = nullptr;
            void* bfExc = nullptr;
            bool bestFit = false;
            if (api_->SafeRuntimeInvoke(members_->mUiTextGetResizeBestFit, uiText, nullptr, bfRes, bfExc) &&
                !bfExc && bfRes && api_->ReadBoxedBool(bfRes, bestFit) && bestFit) {
                int32_t newMax = 0;
                if (members_->mUiTextGetResizeMaxSize && members_->mUiTextSetResizeMaxSize) {
                    void* r = nullptr;
                    void* e = nullptr;
                    int32_t maxSz = 0;
                    if (api_->SafeRuntimeInvoke(members_->mUiTextGetResizeMaxSize, uiText, nullptr, r, e) &&
                        !e && r && api_->ReadBoxedInt32(r, maxSz) && maxSz > 0) {
                        newMax = std::max<int32_t>(1, static_cast<int32_t>(std::lround(static_cast<double>(maxSz) * scale)));
                        void* args[1] = {&newMax};
                        void* sr = nullptr;
                        void* se = nullptr;
                        api_->SafeRuntimeInvoke(members_->mUiTextSetResizeMaxSize, uiText, args, sr, se);
                    }
                }
                if (members_->mUiTextGetResizeMinSize && members_->mUiTextSetResizeMinSize) {
                    void* r = nullptr;
                    void* e = nullptr;
                    int32_t minSz = 0;
                    if (api_->SafeRuntimeInvoke(members_->mUiTextGetResizeMinSize, uiText, nullptr, r, e) &&
                        !e && r && api_->ReadBoxedInt32(r, minSz) && minSz > 0) {
                        int32_t newMin = std::max<int32_t>(1, static_cast<int32_t>(std::lround(static_cast<double>(minSz) * scale)));
                        if (newMax > 0 && newMin > newMax) {
                            newMin = newMax;
                        }
                        void* args[1] = {&newMin};
                        void* sr = nullptr;
                        void* se = nullptr;
                        api_->SafeRuntimeInvoke(members_->mUiTextSetResizeMinSize, uiText, args, sr, se);
                    }
                }
            }
        }
    }

    if (std::fabs(lineHeightScale - 1.0f) > 0.001f &&
        members_->mUiTextGetLineSpacing && members_->mUiTextSetLineSpacing) {
        void* r = nullptr;
        void* e = nullptr;
        float ls = 0.0f;
        if (api_->SafeRuntimeInvoke(members_->mUiTextGetLineSpacing, uiText, nullptr, r, e) &&
            !e && r && api_->ReadBoxedNumberAsFloat(r, ls) && ls > 0.0f) {
            float newLs = ls * lineHeightScale;
            void* args[1] = {&newLs};
            void* sr = nullptr;
            void* se = nullptr;
            api_->SafeRuntimeInvoke(members_->mUiTextSetLineSpacing, uiText, args, sr, se);
        }
    }
}

void Il2CppLegacyPatcher::CalibrateTextMeshOnce(void* textMesh, float scale, float lineHeightScale) {
    if (!api_ || !members_ || !textMesh) return;
    if (std::fabs(scale - 1.0f) <= 0.001f && std::fabs(lineHeightScale - 1.0f) <= 0.001f) {
        return;
    }

    {
        std::lock_guard<std::mutex> lock(mutex_);
        if (!calibratedComponents_.insert(textMesh).second) {
            return;
        }
    }

    if (std::fabs(scale - 1.0f) > 0.001f) {
        bool scaledFontSize = false;
        if (members_->mTextMeshGetFontSize && members_->mTextMeshSetFontSize) {
            void* r = nullptr;
            void* e = nullptr;
            int32_t fontSize = 0;
            if (api_->SafeRuntimeInvoke(members_->mTextMeshGetFontSize, textMesh, nullptr, r, e) &&
                !e && r && api_->ReadBoxedInt32(r, fontSize) && fontSize > 0) {
                int32_t newSize = std::max<int32_t>(1, static_cast<int32_t>(std::lround(static_cast<double>(fontSize) * scale)));
                void* args[1] = {&newSize};
                void* sr = nullptr;
                void* se = nullptr;
                if (api_->SafeRuntimeInvoke(members_->mTextMeshSetFontSize, textMesh, args, sr, se) && !se) {
                    scaledFontSize = true;
                }
            }
        }

        if (!scaledFontSize && members_->mTextMeshGetCharSize && members_->mTextMeshSetCharSize) {
            void* r = nullptr;
            void* e = nullptr;
            float charSize = 0.0f;
            if (api_->SafeRuntimeInvoke(members_->mTextMeshGetCharSize, textMesh, nullptr, r, e) &&
                !e && r && api_->ReadBoxedNumberAsFloat(r, charSize) && charSize > 0.0f) {
                float newCharSize = charSize * scale;
                void* args[1] = {&newCharSize};
                void* sr = nullptr;
                void* se = nullptr;
                api_->SafeRuntimeInvoke(members_->mTextMeshSetCharSize, textMesh, args, sr, se);
            }
        }
    }

    if (std::fabs(lineHeightScale - 1.0f) > 0.001f &&
        members_->mTextMeshGetLineSpacing && members_->mTextMeshSetLineSpacing) {
        void* r = nullptr;
        void* e = nullptr;
        float ls = 0.0f;
        if (api_->SafeRuntimeInvoke(members_->mTextMeshGetLineSpacing, textMesh, nullptr, r, e) &&
            !e && r && api_->ReadBoxedNumberAsFloat(r, ls) && ls > 0.0f) {
            float newLs = ls * lineHeightScale;
            void* args[1] = {&newLs};
            void* sr = nullptr;
            void* se = nullptr;
            api_->SafeRuntimeInvoke(members_->mTextMeshSetLineSpacing, textMesh, args, sr, se);
        }
    }
}

void Il2CppLegacyPatcher::PatchUiTextComponent(void* uiText) {
    if (!enabled_ || !uiText || !members_->mUiTextGetFont || !members_->mUiTextSetFont || t_inLegacyPatcher) {
        return;
    }
    if (members_->klassUiText && !api_->IsInstanceOf(uiText, members_->klassUiText)) {
        return;
    }

    void* origFont = nullptr;
    void* exc = nullptr;
    if (!api_->SafeRuntimeInvoke(members_->mUiTextGetFont, uiText, nullptr, origFont, exc) || exc || !origFont) {
        return;
    }
    if (IsOurFont(origFont)) {
        return;
    }

    ResolvedLegacyRule rule;
    void* replacement = GetOrCreateReplacementForOrigFont(origFont, rule);
    if (!replacement) {
        return;
    }

    ScopedLegacyPatcherGuard guard;
    void* setArgs[1] = {replacement};
    void* r = nullptr;
    void* setExc = nullptr;
    if (!api_->SafeRuntimeInvoke(members_->mUiTextSetFont, uiText, setArgs, r, setExc) || setExc) {
        if (setExc && logger_) {
            logger_->Warn("LEGACY_PATCHER", "UI.Text.set_font failed: " + api_->FormatException(setExc));
        }
        return;
    }

    CalibrateUiTextOnce(uiText, rule.scale, rule.lineHeightScale);

    if (members_->mUiTextFontTextureChanged) {
        void* fr = nullptr;
        void* fe = nullptr;
        api_->SafeRuntimeInvoke(members_->mUiTextFontTextureChanged, uiText, nullptr, fr, fe);
    }
    if (members_->mUiTextSetAllDirty) {
        void* dr = nullptr;
        void* de = nullptr;
        api_->SafeRuntimeInvoke(members_->mUiTextSetAllDirty, uiText, nullptr, dr, de);
    }
}

void Il2CppLegacyPatcher::EnsureUiTextPatchedBeforeRender(void* uiText) {
    if (!enabled_ || !uiText || !members_->mUiTextGetFont || t_inLegacyPatcher) {
        return;
    }
    if (members_->klassUiText && !api_->IsInstanceOf(uiText, members_->klassUiText)) {
        return;
    }

    void* origFont = nullptr;
    void* exc = nullptr;
    if (!api_->SafeRuntimeInvoke(members_->mUiTextGetFont, uiText, nullptr, origFont, exc) || exc || !origFont) {
        return;
    }
    if (IsOurFont(origFont) || IsSkippedFont(origFont)) {
        return;
    }

    if (logger_ && renderInterceptLogCount_.fetch_add(1) < 12) {
        std::string fName = ReadObjectName(origFont);
        logger_->Info(
            "LEGACY_PATCHER",
            "[LEGACY RENDER INTERCEPT] (UI.Text.OnPopulateMesh) detected unpatched font=\"" + fName + "\" -> patching before mesh generation.");
    }
    PatchUiTextComponent(uiText);
}

void Il2CppLegacyPatcher::EnsureTextMeshPatched(void* textMesh) {
    if (!enabled_ || !textMesh || !members_->mTextMeshGetFont || !members_->mTextMeshSetFont || t_inLegacyPatcher) {
        return;
    }
    if (members_->klassTextMesh && !api_->IsInstanceOf(textMesh, members_->klassTextMesh)) {
        return;
    }

    void* origFont = nullptr;
    void* exc = nullptr;
    if (!api_->SafeRuntimeInvoke(members_->mTextMeshGetFont, textMesh, nullptr, origFont, exc) || exc || !origFont) {
        return;
    }
    if (IsOurFont(origFont) || IsSkippedFont(origFont)) {
        return;
    }

    ResolvedLegacyRule rule;
    void* replacement = GetOrCreateReplacementForOrigFont(origFont, rule);
    if (!replacement) {
        return;
    }

    ScopedLegacyPatcherGuard guard;
    void* setArgs[1] = {replacement};
    void* r = nullptr;
    void* setExc = nullptr;
    if (!api_->SafeRuntimeInvoke(members_->mTextMeshSetFont, textMesh, setArgs, r, setExc) || setExc) {
        return;
    }
    CalibrateTextMeshOnce(textMesh, rule.scale, rule.lineHeightScale);

    if (logger_ && renderInterceptLogCount_.fetch_add(1) < 12) {
        std::string fName = ReadObjectName(origFont);
        logger_->Info(
            "LEGACY_PATCHER",
            "[LEGACY RENDER INTERCEPT] (TextMesh.set_text) swapped unpatched font=\"" + fName + "\".");
    }
}

void* Il2CppLegacyPatcher::ResolveReplacementForUiTextSetFont(void* uiText, void* incomingFont) {
    if (!enabled_ || !incomingFont || t_inLegacyPatcher || IsOurFont(incomingFont)) {
        return nullptr;
    }
    if (uiText && members_->klassUiText && !api_->IsInstanceOf(uiText, members_->klassUiText)) {
        return nullptr;
    }

    ResolvedLegacyRule rule;
    void* replacement = GetOrCreateReplacementForOrigFont(incomingFont, rule);
    if (replacement && uiText) {
        ScopedLegacyPatcherGuard guard;
        CalibrateUiTextOnce(uiText, rule.scale, rule.lineHeightScale);
    }
    return replacement;
}

void* Il2CppLegacyPatcher::ResolveReplacementForTextMeshSetFont(void* textMesh, void* incomingFont) {
    if (!enabled_ || !incomingFont || t_inLegacyPatcher || IsOurFont(incomingFont)) {
        return nullptr;
    }
    if (textMesh && members_->klassTextMesh && !api_->IsInstanceOf(textMesh, members_->klassTextMesh)) {
        return nullptr;
    }

    ResolvedLegacyRule rule;
    void* replacement = GetOrCreateReplacementForOrigFont(incomingFont, rule);
    if (replacement && textMesh) {
        ScopedLegacyPatcherGuard guard;
        CalibrateTextMeshOnce(textMesh, rule.scale, rule.lineHeightScale);
    }
    return replacement;
}

} // namespace afu::il2cpp
