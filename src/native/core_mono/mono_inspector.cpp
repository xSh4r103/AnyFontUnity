#include "mono_inspector.h"

#include <cstdio>
#include <cstring>

namespace afu::mono {

namespace {

thread_local bool t_inInspector = false;

struct ReentrancyGuard {
    bool active = false;
    ReentrancyGuard() {
        if (!t_inInspector) {
            t_inInspector = true;
            active = true;
        }
    }
    ~ReentrancyGuard() {
        if (active) {
            t_inInspector = false;
        }
    }
};

std::string PtrToHex(void* ptr) {
    char buf[32]{};
    std::snprintf(buf, sizeof(buf), "0x%p", ptr);
    return std::string(buf);
}

void* SafeInvokeInstanceOrStatic(const MonoApi& api, void* method, void* preferredInstance) {
    if (!method) {
        return nullptr;
    }
    void* res = nullptr;
    void* exc = nullptr;
    if (preferredInstance) {
        if (api.SafeRuntimeInvoke(method, preferredInstance, nullptr, res, exc) && !exc && res) {
            return res;
        }
    }
    res = nullptr;
    exc = nullptr;
    if (api.SafeRuntimeInvoke(method, nullptr, nullptr, res, exc) && !exc && res) {
        return res;
    }
    return nullptr;
}

} // namespace

void ResolveMonoUnityMembers(const MonoApi& api, ResolvedMonoUnityMembers& out, afu::Logger& logger) {
    out = ResolvedMonoUnityMembers{};

    out.klassObject = api.FindClass({"UnityEngine"}, "Object");
    if (out.klassObject) {
        out.mObjectGetName = api.FindMethod(out.klassObject, "get_name", 0);
        out.mObjectSetName = api.FindMethod(out.klassObject, "set_name", 1);
        out.mObjectSetHideFlags = api.FindMethod(out.klassObject, "set_hideFlags", 1);
        out.mObjectGetInstanceId = api.FindMethod(out.klassObject, "GetInstanceID", 0);
    }

    out.klassFontEngine = api.FindClass({"UnityEngine.TextCore.LowLevel", "UnityEngine.TextCore"}, "FontEngine");
    if (out.klassFontEngine) {
        out.mFontEngineInitialize = api.FindMethod(out.klassFontEngine, "InitializeFontEngine", 0);
    }

    out.klassMaterial = api.FindClass({"UnityEngine"}, "Material");
    if (out.klassMaterial) {
        out.mMaterialGetShader = api.FindMethod(out.klassMaterial, "get_shader", 0);
        out.mMaterialSetShader = api.FindMethod(out.klassMaterial, "set_shader", 1);
        out.mMaterialCtorClone = api.FindMethodBySignature(out.klassMaterial, ".ctor", 1, "Material");
        out.mMaterialHasProperty = api.FindMethodBySignature(out.klassMaterial, "HasProperty", 1, "String");
        out.mMaterialGetFloat = api.FindMethodBySignature(out.klassMaterial, "GetFloat", 1, "String");
        out.mMaterialSetFloat = api.FindMethodBySignature(out.klassMaterial, "SetFloat", 2, "String");
        out.mMaterialGetColor = api.FindMethodBySignature(out.klassMaterial, "GetColor", 1, "String");
        out.mMaterialSetColor = api.FindMethodBySignature(out.klassMaterial, "SetColor", 2, "String");
        out.mMaterialGetTexture = api.FindMethodBySignature(out.klassMaterial, "GetTexture", 1, "String");
        out.mMaterialSetTexture = api.FindMethodBySignature(out.klassMaterial, "SetTexture", 2, "String");
        out.mMaterialIsKeywordEnabled = api.FindMethodBySignature(out.klassMaterial, "IsKeywordEnabled", 1, "String");
        out.mMaterialEnableKeyword = api.FindMethodBySignature(out.klassMaterial, "EnableKeyword", 1, "String");
    }

    out.klassTmpText = api.FindClass({"TMPro"}, "TMP_Text");
    if (out.klassTmpText) {
        out.mTmpTextGetFont = api.FindMethod(out.klassTmpText, "get_font", 0);
        out.mTmpTextSetFont = api.FindMethod(out.klassTmpText, "set_font", 1);
        out.mTmpTextGetText = api.FindMethod(out.klassTmpText, "get_text", 0);
        out.mTmpTextGetColor = api.FindMethod(out.klassTmpText, "get_color", 0);
        out.mTmpTextGetSharedMaterial = api.FindMethod(out.klassTmpText, "get_fontSharedMaterial", 0);
        out.mTmpTextSetSharedMaterial = api.FindMethod(out.klassTmpText, "set_fontSharedMaterial", 1);
        out.mTmpTextSetFontMaterial = api.FindMethod(out.klassTmpText, "set_fontMaterial", 1);
        out.mTmpTextSetAllDirty = api.FindMethod(out.klassTmpText, "SetAllDirty", 0);
        if (!out.mTmpTextSetAllDirty) {
            out.mTmpTextSetAllDirty = api.FindMethod(out.klassTmpText, "SetVerticesDirty", 0);
        }
        out.mTmpTextForceMeshUpdate2 = api.FindMethod(out.klassTmpText, "ForceMeshUpdate", 2);
        out.mTmpTextForceMeshUpdate0 = api.FindMethod(out.klassTmpText, "ForceMeshUpdate", 0);
    }

    out.klassTextMeshProUGUI = api.FindClass({"TMPro"}, "TextMeshProUGUI");
    if (out.klassTextMeshProUGUI) {
        out.mUguiOnEnable = api.FindMethod(out.klassTextMeshProUGUI, "OnEnable", 0);
        out.mUguiAwake = api.FindMethod(out.klassTextMeshProUGUI, "Awake", 0);
        out.mUguiOnPreRenderCanvas = api.FindMethod(out.klassTextMeshProUGUI, "OnPreRenderCanvas", 0);
        out.mUguiUpdateMaterial = api.FindMethod(out.klassTextMeshProUGUI, "UpdateMaterial", 0);
    }

    out.klassTextMeshPro = api.FindClass({"TMPro"}, "TextMeshPro");
    if (out.klassTextMeshPro) {
        out.mTmp3dOnEnable = api.FindMethod(out.klassTextMeshPro, "OnEnable", 0);
        out.mTmp3dAwake = api.FindMethod(out.klassTextMeshPro, "Awake", 0);
        out.mTmp3dOnPreRenderObject = api.FindMethod(out.klassTextMeshPro, "OnPreRenderObject", 0);
        out.mTmp3dUpdateMaterial = api.FindMethod(out.klassTextMeshPro, "UpdateMaterial", 0);
    }

    out.klassTmpFontAsset = api.FindClass({"TMPro"}, "TMP_FontAsset");
    if (out.klassTmpFontAsset) {
        out.mTmpFontReadDef = api.FindMethod(out.klassTmpFontAsset, "ReadFontAssetDefinition", 0);
        if (!out.mTmpFontReadDef) {
            out.mTmpFontReadDef = api.FindMethod(out.klassTmpFontAsset, "ReadFontDefinition", 0);
        }
    }

    out.klassTextCoreFontAsset = api.FindClass({"UnityEngine.TextCore.Text"}, "FontAsset");
    if (out.klassTextCoreFontAsset) {
        out.mTextCoreFontReadDef = api.FindMethod(out.klassTextCoreFontAsset, "ReadFontAssetDefinition", 0);
    }

    out.klassTextCoreSettings = api.FindClass({"UnityEngine.TextCore.Text"}, "TextSettings");
    if (out.klassTextCoreSettings) {
        out.mTextCoreSettingsGetDefaultFont = api.FindMethod(out.klassTextCoreSettings, "get_defaultFontAsset", 0);
        out.mTextCoreSettingsSetDefaultFont = api.FindMethod(out.klassTextCoreSettings, "set_defaultFontAsset", 1);
    }

    out.klassUiElementsTextUtilities = api.FindClass({"UnityEngine.UIElements"}, "TextUtilities");
    if (out.klassUiElementsTextUtilities) {
        void* m = api.FindMethodBySignature(out.klassUiElementsTextUtilities, "GetFontAsset", 1, "VisualElement");
        if (!m) {
            m = api.FindMethod(out.klassUiElementsTextUtilities, "GetFontAsset", 1);
        }
        if (m) {
            void* retClass = api.GetMethodReturnClass(m);
            const char* retName = (retClass && api.class_get_name) ? api.class_get_name(retClass) : nullptr;
            if ((retClass && retClass == out.klassTextCoreFontAsset) ||
                (retName && std::strcmp(retName, "FontAsset") == 0)) {
                out.mUitkGetFontAsset = m;
            }
        }
    }

    out.klassTmpSettings = api.FindClass({"TMPro"}, "TMP_Settings");
    if (out.klassTmpSettings) {
        out.mTmpSettingsGetInstance = api.FindMethod(out.klassTmpSettings, "get_instance", 0);
        if (!out.mTmpSettingsGetInstance) {
            out.mTmpSettingsGetInstance = api.FindMethod(out.klassTmpSettings, "GetSettings", 0);
        }
        out.mTmpSettingsGetDefaultFont = api.FindMethod(out.klassTmpSettings, "get_defaultFontAsset", 0);
        out.mTmpSettingsSetDefaultFont = api.FindMethod(out.klassTmpSettings, "set_defaultFontAsset", 1);
        out.mTmpSettingsGetFallbackFonts = api.FindMethod(out.klassTmpSettings, "get_fallbackFontAssets", 0);
    }

    out.klassUiText = api.FindClass({"UnityEngine.UI"}, "Text");
    if (out.klassUiText) {
        out.mUiTextOnEnable = api.FindMethod(out.klassUiText, "OnEnable", 0);
        out.mUiTextOnPopulateMesh = api.FindMethod(out.klassUiText, "OnPopulateMesh", 1);
        out.mUiTextGetFont = api.FindMethod(out.klassUiText, "get_font", 0);
        out.mUiTextSetFont = api.FindMethod(out.klassUiText, "set_font", 1);
        out.mUiTextGetFontSize = api.FindMethod(out.klassUiText, "get_fontSize", 0);
        out.mUiTextSetFontSize = api.FindMethod(out.klassUiText, "set_fontSize", 1);
        out.mUiTextGetLineSpacing = api.FindMethod(out.klassUiText, "get_lineSpacing", 0);
        out.mUiTextSetLineSpacing = api.FindMethod(out.klassUiText, "set_lineSpacing", 1);
        out.mUiTextGetResizeBestFit = api.FindMethod(out.klassUiText, "get_resizeTextForBestFit", 0);
        out.mUiTextGetResizeMinSize = api.FindMethod(out.klassUiText, "get_resizeTextMinSize", 0);
        out.mUiTextSetResizeMinSize = api.FindMethod(out.klassUiText, "set_resizeTextMinSize", 1);
        out.mUiTextGetResizeMaxSize = api.FindMethod(out.klassUiText, "get_resizeTextMaxSize", 0);
        out.mUiTextSetResizeMaxSize = api.FindMethod(out.klassUiText, "set_resizeTextMaxSize", 1);
        out.mUiTextSetAllDirty = api.FindMethod(out.klassUiText, "SetAllDirty", 0);
        if (!out.mUiTextSetAllDirty) {
            out.mUiTextSetAllDirty = api.FindMethod(out.klassUiText, "SetVerticesDirty", 0);
        }
        out.mUiTextFontTextureChanged = api.FindMethod(out.klassUiText, "FontTextureChanged", 0);
    }

    out.klassTextMesh = api.FindClass({"UnityEngine"}, "TextMesh");
    if (out.klassTextMesh) {
        out.mTextMeshGetFont = api.FindMethod(out.klassTextMesh, "get_font", 0);
        out.mTextMeshSetFont = api.FindMethod(out.klassTextMesh, "set_font", 1);
        out.mTextMeshSetText = api.FindMethod(out.klassTextMesh, "set_text", 1);
        out.mTextMeshGetFontSize = api.FindMethod(out.klassTextMesh, "get_fontSize", 0);
        out.mTextMeshSetFontSize = api.FindMethod(out.klassTextMesh, "set_fontSize", 1);
        out.mTextMeshGetCharSize = api.FindMethod(out.klassTextMesh, "get_characterSize", 0);
        out.mTextMeshSetCharSize = api.FindMethod(out.klassTextMesh, "set_characterSize", 1);
        out.mTextMeshGetLineSpacing = api.FindMethod(out.klassTextMesh, "get_lineSpacing", 0);
        out.mTextMeshSetLineSpacing = api.FindMethod(out.klassTextMesh, "set_lineSpacing", 1);
    }

    out.klassFont = api.FindClass({"UnityEngine"}, "Font");
    if (out.klassFont) {
        out.mFontGetFontSize = api.FindMethod(out.klassFont, "get_fontSize", 0);
        out.mFontGetLineHeight = api.FindMethod(out.klassFont, "get_lineHeight", 0);
        out.mFontGetMaterial = api.FindMethod(out.klassFont, "get_material", 0);
    }

    out.klassTexture = api.FindClass({"UnityEngine"}, "Texture");
    if (out.klassTexture) {
        out.mTextureGetWidth = api.FindMethod(out.klassTexture, "get_width", 0);
        out.mTextureGetHeight = api.FindMethod(out.klassTexture, "get_height", 0);
        out.mTextureGetFilterMode = api.FindMethod(out.klassTexture, "get_filterMode", 0);
        out.mTextureSetFilterMode = api.FindMethod(out.klassTexture, "set_filterMode", 1);
        out.mTextureGetWrapMode = api.FindMethod(out.klassTexture, "get_wrapMode", 0);
        out.mTextureSetWrapMode = api.FindMethod(out.klassTexture, "set_wrapMode", 1);
    }

    out.klassTexture2D = api.FindClass({"UnityEngine"}, "Texture2D");
    if (out.klassTexture2D) {
        out.mTex2DLoadImage2 = api.FindMethodByParamTypes(out.klassTexture2D, "LoadImage", {"Byte[]", "Boolean"});
        if (!out.mTex2DLoadImage2) {
            out.mTex2DLoadImage2 = api.FindMethodBySignature(out.klassTexture2D, "LoadImage", 2, "Byte[]");
        }
        out.mTex2DLoadImage1 = api.FindMethodByParamTypes(out.klassTexture2D, "LoadImage", {"Byte[]"});
        if (!out.mTex2DLoadImage1) {
            out.mTex2DLoadImage1 = api.FindMethodBySignature(out.klassTexture2D, "LoadImage", 1, "Byte[]");
        }
        out.mTex2DReinitialize4 = api.FindMethodByParamTypes(out.klassTexture2D, "Reinitialize", {"Int32", "Int32", nullptr, "Boolean"});
        if (!out.mTex2DReinitialize4) {
            out.mTex2DReinitialize4 = api.FindMethodByParamTypes(out.klassTexture2D, "Resize", {"Int32", "Int32", nullptr, "Boolean"});
        }
        if (!out.mTex2DReinitialize4) {
            out.mTex2DReinitialize4 = api.FindMethodBySignature(out.klassTexture2D, "Reinitialize", 4, "Int32");
        }
        if (!out.mTex2DReinitialize4) {
            out.mTex2DReinitialize4 = api.FindMethodBySignature(out.klassTexture2D, "Resize", 4, "Int32");
        }
        out.mTex2DReinitialize2 = api.FindMethodByParamTypes(out.klassTexture2D, "Reinitialize", {"Int32", "Int32"});
        if (!out.mTex2DReinitialize2) {
            out.mTex2DReinitialize2 = api.FindMethodByParamTypes(out.klassTexture2D, "Resize", {"Int32", "Int32"});
        }
        out.mTex2DLoadRawTextureData1 = api.FindMethodBySignature(out.klassTexture2D, "LoadRawTextureData", 1, "Byte[]");
        out.mTex2DLoadRawTextureData2 = api.FindMethodByParamTypes(out.klassTexture2D, "LoadRawTextureData", {"IntPtr", "Int32"});
        out.mTex2DApply2 = api.FindMethod(out.klassTexture2D, "Apply", 2);
        out.mTex2DApply0 = api.FindMethod(out.klassTexture2D, "Apply", 0);
    }

    out.klassImageConversion = api.FindClass({"UnityEngine"}, "ImageConversion");
    if (out.klassImageConversion) {
        out.mImageConvLoadImage3 = api.FindMethodByParamTypes(out.klassImageConversion, "LoadImage", {"Texture2D", "Byte[]", "Boolean"});
        if (!out.mImageConvLoadImage3) {
            out.mImageConvLoadImage3 = api.FindMethodBySignature(out.klassImageConversion, "LoadImage", 3, "Texture2D");
        }
        out.mImageConvLoadImage2 = api.FindMethodByParamTypes(out.klassImageConversion, "LoadImage", {"Texture2D", "Byte[]"});
    }

    out.klassResources = api.FindClass({"UnityEngine"}, "Resources");
    if (out.klassResources) {
        out.mResourcesFindObjectsOfTypeAll = api.FindMethodBySignature(out.klassResources, "FindObjectsOfTypeAll", 1, "Type");
        if (!out.mResourcesFindObjectsOfTypeAll) {
            out.mResourcesFindObjectsOfTypeAll = api.FindMethod(out.klassResources, "FindObjectsOfTypeAll", 1);
        }
        out.mResourcesLoad2 = api.FindMethodByParamTypes(out.klassResources, "Load", {"String", "Type"});
        if (!out.mResourcesLoad2) {
            out.mResourcesLoad1 = api.FindMethodByParamTypes(out.klassResources, "Load", {"String"});
        }
    }

    out.klassSprite = api.FindClass({"UnityEngine"}, "Sprite");
    if (out.klassSprite) {
        out.mSpriteGetTexture = api.FindMethod(out.klassSprite, "get_texture", 0);
    }

    out.klassCanvas = api.FindClass({"UnityEngine"}, "Canvas");
    if (out.klassCanvas) {
        out.mCanvasSendWillRenderCanvases = api.FindMethod(out.klassCanvas, "SendWillRenderCanvases", 0);
    }

    out.klassUiImage = api.FindClass({"UnityEngine.UI"}, "Image");
    if (out.klassUiImage) {
        out.mUiImageOnEnable = api.FindMethod(out.klassUiImage, "OnEnable", 0);
        out.mUiImageSetSprite = api.FindMethod(out.klassUiImage, "set_sprite", 1);
        out.mUiImageGetMainTexture = api.FindMethod(out.klassUiImage, "get_mainTexture", 0);
    }

    out.klassUiRawImage = api.FindClass({"UnityEngine.UI"}, "RawImage");
    if (out.klassUiRawImage) {
        out.mUiRawImageOnEnable = api.FindMethod(out.klassUiRawImage, "OnEnable", 0);
        out.mUiRawImageSetTexture = api.FindMethod(out.klassUiRawImage, "set_texture", 1);
        out.mUiRawImageGetTexture = api.FindMethod(out.klassUiRawImage, "get_texture", 0);
        if (!out.mUiRawImageGetTexture) {
            out.mUiRawImageGetTexture = api.FindMethod(out.klassUiRawImage, "get_mainTexture", 0);
        }
    }

    out.klassUiSprite = api.FindClass({"", "NGUI"}, "UISprite");
    if (out.klassUiSprite) {
        out.mUiSpriteOnInit = api.FindMethod(out.klassUiSprite, "OnInit", 0);
        out.mUiSpriteGetMainTexture = api.FindMethod(out.klassUiSprite, "get_mainTexture", 0);
    }

    out.klassUiTexture = api.FindClass({"", "NGUI"}, "UITexture");
    if (out.klassUiTexture) {
        out.mUiTextureOnInit = api.FindMethod(out.klassUiTexture, "OnInit", 0);
        out.mUiTextureGetMainTexture = api.FindMethod(out.klassUiTexture, "get_mainTexture", 0);
    }

    out.klassUiPanel = api.FindClass({"", "NGUI"}, "UIPanel");
    if (out.klassUiPanel) {
        out.mUiPanelLateUpdate = api.FindMethod(out.klassUiPanel, "LateUpdate", 0);
    }

    auto resolveNguiFontClass = [&](const char* className, ResolvedMonoUnityMembers::NguiFontClassMembers& dst) {
        dst.klass = api.FindClass({"", "NGUI"}, className);
        if (!dst.klass) {
            return;
        }
        dst.mGetDefaultSize = api.FindMethod(dst.klass, "get_defaultSize", 0);
        dst.mSetDefaultSize = api.FindMethod(dst.klass, "set_defaultSize", 1);
        dst.mGetDynamicFont = api.FindMethod(dst.klass, "get_dynamicFont", 0);
        dst.mSetDynamicFont = api.FindMethod(dst.klass, "set_dynamicFont", 1);
        dst.mSetAtlas = api.FindMethod(dst.klass, "set_atlas", 1);
        dst.mSetMaterial = api.FindMethod(dst.klass, "set_material", 1);
        dst.mMarkAsChanged = api.FindMethod(dst.klass, "MarkAsChanged", 0);
    };

    resolveNguiFontClass("UIFont", out.nguiFont);
    resolveNguiFontClass("NGUIFont", out.nguiFontSO);

    out.klassUiLabel = api.FindClass({"", "NGUI"}, "UILabel");
    if (out.klassUiLabel) {
        out.mUiLabelOnInit = api.FindMethod(out.klassUiLabel, "OnInit", 0);
        out.mUiLabelProcessText2 = api.FindMethod(out.klassUiLabel, "ProcessText", 2);
        out.mUiLabelGetBitmapFont = api.FindMethod(out.klassUiLabel, "get_bitmapFont", 0);
        out.mUiLabelSetBitmapFont = api.FindMethod(out.klassUiLabel, "set_bitmapFont", 1);
        if (!out.mUiLabelGetBitmapFont) {
            out.mUiLabelGetBitmapFont = api.FindMethod(out.klassUiLabel, "get_font", 0);
        }
        if (!out.mUiLabelSetBitmapFont) {
            out.mUiLabelSetBitmapFont = api.FindMethod(out.klassUiLabel, "set_font", 1);
        }
        out.mUiLabelGetTrueTypeFont = api.FindMethod(out.klassUiLabel, "get_trueTypeFont", 0);
        out.mUiLabelSetTrueTypeFont = api.FindMethod(out.klassUiLabel, "set_trueTypeFont", 1);
        out.mUiLabelGetFontSize = api.FindMethod(out.klassUiLabel, "get_fontSize", 0);
        out.mUiLabelSetFontSize = api.FindMethod(out.klassUiLabel, "set_fontSize", 1);
        out.mUiLabelGetSpacingY = api.FindMethod(out.klassUiLabel, "get_spacingY", 0);
        out.mUiLabelSetSpacingY = api.FindMethod(out.klassUiLabel, "set_spacingY", 1);
        out.mUiLabelMarkAsChanged = api.FindMethod(out.klassUiLabel, "MarkAsChanged", 0);
    }

    logger.Info("MONO_RESOLVER",
        "Classes: Object=" + PtrToHex(out.klassObject) +
        " TMP_Text=" + PtrToHex(out.klassTmpText) +
        " TMP_UGUI=" + PtrToHex(out.klassTextMeshProUGUI) +
        " TMP_3D=" + PtrToHex(out.klassTextMeshPro) +
        " TMP_FontAsset=" + PtrToHex(out.klassTmpFontAsset) +
        " TextCore.FontAsset=" + PtrToHex(out.klassTextCoreFontAsset) +
        " UITK.TextUtilities=" + PtrToHex(out.klassUiElementsTextUtilities) +
        " TMP_Settings=" + PtrToHex(out.klassTmpSettings) +
        " UI.Text=" + PtrToHex(out.klassUiText) +
        " TextMesh=" + PtrToHex(out.klassTextMesh) +
        " Font=" + PtrToHex(out.klassFont) +
        " UIFont=" + PtrToHex(out.nguiFont.klass) +
        " UILabel=" + PtrToHex(out.klassUiLabel) +
        " Texture2D=" + PtrToHex(out.klassTexture2D) +
        " ImageConversion=" + PtrToHex(out.klassImageConversion) +
        " Resources=" + PtrToHex(out.klassResources) +
        " Canvas=" + PtrToHex(out.klassCanvas) +
        " UISprite=" + PtrToHex(out.klassUiSprite));
}

void MonoRuntimeInspector::Initialize(
    const MonoApi* api,
    const ResolvedMonoUnityMembers* members,
    afu::Logger* logger,
    std::wstring inspectJsonPath,
    std::string processName) {
    api_ = api;
    members_ = members;
    logger_ = logger;
    inspectJsonPath_ = std::move(inspectJsonPath);

    std::lock_guard<std::mutex> lock(mutex_);
    seenPtrs_.clear();
    seenKeys_.clear();
    report_ = afu::InspectReport{};
    report_.schema_version = afu::kContractSchemaVersion;
    report_.process_name = std::move(processName);
    report_.backend = "mono";
    report_.arch =
#if defined(_M_X64) || defined(__x86_64__)
        "x64";
#elif defined(_M_IX86) || defined(__i386__)
        "x86";
#else
        "unknown";
#endif
}

bool MonoRuntimeInspector::TryMarkPtrSeen(void* ptr) {
    if (!ptr) {
        return false;
    }
    std::lock_guard<std::mutex> lock(mutex_);
    return seenPtrs_.insert(ptr).second;
}

bool MonoRuntimeInspector::RecordDetectedFont(afu::DetectedRuntimeFont font) {
    if (font.name.empty() || font.name.rfind("[AFU] ", 0) == 0) {
        return false;
    }

    std::string key = font.engine + "|" + font.name;
    afu::InspectReport snapshot;
    {
        std::lock_guard<std::mutex> lock(mutex_);
        if (!seenKeys_.insert(key).second) {
            return false;
        }
        report_.detected_fonts.push_back(font);
        snapshot = report_;
    }

    if (logger_) {
        char metrics[160]{};
        std::snprintf(
            metrics,
            sizeof(metrics),
            "pt=%.1f scale=%.2f lh=%.1f glyphs=%d",
            font.point_size,
            font.scale,
            font.line_height,
            font.glyph_count);
        logger_->Info(
            "INSPECT",
            "[FONT DETECTED] name=\"" + font.name + "\" norm=\"" + font.normalized_name +
            "\" engine=" + font.engine + " atlas=" + font.atlas_mode + " (" + metrics + ") shader=\"" + font.material_shader + "\"");
    }

    std::string writeErr;
    if (!afu::WriteInspectReportAtomic(inspectJsonPath_, snapshot, writeErr)) {
        if (logger_) {
            logger_->Error("INSPECT", "Failed to write inspect.json: " + writeErr);
        }
    }
    return true;
}

std::string MonoRuntimeInspector::ReadObjectName(void* obj) const {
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

std::string MonoRuntimeInspector::ReadMaterialShaderName(void* materialObj) const {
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

int MonoRuntimeInspector::ReadListCount(void* listObj) const {
    if (!api_ || !listObj || !api_->object_get_class) {
        return 0;
    }
    void* listClass = api_->object_get_class(listObj);
    if (!listClass) {
        return 0;
    }
    void* mGetCount = api_->FindMethod(listClass, "get_Count", 0);
    if (!mGetCount) {
        return 0;
    }
    void* res = nullptr;
    void* exc = nullptr;
    if (!api_->SafeRuntimeInvoke(mGetCount, listObj, nullptr, res, exc) || exc || !res) {
        return 0;
    }
    int32_t count = 0;
    return api_->ReadBoxedInt32(res, count) ? static_cast<int>(count) : 0;
}

void MonoRuntimeInspector::InspectFontAssetMetadata(void* fontAsset, const char* defaultEngine, afu::DetectedRuntimeFont& outFont) const {
    outFont = afu::DetectedRuntimeFont{};
    outFont.name = ReadObjectName(fontAsset);
    outFont.normalized_name = afu::NormalizeFontName(outFont.name);

    std::string ns = api_->GetObjectClassNamespace(fontAsset);
    if (ns == "UnityEngine.TextCore.Text") {
        outFont.engine = "textcore";
    } else {
        outFont.engine = defaultEngine ? defaultEngine : "tmp";
    }

    void* assetClass = api_->object_get_class ? api_->object_get_class(fontAsset) : nullptr;
    if (!assetClass) {
        return;
    }

    if (outFont.name.empty()) {
        void* srcFont = nullptr;
        if (void* mGetSrc = api_->FindMethod(assetClass, "get_sourceFontFile", 0)) {
            void* exc = nullptr;
            if (!api_->SafeRuntimeInvoke(mGetSrc, fontAsset, nullptr, srcFont, exc) || exc) {
                srcFont = nullptr;
            }
        }
        if (!srcFont) {
            srcFont = api_->ReadObjectFieldPtr(fontAsset, "m_SourceFontFile");
        }
        if (srcFont) {
            std::string srcName = ReadObjectName(srcFont);
            if (!srcName.empty()) {
                outFont.name = srcName;
                outFont.normalized_name = afu::NormalizeFontName(outFont.name);
            }
        }
    }

    // Atlas population mode (0 = Static, 1 = Dynamic, 2 = DynamicOS)
    if (void* mPopMode = api_->FindMethod(assetClass, "get_atlasPopulationMode", 0)) {
        void* res = nullptr;
        void* exc = nullptr;
        if (api_->SafeRuntimeInvoke(mPopMode, fontAsset, nullptr, res, exc) && !exc && res) {
            int32_t modeVal = -1;
            if (api_->ReadBoxedInt32(res, modeVal)) {
                if (modeVal == 0) outFont.atlas_mode = "static";
                else if (modeVal == 1 || modeVal == 2) outFont.atlas_mode = "dynamic";
            }
        }
    }

    // FaceInfo (boxed value type: unbox before invoking getter methods on FaceInfo)
    if (void* mGetFaceInfo = api_->FindMethod(assetClass, "get_faceInfo", 0)) {
        void* boxedFaceInfo = nullptr;
        void* exc = nullptr;
        if (api_->SafeRuntimeInvoke(mGetFaceInfo, fontAsset, nullptr, boxedFaceInfo, exc) && !exc && boxedFaceInfo) {
            void* faceClass = api_->object_get_class ? api_->object_get_class(boxedFaceInfo) : nullptr;
            void* unboxed = api_->object_unbox ? api_->object_unbox(boxedFaceInfo) : nullptr;
            if (faceClass && unboxed) {
                if (outFont.name.empty()) {
                    if (void* mFam = api_->FindMethod(faceClass, "get_familyName", 0)) {
                        void* r = nullptr;
                        void* e = nullptr;
                        if (api_->SafeRuntimeInvoke(mFam, unboxed, nullptr, r, e) && !e && r) {
                            std::string famName = api_->ReadMonoStringUtf8(r);
                            if (!famName.empty()) {
                                outFont.name = famName;
                                outFont.normalized_name = afu::NormalizeFontName(outFont.name);
                            }
                        }
                    }
                }
                if (void* mPt = api_->FindMethod(faceClass, "get_pointSize", 0)) {
                    void* r = nullptr;
                    void* e = nullptr;
                    if (api_->SafeRuntimeInvoke(mPt, unboxed, nullptr, r, e) && !e && r) {
                        api_->ReadBoxedNumberAsFloat(r, outFont.point_size);
                    }
                }
                if (void* mScale = api_->FindMethod(faceClass, "get_scale", 0)) {
                    void* r = nullptr;
                    void* e = nullptr;
                    if (api_->SafeRuntimeInvoke(mScale, unboxed, nullptr, r, e) && !e && r) {
                        api_->ReadBoxedNumberAsFloat(r, outFont.scale);
                    }
                }
                if (void* mLh = api_->FindMethod(faceClass, "get_lineHeight", 0)) {
                    void* r = nullptr;
                    void* e = nullptr;
                    if (api_->SafeRuntimeInvoke(mLh, unboxed, nullptr, r, e) && !e && r) {
                        api_->ReadBoxedNumberAsFloat(r, outFont.line_height);
                    }
                }
            }
        }
    }

    // Glyph count
    void* mGlyphTable = api_->FindMethod(assetClass, "get_glyphTable", 0);
    if (!mGlyphTable) {
        mGlyphTable = api_->FindMethod(assetClass, "get_characterTable", 0);
    }
    if (mGlyphTable) {
        void* listObj = nullptr;
        void* exc = nullptr;
        if (api_->SafeRuntimeInvoke(mGlyphTable, fontAsset, nullptr, listObj, exc) && !exc && listObj) {
            outFont.glyph_count = ReadListCount(listObj);
        }
    }

    // Material shader name (property getter first, then field fallback for TMP_Asset.material)
    void* matObj = nullptr;
    if (void* mGetMat = api_->FindMethod(assetClass, "get_material", 0)) {
        void* exc = nullptr;
        if (!api_->SafeRuntimeInvoke(mGetMat, fontAsset, nullptr, matObj, exc) || exc) {
            matObj = nullptr;
        }
    }
    if (!matObj) {
        matObj = api_->ReadObjectFieldPtr(fontAsset, "material");
    }
    if (!matObj) {
        matObj = api_->ReadObjectFieldPtr(fontAsset, "m_Material");
    }
    if (matObj) {
        outFont.material_shader = ReadMaterialShaderName(matObj);
    }
}

void MonoRuntimeInspector::ScanTmpSettingsOnce() {
    if (!api_ || !members_ || !members_->klassTmpSettings) {
        return;
    }
    bool expected = false;
    if (!settingsScanned_.compare_exchange_strong(expected, true)) {
        return;
    }

    void* settingsInstance = nullptr;
    if (members_->mTmpSettingsGetInstance) {
        void* exc = nullptr;
        if (!api_->SafeRuntimeInvoke(members_->mTmpSettingsGetInstance, nullptr, nullptr, settingsInstance, exc) || exc) {
            settingsInstance = nullptr;
        }
    }

    if (void* defFont = SafeInvokeInstanceOrStatic(*api_, members_->mTmpSettingsGetDefaultFont, settingsInstance)) {
        OnTmpFontAsset(defFont, "tmp");
    }

    if (void* listObj = SafeInvokeInstanceOrStatic(*api_, members_->mTmpSettingsGetFallbackFonts, settingsInstance)) {
        void* listClass = api_->object_get_class ? api_->object_get_class(listObj) : nullptr;
        if (listClass) {
            int count = ReadListCount(listObj);
            void* mGetItem = api_->FindMethod(listClass, "get_Item", 1);
            if (mGetItem && count > 0 && count < 512) {
                for (int i = 0; i < count; ++i) {
                    int32_t idx = i;
                    void* params[1] = {&idx};
                    void* item = nullptr;
                    void* itemExc = nullptr;
                    if (api_->SafeRuntimeInvoke(mGetItem, listObj, params, item, itemExc) && !itemExc && item) {
                        OnTmpFontAsset(item, "tmp");
                    }
                }
            }
        }
    }
}

void MonoRuntimeInspector::OnTmpTextComponent(void* textComponent) {
    if (!api_ || !members_ || !textComponent || !members_->mTmpTextGetFont) {
        return;
    }
    if (members_->klassTmpText && !api_->IsInstanceOf(textComponent, members_->klassTmpText)) {
        return;
    }

    ScanTmpSettingsOnce();

    void* fontAsset = nullptr;
    void* exc = nullptr;
    if (api_->SafeRuntimeInvoke(members_->mTmpTextGetFont, textComponent, nullptr, fontAsset, exc) && !exc && fontAsset) {
        OnTmpFontAsset(fontAsset, "tmp");
    }
}

void MonoRuntimeInspector::OnTmpFontAsset(void* fontAsset, const char* defaultEngine) {
    if (!api_ || !members_ || !fontAsset) {
        return;
    }
    ReentrancyGuard guard;
    if (!guard.active) {
        return;
    }
    if (!TryMarkPtrSeen(fontAsset)) {
        return;
    }

    afu::DetectedRuntimeFont font;
    InspectFontAssetMetadata(fontAsset, defaultEngine, font);
    RecordDetectedFont(std::move(font));
}

void MonoRuntimeInspector::OnLegacyUiTextComponent(void* uiText) {
    if (!api_ || !members_ || !uiText || !members_->mUiTextGetFont) {
        return;
    }
    if (members_->klassUiText && !api_->IsInstanceOf(uiText, members_->klassUiText)) {
        return;
    }

    void* fontObj = nullptr;
    void* exc = nullptr;
    if (api_->SafeRuntimeInvoke(members_->mUiTextGetFont, uiText, nullptr, fontObj, exc) && !exc && fontObj) {
        OnLegacyFont(fontObj);
    }
}

void MonoRuntimeInspector::OnLegacyTextMeshComponent(void* textMesh) {
    if (!api_ || !members_ || !textMesh || !members_->mTextMeshGetFont) {
        return;
    }
    if (members_->klassTextMesh && !api_->IsInstanceOf(textMesh, members_->klassTextMesh)) {
        return;
    }

    void* fontObj = nullptr;
    void* exc = nullptr;
    if (api_->SafeRuntimeInvoke(members_->mTextMeshGetFont, textMesh, nullptr, fontObj, exc) && !exc && fontObj) {
        OnLegacyFont(fontObj);
    }
}

void MonoRuntimeInspector::OnLegacyFont(void* fontObj) {
    if (!api_ || !members_ || !fontObj) {
        return;
    }
    ReentrancyGuard guard;
    if (!guard.active) {
        return;
    }
    if (members_->klassFont && !api_->IsInstanceOf(fontObj, members_->klassFont)) {
        return;
    }
    if (!TryMarkPtrSeen(fontObj)) {
        return;
    }

    afu::DetectedRuntimeFont font;
    font.name = ReadObjectName(fontObj);
    font.normalized_name = afu::NormalizeFontName(font.name);
    font.engine = "legacy_ui";
    font.atlas_mode = "dynamic";
    font.scale = 1.0f;

    if (members_->mFontGetFontSize) {
        void* r = nullptr;
        void* e = nullptr;
        if (api_->SafeRuntimeInvoke(members_->mFontGetFontSize, fontObj, nullptr, r, e) && !e && r) {
            api_->ReadBoxedNumberAsFloat(r, font.point_size);
        }
    }
    if (members_->mFontGetLineHeight) {
        void* r = nullptr;
        void* e = nullptr;
        if (api_->SafeRuntimeInvoke(members_->mFontGetLineHeight, fontObj, nullptr, r, e) && !e && r) {
            api_->ReadBoxedNumberAsFloat(r, font.line_height);
        }
    }
    if (members_->mFontGetMaterial) {
        void* matObj = nullptr;
        void* e = nullptr;
        if (api_->SafeRuntimeInvoke(members_->mFontGetMaterial, fontObj, nullptr, matObj, e) && !e && matObj) {
            font.material_shader = ReadMaterialShaderName(matObj);
        }
    }

    RecordDetectedFont(std::move(font));
}

void MonoRuntimeInspector::OnNguiFont(void* nguiFontObj) {
    if (!api_ || !members_ || !nguiFontObj) {
        return;
    }
    ReentrancyGuard guard;
    if (!guard.active) {
        return;
    }
    const ResolvedMonoUnityMembers::NguiFontClassMembers* ngm = nullptr;
    if (members_->nguiFont.klass && api_->IsInstanceOf(nguiFontObj, members_->nguiFont.klass)) {
        ngm = &members_->nguiFont;
    } else if (members_->nguiFontSO.klass && api_->IsInstanceOf(nguiFontObj, members_->nguiFontSO.klass)) {
        ngm = &members_->nguiFontSO;
    } else {
        return;
    }
    if (!TryMarkPtrSeen(nguiFontObj)) {
        return;
    }

    afu::DetectedRuntimeFont font;
    font.name = ReadObjectName(nguiFontObj);
    font.normalized_name = afu::NormalizeFontName(font.name);
    font.engine = "ngui";
    font.atlas_mode = "bitmap";
    font.scale = 1.0f;
    font.material_shader = "NGUI UIFont";

    if (ngm->mGetDefaultSize) {
        void* r = nullptr;
        void* e = nullptr;
        if (api_->SafeRuntimeInvoke(ngm->mGetDefaultSize, nguiFontObj, nullptr, r, e) && !e && r) {
            api_->ReadBoxedNumberAsFloat(r, font.point_size);
        }
    }
    if (ngm->mGetDynamicFont) {
        void* dynFont = nullptr;
        void* e = nullptr;
        if (api_->SafeRuntimeInvoke(ngm->mGetDynamicFont, nguiFontObj, nullptr, dynFont, e) && !e && dynFont) {
            font.atlas_mode = "dynamic";
        }
    }

    RecordDetectedFont(std::move(font));
}

} // namespace afu::mono
