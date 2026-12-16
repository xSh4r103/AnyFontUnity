#pragma once

#include <cstdint>
#include <mutex>
#include <string>
#include <unordered_map>
#include <unordered_set>
#include <vector>

#include "afu_contracts.h"
#include "afu_logger.h"
#include "il2cpp_api.h"
#include "il2cpp_inspector.h"

namespace afu::il2cpp {

class Il2CppTexturePatcher {
public:
    void Initialize(
        const Il2CppApi* api,
        const ResolvedUnityMembers* members,
        afu::Logger* logger,
        const afu::RuntimeConfig* config,
        std::wstring gameDirW);

    bool IsEnabled() const { return enabled_; }

    /// Must be called on the Unity main thread (inside a Unity lifecycle hook).
    void SweepLoadedTexturesIfNeeded(bool force = false);
    void PatchTextureIfMatched(void* texObj);
    void PatchSpriteTextureIfMatched(void* spriteObj);
    void PatchUiImageIfMatched(void* imageObj);
    void PatchUiRawImageIfMatched(void* rawImageObj);
    void PatchNguiWidgetIfMatched(void* widgetObj, bool isUiTexture);

private:
    bool PatchSingleTextureInternal(void* domain, void* texObj);
    bool LoadPngBytesCached(const std::string& relImageFile, std::vector<uint8_t>& outBytes);
    bool ReplaceTexturePixelsInPlace(
        void* domain,
        void* tex2dObj,
        const std::vector<uint8_t>& pngBytes,
        std::string& outMethod,
        int32_t& outAfterW,
        int32_t& outAfterH);
    int32_t ReadObjectInstanceId(void* obj) const;
    std::string ReadObjectName(void* obj) const;
    bool ReadTextureDimensions(void* texObj, int32_t& outW, int32_t& outH) const;
    bool ReadTextureIntProp(void* getter, void* texObj, int32_t& outVal) const;
    void WriteTextureIntProp(void* setter, void* texObj, int32_t val) const;

    const Il2CppApi* api_ = nullptr;
    const ResolvedUnityMembers* members_ = nullptr;
    afu::Logger* logger_ = nullptr;
    const afu::RuntimeConfig* config_ = nullptr;
    std::wstring gameDirW_;
    bool enabled_ = false;
    size_t enabledRuleCount_ = 0;

    std::mutex mutex_;
    uint64_t lastSweepTickMs_ = 0;
    void* cachedTex2DTypeObj_ = nullptr;
    std::unordered_set<int32_t> patchedInstanceIds_;
    std::unordered_set<int32_t> failedInstanceIds_;
    std::unordered_set<int32_t> ignoredInstanceIds_;
    std::unordered_set<std::string> matchedRuleKeys_;
    std::unordered_map<std::string, std::vector<uint8_t>> pngCache_;
    std::unordered_set<std::string> missingPngLogged_;
};

} // namespace afu::il2cpp
