#include "il2cpp_texture_patcher.h"

#include <cstring>

#include "afu_png_decoder.h"
#include "afu_utf8.h"

namespace afu::il2cpp {

namespace {

thread_local bool t_inIl2CppTexSweep = false;

struct ScopedTexSweepGuard {
    bool entered = false;
    ScopedTexSweepGuard() {
        if (!t_inIl2CppTexSweep) {
            t_inIl2CppTexSweep = true;
            entered = true;
        }
    }
    ~ScopedTexSweepGuard() {
        if (entered) {
            t_inIl2CppTexSweep = false;
        }
    }
};

std::string MakeRuleKey(const afu::TextureMappingEntry& rule) {
    return rule.texture_name + "#" + std::to_string(rule.orig_width) + "x" + std::to_string(rule.orig_height);
}

bool TryReadPngHeaderSize(const std::vector<uint8_t>& bytes, int32_t& outW, int32_t& outH) {
    outW = 0;
    outH = 0;
    static constexpr uint8_t kSig[8] = {137, 80, 78, 71, 13, 10, 26, 10};
    if (bytes.size() < 24 || std::memcmp(bytes.data(), kSig, 8) != 0 || std::memcmp(bytes.data() + 12, "IHDR", 4) != 0) {
        return false;
    }
    uint32_t w = (static_cast<uint32_t>(bytes[16]) << 24) |
                 (static_cast<uint32_t>(bytes[17]) << 16) |
                 (static_cast<uint32_t>(bytes[18]) << 8) |
                 static_cast<uint32_t>(bytes[19]);
    uint32_t h = (static_cast<uint32_t>(bytes[20]) << 24) |
                 (static_cast<uint32_t>(bytes[21]) << 16) |
                 (static_cast<uint32_t>(bytes[22]) << 8) |
                 static_cast<uint32_t>(bytes[23]);
    if (w == 0 || h == 0 || w > 16384 || h > 16384) {
        return false;
    }
    outW = static_cast<int32_t>(w);
    outH = static_cast<int32_t>(h);
    return true;
}

} // namespace

void Il2CppTexturePatcher::Initialize(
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

    size_t ruleCount = 0;
    if (config_) {
        for (const auto& entry : config_->texture_mappings) {
            if (entry.enabled && !entry.texture_name.empty() && !entry.image_file.empty()) {
                ++ruleCount;
            }
        }
    }

    enabledRuleCount_ = ruleCount;
    bool hasUnityTexApi = members_ != nullptr &&
                          members_->klassTexture2D != nullptr &&
                          members_->klassResources != nullptr &&
                          members_->mResourcesFindObjectsOfTypeAll != nullptr &&
                          members_->mObjectGetName != nullptr &&
                          members_->mTextureGetWidth != nullptr &&
                          members_->mTextureGetHeight != nullptr;

    enabled_ = (api_ != nullptr &&
                hasUnityTexApi &&
                config_ != nullptr &&
                afu::EqualsIgnoreCaseAscii(config_->mode, "patch") &&
                enabledRuleCount_ > 0);

    {
        std::lock_guard<std::mutex> lock(mutex_);
        lastSweepTickMs_ = 0;
        cachedTex2DTypeObj_ = nullptr;
        patchedInstanceIds_.clear();
        failedInstanceIds_.clear();
        ignoredInstanceIds_.clear();
        matchedRuleKeys_.clear();
        pngCache_.clear();
        missingPngLogged_.clear();
    }

    if (enabled_) {
        for (const auto& entry : config_->texture_mappings) {
            if (entry.enabled && !entry.texture_name.empty() && !entry.image_file.empty()) {
                std::vector<uint8_t> dummy;
                (void)LoadPngBytesCached(entry.image_file, dummy);
            }
        }
        if (logger_) {
            logger_->Info("TEX_PATCHER", "Initialized IL2CPP TexturePatcher with " + std::to_string(enabledRuleCount_) + " active rule(s).");
        }
    }
}

void Il2CppTexturePatcher::SweepLoadedTexturesIfNeeded(bool force) {
    if (!enabled_ || !api_ || !members_ || !config_) {
        return;
    }

    ScopedTexSweepGuard guard;
    if (!guard.entered) {
        return;
    }

    uint64_t nowMs = GetTickCount64();
    void* typeObj = nullptr;
    {
        std::lock_guard<std::mutex> lock(mutex_);
        if (!force && lastSweepTickMs_ != 0) {
            uint64_t intervalMs = (matchedRuleKeys_.size() < enabledRuleCount_) ? 150ULL : 1500ULL;
            if ((nowMs - lastSweepTickMs_) < intervalMs) {
                return;
            }
        }
        lastSweepTickMs_ = nowMs;
        typeObj = cachedTex2DTypeObj_;
    }

    void* domain = api_->domain_get ? api_->domain_get() : nullptr;
    if (!domain) {
        return;
    }

    if (!typeObj) {
        typeObj = api_->GetSystemTypeObject(domain, members_->klassTexture2D);
        if (!typeObj) {
            return;
        }
        api_->PinObject(typeObj);
        std::lock_guard<std::mutex> lock(mutex_);
        cachedTex2DTypeObj_ = typeObj;
    }

    void* args[1] = {typeObj};
    void* arrRes = nullptr;
    void* arrExc = nullptr;
    if (!api_->SafeRuntimeInvoke(members_->mResourcesFindObjectsOfTypeAll, nullptr, args, arrRes, arrExc) || arrExc || !arrRes) {
        return;
    }

    std::vector<void*> texObjects;
    if (!api_->ReadManagedObjectArray(domain, arrRes, texObjects) || texObjects.empty()) {
        return;
    }

    for (void* texObj : texObjects) {
        (void)PatchSingleTextureInternal(domain, texObj);
    }
}

void Il2CppTexturePatcher::PatchTextureIfMatched(void* texObj) {
    if (!enabled_ || !texObj || !api_ || !members_ || !config_) {
        return;
    }

    ScopedTexSweepGuard guard;
    if (!guard.entered) {
        return;
    }

    if (!api_->IsInstanceOf(texObj, members_->klassTexture2D)) {
        return;
    }

    if (void* domain = api_->domain_get ? api_->domain_get() : nullptr) {
        (void)PatchSingleTextureInternal(domain, texObj);
    }
}

void Il2CppTexturePatcher::PatchSpriteTextureIfMatched(void* spriteObj) {
    if (!enabled_ || !spriteObj || !api_ || !members_ || !config_ || !members_->mSpriteGetTexture) {
        return;
    }

    ScopedTexSweepGuard guard;
    if (!guard.entered) {
        return;
    }

    if (!members_->klassSprite || !api_->IsInstanceOf(spriteObj, members_->klassSprite)) {
        return;
    }

    void* texObj = nullptr;
    void* exc = nullptr;
    if (!api_->SafeRuntimeInvoke(members_->mSpriteGetTexture, spriteObj, nullptr, texObj, exc) || exc || !texObj) {
        return;
    }

    if (!api_->IsInstanceOf(texObj, members_->klassTexture2D)) {
        return;
    }

    if (void* domain = api_->domain_get ? api_->domain_get() : nullptr) {
        (void)PatchSingleTextureInternal(domain, texObj);
    }
}

void Il2CppTexturePatcher::PatchUiImageIfMatched(void* imageObj) {
    if (!enabled_ || !imageObj || !api_ || !members_ || !config_ || !members_->mUiImageGetMainTexture) {
        return;
    }

    ScopedTexSweepGuard guard;
    if (!guard.entered) {
        return;
    }

    if (!members_->klassUiImage || !api_->IsInstanceOf(imageObj, members_->klassUiImage)) {
        return;
    }

    void* texObj = nullptr;
    void* exc = nullptr;
    if (!api_->SafeRuntimeInvoke(members_->mUiImageGetMainTexture, imageObj, nullptr, texObj, exc) || exc || !texObj) {
        return;
    }

    if (!api_->IsInstanceOf(texObj, members_->klassTexture2D)) {
        return;
    }

    if (void* domain = api_->domain_get ? api_->domain_get() : nullptr) {
        (void)PatchSingleTextureInternal(domain, texObj);
    }
}

void Il2CppTexturePatcher::PatchUiRawImageIfMatched(void* rawImageObj) {
    if (!enabled_ || !rawImageObj || !api_ || !members_ || !config_ || !members_->mUiRawImageGetTexture) {
        return;
    }

    ScopedTexSweepGuard guard;
    if (!guard.entered) {
        return;
    }

    if (!members_->klassUiRawImage || !api_->IsInstanceOf(rawImageObj, members_->klassUiRawImage)) {
        return;
    }

    void* texObj = nullptr;
    void* exc = nullptr;
    if (!api_->SafeRuntimeInvoke(members_->mUiRawImageGetTexture, rawImageObj, nullptr, texObj, exc) || exc || !texObj) {
        return;
    }

    if (!api_->IsInstanceOf(texObj, members_->klassTexture2D)) {
        return;
    }

    if (void* domain = api_->domain_get ? api_->domain_get() : nullptr) {
        (void)PatchSingleTextureInternal(domain, texObj);
    }
}

void Il2CppTexturePatcher::PatchNguiWidgetIfMatched(void* widgetObj, bool isUiTexture) {
    if (!enabled_ || !widgetObj || !api_ || !members_ || !config_) {
        return;
    }

    void* getter = isUiTexture ? members_->mUiTextureGetMainTexture : members_->mUiSpriteGetMainTexture;
    if (!getter) {
        return;
    }

    ScopedTexSweepGuard guard;
    if (!guard.entered) {
        return;
    }

    void* expectedClass = isUiTexture ? members_->klassUiTexture : members_->klassUiSprite;
    if (!expectedClass || !api_->IsInstanceOf(widgetObj, expectedClass)) {
        return;
    }

    void* texObj = nullptr;
    void* exc = nullptr;
    if (!api_->SafeRuntimeInvoke(getter, widgetObj, nullptr, texObj, exc) || exc || !texObj) {
        return;
    }

    if (!api_->IsInstanceOf(texObj, members_->klassTexture2D)) {
        return;
    }

    if (void* domain = api_->domain_get ? api_->domain_get() : nullptr) {
        (void)PatchSingleTextureInternal(domain, texObj);
    }
}

bool Il2CppTexturePatcher::PatchSingleTextureInternal(void* domain, void* texObj) {
    if (!domain || !texObj) {
        return false;
    }

    int32_t instanceId = ReadObjectInstanceId(texObj);
    if (instanceId != 0) {
        std::lock_guard<std::mutex> lock(mutex_);
        if (patchedInstanceIds_.find(instanceId) != patchedInstanceIds_.end() ||
            failedInstanceIds_.find(instanceId) != failedInstanceIds_.end() ||
            ignoredInstanceIds_.find(instanceId) != ignoredInstanceIds_.end()) {
            return false;
        }
    }

    std::string texName = ReadObjectName(texObj);
    if (texName.empty()) {
        return false;
    }

    int32_t texW = 0;
    int32_t texH = 0;
    if (!ReadTextureDimensions(texObj, texW, texH) || texW <= 0 || texH <= 0) {
        return false;
    }

    const afu::TextureMappingEntry* rule = afu::FindTextureMapping(*config_, texName, texW, texH);
    if (!rule) {
        if (instanceId != 0) {
            std::lock_guard<std::mutex> lock(mutex_);
            ignoredInstanceIds_.insert(instanceId);
        }
        return false;
    }

    std::vector<uint8_t> pngBytes;
    if (!LoadPngBytesCached(rule->image_file, pngBytes)) {
        if (instanceId != 0) {
            std::lock_guard<std::mutex> lock(mutex_);
            failedInstanceIds_.insert(instanceId);
        }
        return false;
    }

    std::string swapMethod;
    int32_t afterW = 0;
    int32_t afterH = 0;
    if (!ReplaceTexturePixelsInPlace(domain, texObj, pngBytes, swapMethod, afterW, afterH)) {
        if (instanceId != 0) {
            std::lock_guard<std::mutex> lock(mutex_);
            failedInstanceIds_.insert(instanceId);
        }
        if (logger_) {
            logger_->Warn("TEX_PATCHER", "Failed to swap texture \"" + texName + "\" (" +
                std::to_string(texW) + "x" + std::to_string(texH) + ", after=" +
                std::to_string(afterW) + "x" + std::to_string(afterH) + ") -> \"" + rule->image_file + "\"");
        }
        return false;
    }

    {
        std::lock_guard<std::mutex> lock(mutex_);
        if (instanceId != 0) {
            patchedInstanceIds_.insert(instanceId);
        }
        matchedRuleKeys_.insert(MakeRuleKey(*rule));
    }

    if (logger_) {
        logger_->Info("TEX_PATCHER", "[TEX SWAP] \"" + texName + "\" (" +
            std::to_string(texW) + "x" + std::to_string(texH) + " -> " +
            std::to_string(afterW) + "x" + std::to_string(afterH) + ") -> \"" +
            rule->image_file + "\" (" + std::to_string(pngBytes.size()) + " bytes, " + swapMethod + ")");
    }
    return true;
}

bool Il2CppTexturePatcher::LoadPngBytesCached(const std::string& relImageFile, std::vector<uint8_t>& outBytes) {
    {
        std::lock_guard<std::mutex> lock(mutex_);
        auto it = pngCache_.find(relImageFile);
        if (it != pngCache_.end()) {
            outBytes = it->second;
            return true;
        }
        if (missingPngLogged_.find(relImageFile) != missingPngLogged_.end()) {
            return false;
        }
    }

    std::wstring resolvedPath = afu::ResolvePathRelativeToBase(gameDirW_, relImageFile);
    std::vector<uint8_t> bytes;
    std::string err;
    if (!afu::ReadBinaryFileBytes(resolvedPath, bytes, err)) {
        std::lock_guard<std::mutex> lock(mutex_);
        missingPngLogged_.insert(relImageFile);
        if (logger_) {
            logger_->Warn("TEX_PATCHER", "Cannot read replacement PNG \"" + relImageFile + "\": " + err);
        }
        return false;
    }

    std::lock_guard<std::mutex> lock(mutex_);
    pngCache_[relImageFile] = bytes;
    outBytes = std::move(bytes);
    return true;
}

bool Il2CppTexturePatcher::ReplaceTexturePixelsInPlace(
    void* domain,
    void* tex2dObj,
    const std::vector<uint8_t>& pngBytes,
    std::string& outMethod,
    int32_t& outAfterW,
    int32_t& outAfterH) {
    outAfterW = 0;
    outAfterH = 0;
    if (!domain || !tex2dObj || pngBytes.empty()) {
        return false;
    }

    int32_t origFilterMode = -1;
    int32_t origWrapMode = -1;
    bool hasFilter = ReadTextureIntProp(members_->mTextureGetFilterMode, tex2dObj, origFilterMode);
    bool hasWrap = ReadTextureIntProp(members_->mTextureGetWrapMode, tex2dObj, origWrapMode);

    int32_t expectedW = 0;
    int32_t expectedH = 0;
    TryReadPngHeaderSize(pngBytes, expectedW, expectedH);

    auto tryLoadImageOverloads = [&](void* pngArray, const char* stageTag) -> bool {
        if (!pngArray) {
            return false;
        }

        auto checkResult = [&](const char* methodLabel, void* res, void* exc) -> bool {
            if (exc) {
                if (logger_) {
                    logger_->Warn("TEX_PATCHER", std::string(methodLabel) + " (" + stageTag + ") threw: " + api_->FormatException(exc));
                }
                return false;
            }
            bool ok = false;
            if (!res || !api_->ReadBoxedBool(res, ok) || !ok) {
                return false;
            }

            int32_t wNow = 0;
            int32_t hNow = 0;
            ReadTextureDimensions(tex2dObj, wNow, hNow);
            outAfterW = wNow;
            outAfterH = hNow;

            if (expectedW > 0 && expectedH > 0 && (wNow != expectedW || hNow != expectedH)) {
                if (logger_) {
                    logger_->Debug("TEX_PATCHER", std::string(methodLabel) + " (" + stageTag + ") returned true but texture became " +
                        std::to_string(wNow) + "x" + std::to_string(hNow) + " (expected " +
                        std::to_string(expectedW) + "x" + std::to_string(expectedH) + ").");
                }
                return false;
            }

            outMethod = std::string(methodLabel) + (std::strcmp(stageTag, "direct") == 0 ? "" : (" [" + std::string(stageTag) + "]"));
            return true;
        };

        if (members_->mImageConvLoadImage3) {
            uint8_t markNonReadable = 0;
            void* args[3] = {tex2dObj, pngArray, &markNonReadable};
            void* res = nullptr;
            void* exc = nullptr;
            api_->SafeRuntimeInvoke(members_->mImageConvLoadImage3, nullptr, args, res, exc);
            if (checkResult("ImageConversion.LoadImage(3)", res, exc)) {
                return true;
            }
        }

        if (members_->mImageConvLoadImage2) {
            void* args[2] = {tex2dObj, pngArray};
            void* res = nullptr;
            void* exc = nullptr;
            api_->SafeRuntimeInvoke(members_->mImageConvLoadImage2, nullptr, args, res, exc);
            if (checkResult("ImageConversion.LoadImage(2)", res, exc)) {
                return true;
            }
        }

        if (members_->mTex2DLoadImage2) {
            uint8_t markNonReadable = 0;
            void* args[2] = {pngArray, &markNonReadable};
            void* res = nullptr;
            void* exc = nullptr;
            api_->SafeRuntimeInvoke(members_->mTex2DLoadImage2, tex2dObj, args, res, exc);
            if (checkResult("Texture2D.LoadImage(2)", res, exc)) {
                return true;
            }
        }

        if (members_->mTex2DLoadImage1) {
            void* args[1] = {pngArray};
            void* res = nullptr;
            void* exc = nullptr;
            api_->SafeRuntimeInvoke(members_->mTex2DLoadImage1, tex2dObj, args, res, exc);
            if (checkResult("Texture2D.LoadImage(1)", res, exc)) {
                return true;
            }
        }

        return false;
    };

    void* pngArray = api_->CreateManagedByteArray(domain, pngBytes.data(), pngBytes.size());
    bool swapped = tryLoadImageOverloads(pngArray, "direct");
    if (!swapped && pngArray && outAfterW == 8 && outAfterH == 8 && expectedW > 0 && expectedW != 8) {
        swapped = tryLoadImageOverloads(pngArray, "post-8x8-retry");
    }

    // Recovery 1: Switch compressed texture (e.g. DXT5 on non-multiple-of-4 dimensions like 94x94)
    // to uncompressed RGBA32 first, then retry LoadImage.
    if (!swapped && pngArray && (members_->mTex2DReinitialize4 || members_->mTex2DReinitialize2)) {
        bool unlocked = false;
        if (members_->mTex2DReinitialize4) {
            int32_t wArg = 2;
            int32_t hArg = 2;
            int32_t fmtRgba32 = 4; // TextureFormat.RGBA32
            uint8_t hasMip = 0;
            void* rArgs[4] = {&wArg, &hArg, &fmtRgba32, &hasMip};
            void* rRes = nullptr;
            void* rExc = nullptr;
            bool rOk = false;
            if (api_->SafeRuntimeInvoke(members_->mTex2DReinitialize4, tex2dObj, rArgs, rRes, rExc) &&
                !rExc && rRes && api_->ReadBoxedBool(rRes, rOk) && rOk) {
                unlocked = true;
            }
        } else if (members_->mTex2DReinitialize2) {
            int32_t wArg = 2;
            int32_t hArg = 2;
            void* rArgs[2] = {&wArg, &hArg};
            void* rRes = nullptr;
            void* rExc = nullptr;
            bool rOk = false;
            if (api_->SafeRuntimeInvoke(members_->mTex2DReinitialize2, tex2dObj, rArgs, rRes, rExc) &&
                !rExc && rRes && api_->ReadBoxedBool(rRes, rOk) && rOk) {
                unlocked = true;
            }
        }

        if (unlocked) {
            swapped = tryLoadImageOverloads(pngArray, "RGBA32-unlock");
        }
    }

    // Recovery 2: WIC decode to bottom-up RGBA32 + Reinitialize/Resize + LoadRawTextureData + Apply
    if (!swapped &&
        (members_->mTex2DLoadRawTextureData2 || members_->mTex2DLoadRawTextureData1) &&
        (members_->mTex2DApply2 || members_->mTex2DApply0)) {
        std::vector<uint8_t> rgba;
        int decW = 0;
        int decH = 0;
        std::string decErr;
        if (afu::DecodePngToUnityBottomUpRgba32(pngBytes.data(), pngBytes.size(), rgba, decW, decH, decErr)) {
            int32_t curW = 0;
            int32_t curH = 0;
            ReadTextureDimensions(tex2dObj, curW, curH);

            bool sizedOk = false;
            if (members_->mTex2DReinitialize4) {
                int32_t wArg = decW;
                int32_t hArg = decH;
                int32_t fmtRgba32 = 4; // TextureFormat.RGBA32
                uint8_t hasMip = 0;
                void* rArgs[4] = {&wArg, &hArg, &fmtRgba32, &hasMip};
                void* rRes = nullptr;
                void* rExc = nullptr;
                bool rOk = false;
                if (api_->SafeRuntimeInvoke(members_->mTex2DReinitialize4, tex2dObj, rArgs, rRes, rExc) &&
                    !rExc && rRes && api_->ReadBoxedBool(rRes, rOk) && rOk) {
                    sizedOk = true;
                } else if (rExc && logger_) {
                    logger_->Warn("TEX_PATCHER", "Reinitialize(4) threw: " + api_->FormatException(rExc));
                }
            }
            if (!sizedOk && members_->mTex2DReinitialize2) {
                int32_t wArg = decW;
                int32_t hArg = decH;
                void* rArgs[2] = {&wArg, &hArg};
                void* rRes = nullptr;
                void* rExc = nullptr;
                bool rOk = false;
                if (api_->SafeRuntimeInvoke(members_->mTex2DReinitialize2, tex2dObj, rArgs, rRes, rExc) &&
                    !rExc && rRes && api_->ReadBoxedBool(rRes, rOk) && rOk) {
                    sizedOk = true;
                }
            }
            if (!sizedOk) {
                ReadTextureDimensions(tex2dObj, curW, curH);
                sizedOk = (curW == decW && curH == decH);
            }

            if (sizedOk) {
                bool rawLoaded = false;
                const char* rawMethod = "";

                if (members_->mTex2DLoadRawTextureData2) {
                    void* rawPtr = rgba.data();
                    int32_t rawLen = static_cast<int32_t>(rgba.size());
                    void* lArgs[2] = {&rawPtr, &rawLen};
                    void* lRes = nullptr;
                    void* lExc = nullptr;
                    if (api_->SafeRuntimeInvoke(members_->mTex2DLoadRawTextureData2, tex2dObj, lArgs, lRes, lExc) && !lExc) {
                        rawLoaded = true;
                        rawMethod = "WIC+LoadRawTextureData(IntPtr)";
                    } else if (lExc && logger_) {
                        logger_->Warn("TEX_PATCHER", "LoadRawTextureData(IntPtr,int) threw: " + api_->FormatException(lExc));
                    }
                }

                if (!rawLoaded && members_->mTex2DLoadRawTextureData1) {
                    if (void* rawArr = api_->CreateManagedByteArray(domain, rgba.data(), rgba.size())) {
                        void* lArgs[1] = {rawArr};
                        void* lRes = nullptr;
                        void* lExc = nullptr;
                        if (api_->SafeRuntimeInvoke(members_->mTex2DLoadRawTextureData1, tex2dObj, lArgs, lRes, lExc) && !lExc) {
                            rawLoaded = true;
                            rawMethod = "WIC+LoadRawTextureData(Byte[])";
                        } else if (lExc && logger_) {
                            logger_->Warn("TEX_PATCHER", "LoadRawTextureData(Byte[]) threw: " + api_->FormatException(lExc));
                        }
                    }
                }

                if (rawLoaded) {
                    bool applied = false;
                    void* aRes = nullptr;
                    void* aExc = nullptr;
                    if (members_->mTex2DApply2) {
                        uint8_t updateMip = 1;
                        uint8_t makeNoLongerReadable = 0;
                        void* aArgs[2] = {&updateMip, &makeNoLongerReadable};
                        if (api_->SafeRuntimeInvoke(members_->mTex2DApply2, tex2dObj, aArgs, aRes, aExc) && !aExc) {
                            applied = true;
                            outMethod = std::string(rawMethod) + "+Apply(2)";
                        }
                    } else if (members_->mTex2DApply0) {
                        if (api_->SafeRuntimeInvoke(members_->mTex2DApply0, tex2dObj, nullptr, aRes, aExc) && !aExc) {
                            applied = true;
                            outMethod = std::string(rawMethod) + "+Apply(0)";
                        }
                    }

                    if (applied) {
                        ReadTextureDimensions(tex2dObj, outAfterW, outAfterH);
                        swapped = (outAfterW == decW && outAfterH == decH);
                    }
                }
            } else if (logger_) {
                logger_->Warn("TEX_PATCHER", "WIC recovery could not resize texture to " +
                    std::to_string(decW) + "x" + std::to_string(decH));
            }
        } else if (logger_) {
            logger_->Warn("TEX_PATCHER", "WIC fallback decode failed: " + decErr);
        }
    }

    if (outAfterW <= 0 || outAfterH <= 0) {
        ReadTextureDimensions(tex2dObj, outAfterW, outAfterH);
    }

    if (swapped) {
        if (hasFilter) {
            WriteTextureIntProp(members_->mTextureSetFilterMode, tex2dObj, origFilterMode);
        }
        if (hasWrap) {
            WriteTextureIntProp(members_->mTextureSetWrapMode, tex2dObj, origWrapMode);
        }
    }

    return swapped;
}

int32_t Il2CppTexturePatcher::ReadObjectInstanceId(void* obj) const {
    if (!obj || !members_->mObjectGetInstanceId) {
        return 0;
    }
    void* res = nullptr;
    void* exc = nullptr;
    int32_t id = 0;
    if (api_->SafeRuntimeInvoke(members_->mObjectGetInstanceId, obj, nullptr, res, exc) && !exc && res) {
        api_->ReadBoxedInt32(res, id);
    }
    return id;
}

std::string Il2CppTexturePatcher::ReadObjectName(void* obj) const {
    if (!obj || !members_->mObjectGetName) {
        return {};
    }
    void* res = nullptr;
    void* exc = nullptr;
    if (!api_->SafeRuntimeInvoke(members_->mObjectGetName, obj, nullptr, res, exc) || exc || !res) {
        return {};
    }
    return api_->ReadIl2CppStringUtf8(res);
}

bool Il2CppTexturePatcher::ReadTextureDimensions(void* texObj, int32_t& outW, int32_t& outH) const {
    outW = 0;
    outH = 0;
    if (!texObj || !members_->mTextureGetWidth || !members_->mTextureGetHeight) {
        return false;
    }
    void* rW = nullptr;
    void* eW = nullptr;
    void* rH = nullptr;
    void* eH = nullptr;
    if (!api_->SafeRuntimeInvoke(members_->mTextureGetWidth, texObj, nullptr, rW, eW) || eW || !rW ||
        !api_->ReadBoxedInt32(rW, outW)) {
        return false;
    }
    if (!api_->SafeRuntimeInvoke(members_->mTextureGetHeight, texObj, nullptr, rH, eH) || eH || !rH ||
        !api_->ReadBoxedInt32(rH, outH)) {
        return false;
    }
    return true;
}

bool Il2CppTexturePatcher::ReadTextureIntProp(void* getter, void* texObj, int32_t& outVal) const {
    outVal = 0;
    if (!getter || !texObj) {
        return false;
    }
    void* res = nullptr;
    void* exc = nullptr;
    return api_->SafeRuntimeInvoke(getter, texObj, nullptr, res, exc) &&
           !exc && res && api_->ReadBoxedInt32(res, outVal);
}

void Il2CppTexturePatcher::WriteTextureIntProp(void* setter, void* texObj, int32_t val) const {
    if (!setter || !texObj) {
        return;
    }
    void* args[1] = {&val};
    void* res = nullptr;
    void* exc = nullptr;
    api_->SafeRuntimeInvoke(setter, texObj, args, res, exc);
}

} // namespace afu::il2cpp
