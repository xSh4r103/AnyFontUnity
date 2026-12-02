#include "mono_textcore_patcher.h"
#include "mono_font_factory.h"
#include "afu_utf8.h"

#include <cmath>
#include <cstdio>
#include <cstring>

namespace afu::mono {

namespace {

thread_local bool t_inTextCorePatcher = false;

struct ScopedTextCoreGuard {
    bool entered = false;
    ScopedTextCoreGuard() {
        if (!t_inTextCorePatcher) {
            t_inTextCorePatcher = true;
            entered = true;
        }
    }
    ~ScopedTextCoreGuard() {
        if (entered) {
            t_inTextCorePatcher = false;
        }
    }
};

std::wstring MakeRuleCacheKey(const std::wstring& pathW, float scale, float lhScale) {
    wchar_t suffix[64]{};
    std::swprintf(suffix, 64, L"|%.4f|%.4f", scale, lhScale);
    return pathW + suffix;
}

} // namespace

bool MonoTextCorePatcher::IsInPatcherCallback() {
    return t_inTextCorePatcher;
}

void MonoTextCorePatcher::Initialize(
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
    enabled_ = (api_ != nullptr && members_ != nullptr && config_ != nullptr &&
                members_->klassTextCoreFontAsset != nullptr &&
                afu::EqualsIgnoreCaseAscii(config_->mode, "patch") &&
                config_->global_options.enable_textcore);

    std::lock_guard<std::mutex> lock(mutex_);
    ourCreatedFonts_.clear();
    skippedOrigFonts_.clear();
    processedOrigFonts_.clear();
    origToReplacement_.clear();
    cacheByRuleKey_.clear();
}

bool MonoTextCorePatcher::IsOurFont(void* fontAsset) {
    if (!fontAsset) return false;
    std::lock_guard<std::mutex> lock(mutex_);
    return ourCreatedFonts_.find(fontAsset) != ourCreatedFonts_.end();
}

std::string MonoTextCorePatcher::ReadObjectName(void* obj) const {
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

std::string MonoTextCorePatcher::ReadSourceFontFileName(void* fontAsset) const {
    if (!api_ || !fontAsset || !api_->object_get_class) {
        return {};
    }
    void* assetClass = api_->object_get_class(fontAsset);
    void* srcFont = nullptr;
    if (assetClass) {
        if (void* mGetSrc = api_->FindMethod(assetClass, "get_sourceFontFile", 0)) {
            void* exc = nullptr;
            if (!api_->SafeRuntimeInvoke(mGetSrc, fontAsset, nullptr, srcFont, exc) || exc) {
                srcFont = nullptr;
            }
        }
    }
    if (!srcFont) {
        srcFont = api_->ReadObjectFieldPtr(fontAsset, "m_SourceFontFile");
    }
    return srcFont ? ReadObjectName(srcFont) : std::string{};
}

std::string MonoTextCorePatcher::ReadFaceInfoFamilyName(void* fontAsset) const {
    if (!api_ || !fontAsset || !api_->object_get_class || !api_->object_unbox) {
        return {};
    }
    void* assetClass = api_->object_get_class(fontAsset);
    if (!assetClass) {
        return {};
    }
    void* mGetFace = api_->FindMethod(assetClass, "get_faceInfo", 0);
    if (!mGetFace) {
        return {};
    }
    void* boxedFace = nullptr;
    void* exc = nullptr;
    if (!api_->SafeRuntimeInvoke(mGetFace, fontAsset, nullptr, boxedFace, exc) || exc || !boxedFace) {
        return {};
    }
    void* faceClass = api_->object_get_class(boxedFace);
    void* unboxed = api_->object_unbox(boxedFace);
    if (!faceClass || !unboxed) {
        return {};
    }
    void* mFam = api_->FindMethod(faceClass, "get_familyName", 0);
    if (!mFam) {
        return {};
    }
    void* r = nullptr;
    void* e = nullptr;
    if (!api_->SafeRuntimeInvoke(mFam, unboxed, nullptr, r, e) || e || !r) {
        return {};
    }
    return api_->ReadMonoStringUtf8(r);
}

bool MonoTextCorePatcher::ResolveRuleForFontAsset(
    void* fontAsset,
    const std::string& origName,
    ResolvedTextCoreRule& outRule,
    std::string& outDisplayName) const {
    std::string sourceName = ReadSourceFontFileName(fontAsset);
    std::string familyName = ReadFaceInfoFamilyName(fontAsset);

    if (!origName.empty()) {
        outDisplayName = origName;
    } else if (!sourceName.empty()) {
        outDisplayName = sourceName;
    } else if (!familyName.empty()) {
        outDisplayName = familyName;
    } else {
        outDisplayName = "<unnamed TextCore>";
    }

    if (!config_) {
        return false;
    }

    const std::string* candidates[3] = {&origName, &sourceName, &familyName};
    for (const std::string* cand : candidates) {
        if (cand->empty()) {
            continue;
        }
        if (const afu::FontMappingEntry* mapping = afu::FindFontMapping(*config_, *cand)) {
            if (!mapping->font_file.empty()) {
                outRule.fontFile = mapping->font_file;
                outRule.scale = (mapping->scale > 0.0f) ? mapping->scale : 1.0f;
                outRule.lineHeightScale = (mapping->line_height_scale > 0.0f) ? mapping->line_height_scale : 1.0f;
                outRule.reverseFallback = mapping->reverse_fallback;
                outRule.sourceLabel = "mapping(" + mapping->original_name + ")";
                return true;
            }
        }
    }

    if (config_->default_font.enabled && !config_->default_font.font_file.empty()) {
        outRule.fontFile = config_->default_font.font_file;
        outRule.scale = (config_->default_font.scale > 0.0f) ? config_->default_font.scale : 1.0f;
        outRule.lineHeightScale = (config_->default_font.line_height_scale > 0.0f) ? config_->default_font.line_height_scale : 1.0f;
        outRule.reverseFallback = config_->global_options.reverse_fallback;
        outRule.sourceLabel = "default_font";
        return true;
    }

    return false;
}

bool MonoTextCorePatcher::ResolveRuleForFontName(const std::string& origName, ResolvedTextCoreRule& outRule) const {
    if (!config_) return false;

    if (const afu::FontMappingEntry* mapping = afu::FindFontMapping(*config_, origName)) {
        if (!mapping->font_file.empty()) {
            outRule.fontFile = mapping->font_file;
            outRule.scale = (mapping->scale > 0.0f) ? mapping->scale : 1.0f;
            outRule.lineHeightScale = (mapping->line_height_scale > 0.0f) ? mapping->line_height_scale : 1.0f;
            outRule.reverseFallback = mapping->reverse_fallback;
            outRule.sourceLabel = "mapping(" + mapping->original_name + ")";
            return true;
        }
    }

    if (config_->default_font.enabled && !config_->default_font.font_file.empty()) {
        outRule.fontFile = config_->default_font.font_file;
        outRule.scale = (config_->default_font.scale > 0.0f) ? config_->default_font.scale : 1.0f;
        outRule.lineHeightScale = (config_->default_font.line_height_scale > 0.0f) ? config_->default_font.line_height_scale : 1.0f;
        outRule.reverseFallback = config_->global_options.reverse_fallback;
        outRule.sourceLabel = "default_font";
        return true;
    }

    return false;
}

void MonoTextCorePatcher::ApplyScaleToTextCoreFontAsset(void* fontAsset, float scale, float lineHeightScale) const {
    if (!api_ || !fontAsset || !api_->object_get_class || !api_->object_unbox) {
        return;
    }
    if (std::fabs(scale - 1.0f) <= 0.001f && std::fabs(lineHeightScale - 1.0f) <= 0.001f) {
        return;
    }

    void* assetClass = api_->object_get_class(fontAsset);
    if (!assetClass) return;

    void* mGetFace = api_->FindMethod(assetClass, "get_faceInfo", 0);
    void* mSetFace = api_->FindMethod(assetClass, "set_faceInfo", 1);
    if (!mGetFace || !mSetFace) return;

    void* boxedFace = nullptr;
    void* exc = nullptr;
    if (!api_->SafeRuntimeInvoke(mGetFace, fontAsset, nullptr, boxedFace, exc) || exc || !boxedFace) {
        return;
    }

    void* faceClass = api_->object_get_class(boxedFace);
    void* unboxed = api_->object_unbox(boxedFace);
    if (!faceClass || !unboxed) return;

    bool modified = false;

    if (std::fabs(scale - 1.0f) > 0.001f) {
        void* mGetScale = api_->FindMethod(faceClass, "get_scale", 0);
        void* mSetScale = api_->FindMethod(faceClass, "set_scale", 1);
        if (mGetScale && mSetScale) {
            float curScale = 1.0f;
            void* r = nullptr;
            void* e = nullptr;
            if (api_->SafeRuntimeInvoke(mGetScale, unboxed, nullptr, r, e) && !e && r) {
                api_->ReadBoxedNumberAsFloat(r, curScale);
            }
            if (curScale <= 0.0f) curScale = 1.0f;
            float newScale = curScale * scale;
            const char* pType = api_->GetParamClassName(mSetScale, 0);
            if (pType && std::strcmp(pType, "Int32") == 0) {
                int32_t intVal = static_cast<int32_t>(std::lround(newScale));
                void* args[1] = {&intVal};
                api_->SafeRuntimeInvoke(mSetScale, unboxed, args, r, e);
            } else {
                void* args[1] = {&newScale};
                api_->SafeRuntimeInvoke(mSetScale, unboxed, args, r, e);
            }
            if (!e) modified = true;
        }
    }

    if (std::fabs(lineHeightScale - 1.0f) > 0.001f) {
        void* mGetLh = api_->FindMethod(faceClass, "get_lineHeight", 0);
        void* mSetLh = api_->FindMethod(faceClass, "set_lineHeight", 1);
        if (mGetLh && mSetLh) {
            float curLh = 0.0f;
            void* r = nullptr;
            void* e = nullptr;
            if (api_->SafeRuntimeInvoke(mGetLh, unboxed, nullptr, r, e) && !e && r &&
                api_->ReadBoxedNumberAsFloat(r, curLh) && curLh > 0.0f) {
                float newLh = curLh * lineHeightScale;
                const char* pType = api_->GetParamClassName(mSetLh, 0);
                if (pType && std::strcmp(pType, "Int32") == 0) {
                    int32_t intVal = static_cast<int32_t>(std::lround(newLh));
                    void* args[1] = {&intVal};
                    api_->SafeRuntimeInvoke(mSetLh, unboxed, args, r, e);
                } else {
                    void* args[1] = {&newLh};
                    api_->SafeRuntimeInvoke(mSetLh, unboxed, args, r, e);
                }
                if (!e) modified = true;
            }
        }
    }

    if (modified) {
        void* setArgs[1] = {unboxed};
        void* r = nullptr;
        void* e = nullptr;
        api_->SafeRuntimeInvoke(mSetFace, fontAsset, setArgs, r, e);
    }
}

void* MonoTextCorePatcher::EnsureFallbackList(void* fontAsset) const {
    if (!api_ || !fontAsset || !api_->object_get_class) {
        return nullptr;
    }

    void* assetClass = api_->object_get_class(fontAsset);
    if (!assetClass) return nullptr;

    void* mGetFb = api_->FindMethod(assetClass, "get_fallbackFontAssetTable", 0);
    void* mSetFb = api_->FindMethod(assetClass, "set_fallbackFontAssetTable", 1);
    if (!mGetFb) return nullptr;

    void* fbList = nullptr;
    void* exc = nullptr;
    if (!api_->SafeRuntimeInvoke(mGetFb, fontAsset, nullptr, fbList, exc) || exc) {
        fbList = nullptr;
    }

    if (!fbList) {
        void* listClass = api_->GetMethodReturnClass(mGetFb);
        void* domain = api_->GetRootDomain();
        if (listClass && domain) {
            void* newList = api_->SafeObjectNew(domain, listClass, true);
            if (newList) {
                api_->PinObject(newList);
                if (mSetFb) {
                    void* args[1] = {newList};
                    void* r = nullptr;
                    void* e = nullptr;
                    if (api_->SafeRuntimeInvoke(mSetFb, fontAsset, args, r, e) && !e) {
                        fbList = newList;
                    }
                }
                if (!fbList) {
                    if (api_->WriteObjectFieldPtr(fontAsset, "m_FallbackFontAssetTable", newList)) {
                        fbList = newList;
                    }
                }
            }
        }
    }

    return fbList;
}

bool MonoTextCorePatcher::AttachFallbackEntry(void* targetAsset, void* entryAsset, bool insertFirst) const {
    if (!api_ || !targetAsset || !entryAsset || targetAsset == entryAsset || !api_->object_get_class) {
        return false;
    }

    void* fbList = EnsureFallbackList(targetAsset);
    if (!fbList) {
        return false;
    }

    void* listClass = api_->object_get_class(fbList);
    if (!listClass) return false;

    if (void* mContains = api_->FindMethod(listClass, "Contains", 1)) {
        void* checkArgs[1] = {entryAsset};
        void* res = nullptr;
        void* e = nullptr;
        bool already = false;
        if (api_->SafeRuntimeInvoke(mContains, fbList, checkArgs, res, e) && !e && res &&
            api_->ReadBoxedBool(res, already) && already) {
            return true;
        }
    }

    if (insertFirst) {
        if (void* mInsert = api_->FindMethod(listClass, "Insert", 2)) {
            int32_t idx = 0;
            void* args[2] = {&idx, entryAsset};
            void* res = nullptr;
            void* e = nullptr;
            if (api_->SafeRuntimeInvoke(mInsert, fbList, args, res, e) && !e) {
                return true;
            }
        }
    }

    if (void* mAdd = api_->FindMethod(listClass, "Add", 1)) {
        void* args[1] = {entryAsset};
        void* res = nullptr;
        void* e = nullptr;
        if (api_->SafeRuntimeInvoke(mAdd, fbList, args, res, e) && !e) {
            return true;
        }
    }

    return false;
}

void MonoTextCorePatcher::RemoveFallbackEntry(void* targetAsset, void* entryAsset) const {
    if (!api_ || !targetAsset || !entryAsset || !api_->object_get_class) {
        return;
    }

    void* assetClass = api_->object_get_class(targetAsset);
    if (!assetClass) return;

    void* mGetFb = api_->FindMethod(assetClass, "get_fallbackFontAssetTable", 0);
    if (!mGetFb) return;

    void* fbList = nullptr;
    void* exc = nullptr;
    if (!api_->SafeRuntimeInvoke(mGetFb, targetAsset, nullptr, fbList, exc) || exc || !fbList) {
        return;
    }

    void* listClass = api_->object_get_class(fbList);
    if (!listClass) return;

    if (void* mRemove = api_->FindMethod(listClass, "Remove", 1)) {
        void* args[1] = {entryAsset};
        void* res = nullptr;
        void* e = nullptr;
        api_->SafeRuntimeInvoke(mRemove, fbList, args, res, e);
    }
}

void* FindMonoArrayMethodTc(const MonoApi* api, void* arrClass, const char* methodName, const char* p0Name, const char* p1Name) {
    if (!api || !arrClass || !methodName || !api->class_get_methods || !api->method_get_name) {
        return nullptr;
    }
    int wantCount = p1Name ? 2 : 1;
    void* cur = arrClass;
    while (cur) {
        void* iter = nullptr;
        while (void* m = api->class_get_methods(cur, &iter)) {
            const char* name = api->method_get_name(m);
            if (!name || std::strcmp(name, methodName) != 0) {
                continue;
            }
            if (api->GetMethodParamCount(m) != wantCount) {
                continue;
            }
            const char* c0 = api->GetParamClassName(m, 0);
            if (!c0 || std::strcmp(c0, p0Name) != 0) {
                continue;
            }
            if (p1Name) {
                const char* c1 = api->GetParamClassName(m, 1);
                if (!c1 || std::strcmp(c1, p1Name) != 0) {
                    continue;
                }
            }
            return m;
        }
        cur = api->class_get_parent ? api->class_get_parent(cur) : nullptr;
    }
    return nullptr;
}

void MonoTextCorePatcher::SyncFontWeightTable(void* replacement, void* origFontAsset, const std::string& origName) {
    static thread_local int t_tcWeightSyncDepth = 0;
    struct DepthGuard {
        int& depth;
        explicit DepthGuard(int& d) : depth(d) { ++depth; }
        ~DepthGuard() { --depth; }
    };

    if (!api_ || !replacement || !origFontAsset || !api_->object_get_class || t_tcWeightSyncDepth >= 2) {
        return;
    }
    DepthGuard depthGuard(t_tcWeightSyncDepth);

    auto readWeightTable = [this](void* asset) -> void* {
        if (!asset) return nullptr;
        void* cls = api_->object_get_class(asset);
        if (cls) {
            if (void* mGet = api_->FindMethod(cls, "get_fontWeightTable", 0)) {
                void* res = nullptr;
                void* exc = nullptr;
                if (api_->SafeRuntimeInvoke(mGet, asset, nullptr, res, exc) && !exc && res) {
                    return res;
                }
            }
        }
        if (void* tbl = api_->ReadObjectFieldPtr(asset, "m_FontWeightTable")) {
            return tbl;
        }
        return api_->ReadObjectFieldPtr(asset, "fontWeightTable");
    };

    void* repTable = readWeightTable(replacement);
    if (!repTable) {
        return;
    }

    void* arrClass = api_->object_get_class(repTable);
    if (!arrClass) {
        return;
    }
    void* mGetLen = api_->FindMethod(arrClass, "get_Length", 0);
    void* mGetVal = FindMonoArrayMethodTc(api_, arrClass, "GetValue", "Int32", nullptr);
    void* mSetVal = FindMonoArrayMethodTc(api_, arrClass, "SetValue", "Object", "Int32");
    if (!mGetLen || !mGetVal || !mSetVal) {
        return;
    }

    auto readArrayLen = [this, mGetLen](void* arrObj) -> int32_t {
        void* res = nullptr;
        void* exc = nullptr;
        int32_t len = 0;
        if (arrObj && api_->SafeRuntimeInvoke(mGetLen, arrObj, nullptr, res, exc) && !exc && res &&
            api_->ReadBoxedInt32(res, len)) {
            return len;
        }
        return 0;
    };

    int32_t repLen = readArrayLen(repTable);
    if (repLen <= 1) {
        return;
    }

    std::vector<void*> srcTables;
    if (void* origTbl = readWeightTable(origFontAsset)) {
        srcTables.push_back(origTbl);
    }

    void* origClass = api_->object_get_class(origFontAsset);
    void* origFbList = nullptr;
    if (origClass) {
        if (void* mGetFb = api_->FindMethod(origClass, "get_fallbackFontAssetTable", 0)) {
            void* exc = nullptr;
            if (!api_->SafeRuntimeInvoke(mGetFb, origFontAsset, nullptr, origFbList, exc) || exc) {
                origFbList = nullptr;
            }
        }
    }
    if (!origFbList) {
        origFbList = api_->ReadObjectFieldPtr(origFontAsset, "m_FallbackFontAssetTable");
    }
    if (origFbList) {
        void* listCls = api_->object_get_class(origFbList);
        void* mCount = listCls ? api_->FindMethod(listCls, "get_Count", 0) : nullptr;
        void* mItem = listCls ? api_->FindMethod(listCls, "get_Item", 1) : nullptr;
        if (mCount && mItem) {
            void* cRes = nullptr;
            void* cExc = nullptr;
            int32_t cnt = 0;
            if (api_->SafeRuntimeInvoke(mCount, origFbList, nullptr, cRes, cExc) && !cExc && cRes &&
                api_->ReadBoxedInt32(cRes, cnt)) {
                int32_t cap = (cnt > 16) ? 16 : cnt;
                for (int32_t k = 0; k < cap; ++k) {
                    int32_t idx = k;
                    void* args[1] = {&idx};
                    void* fbAsset = nullptr;
                    void* iExc = nullptr;
                    if (api_->SafeRuntimeInvoke(mItem, origFbList, args, fbAsset, iExc) && !iExc && fbAsset &&
                        fbAsset != origFontAsset && !IsOurFont(fbAsset)) {
                        if (void* fbTbl = readWeightTable(fbAsset)) {
                            srcTables.push_back(fbTbl);
                        }
                    }
                }
            }
        }
    }

    if (srcTables.empty()) {
        return;
    }

    auto resolveTargetForOrigWeight = [this, replacement, origFontAsset](void* origWeightFont) -> void* {
        if (!origWeightFont) {
            return nullptr;
        }
        void* target = replacement;
        if (origWeightFont != origFontAsset && !IsOurFont(origWeightFont)) {
            if (void* mapped = ResolveReplacementForUitkFontAsset(origWeightFont)) {
                target = mapped;
            }
        }
        return target;
    };

    int redirectedCount = 0;
    for (int32_t i = 1; i < repLen; ++i) {
        if (i == 4) {
            continue;
        }

        void* origReg = nullptr;
        void* origItal = nullptr;
        for (void* tbl : srcTables) {
            int32_t srcLen = readArrayLen(tbl);
            if (i >= srcLen) {
                continue;
            }
            int32_t idx = i;
            void* getArgs[1] = {&idx};
            void* boxedPair = nullptr;
            void* exc = nullptr;
            if (!api_->SafeRuntimeInvoke(mGetVal, tbl, getArgs, boxedPair, exc) || exc || !boxedPair) {
                continue;
            }
            if (!origReg) {
                origReg = api_->ReadObjectFieldPtr(boxedPair, "regularTypeface");
            }
            if (!origItal) {
                origItal = api_->ReadObjectFieldPtr(boxedPair, "italicTypeface");
            }
            if (origReg && origItal) {
                break;
            }
        }

        if (!origReg && !origItal) {
            continue;
        }

        int32_t idx = i;
        void* getArgs[1] = {&idx};
        void* repPair = nullptr;
        void* exc = nullptr;
        if (!api_->SafeRuntimeInvoke(mGetVal, repTable, getArgs, repPair, exc) || exc || !repPair) {
            continue;
        }

        bool updated = false;
        if (origReg) {
            void* targetReg = resolveTargetForOrigWeight(origReg);
            void* curRepReg = api_->ReadObjectFieldPtr(repPair, "regularTypeface");
            if (targetReg && curRepReg != targetReg) {
                if (api_->WriteObjectFieldPtr(repPair, "regularTypeface", targetReg)) {
                    updated = true;
                }
            }
        }
        if (origItal) {
            void* targetItal = resolveTargetForOrigWeight(origItal);
            void* curRepItal = api_->ReadObjectFieldPtr(repPair, "italicTypeface");
            if (targetItal && curRepItal != targetItal) {
                if (api_->WriteObjectFieldPtr(repPair, "italicTypeface", targetItal)) {
                    updated = true;
                }
            }
        }

        if (updated) {
            void* setArgs[2] = {repPair, &idx};
            void* setRes = nullptr;
            void* setExc = nullptr;
            if (api_->SafeRuntimeInvoke(mSetVal, repTable, setArgs, setRes, setExc) && !setExc) {
                ++redirectedCount;
            }
        }
    }

    if (redirectedCount > 0 && logger_) {
        logger_->Info(
            "TEXTCORE_PATCHER",
            "[WEIGHT SYNC] Redirected " + std::to_string(redirectedCount) +
                " fontWeightTable slot(s) on replacement for \"" + origName + "\".");
    }
}

void* MonoTextCorePatcher::ResolveReplacementForUitkFontAsset(void* origFontAsset) {
    if (!enabled_ || !origFontAsset || t_inTextCorePatcher) {
        return nullptr;
    }

    {
        std::lock_guard<std::mutex> lock(mutex_);
        if (ourCreatedFonts_.find(origFontAsset) != ourCreatedFonts_.end()) {
            return nullptr;
        }
        if (skippedOrigFonts_.find(origFontAsset) != skippedOrigFonts_.end()) {
            return nullptr;
        }
        auto it = origToReplacement_.find(origFontAsset);
        if (it != origToReplacement_.end()) {
            return it->second;
        }
    }

    if (!api_->IsInstanceOf(origFontAsset, members_->klassTextCoreFontAsset)) {
        return nullptr;
    }
    if (members_->klassTmpFontAsset && api_->IsInstanceOf(origFontAsset, members_->klassTmpFontAsset)) {
        return nullptr;
    }

    std::string origName = ReadObjectName(origFontAsset);
    if (origName.rfind("[AFU] ", 0) == 0) {
        std::lock_guard<std::mutex> lock(mutex_);
        skippedOrigFonts_.insert(origFontAsset);
        return nullptr;
    }

    ResolvedTextCoreRule rule;
    std::string displayName;
    if (!ResolveRuleForFontAsset(origFontAsset, origName, rule, displayName)) {
        std::lock_guard<std::mutex> lock(mutex_);
        skippedOrigFonts_.insert(origFontAsset);
        if (logger_) {
            logger_->Debug("TEXTCORE_PATCHER", "No mapping or default_font for UITK TextCore font \"" + displayName + "\".");
        }
        return nullptr;
    }

    std::wstring resolvedPathW = afu::ResolvePathRelativeToBase(gameDirW_, rule.fontFile);
    std::wstring ruleKey = MakeRuleCacheKey(resolvedPathW, rule.scale, rule.lineHeightScale);

    void* replacement = nullptr;
    {
        std::lock_guard<std::mutex> lock(mutex_);
        auto it = cacheByRuleKey_.find(ruleKey);
        if (it != cacheByRuleKey_.end()) {
            replacement = it->second;
        }
    }

    {
        ScopedTextCoreGuard guard;
        if (!replacement) {
            replacement = CreateDynamicTextCoreFontAsset(*api_, *members_, resolvedPathW, config_->global_options, *logger_);
            if (!replacement) {
                std::lock_guard<std::mutex> lock(mutex_);
                skippedOrigFonts_.insert(origFontAsset);
                return nullptr;
            }
            ApplyScaleToTextCoreFontAsset(replacement, rule.scale, rule.lineHeightScale);

            std::lock_guard<std::mutex> lock(mutex_);
            ourCreatedFonts_.insert(replacement);
            cacheByRuleKey_[ruleKey] = replacement;
        }

        if (rule.reverseFallback) {
            // Prevent any A -> B -> A cycle if Branch B previously added replacement into origFontAsset's fallback table
            RemoveFallbackEntry(origFontAsset, replacement);
            AttachFallbackEntry(replacement, origFontAsset, false);
        }
    }

    {
        std::lock_guard<std::mutex> lock(mutex_);
        origToReplacement_[origFontAsset] = replacement;
        processedOrigFonts_.insert(origFontAsset);
    }

    SyncFontWeightTable(replacement, origFontAsset, displayName);

    if (logger_) {
        char buf[64]{};
        std::snprintf(buf, sizeof(buf), "%.2f", rule.scale);
        logger_->Info(
            "TEXTCORE_PATCHER",
            "[UITK SWAP] \"" + displayName + "\" -> \"" + rule.fontFile + "\" (" + rule.sourceLabel +
            ", scale=" + buf + ", reverseFallback=" + (rule.reverseFallback ? "true" : "false") + ")");
    }
    return replacement;
}

void MonoTextCorePatcher::OnTextCoreFontAssetLoaded(void* origFontAsset) {
    if (!enabled_ || !origFontAsset || t_inTextCorePatcher || IsOurFont(origFontAsset)) {
        return;
    }

    if (!api_->IsInstanceOf(origFontAsset, members_->klassTextCoreFontAsset)) {
        return;
    }
    if (members_->klassTmpFontAsset && api_->IsInstanceOf(origFontAsset, members_->klassTmpFontAsset)) {
        return;
    }

    {
        std::lock_guard<std::mutex> lock(mutex_);
        if (origToReplacement_.find(origFontAsset) != origToReplacement_.end()) {
            return;
        }
        if (!processedOrigFonts_.insert(origFontAsset).second) {
            return;
        }
    }

    std::string origName = ReadObjectName(origFontAsset);
    if (origName.rfind("[AFU] ", 0) == 0) {
        return;
    }

    ResolvedTextCoreRule rule;
    std::string displayName;
    if (!ResolveRuleForFontAsset(origFontAsset, origName, rule, displayName)) {
        if (logger_) {
            logger_->Debug("TEXTCORE_PATCHER", "No mapping or default_font for TextCore font \"" + displayName + "\".");
        }
        return;
    }

    std::wstring resolvedPathW = afu::ResolvePathRelativeToBase(gameDirW_, rule.fontFile);
    std::wstring ruleKey = MakeRuleCacheKey(resolvedPathW, rule.scale, rule.lineHeightScale);

    void* replacement = nullptr;
    {
        std::lock_guard<std::mutex> lock(mutex_);
        auto it = cacheByRuleKey_.find(ruleKey);
        if (it != cacheByRuleKey_.end()) {
            replacement = it->second;
        }
    }

    bool attached = false;
    {
        ScopedTextCoreGuard guard;
        if (!replacement) {
            replacement = CreateDynamicTextCoreFontAsset(*api_, *members_, resolvedPathW, config_->global_options, *logger_);
            if (!replacement) {
                return;
            }
            ApplyScaleToTextCoreFontAsset(replacement, rule.scale, rule.lineHeightScale);

            std::lock_guard<std::mutex> lock(mutex_);
            ourCreatedFonts_.insert(replacement);
            cacheByRuleKey_[ruleKey] = replacement;
        }

        attached = AttachFallbackEntry(origFontAsset, replacement, true);
    }

    if (attached) {
        SyncFontWeightTable(replacement, origFontAsset, displayName);
        if (logger_) {
            char buf[64]{};
            std::snprintf(buf, sizeof(buf), "%.2f", rule.scale);
            logger_->Info(
                "TEXTCORE_PATCHER",
                "[TEXTCORE PATCH] Attached dynamic TextCore replacement \"" + displayName + "\" -> \"" +
                rule.fontFile + "\" (" + rule.sourceLabel + ", scale=" + buf + ")");
        }
    }
}

} // namespace afu::mono
