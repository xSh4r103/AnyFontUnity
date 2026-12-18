#include "mono_tmp_patcher.h"
#include "mono_font_factory.h"
#include "afu_utf8.h"

#include <algorithm>
#include <cctype>
#include <cmath>
#include <cstdio>
#include <cstring>

namespace afu::mono {

namespace {

thread_local bool t_inTmpPatcher = false;

struct ScopedPatcherGuard {
    bool entered = false;
    ScopedPatcherGuard() {
        if (!t_inTmpPatcher) {
            t_inTmpPatcher = true;
            entered = true;
        }
    }
    ~ScopedPatcherGuard() {
        if (entered) {
            t_inTmpPatcher = false;
        }
    }
};

uint64_t MakePairKey(void* a, void* b) {
    uint64_t ha = static_cast<uint64_t>(reinterpret_cast<uintptr_t>(a));
    uint64_t hb = static_cast<uint64_t>(reinterpret_cast<uintptr_t>(b));
    return (ha * 11400714819323198485ULL) ^ (hb + 0x9e3779b97f4a7c15ULL + (ha << 6) + (ha >> 2));
}

bool ContainsIgnoreCaseAscii(const std::string& haystack, const char* needle) {
    if (!needle || !*needle || haystack.empty()) {
        return false;
    }
    size_t needleLen = std::strlen(needle);
    if (haystack.size() < needleLen) {
        return false;
    }
    for (size_t i = 0; i <= haystack.size() - needleLen; ++i) {
        bool match = true;
        for (size_t j = 0; j < needleLen; ++j) {
            auto c1 = static_cast<unsigned char>(std::tolower(static_cast<unsigned char>(haystack[i + j])));
            auto c2 = static_cast<unsigned char>(std::tolower(static_cast<unsigned char>(needle[j])));
            if (c1 != c2) {
                match = false;
                break;
            }
        }
        if (match) {
            return true;
        }
    }
    return false;
}

bool IsBitmapShaderName(const std::string& shaderName) {
    return ContainsIgnoreCaseAscii(shaderName, "bitmap");
}

} // namespace

bool MonoTmpPatcher::IsInPatcherCallback() {
    return t_inTmpPatcher;
}

void MonoTmpPatcher::Initialize(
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
                afu::EqualsIgnoreCaseAscii(config_->mode, "patch") &&
                config_->global_options.enable_tmp);

    std::lock_guard<std::mutex> lock(mutex_);
    ourCreatedFonts_.clear();
    ourCreatedMaterials_.clear();
    skippedOrigFonts_.clear();
    prepopulatedFonts_.clear();
    resourceSwappedFonts_.clear();
    origToReplacement_.clear();
    resourceOrigToReplacement_.clear();
    fontCloneMaterialEnabled_.clear();
    clonedPresetMaterials_.clear();
    settingsPatched_.store(false);
    matInterceptLogCount_.store(0);
    renderInterceptLogCount_.store(0);
    bitmapGuardLogCount_.store(0);
    diagComponentLogCount_.store(0);
}

bool MonoTmpPatcher::IsOurFont(void* fontAsset) {
    if (!fontAsset) return false;
    std::lock_guard<std::mutex> lock(mutex_);
    return ourCreatedFonts_.find(fontAsset) != ourCreatedFonts_.end();
}

bool MonoTmpPatcher::IsOurMaterial(void* material) {
    if (!material) return false;
    std::lock_guard<std::mutex> lock(mutex_);
    return ourCreatedMaterials_.find(material) != ourCreatedMaterials_.end();
}

bool MonoTmpPatcher::IsSkippedFont(void* fontAsset) {
    if (!fontAsset) return false;
    std::lock_guard<std::mutex> lock(mutex_);
    return skippedOrigFonts_.find(fontAsset) != skippedOrigFonts_.end();
}

std::string MonoTmpPatcher::ReadObjectName(void* obj) const {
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

std::string MonoTmpPatcher::ReadMaterialShaderName(void* materialObj) const {
    if (!api_ || !members_ || !materialObj || !members_->mMaterialGetShader) {
        return {};
    }
    void* shaderObj = nullptr;
    void* exc = nullptr;
    if (!api_->SafeRuntimeInvoke(members_->mMaterialGetShader, materialObj, nullptr, shaderObj, exc) || exc || !shaderObj) {
        return {};
    }
    return ReadObjectName(shaderObj);
}

void* MonoTmpPatcher::ReadFontBaseMaterial(void* fontAsset) const {
    if (!api_ || !fontAsset || !api_->object_get_class) {
        return nullptr;
    }
    void* assetClass = api_->object_get_class(fontAsset);
    void* matObj = nullptr;
    if (assetClass) {
        if (void* mGetMat = api_->FindMethod(assetClass, "get_material", 0)) {
            void* exc = nullptr;
            if (!api_->SafeRuntimeInvoke(mGetMat, fontAsset, nullptr, matObj, exc) || exc) {
                matObj = nullptr;
            }
        }
    }
    if (!matObj) {
        matObj = api_->ReadObjectFieldPtr(fontAsset, "material");
    }
    if (!matObj) {
        matObj = api_->ReadObjectFieldPtr(fontAsset, "m_Material");
    }
    return matObj;
}

float MonoTmpPatcher::ReadFontAssetPointSize(void* fontAsset) const {
    if (!api_ || !fontAsset || !api_->object_get_class || !api_->object_unbox) {
        return 0.0f;
    }
    void* assetClass = api_->object_get_class(fontAsset);
    if (!assetClass) {
        return 0.0f;
    }
    void* mGetFace = api_->FindMethod(assetClass, "get_faceInfo", 0);
    if (!mGetFace) {
        return 0.0f;
    }
    void* boxedFace = nullptr;
    void* exc = nullptr;
    if (!api_->SafeRuntimeInvoke(mGetFace, fontAsset, nullptr, boxedFace, exc) || exc || !boxedFace) {
        return 0.0f;
    }
    void* faceClass = api_->object_get_class(boxedFace);
    void* unboxed = api_->object_unbox(boxedFace);
    if (!faceClass || !unboxed) {
        return 0.0f;
    }
    void* mGetPt = api_->FindMethod(faceClass, "get_pointSize", 0);
    if (!mGetPt) {
        return 0.0f;
    }
    float pointSize = 0.0f;
    void* res = nullptr;
    void* pExc = nullptr;
    if (api_->SafeRuntimeInvoke(mGetPt, unboxed, nullptr, res, pExc) && !pExc && res) {
        api_->ReadBoxedNumberAsFloat(res, pointSize);
    }
    return pointSize;
}

int32_t MonoTmpPatcher::ReadFontAssetGlyphCount(void* fontAsset) const {
    if (!api_ || !fontAsset || !api_->object_get_class) {
        return 0;
    }
    void* assetClass = api_->object_get_class(fontAsset);
    if (!assetClass) {
        return 0;
    }
    void* mTable = api_->FindMethod(assetClass, "get_glyphTable", 0);
    if (!mTable) {
        mTable = api_->FindMethod(assetClass, "get_characterTable", 0);
    }
    if (!mTable) {
        return 0;
    }
    void* listObj = nullptr;
    void* exc = nullptr;
    if (!api_->SafeRuntimeInvoke(mTable, fontAsset, nullptr, listObj, exc) || exc || !listObj) {
        return 0;
    }
    void* listClass = api_->object_get_class(listObj);
    void* mCount = listClass ? api_->FindMethod(listClass, "get_Count", 0) : nullptr;
    if (!mCount) {
        return 0;
    }
    int32_t count = 0;
    void* cntRes = nullptr;
    void* cntExc = nullptr;
    if (api_->SafeRuntimeInvoke(mCount, listObj, nullptr, cntRes, cntExc) && !cntExc && cntRes) {
        api_->ReadBoxedInt32(cntRes, count);
    }
    return count;
}

bool MonoTmpPatcher::ResolveRuleForFontName(const std::string& origName, ResolvedFontRule& outRule) const {
    if (!config_) return false;

    if (const afu::FontMappingEntry* mapping = afu::FindFontMapping(*config_, origName)) {
        if (!mapping->font_file.empty()) {
            outRule.fontFile = mapping->font_file;
            outRule.scale = (mapping->scale > 0.0f) ? mapping->scale : 1.0f;
            outRule.lineHeightScale = (mapping->line_height_scale > 0.0f) ? mapping->line_height_scale : 1.0f;
            outRule.reverseFallback = mapping->reverse_fallback;
            outRule.cloneMaterial = mapping->clone_material_properties;
            outRule.sourceLabel = "mapping(" + mapping->original_name + ")";
            return true;
        }
    }

    if (config_->default_font.enabled && !config_->default_font.font_file.empty()) {
        outRule.fontFile = config_->default_font.font_file;
        outRule.scale = (config_->default_font.scale > 0.0f) ? config_->default_font.scale : 1.0f;
        outRule.lineHeightScale = (config_->default_font.line_height_scale > 0.0f) ? config_->default_font.line_height_scale : 1.0f;
        outRule.reverseFallback = config_->global_options.reverse_fallback;
        outRule.cloneMaterial = config_->global_options.clone_material_properties;
        outRule.sourceLabel = "default_font";
        return true;
    }

    return false;
}

void MonoTmpPatcher::ApplyScaleToFontAsset(void* fontAsset, float scale, float lineHeightScale) const {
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
    if (!mGetFace || !mSetFace) {
        if (void* mFontInfo = api_->ReadObjectFieldPtr(fontAsset, "m_fontInfo")) {
            bool legacyModified = false;
            if (std::fabs(scale - 1.0f) > 0.001f) {
                float curScale = 1.0f;
                if (!api_->ReadObjectFieldFloat(mFontInfo, "Scale", curScale) || curScale <= 0.0f) {
                    curScale = 1.0f;
                }
                float newScale = curScale * scale;
                if (api_->WriteObjectFieldValue(mFontInfo, "Scale", &newScale)) {
                    legacyModified = true;
                }
            }
            if (std::fabs(lineHeightScale - 1.0f) > 0.001f) {
                float curLh = 0.0f;
                if (api_->ReadObjectFieldFloat(mFontInfo, "LineHeight", curLh) && curLh > 0.0f) {
                    float newLh = curLh * lineHeightScale;
                    if (api_->WriteObjectFieldValue(mFontInfo, "LineHeight", &newLh)) {
                        legacyModified = true;
                    }
                }
            }
            if (legacyModified && logger_) {
                char buf[96]{};
                std::snprintf(buf, sizeof(buf), "scale=%.3f, lineHeightScale=%.3f", scale, lineHeightScale);
                logger_->Info("PATCHER", std::string("Applied TMP 1.0 m_fontInfo calibration (") + buf + ")");
            }
        }
        return;
    }

    void* boxedFace = nullptr;
    void* exc = nullptr;
    if (!api_->SafeRuntimeInvoke(mGetFace, fontAsset, nullptr, boxedFace, exc) || exc || !boxedFace) {
        return;
    }

    void* faceClass = api_->object_get_class(boxedFace);
    void* unboxed = api_->object_unbox(boxedFace);
    if (!faceClass || !unboxed) {
        return;
    }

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
        if (api_->SafeRuntimeInvoke(mSetFace, fontAsset, setArgs, r, e) && !e) {
            if (logger_) {
                char buf[96]{};
                std::snprintf(buf, sizeof(buf), "scale=%.3f, lineHeightScale=%.3f", scale, lineHeightScale);
                logger_->Info("PATCHER", std::string("Applied FaceInfo calibration (") + buf + ")");
            }
        } else if (e && logger_) {
            logger_->Warn("PATCHER", "TMP_FontAsset.set_faceInfo failed: " + api_->FormatException(e));
        }
    }
}

