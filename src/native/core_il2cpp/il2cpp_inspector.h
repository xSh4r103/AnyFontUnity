#pragma once

#include <atomic>
#include <mutex>
#include <string>
#include <unordered_set>

#include "afu_contracts.h"
#include "afu_logger.h"
#include "il2cpp_api.h"

namespace afu::il2cpp {

struct ResolvedUnityMembers {
    void* klassObject = nullptr;
    void* mObjectGetName = nullptr;
    void* mObjectSetName = nullptr;
    void* mObjectSetHideFlags = nullptr;
    void* mObjectGetInstanceId = nullptr;

    void* klassFontEngine = nullptr;
    void* mFontEngineInitialize = nullptr;

    void* klassMaterial = nullptr;
    void* mMaterialGetShader = nullptr;
    void* mMaterialSetShader = nullptr;
    void* mMaterialCtorClone = nullptr;
    void* mMaterialHasProperty = nullptr;
    void* mMaterialGetFloat = nullptr;
    void* mMaterialSetFloat = nullptr;
    void* mMaterialGetColor = nullptr;
    void* mMaterialSetColor = nullptr;
    void* mMaterialGetTexture = nullptr;
    void* mMaterialSetTexture = nullptr;
    void* mMaterialIsKeywordEnabled = nullptr;
    void* mMaterialEnableKeyword = nullptr;

    void* klassTmpText = nullptr;
    void* mTmpTextGetFont = nullptr;
    void* mTmpTextSetFont = nullptr;
    void* mTmpTextGetText = nullptr;
    void* mTmpTextGetColor = nullptr;
    void* mTmpTextGetSharedMaterial = nullptr;
    void* mTmpTextSetSharedMaterial = nullptr;
    void* mTmpTextSetFontMaterial = nullptr;
    void* mTmpTextSetAllDirty = nullptr;
    void* mTmpTextForceMeshUpdate2 = nullptr;
    void* mTmpTextForceMeshUpdate0 = nullptr;

    void* klassTextMeshProUGUI = nullptr;
    void* mUguiOnEnable = nullptr;
    void* mUguiAwake = nullptr;
    void* mUguiOnPreRenderCanvas = nullptr;
    void* mUguiUpdateMaterial = nullptr;

    void* klassTextMeshPro = nullptr;
    void* mTmp3dOnEnable = nullptr;
    void* mTmp3dAwake = nullptr;
    void* mTmp3dOnPreRenderObject = nullptr;
    void* mTmp3dUpdateMaterial = nullptr;

    void* klassTmpFontAsset = nullptr;
    void* mTmpFontReadDef = nullptr;

    void* klassTextCoreFontAsset = nullptr;
    void* mTextCoreFontReadDef = nullptr;
    void* klassTextCoreSettings = nullptr;
    void* mTextCoreSettingsGetDefaultFont = nullptr;
    void* mTextCoreSettingsSetDefaultFont = nullptr;

    void* klassUiElementsTextUtilities = nullptr;
    void* mUitkGetFontAsset = nullptr;

    void* klassTmpSettings = nullptr;
    void* mTmpSettingsGetInstance = nullptr;
    void* mTmpSettingsGetDefaultFont = nullptr;
    void* mTmpSettingsSetDefaultFont = nullptr;
    void* mTmpSettingsGetFallbackFonts = nullptr;

    void* klassUiText = nullptr;
    void* mUiTextOnEnable = nullptr;
    void* mUiTextOnPopulateMesh = nullptr;
    void* mUiTextGetFont = nullptr;
    void* mUiTextSetFont = nullptr;
    void* mUiTextGetFontSize = nullptr;
    void* mUiTextSetFontSize = nullptr;
    void* mUiTextGetLineSpacing = nullptr;
    void* mUiTextSetLineSpacing = nullptr;
    void* mUiTextGetResizeBestFit = nullptr;
    void* mUiTextGetResizeMinSize = nullptr;
    void* mUiTextSetResizeMinSize = nullptr;
    void* mUiTextGetResizeMaxSize = nullptr;
    void* mUiTextSetResizeMaxSize = nullptr;
    void* mUiTextSetAllDirty = nullptr;
    void* mUiTextFontTextureChanged = nullptr;

    void* klassTextMesh = nullptr;
    void* mTextMeshGetFont = nullptr;
    void* mTextMeshSetFont = nullptr;
    void* mTextMeshSetText = nullptr;
    void* mTextMeshGetFontSize = nullptr;
    void* mTextMeshSetFontSize = nullptr;
    void* mTextMeshGetCharSize = nullptr;
    void* mTextMeshSetCharSize = nullptr;
    void* mTextMeshGetLineSpacing = nullptr;
    void* mTextMeshSetLineSpacing = nullptr;

    void* klassFont = nullptr;
    void* mFontGetFontSize = nullptr;
    void* mFontGetLineHeight = nullptr;
    void* mFontGetMaterial = nullptr;