void MonoTmpPatcher::AttachReverseFallback(void* customAsset, void* origAsset, const std::string& origName) const {
    if (!api_ || !customAsset || !origAsset || customAsset == origAsset || !api_->object_get_class) {
        return;
    }

    void* assetClass = api_->object_get_class(customAsset);
    if (!assetClass) return;

    void* mGetFallback = api_->FindMethod(assetClass, "get_fallbackFontAssetTable", 0);
    void* mSetFallback = api_->FindMethod(assetClass, "set_fallbackFontAssetTable", 1);
    if (!mGetFallback) {
        mGetFallback = api_->FindMethod(assetClass, "get_fallbackFontAssets", 0);
    }
    if (!mSetFallback) {
        mSetFallback = api_->FindMethod(assetClass, "set_fallbackFontAssets", 1);
    }

    void* fallbackList = nullptr;
    void* exc = nullptr;
    if (mGetFallback) {
        if (!api_->SafeRuntimeInvoke(mGetFallback, customAsset, nullptr, fallbackList, exc) || exc) {
            fallbackList = nullptr;
        }
    }
    if (!fallbackList) {
        fallbackList = api_->ReadObjectFieldPtr(customAsset, "fallbackFontAssets");
    }

    if (!fallbackList && api_->object_new) {
        void* listClass = nullptr;
        void* origFallbackList = nullptr;
        void* origExc = nullptr;
        if (mGetFallback && api_->SafeRuntimeInvoke(mGetFallback, origAsset, nullptr, origFallbackList, origExc) &&
            !origExc && origFallbackList) {
            listClass = api_->object_get_class(origFallbackList);
        }
        if (!listClass) {
            if (void* legacyOrigFb = api_->ReadObjectFieldPtr(origAsset, "fallbackFontAssets")) {
                listClass = api_->object_get_class(legacyOrigFb);
            }
        }
        if (!listClass && mGetFallback) {
            listClass = api_->GetMethodReturnClass(mGetFallback);
        }
        void* domain = api_->GetRootDomain();
        if (listClass && domain) {
            void* newList = api_->SafeObjectNew(domain, listClass, true);
            if (newList) {
                api_->PinObject(newList);
                if (mSetFallback) {
                    void* args[1] = {newList};
                    void* r = nullptr;
                    void* e = nullptr;
                    if (api_->SafeRuntimeInvoke(mSetFallback, customAsset, args, r, e) && !e) {
                        fallbackList = newList;
                    }
                }
                if (!fallbackList) {
                    if (api_->WriteObjectFieldPtr(customAsset, "m_FallbackFontAssetTable", newList)) {
                        fallbackList = newList;
                    } else if (api_->WriteObjectFieldPtr(customAsset, "fallbackFontAssets", newList)) {
                        fallbackList = newList;
                    }
                }
            }
        }
    }

    if (!fallbackList) {
        if (logger_) {
            logger_->Warn("PATCHER", "Could not access fallbackFontAssetTable on custom font for reverse fallback.");
        }
        return;
    }

    void* listClass = api_->object_get_class(fallbackList);
    if (!listClass) return;

    if (void* mContains = api_->FindMethod(listClass, "Contains", 1)) {
        void* checkArgs[1] = {origAsset};
        void* res = nullptr;
        void* e = nullptr;
        bool already = false;
        if (api_->SafeRuntimeInvoke(mContains, fallbackList, checkArgs, res, e) && !e && res &&
            api_->ReadBoxedBool(res, already) && already) {
            return;
        }
    }

    if (void* mAdd = api_->FindMethod(listClass, "Add", 1)) {
        void* addArgs[1] = {origAsset};
        void* res = nullptr;
        void* e = nullptr;
        if (api_->SafeRuntimeInvoke(mAdd, fallbackList, addArgs, res, e) && !e) {
            if (logger_) {
                logger_->Info("PATCHER", "[REVERSE FALLBACK] Attached original font \"" + origName + "\" as fallback of replacement font.");
            }
        } else if (e && logger_) {
            logger_->Warn("PATCHER", "Reverse fallback List.Add threw: " + api_->FormatException(e));
        }
    }
}