    void* klassTexture = nullptr;
    void* mTextureGetWidth = nullptr;
    void* mTextureGetHeight = nullptr;
    void* mTextureGetFilterMode = nullptr;
    void* mTextureSetFilterMode = nullptr;
    void* mTextureGetWrapMode = nullptr;
    void* mTextureSetWrapMode = nullptr;

    void* klassTexture2D = nullptr;
    void* mTex2DLoadImage2 = nullptr;
    void* mTex2DLoadImage1 = nullptr;
    void* mTex2DReinitialize4 = nullptr;
    void* mTex2DReinitialize2 = nullptr;
    void* mTex2DLoadRawTextureData1 = nullptr;
    void* mTex2DLoadRawTextureData2 = nullptr;
    void* mTex2DApply2 = nullptr;
    void* mTex2DApply0 = nullptr;

    void* klassImageConversion = nullptr;
    void* mImageConvLoadImage3 = nullptr;
    void* mImageConvLoadImage2 = nullptr;

    void* klassResources = nullptr;
    void* mResourcesFindObjectsOfTypeAll = nullptr;
    void* mResourcesLoad2 = nullptr;
    void* mResourcesLoad1 = nullptr;

    void* klassSprite = nullptr;
    void* mSpriteGetTexture = nullptr;

    void* klassCanvas = nullptr;
    void* mCanvasSendWillRenderCanvases = nullptr;
    void* klassUiImage = nullptr;
    void* mUiImageOnEnable = nullptr;
    void* mUiImageSetSprite = nullptr;
    void* mUiImageGetMainTexture = nullptr;
    void* klassUiRawImage = nullptr;
    void* mUiRawImageOnEnable = nullptr;
    void* mUiRawImageSetTexture = nullptr;
    void* mUiRawImageGetTexture = nullptr;
    void* klassUiSprite = nullptr;
    void* mUiSpriteOnInit = nullptr;
    void* mUiSpriteGetMainTexture = nullptr;
    void* klassUiTexture = nullptr;
    void* mUiTextureOnInit = nullptr;
    void* mUiTextureGetMainTexture = nullptr;
    void* klassUiPanel = nullptr;
    void* mUiPanelLateUpdate = nullptr;

    struct NguiFontClassMembers {
        void* klass = nullptr;
        void* mGetDefaultSize = nullptr;
        void* mSetDefaultSize = nullptr;
        void* mGetDynamicFont = nullptr;
        void* mSetDynamicFont = nullptr;
        void* mSetAtlas = nullptr;
        void* mSetMaterial = nullptr;
        void* mMarkAsChanged = nullptr;
    };

    NguiFontClassMembers nguiFont;
    NguiFontClassMembers nguiFontSO;

    void* klassUiLabel = nullptr;
    void* mUiLabelOnInit = nullptr;
    void* mUiLabelProcessText2 = nullptr;
    void* mUiLabelGetBitmapFont = nullptr;
    void* mUiLabelSetBitmapFont = nullptr;
    void* mUiLabelGetTrueTypeFont = nullptr;
    void* mUiLabelSetTrueTypeFont = nullptr;
    void* mUiLabelGetFontSize = nullptr;
    void* mUiLabelSetFontSize = nullptr;
    void* mUiLabelGetSpacingY = nullptr;
    void* mUiLabelSetSpacingY = nullptr;
    void* mUiLabelMarkAsChanged = nullptr;
};

class Il2CppRuntimeInspector {
public:
    void Initialize(
        const Il2CppApi* api,
        const ResolvedUnityMembers* members,
        afu::Logger* logger,
        std::wstring inspectJsonPath,
        std::string processName);

    void ScanTmpSettingsOnce();
    void OnTmpTextComponent(void* textComponent);
    void OnTmpFontAsset(void* fontAsset, const char* defaultEngine);
    void OnLegacyUiTextComponent(void* uiText);
    void OnLegacyTextMeshComponent(void* textMesh);
    void OnLegacyFont(void* fontObj);
    void OnNguiFont(void* nguiFontObj);

    const ResolvedUnityMembers* Members() const { return members_; }
    const Il2CppApi* Api() const { return api_; }

private:
    bool TryMarkPtrSeen(void* ptr);
    bool RecordDetectedFont(afu::DetectedRuntimeFont font);
    std::string ReadObjectName(void* obj) const;
    std::string ReadMaterialShaderName(void* materialObj) const;
    int ReadListCount(void* listObj) const;
    void InspectFontAssetMetadata(void* fontAsset, const char* defaultEngine, afu::DetectedRuntimeFont& outFont) const;

    const Il2CppApi* api_ = nullptr;
    const ResolvedUnityMembers* members_ = nullptr;
    afu::Logger* logger_ = nullptr;
    std::wstring inspectJsonPath_;

    std::mutex mutex_;
    std::atomic<bool> settingsScanned_{false};
    std::unordered_set<void*> seenPtrs_;
    std::unordered_set<std::string> seenKeys_;
    afu::InspectReport report_;
};

void ResolveUnityMembers(const Il2CppApi& api, void* domain, ResolvedUnityMembers& out, afu::Logger& logger);

} // namespace afu::il2cpp