void* FindMonoArrayMethod(const MonoApi* api, void* arrClass, const char* methodName, const char* p0Name, const char* p1Name) {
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

void MonoTmpPatcher::SyncFontWeightTable(void* replacement, void* origFontAsset, const std::string& origName) {
    static thread_local int t_weightSyncDepth = 0;
    struct DepthGuard {
        int& depth;
        explicit DepthGuard(int& d) : depth(d) { ++depth; }
        ~DepthGuard() { --depth; }
    };

    if (!api_ || !replacement || !origFontAsset || !api_->object_get_class || t_weightSyncDepth >= 2) {
        return;
    }
    DepthGuard depthGuard(t_weightSyncDepth);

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
    void* mGetVal = FindMonoArrayMethod(api_, arrClass, "GetValue", "Int32", nullptr);
    void* mSetVal = FindMonoArrayMethod(api_, arrClass, "SetValue", "Object", "Int32");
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

    // Also inspect 1-level fallbacks of origFontAsset so fallback weight slots cannot hijack Reverse Fallback.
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
    if (!origFbList) {
        origFbList = api_->ReadObjectFieldPtr(origFontAsset, "fallbackFontAssetTable");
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
            if (void* mapped = GetOrCreateReplacementForOrigFont(origWeightFont)) {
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
            "PATCHER",
            "[WEIGHT SYNC] Redirected " + std::to_string(redirectedCount) +
                " fontWeightTable slot(s) on replacement for \"" + origName + "\".");
    }
}

void MonoTmpPatcher::CopySdfStyleProperties(void* srcMat, void* dstMat) const {
    if (!api_ || !members_ || !srcMat || !dstMat || srcMat == dstMat) {
        return;
    }
    if (!members_->mMaterialHasProperty || !members_->mMaterialGetFloat || !members_->mMaterialSetFloat) {
        return;
    }

    // Bitmap Shader Guard: never copy Bitmap shader style onto SDF replacement material
    std::string srcShader = ReadMaterialShaderName(srcMat);
    if (IsBitmapShaderName(srcShader)) {
        if (logger_) {
            logger_->Info("PATCHER", "[BITMAP GUARD] Skipped copying Bitmap material style shader=\"" + srcShader + "\" onto SDF replacement.");
        }
        return;
    }

    auto hasProp = [this](void* mat, const char* propName) -> bool {
        void* s = api_->NewStringUtf8(nullptr, propName);
        if (!s) return false;
        void* args[1] = {s};
        void* res = nullptr;
        void* exc = nullptr;
        bool has = false;
        return api_->SafeRuntimeInvoke(members_->mMaterialHasProperty, mat, args, res, exc) &&
               !exc && res && api_->ReadBoxedBool(res, has) && has;
    };

    const char* floatProps[] = {
        "_FaceDilate",
        "_OutlineWidth",
        "_OutlineSoftness",
        "_UnderlayOffsetX",
        "_UnderlayOffsetY",
        "_UnderlayDilate",
        "_UnderlaySoftness",
        "_GlowOffset",
        "_GlowInner",
        "_GlowOuter",
        "_GlowPower"
    };

    for (const char* prop : floatProps) {
        if (!hasProp(srcMat, prop) || !hasProp(dstMat, prop)) {
            continue;
        }
        void* s = api_->NewStringUtf8(nullptr, prop);
        void* getArgs[1] = {s};
        void* boxedVal = nullptr;
        void* exc = nullptr;
        float val = 0.0f;
        if (s && api_->SafeRuntimeInvoke(members_->mMaterialGetFloat, srcMat, getArgs, boxedVal, exc) &&
            !exc && boxedVal && api_->ReadBoxedNumberAsFloat(boxedVal, val)) {
            if (std::strcmp(prop, "_FaceDilate") == 0 && (val < -0.9f || val > 0.9f)) {
                continue;
            }
            void* setArgs[2] = {s, &val};
            void* r = nullptr;
            api_->SafeRuntimeInvoke(members_->mMaterialSetFloat, dstMat, setArgs, r, exc);
        }
    }

    if (members_->mMaterialGetColor && members_->mMaterialSetColor && api_->object_unbox) {
        const char* colorProps[] = {
            "_FaceColor",
            "_OutlineColor",
            "_UnderlayColor",
            "_GlowColor"
        };
        for (const char* prop : colorProps) {
            if (!hasProp(srcMat, prop) || !hasProp(dstMat, prop)) {
                continue;
            }
            void* s = api_->NewStringUtf8(nullptr, prop);
            void* getArgs[1] = {s};
            void* boxedColor = nullptr;
            void* exc = nullptr;
            if (s && api_->SafeRuntimeInvoke(members_->mMaterialGetColor, srcMat, getArgs, boxedColor, exc) &&
                !exc && boxedColor) {
                void* unboxedColor = api_->object_unbox(boxedColor);
                if (unboxedColor) {
                    if (std::strcmp(prop, "_FaceColor") == 0) {
                        const float* rgba = reinterpret_cast<const float*>(unboxedColor);
                        if (rgba[3] <= 0.01f) {
                            continue;
                        }
                    }
                    void* setArgs[2] = {s, unboxedColor};
                    void* r = nullptr;
                    api_->SafeRuntimeInvoke(members_->mMaterialSetColor, dstMat, setArgs, r, exc);
                }
            }
        }
    }

    if (members_->mMaterialIsKeywordEnabled && members_->mMaterialEnableKeyword) {
        const char* keywords[] = {
            "OUTLINE_ON",
            "UNDERLAY_ON",
            "UNDERLAY_INNER",
            "GLOW_ON"
        };
        for (const char* kw : keywords) {
            void* s = api_->NewStringUtf8(nullptr, kw);
            if (!s) continue;
            void* args[1] = {s};
            void* res = nullptr;
            void* exc = nullptr;
            bool enabled = false;
            if (api_->SafeRuntimeInvoke(members_->mMaterialIsKeywordEnabled, srcMat, args, res, exc) &&
                !exc && res && api_->ReadBoxedBool(res, enabled) && enabled) {
                void* r = nullptr;
                api_->SafeRuntimeInvoke(members_->mMaterialEnableKeyword, dstMat, args, r, exc);
            }
        }
    }
}

void* MonoTmpPatcher::GetOrCreateReplacementForOrigFont(
    void* origFontAsset,
    const afu::GlobalOptionsConfig* optsOverride,
    bool forceDisableReverseFallback,
    bool useResourceCache) {
    if (!enabled_ || !origFontAsset) {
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
        auto& cacheMap = useResourceCache ? resourceOrigToReplacement_ : origToReplacement_;
        auto it = cacheMap.find(origFontAsset);
        if (it != cacheMap.end()) {
            return it->second;
        }
    }

    std::string origName = ReadObjectName(origFontAsset);
    ResolvedFontRule rule;
    if (!ResolveRuleForFontName(origName, rule)) {
        std::lock_guard<std::mutex> lock(mutex_);
        skippedOrigFonts_.insert(origFontAsset);
        if (logger_) {
            logger_->Debug("PATCHER", "No mapping or default_font for \"" + origName + "\"; keeping original.");
        }
        return nullptr;
    }

    const afu::GlobalOptionsConfig& effectiveOpts = optsOverride ? *optsOverride : config_->global_options;
    std::wstring resolvedPathW = afu::ResolvePathRelativeToBase(gameDirW_, rule.fontFile);
    void* replacement = CreateDynamicTmpFontAsset(*api_, *members_, resolvedPathW, effectiveOpts, *logger_, origFontAsset);
    if (!replacement) {
        std::lock_guard<std::mutex> lock(mutex_);
        skippedOrigFonts_.insert(origFontAsset);
        return nullptr;
    }

    void* origBaseMat = ReadFontBaseMaterial(origFontAsset);
    void* newBaseMat = ReadFontBaseMaterial(replacement);

    // Shader self-healing with Bitmap Shader Guard
    if (newBaseMat && members_->mMaterialGetShader && members_->mMaterialSetShader) {
        std::string newShaderName = ReadMaterialShaderName(newBaseMat);
        bool brokenShader = (newShaderName.empty() || newShaderName == "Hidden/InternalErrorShader");
        if (brokenShader && origBaseMat) {
            void* origShader = nullptr;
            void* oExc = nullptr;
            if (api_->SafeRuntimeInvoke(members_->mMaterialGetShader, origBaseMat, nullptr, origShader, oExc) &&
                !oExc && origShader) {
                std::string origShaderName = ReadObjectName(origShader);
                if (!origShaderName.empty() &&
                    origShaderName != "Hidden/InternalErrorShader" &&
                    !IsBitmapShaderName(origShaderName)) {
                    void* setArgs[1] = {origShader};
                    void* r = nullptr;
                    void* setExc = nullptr;
                    if (api_->SafeRuntimeInvoke(members_->mMaterialSetShader, newBaseMat, setArgs, r, setExc) && !setExc) {
                        if (logger_) {
                            logger_->Info("PATCHER", "[SHADER REPAIR] Restored shader \"" + origShaderName + "\" onto replacement base material.");
                        }
                    }
                } else if (IsBitmapShaderName(origShaderName) && logger_) {
                    logger_->Info("PATCHER", "[BITMAP GUARD] Refused to copy Bitmap shader \"" + origShaderName + "\" onto SDF replacement.");
                }
            }
        }
    }

    ApplyScaleToFontAsset(replacement, rule.scale, rule.lineHeightScale);

    bool attachFb = rule.reverseFallback && !forceDisableReverseFallback;
    if (attachFb) {
        AttachReverseFallback(replacement, origFontAsset, origName);
    }

    if (rule.cloneMaterial) {
        CopySdfStyleProperties(origBaseMat, newBaseMat);
    }

    {
        std::lock_guard<std::mutex> lock(mutex_);
        ourCreatedFonts_.insert(replacement);
        if (newBaseMat) {
            ourCreatedMaterials_.insert(newBaseMat);
        }
        if (useResourceCache) {
            resourceOrigToReplacement_[origFontAsset] = replacement;
        } else {
            origToReplacement_[origFontAsset] = replacement;
            fontCloneMaterialEnabled_[origFontAsset] = rule.cloneMaterial;
        }
    }

    SyncFontWeightTable(replacement, origFontAsset, origName);

    if (logger_) {
        char scaleBuf[64]{};
        std::snprintf(scaleBuf, sizeof(scaleBuf), "%.2f", rule.scale);
        logger_->Info(
            "PATCHER",
            "[SWAP CREATED] \"" + origName + "\" -> \"" + rule.fontFile + "\" (" + rule.sourceLabel +
            ", scale=" + scaleBuf + ", reverseFallback=" + (attachFb ? "true" : "false") +
            (useResourceCache ? ", isolated=true)" : ")"));
    }
    return replacement;
}

void* MonoTmpPatcher::GetOrCreateClonedPresetMaterial(void* origSharedMat, void* replacementFont) {
    if (!api_ || !members_ || !origSharedMat || !replacementFont) {
        return nullptr;
    }
    if (!members_->klassMaterial || !members_->mMaterialCtorClone || !api_->object_new) {
        return nullptr;
    }

    uint64_t key = MakePairKey(origSharedMat, replacementFont);
    {
        std::lock_guard<std::mutex> lock(mutex_);
        auto it = clonedPresetMaterials_.find(key);
        if (it != clonedPresetMaterials_.end()) {
            return it->second;
        }
    }

    void* newBaseMat = ReadFontBaseMaterial(replacementFont);
    if (!newBaseMat || origSharedMat == newBaseMat) {
        return nullptr;
    }

    // Bitmap Shader Guard + TMP SDF shader verification
    std::string shaderName = ReadMaterialShaderName(origSharedMat);
    if (IsBitmapShaderName(shaderName)) {
        if (logger_ && bitmapGuardLogCount_.fetch_add(1) < 10) {
            logger_->Info("PATCHER", "[BITMAP GUARD] Blocked cloning Bitmap preset shader=\"" + shaderName + "\"; will use clean SDF base material.");
        }
        return nullptr;
    }
    if (!shaderName.empty() &&
        shaderName.find("TextMeshPro") == std::string::npos &&
        shaderName.find("TextCore") == std::string::npos &&
        shaderName.find("SDF") == std::string::npos) {
        return nullptr;
    }

    void* atlasTex = nullptr;
    if (members_->mMaterialHasProperty && members_->mMaterialGetTexture) {
        if (void* sMainTex = api_->NewStringUtf8(nullptr, "_MainTex")) {
            void* getArgs[1] = {sMainTex};
            void* e = nullptr;
            if (!api_->SafeRuntimeInvoke(members_->mMaterialGetTexture, newBaseMat, getArgs, atlasTex, e) || e) {
                atlasTex = nullptr;
            }
        }
    }
    if (!atlasTex && api_->object_get_class) {
        if (void* repClass = api_->object_get_class(replacementFont)) {
            if (void* mGetTex = api_->FindMethod(repClass, "get_atlasTexture", 0)) {
                void* e = nullptr;
                if (!api_->SafeRuntimeInvoke(mGetTex, replacementFont, nullptr, atlasTex, e) || e) {
                    atlasTex = nullptr;
                }
            }
        }
    }
    if (!atlasTex) {
        if (logger_) {
            logger_->Warn("PATCHER", "[MATERIAL CLONE] Aborted preset clone: replacement atlas texture is null.");
        }
        return nullptr;
    }

    void* domain = api_->GetRootDomain();
    void* clonedMat = domain ? api_->SafeObjectNew(domain, members_->klassMaterial, false) : nullptr;
    if (!clonedMat) {
        return nullptr;
    }

    void* ctorArgs[1] = {origSharedMat};
    void* res = nullptr;
    void* exc = nullptr;
    if (!api_->SafeRuntimeInvoke(members_->mMaterialCtorClone, clonedMat, ctorArgs, res, exc) || exc) {
        return nullptr;
    }

    api_->PinObject(clonedMat);
    if (members_->mObjectSetHideFlags) {
        int32_t hf = 32;
        void* args[1] = {&hf};
        void* r = nullptr;
        void* e = nullptr;
        api_->SafeRuntimeInvoke(members_->mObjectSetHideFlags, clonedMat, args, r, e);
    }

    if (members_->mMaterialSetTexture) {
        if (void* sMainTex = api_->NewStringUtf8(nullptr, "_MainTex")) {
            void* setArgs[2] = {sMainTex, atlasTex};
            void* r = nullptr;
            void* e = nullptr;
            api_->SafeRuntimeInvoke(members_->mMaterialSetTexture, clonedMat, setArgs, r, e);
        }
    }

    float clonedTexWidth = 0.0f;
    float clonedTexHeight = 0.0f;
    float clonedGradScale = 0.0f;
    if (members_->mMaterialHasProperty && members_->mMaterialGetFloat && members_->mMaterialSetFloat) {
        const char* atlasFloatProps[] = {"_TextureWidth", "_TextureHeight", "_GradientScale"};
        for (int i = 0; i < 3; ++i) {
            const char* prop = atlasFloatProps[i];
            void* s = api_->NewStringUtf8(nullptr, prop);
            if (!s) continue;
            void* hasArgs[1] = {s};
            void* hasRes = nullptr;
            void* e = nullptr;
            bool hasSrc = false;
            bool hasDst = false;
            if (api_->SafeRuntimeInvoke(members_->mMaterialHasProperty, newBaseMat, hasArgs, hasRes, e) && !e && hasRes) {
                api_->ReadBoxedBool(hasRes, hasSrc);
            }
            if (api_->SafeRuntimeInvoke(members_->mMaterialHasProperty, clonedMat, hasArgs, hasRes, e) && !e && hasRes) {
                api_->ReadBoxedBool(hasRes, hasDst);
            }
            if (!hasSrc || !hasDst) continue;

            void* valBox = nullptr;
            float val = 0.0f;
            if (api_->SafeRuntimeInvoke(members_->mMaterialGetFloat, newBaseMat, hasArgs, valBox, e) &&
                !e && valBox && api_->ReadBoxedNumberAsFloat(valBox, val) && val > 0.0f) {
                void* setArgs[2] = {s, &val};
                void* r = nullptr;
                api_->SafeRuntimeInvoke(members_->mMaterialSetFloat, clonedMat, setArgs, r, e);
                if (i == 0) clonedTexWidth = val;
                else if (i == 1) clonedTexHeight = val;
                else if (i == 2) clonedGradScale = val;
            }
        }
    }

    if (logger_) {
        char buf[192]{};
        std::snprintf(
            buf,
            sizeof(buf),
            "[MATERIAL CLONE] Cloned preset shader=\"%s\" tex=0x%p w=%.0f h=%.0f grad=%.2f",
            shaderName.c_str(),
            atlasTex,
            clonedTexWidth,
            clonedTexHeight,
            clonedGradScale);
        logger_->Info("PATCHER", buf);
    }

    {
        std::lock_guard<std::mutex> lock(mutex_);
        clonedPresetMaterials_[key] = clonedMat;
        ourCreatedMaterials_.insert(clonedMat);
    }
    return clonedMat;
}

void MonoTmpPatcher::ApplyMaterialPresetIfNeeded(void* textComponent, void* origSharedMat, void* origFontAsset, void* replacementFont) {
    if (!enabled_ || !textComponent || !origSharedMat || !replacementFont || !members_->mTmpTextSetSharedMaterial) {
        return;
    }

    bool cloneEnabled = config_->global_options.clone_material_properties;
    {
        std::lock_guard<std::mutex> lock(mutex_);
        auto it = fontCloneMaterialEnabled_.find(origFontAsset);
        if (it != fontCloneMaterialEnabled_.end()) {
            cloneEnabled = it->second;
        }
    }
    if (!cloneEnabled) {
        return;
    }

    void* origBaseMat = ReadFontBaseMaterial(origFontAsset);
    if (origSharedMat == origBaseMat) {
        return;
    }

    if (void* clonedPreset = GetOrCreateClonedPresetMaterial(origSharedMat, replacementFont)) {
        ScopedPatcherGuard guard;
        void* matArgs[1] = {clonedPreset};
        void* r = nullptr;
        void* e = nullptr;
        api_->SafeRuntimeInvoke(members_->mTmpTextSetSharedMaterial, textComponent, matArgs, r, e);
    }
}

void MonoTmpPatcher::PatchTmpSettingsOnce() {
    if (!enabled_ || !members_ || !members_->klassTmpSettings) {
        return;
    }
    bool expected = false;
    if (!settingsPatched_.compare_exchange_strong(expected, true)) {
        return;
    }

    void* settingsInstance = nullptr;
    if (members_->mTmpSettingsGetInstance) {
        void* exc = nullptr;
        if (!api_->SafeRuntimeInvoke(members_->mTmpSettingsGetInstance, nullptr, nullptr, settingsInstance, exc) || exc) {
            settingsInstance = nullptr;
        }
    }

    if (members_->mTmpSettingsGetDefaultFont && members_->mTmpSettingsSetDefaultFont) {
        void* defFont = nullptr;
        void* targetInst = settingsInstance;
        void* exc = nullptr;
        if (settingsInstance) {
            if (!api_->SafeRuntimeInvoke(members_->mTmpSettingsGetDefaultFont, settingsInstance, nullptr, defFont, exc) || exc) {
                defFont = nullptr;
                targetInst = nullptr;
            }
        }
        if (!defFont) {
            exc = nullptr;
            if (api_->SafeRuntimeInvoke(members_->mTmpSettingsGetDefaultFont, nullptr, nullptr, defFont, exc) && !exc) {
                targetInst = nullptr;
            } else {
                defFont = nullptr;
            }
        }

        if (defFont && !IsOurFont(defFont)) {
            if (void* rep = GetOrCreateReplacementForOrigFont(defFont)) {
                ScopedPatcherGuard guard;
                void* args[1] = {rep};
                void* r = nullptr;
                exc = nullptr;
                api_->SafeRuntimeInvoke(members_->mTmpSettingsSetDefaultFont, targetInst, args, r, exc);
                if (!exc && logger_) {
                    logger_->Info("PATCHER", "Replaced TMP_Settings.defaultFontAsset.");
                }
            }
        }
    }

    if (members_->mTmpSettingsGetFallbackFonts && api_->object_get_class) {
        void* fbList = nullptr;
        void* exc = nullptr;
        if (settingsInstance) {
            if (!api_->SafeRuntimeInvoke(members_->mTmpSettingsGetFallbackFonts, settingsInstance, nullptr, fbList, exc) || exc) {
                fbList = nullptr;
            }
        }
        if (!fbList) {
            exc = nullptr;
            if (!api_->SafeRuntimeInvoke(members_->mTmpSettingsGetFallbackFonts, nullptr, nullptr, fbList, exc) || exc) {
                fbList = nullptr;
            }
        }
        if (fbList) {
            void* listCls = api_->object_get_class(fbList);
            void* mCnt = listCls ? api_->FindMethod(listCls, "get_Count", 0) : nullptr;
            void* mGetItem = listCls ? api_->FindMethod(listCls, "get_Item", 1) : nullptr;
            void* mSetItem = listCls ? api_->FindMethod(listCls, "set_Item", 2) : nullptr;
            if (mCnt && mGetItem && mSetItem) {
                void* cntRes = nullptr;
                void* cntExc = nullptr;
                int32_t count = 0;
                if (api_->SafeRuntimeInvoke(mCnt, fbList, nullptr, cntRes, cntExc) && !cntExc && cntRes &&
                    api_->ReadBoxedInt32(cntRes, count) && count > 0) {
                    int32_t cap = std::min<int32_t>(count, 64);
                    int32_t replacedCount = 0;
                    for (int32_t i = 0; i < cap; ++i) {
                        int32_t idx = i;
                        void* getArgs[1] = {&idx};
                        void* origFb = nullptr;
                        void* itemExc = nullptr;
                        if (!api_->SafeRuntimeInvoke(mGetItem, fbList, getArgs, origFb, itemExc) ||
                            itemExc || !origFb || IsOurFont(origFb)) {
                            continue;
                        }
                        std::string fbName = ReadObjectName(origFb);
                        if (fbName.empty() || afu::FindFontMapping(*config_, fbName) == nullptr) {
                            continue;
                        }
                        if (void* rep = GetOrCreateReplacementForOrigFont(origFb)) {
                            ScopedPatcherGuard guard;
                            void* setArgs[2] = {&idx, rep};
                            void* setRes = nullptr;
                            void* setExc = nullptr;
                            if (api_->SafeRuntimeInvoke(mSetItem, fbList, setArgs, setRes, setExc) && !setExc) {
                                ++replacedCount;
                            }
                        }
                    }
                    if (replacedCount > 0 && logger_) {
                        logger_->Info(
                            "PATCHER",
                            "[SETTINGS FALLBACK] Replaced " + std::to_string(replacedCount) +
                                " explicitly mapped entry(ies) in TMP_Settings.fallbackFontAssets.");
                    }
                }
            }
        }
    }
}

void MonoTmpPatcher::PatchTmpTextComponent(void* textComponent, bool allowForceMeshUpdate, const char* hookTag) {
    if (!enabled_ || !textComponent || !members_->mTmpTextGetFont || !members_->mTmpTextSetFont) {
        return;
    }
    if (members_->klassTmpText && !api_->IsInstanceOf(textComponent, members_->klassTmpText)) {
        return;
    }
    if (t_inTmpPatcher) {
        return;
    }

    PatchTmpSettingsOnce();

    void* origFont = nullptr;
    void* exc = nullptr;
    if (!api_->SafeRuntimeInvoke(members_->mTmpTextGetFont, textComponent, nullptr, origFont, exc) || exc || !origFont) {
        return;
    }
    if (IsOurFont(origFont)) {
        return;
    }

    void* origSharedMat = nullptr;
    if (members_->mTmpTextGetSharedMaterial) {
        void* mExc = nullptr;
        if (!api_->SafeRuntimeInvoke(members_->mTmpTextGetSharedMaterial, textComponent, nullptr, origSharedMat, mExc) || mExc) {
            origSharedMat = nullptr;
        }
    }

    void* replacement = GetOrCreateReplacementForOrigFont(origFont);
    if (!replacement) {
        return;
    }

    {
        ScopedPatcherGuard guard;
        void* fontArgs[1] = {replacement};
        void* r = nullptr;
        void* setExc = nullptr;
        if (!api_->SafeRuntimeInvoke(members_->mTmpTextSetFont, textComponent, fontArgs, r, setExc) || setExc) {
            if (setExc && logger_) {
                logger_->Warn("PATCHER", "TMP_Text.set_font failed: " + api_->FormatException(setExc));
            }
            return;
        }
    }

    ApplyMaterialPresetIfNeeded(textComponent, origSharedMat, origFont, replacement);

    if (members_->mTmpTextGetSharedMaterial && members_->mTmpTextSetSharedMaterial) {
        void* curMat = nullptr;
        void* cmExc = nullptr;
        if (api_->SafeRuntimeInvoke(members_->mTmpTextGetSharedMaterial, textComponent, nullptr, curMat, cmExc) && !cmExc) {
            if (!curMat || !IsOurMaterial(curMat)) {
                if (void* newBaseMat = ReadFontBaseMaterial(replacement)) {
                    ScopedPatcherGuard guard;
                    void* args[1] = {newBaseMat};
                    void* r = nullptr;
                    void* smExc = nullptr;
                    api_->SafeRuntimeInvoke(members_->mTmpTextSetSharedMaterial, textComponent, args, r, smExc);
                }
            }
        }
    }

    {
        ScopedPatcherGuard guard;
        if (members_->mTmpTextSetAllDirty) {
            void* r = nullptr;
            void* dExc = nullptr;
            api_->SafeRuntimeInvoke(members_->mTmpTextSetAllDirty, textComponent, nullptr, r, dExc);
        }
        if (allowForceMeshUpdate) {
            if (members_->mTmpTextForceMeshUpdate2) {
                bool ignoreActive = false;
                bool forceTextParsing = false;
                void* args[2] = {&ignoreActive, &forceTextParsing};
                void* r = nullptr;
                void* fExc = nullptr;
                api_->SafeRuntimeInvoke(members_->mTmpTextForceMeshUpdate2, textComponent, args, r, fExc);
            } else if (members_->mTmpTextForceMeshUpdate0) {
                void* r = nullptr;
                void* fExc = nullptr;
                api_->SafeRuntimeInvoke(members_->mTmpTextForceMeshUpdate0, textComponent, nullptr, r, fExc);
            }
        }
    }

    LogPatchedComponentDiagnostics(textComponent, origFont, replacement, origSharedMat, hookTag);
}

bool MonoTmpPatcher::EnsurePatchedBeforeRender(void* textComponent, const char* hookTag) {
    if (!enabled_ || !textComponent || t_inTmpPatcher || !members_->mTmpTextGetFont) {
        return false;
    }
    if (members_->klassTmpText && !api_->IsInstanceOf(textComponent, members_->klassTmpText)) {
        return false;
    }

    void* curFont = nullptr;
    void* exc = nullptr;
    if (!api_->SafeRuntimeInvoke(members_->mTmpTextGetFont, textComponent, nullptr, curFont, exc) || exc || !curFont) {
        return false;
    }
    if (IsSkippedFont(curFont)) {
        return false;
    }

    // Branch 1: Direct field overwrite (e.g. Unity.Localization JsonUtility.FromJsonOverwrite) bypassed set_font
    if (!IsOurFont(curFont)) {
        if (logger_ && renderInterceptLogCount_.fetch_add(1) < 12) {
            std::string fName = ReadObjectName(curFont);
            logger_->Info(
                "PATCHER",
                std::string("[RENDER INTERCEPT] (") + (hookTag ? hookTag : "GenerateTextMesh") +
                ") detected unpatched m_fontAsset=\"" + fName + "\" -> patching before mesh generation.");
        }
        PatchTmpTextComponent(textComponent, false, hookTag ? hookTag : "GenerateTextMesh");
        return true;
    }

    // Branch 2: Font is ours, verify m_sharedMaterial wasn't directly overwritten either
    if (members_->mTmpTextGetSharedMaterial && members_->mTmpTextSetSharedMaterial) {
        void* curMat = nullptr;
        void* mExc = nullptr;
        if (api_->SafeRuntimeInvoke(members_->mTmpTextGetSharedMaterial, textComponent, nullptr, curMat, mExc) &&
            !mExc && (!curMat || !IsOurMaterial(curMat))) {
            void* sub = curMat ? ResolveReplacementMaterialForText(textComponent, curMat) : ReadFontBaseMaterial(curFont);
            if (!sub) {
                sub = ReadFontBaseMaterial(curFont);
            }
            if (sub) {
                ScopedPatcherGuard guard;
                void* args[1] = {sub};
                void* r = nullptr;
                void* sExc = nullptr;
                api_->SafeRuntimeInvoke(members_->mTmpTextSetSharedMaterial, textComponent, args, r, sExc);
                return true;
            }
        }
    }
    return false;
}

void MonoTmpPatcher::FlushMaterialToRenderer(void* textComponent) {
    if (!enabled_ || !textComponent || !members_->mTmpTextGetFont) {
        return;
    }
    if (t_inTmpPatcher) {
        return;
    }
    ScopedPatcherGuard guard;

    void* curFont = nullptr;
    void* exc = nullptr;
    if (!api_->SafeRuntimeInvoke(members_->mTmpTextGetFont, textComponent, nullptr, curFont, exc) ||
        exc || !curFont || !IsOurFont(curFont)) {
        return;
    }

    if (members_->mTmpTextGetSharedMaterial && members_->mTmpTextSetSharedMaterial) {
        void* curMat = nullptr;
        void* mExc = nullptr;
        if (api_->SafeRuntimeInvoke(members_->mTmpTextGetSharedMaterial, textComponent, nullptr, curMat, mExc) &&
            !mExc && (!curMat || !IsOurMaterial(curMat))) {
            if (void* baseMat = ReadFontBaseMaterial(curFont)) {
                void* args[1] = {baseMat};
                void* r = nullptr;
                void* sExc = nullptr;
                api_->SafeRuntimeInvoke(members_->mTmpTextSetSharedMaterial, textComponent, args, r, sExc);
            }
        }
    }

    if (members_->klassTextMeshProUGUI && api_->IsInstanceOf(textComponent, members_->klassTextMeshProUGUI)) {
        if (members_->mUguiUpdateMaterial) {
            void* r = nullptr;
            void* uExc = nullptr;
            api_->SafeRuntimeInvoke(members_->mUguiUpdateMaterial, textComponent, nullptr, r, uExc);
        }
    } else if (members_->klassTextMeshPro && api_->IsInstanceOf(textComponent, members_->klassTextMeshPro)) {
        if (members_->mTmp3dUpdateMaterial) {
            void* r = nullptr;
            void* uExc = nullptr;
            api_->SafeRuntimeInvoke(members_->mTmp3dUpdateMaterial, textComponent, nullptr, r, uExc);
        }
    }
}

void* MonoTmpPatcher::ResolveReplacementForSetFont(void* incomingFont) {
    if (!enabled_ || !incomingFont || t_inTmpPatcher || IsOurFont(incomingFont)) {
        return nullptr;
    }
    return GetOrCreateReplacementForOrigFont(incomingFont);
}

void MonoTmpPatcher::PrepopulateFontAssetIfNeeded(void* replacementFont, const std::string& origName) {
    if (!api_ || !replacementFont || !api_->object_get_class) {
        return;
    }

    {
        std::lock_guard<std::mutex> lock(mutex_);
        if (!prepopulatedFonts_.insert(replacementFont).second) {
            return;
        }
    }

    void* repClass = api_->object_get_class(replacementFont);
    if (!repClass) {
        return;
    }

    std::string charset = afu::BuildDefaultPrepopulateCharsetUtf8();
    void* charsetStr = api_->NewStringUtf8(nullptr, charset);
    if (!charsetStr) {
        return;
    }

    void* mTryAdd2 = api_->FindMethodByParamTypes(repClass, "TryAddCharacters", {"String", "Boolean"});
    void* mTryAdd3 = mTryAdd2 ? nullptr : api_->FindMethodByParamTypes(repClass, "TryAddCharacters", {"String", "String&", "Boolean"});
    if (!mTryAdd2 && !mTryAdd3) {
        mTryAdd3 = api_->FindMethod(repClass, "TryAddCharacters", 3);
        if (mTryAdd3) {
            const char* p0 = api_->GetParamClassName(mTryAdd3, 0);
            if (!p0 || std::strcmp(p0, "String") != 0) {
                mTryAdd3 = nullptr;
            }
        }
    }
    void* mTryAdd1 = (mTryAdd2 || mTryAdd3) ? nullptr : api_->FindMethodByParamTypes(repClass, "TryAddCharacters", {"String"});

    void* tryRes = nullptr;
    void* tryExc = nullptr;
    bool includeFontFeatures = false;
    if (mTryAdd2) {
        void* args[2] = {charsetStr, &includeFontFeatures};
        api_->SafeRuntimeInvoke(mTryAdd2, replacementFont, args, tryRes, tryExc);
    } else if (mTryAdd3) {
        void* missingChars = nullptr;
        void* args[3] = {charsetStr, &missingChars, &includeFontFeatures};
        api_->SafeRuntimeInvoke(mTryAdd3, replacementFont, args, tryRes, tryExc);
    } else if (mTryAdd1) {
        void* args[1] = {charsetStr};
        api_->SafeRuntimeInvoke(mTryAdd1, replacementFont, args, tryRes, tryExc);
    }

    if (tryExc && logger_) {
        logger_->Warn("PATCHER", "[RESOURCE PREPOP] TryAddCharacters failed for \"" + origName + "\": " + api_->FormatException(tryExc));
    }

    if (void* mGetCharLookup = api_->FindMethod(repClass, "get_characterLookupTable", 0)) {
        void* lut = nullptr;
        void* lutExc = nullptr;
        api_->SafeRuntimeInvoke(mGetCharLookup, replacementFont, nullptr, lut, lutExc);
    }

    int32_t afterGlyphs = ReadFontAssetGlyphCount(replacementFont);
    int32_t atlasPages = 1;
    if (void* mGetAtlases = api_->FindMethod(repClass, "get_atlasTextures", 0)) {
        void* arrObj = nullptr;
        void* aExc = nullptr;
        if (api_->SafeRuntimeInvoke(mGetAtlases, replacementFont, nullptr, arrObj, aExc) && !aExc && arrObj) {
            std::vector<void*> pages;
            if (api_->ReadManagedObjectArray(arrObj, pages)) {
                atlasPages = static_cast<int32_t>(pages.size());
            } else if (void* arrClass = api_->object_get_class(arrObj)) {
                if (void* mLen = api_->FindMethod(arrClass, "get_Length", 0)) {
                    void* lr = nullptr;
                    void* le = nullptr;
                    if (api_->SafeRuntimeInvoke(mLen, arrObj, nullptr, lr, le) && !le && lr) {
                        api_->ReadBoxedInt32(lr, atlasPages);
                    }
                }
            }
        }
    }

    if (logger_) {
        logger_->Info(
            "PATCHER",
            "[RESOURCE PREPOP] \"" + origName + "\" glyphs=" + std::to_string(afterGlyphs) +
            " atlasPages=" + std::to_string(atlasPages));
    }
}

void* MonoTmpPatcher::ResolveReplacementForResourceLoad(void* loadedFontAsset) {
    if (!enabled_ || !loadedFontAsset || t_inTmpPatcher || IsOurFont(loadedFontAsset) || IsSkippedFont(loadedFontAsset)) {
        return nullptr;
    }

    ScopedPatcherGuard guard;

    std::string origName = ReadObjectName(loadedFontAsset);
    ResolvedFontRule rule;
    if (!ResolveRuleForFontName(origName, rule)) {
        std::lock_guard<std::mutex> lock(mutex_);
        skippedOrigFonts_.insert(loadedFontAsset);
        return nullptr;
    }

    int32_t origGlyphs = ReadFontAssetGlyphCount(loadedFontAsset);
    float origPt = ReadFontAssetPointSize(loadedFontAsset);

    bool isolated = (origGlyphs >= 32);
    bool alreadyMapped = false;
    {
        std::lock_guard<std::mutex> lock(mutex_);
        const auto& cacheMap = isolated ? resourceOrigToReplacement_ : origToReplacement_;
        alreadyMapped = (cacheMap.find(loadedFontAsset) != cacheMap.end());
    }

    void* replacement = nullptr;
    int32_t usedSamplingSize = config_->global_options.tmp_sampling_size;
    int32_t usedAtlasSize = config_->global_options.tmp_atlas_width;

    if (isolated && !alreadyMapped) {
        afu::GlobalOptionsConfig resOpts = config_->global_options;
        if (origPt > 0.0f) {
            int32_t scaledPt = static_cast<int32_t>(std::lround(origPt * rule.scale));
            resOpts.tmp_sampling_size = std::clamp(scaledPt, 16, 128);
        }
        int32_t minAtlas = (resOpts.tmp_sampling_size > 80) ? 4096 : 2048;
        resOpts.tmp_atlas_width = std::max(resOpts.tmp_atlas_width, minAtlas);
        resOpts.tmp_atlas_height = std::max(resOpts.tmp_atlas_height, minAtlas);
        resOpts.tmp_padding = std::max(resOpts.tmp_padding, 5);
        usedSamplingSize = resOpts.tmp_sampling_size;
        usedAtlasSize = resOpts.tmp_atlas_width;
        replacement = GetOrCreateReplacementForOrigFont(loadedFontAsset, &resOpts, true, true);
    } else {
        replacement = GetOrCreateReplacementForOrigFont(loadedFontAsset, nullptr, isolated, isolated);
    }

    if (!replacement) {
        return nullptr;
    }

    if (isolated) {
        PrepopulateFontAssetIfNeeded(replacement, origName);
    }

    bool shouldLogSwap = false;
    {
        std::lock_guard<std::mutex> lock(mutex_);
        shouldLogSwap = resourceSwappedFonts_.insert(loadedFontAsset).second;
    }
    if (shouldLogSwap && logger_) {
        char buf[288]{};
        std::snprintf(
            buf,
            sizeof(buf),
            "[RESOURCE SWAP] \"%s\" -> replacement=0x%p (origGlyphs=%d, origPt=%.1f, sampling=%d, atlas=%dx%d, isolated=%s)",
            origName.c_str(),
            replacement,
            origGlyphs,
            origPt,
            usedSamplingSize,
            usedAtlasSize,
            usedAtlasSize,
            isolated ? "true" : "false");
        logger_->Info("PATCHER", buf);
    }

    return replacement;
}

void* MonoTmpPatcher::ResolveReplacementMaterialForText(void* textComponent, void* incomingMaterial) {
    if (!enabled_ || !textComponent || !incomingMaterial || t_inTmpPatcher || IsOurMaterial(incomingMaterial)) {
        return nullptr;
    }
    if (members_->klassTmpText && !api_->IsInstanceOf(textComponent, members_->klassTmpText)) {
        return nullptr;
    }

    void* curFont = nullptr;
    void* exc = nullptr;
    if (!members_->mTmpTextGetFont ||
        !api_->SafeRuntimeInvoke(members_->mTmpTextGetFont, textComponent, nullptr, curFont, exc) ||
        exc || !curFont || !IsOurFont(curFont)) {
        return nullptr;
    }

    void* newBaseMat = ReadFontBaseMaterial(curFont);
    if (!newBaseMat || incomingMaterial == newBaseMat) {
        return nullptr;
    }

    auto readMainTex = [this](void* mat) -> void* {
        if (!mat || !members_->mMaterialGetTexture) return nullptr;
        void* s = api_->NewStringUtf8(nullptr, "_MainTex");
        if (!s) return nullptr;
        if (members_->mMaterialHasProperty) {
            void* hasArgs[1] = {s};
            void* hasRes = nullptr;
            void* hExc = nullptr;
            bool has = false;
            if (!api_->SafeRuntimeInvoke(members_->mMaterialHasProperty, mat, hasArgs, hasRes, hExc) ||
                hExc || !hasRes || !api_->ReadBoxedBool(hasRes, has) || !has) {
                return nullptr;
            }
        }
        void* tex = nullptr;
        void* tExc = nullptr;
        void* args[1] = {s};
        if (!api_->SafeRuntimeInvoke(members_->mMaterialGetTexture, mat, args, tex, tExc) || tExc) {
            return nullptr;
        }
        return tex;
    };

    void* inTex = readMainTex(incomingMaterial);
    void* ourTex = readMainTex(newBaseMat);
    if (!ourTex && api_->object_get_class) {
        if (void* curClass = api_->object_get_class(curFont)) {
            if (void* mGetTex = api_->FindMethod(curClass, "get_atlasTexture", 0)) {
                void* tExc = nullptr;
                if (!api_->SafeRuntimeInvoke(mGetTex, curFont, nullptr, ourTex, tExc) || tExc) {
                    ourTex = nullptr;
                }
            }
        }
    }
    if (inTex && ourTex && inTex == ourTex) {
        return nullptr;
    }

    ScopedPatcherGuard guard;
    void* sub = nullptr;
    if (config_->global_options.clone_material_properties) {
        sub = GetOrCreateClonedPresetMaterial(incomingMaterial, curFont);
    }
    if (!sub) {
        sub = newBaseMat;
    }

    if (sub && logger_ && matInterceptLogCount_.fetch_add(1) < 12) {
        std::string inShader = ReadMaterialShaderName(incomingMaterial);
        char buf[256]{};
        std::snprintf(
            buf,
            sizeof(buf),
            "[MAT INTERCEPT] Intercepted external material overwrite (shader=\"%s\", inTex=0x%p) -> substituted mat=0x%p",
            inShader.c_str(),
            inTex,
            sub);
        logger_->Info("PATCHER", buf);
    }
    return sub;
}

void MonoTmpPatcher::LogPatchedComponentDiagnostics(
    void* textComponent,
    void* /*origFont*/,
    void* replacementFont,
    void* /*origSharedMat*/,
    const char* hookTag) {
    if (!logger_ || !textComponent || !replacementFont) {
        return;
    }
    if (diagComponentLogCount_.load() >= 10) {
        return;
    }

    std::string textSnippet;
    uint32_t sampleCh = 0;
    if (members_->mTmpTextGetText) {
        void* strObj = nullptr;
        void* tExc = nullptr;
        if (api_->SafeRuntimeInvoke(members_->mTmpTextGetText, textComponent, nullptr, strObj, tExc) && !tExc && strObj) {
            textSnippet = api_->ReadMonoStringUtf8(strObj);
            if (api_->string_chars && api_->string_length) {
                int32_t len = api_->string_length(strObj);
                const wchar_t* chars = api_->string_chars(strObj);
                if (chars && len > 0) {
                    sampleCh = static_cast<uint32_t>(chars[0]);
                    for (int32_t i = 0; i < len && i < 64; ++i) {
                        if (chars[i] > 0x20) {
                            sampleCh = static_cast<uint32_t>(chars[i]);
                            break;
                        }
                    }
                }
            }
        }
    }

    static std::atomic<int> s_emptyLogCount{0};
    if (textSnippet.empty() && s_emptyLogCount.fetch_add(1) >= 3) {
        return;
    }

    int idx = diagComponentLogCount_.fetch_add(1) + 1;
    if (idx > 10) {
        return;
    }

    for (char& c : textSnippet) {
        if (c == '\r' || c == '\n' || c == '\t') {
            c = ' ';
        }
    }
    if (textSnippet.size() > 32) {
        textSnippet.resize(32);
        textSnippet += "...";
    }

    void* finalMat = nullptr;
    if (members_->mTmpTextGetSharedMaterial) {
        void* e = nullptr;
        if (!api_->SafeRuntimeInvoke(members_->mTmpTextGetSharedMaterial, textComponent, nullptr, finalMat, e) || e) {
            finalMat = nullptr;
        }
    }

    std::string finalShader;
    void* finalTex = nullptr;
    float faceAlpha = -1.0f;
    if (finalMat) {
        finalShader = ReadMaterialShaderName(finalMat);
        if (members_->mMaterialGetTexture) {
            if (void* sMainTex = api_->NewStringUtf8(nullptr, "_MainTex")) {
                bool has = true;
                if (members_->mMaterialHasProperty) {
                    void* hArgs[1] = {sMainTex};
                    void* hRes = nullptr;
                    void* hExc = nullptr;
                    has = api_->SafeRuntimeInvoke(members_->mMaterialHasProperty, finalMat, hArgs, hRes, hExc) &&
                          !hExc && hRes && api_->ReadBoxedBool(hRes, has) && has;
                }
                if (has) {
                    void* args[1] = {sMainTex};
                    void* e = nullptr;
                    if (!api_->SafeRuntimeInvoke(members_->mMaterialGetTexture, finalMat, args, finalTex, e) || e) {
                        finalTex = nullptr;
                    }
                }
            }
        }
        if (members_->mMaterialGetColor && api_->object_unbox) {
            if (void* sFaceColor = api_->NewStringUtf8(nullptr, "_FaceColor")) {
                bool has = true;
                if (members_->mMaterialHasProperty) {
                    void* hArgs[1] = {sFaceColor};
                    void* hRes = nullptr;
                    void* hExc = nullptr;
                    has = api_->SafeRuntimeInvoke(members_->mMaterialHasProperty, finalMat, hArgs, hRes, hExc) &&
                          !hExc && hRes && api_->ReadBoxedBool(hRes, has) && has;
                }
                if (has) {
                    void* args[1] = {sFaceColor};
                    void* cBox = nullptr;
                    void* e = nullptr;
                    if (api_->SafeRuntimeInvoke(members_->mMaterialGetColor, finalMat, args, cBox, e) && !e && cBox) {
                        if (void* unboxed = api_->object_unbox(cBox)) {
                            faceAlpha = reinterpret_cast<const float*>(unboxed)[3];
                        }
                    }
                }
            }
        }
    }

    float textAlpha = -1.0f;
    if (members_->mTmpTextGetColor && api_->object_unbox) {
        void* cBox = nullptr;
        void* e = nullptr;
        if (api_->SafeRuntimeInvoke(members_->mTmpTextGetColor, textComponent, nullptr, cBox, e) && !e && cBox) {
            if (void* unboxed = api_->object_unbox(cBox)) {
                textAlpha = reinterpret_cast<const float*>(unboxed)[3];
            }
        }
    }

    void* repClass = api_->object_get_class ? api_->object_get_class(replacementFont) : nullptr;
    void* repTex = nullptr;
    int32_t repW = 0;
    int32_t repH = 0;
    int32_t fbCount = -1;
    std::string hasWithFbStr = "n/a";

    if (repClass) {
        if (void* mGetTex = api_->FindMethod(repClass, "get_atlasTexture", 0)) {
            void* e = nullptr;
            if (!api_->SafeRuntimeInvoke(mGetTex, replacementFont, nullptr, repTex, e) || e) {
                repTex = nullptr;
            }
        }
        if (repTex) {
            if (members_->mTextureGetWidth) {
                void* r = nullptr;
                void* e = nullptr;
                if (api_->SafeRuntimeInvoke(members_->mTextureGetWidth, repTex, nullptr, r, e) && !e && r) {
                    api_->ReadBoxedInt32(r, repW);
                }
            }
            if (members_->mTextureGetHeight) {
                void* r = nullptr;
                void* e = nullptr;
                if (api_->SafeRuntimeInvoke(members_->mTextureGetHeight, repTex, nullptr, r, e) && !e && r) {
                    api_->ReadBoxedInt32(r, repH);
                }
            }
        }

        void* mGetFb = api_->FindMethod(repClass, "get_fallbackFontAssetTable", 0);
        if (!mGetFb) mGetFb = api_->FindMethod(repClass, "get_fallbackFontAssets", 0);
        if (mGetFb) {
            void* fbList = nullptr;
            void* e = nullptr;
            if (api_->SafeRuntimeInvoke(mGetFb, replacementFont, nullptr, fbList, e) && !e && fbList) {
                if (void* lc = api_->object_get_class(fbList)) {
                    if (void* mCnt = api_->FindMethod(lc, "get_Count", 0)) {
                        void* cr = nullptr;
                        void* ce = nullptr;
                        if (api_->SafeRuntimeInvoke(mCnt, fbList, nullptr, cr, ce) && !ce && cr) {
                            api_->ReadBoxedInt32(cr, fbCount);
                        }
                    }
                }
            }
        }

        if (sampleCh != 0) {
            void* mHasChar = nullptr;
            if (api_->class_get_methods && api_->method_get_name) {
                void* cur = repClass;
                while (cur && !mHasChar) {
                    void* iter = nullptr;
                    void* m = nullptr;
                    while ((m = api_->class_get_methods(cur, &iter)) != nullptr) {
                        const char* mn = api_->method_get_name(m);
                        if (!mn || std::strcmp(mn, "HasCharacter") != 0) continue;
                        if (api_->GetMethodParamCount(m) != 3) continue;
                        mHasChar = m;
                        const char* p0 = api_->GetParamClassName(m, 0);
                        if (p0 && std::strcmp(p0, "Char") == 0) break;
                    }
                    cur = api_->class_get_parent ? api_->class_get_parent(cur) : nullptr;
                }
            } else {
                mHasChar = api_->FindMethod(repClass, "HasCharacter", 3);
            }

            if (mHasChar) {
                bool searchFb = true;
                bool tryAdd = true;
                void* args[3] = {&sampleCh, &searchFb, &tryAdd};
                void* hr = nullptr;
                void* he = nullptr;
                bool hasRes = false;
                if (api_->SafeRuntimeInvoke(mHasChar, replacementFont, args, hr, he) && !he && hr &&
                    api_->ReadBoxedBool(hr, hasRes)) {
                    hasWithFbStr = hasRes ? "true" : "false";
                } else if (he) {
                    hasWithFbStr = "exc";
                }
            }
        }
    }

    char buf[512]{};
    std::snprintf(
        buf,
        sizeof(buf),
        "[PATCH DIAG #%d (%s)] text=\"%s\" sampleU=0x%04X hasWithFb=%s fbCnt=%d repTex=0x%p (%dx%d) finalMat=0x%p shader=\"%s\" finalTex=0x%p faceA=%.2f txtA=%.2f",
        idx,
        hookTag ? hookTag : "?",
        textSnippet.c_str(),
        sampleCh,
        hasWithFbStr.c_str(),
        fbCount,
        repTex,
        repW,
        repH,
        finalMat,
        finalShader.c_str(),
        finalTex,
        faceAlpha,
        textAlpha);
    logger_->Info("PATCHER", buf);
}

} // namespace afu::mono
