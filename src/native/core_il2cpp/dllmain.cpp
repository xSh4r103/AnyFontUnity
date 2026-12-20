#include <windows.h>
#include <MinHook.h>
#include <atomic>
#include <cstdio>
#include <string>
#include <unordered_set>

#include "afu_common.h"
#include "afu_contracts.h"
#include "afu_logger.h"
#include "afu_utf8.h"
#include "afu_virtual_os_fonts.h"
#include "il2cpp_api.h"
#include "il2cpp_inspector.h"
#include "il2cpp_tmp_patcher.h"
#include "il2cpp_legacy_patcher.h"
#include "il2cpp_textcore_patcher.h"
#include "il2cpp_ngui_patcher.h"
#include "il2cpp_texture_patcher.h"

namespace {

using VoidMethod_t = void (*)(void* __this, void* method_info);
using StaticVoidMethod_t = void (*)(void* method_info);
using Arg1VoidMethod_t = void (*)(void* __this, void* arg0, void* method_info);
using SetterMethod_t = void (*)(void* __this, void* value, void* method_info);
using StaticFn1Ret_t = void* (*)(void* arg0, void* method_info);
using StaticFn2Ret_t = void* (*)(void* arg0, void* arg1, void* method_info);
using UiLabelProcessText_t = void (*)(void* __this, uint8_t legacyMode, uint8_t full, void* method_info);
using Il2CppInit_t = int (*)(const char* domain_name);
using Il2CppInitUtf16_t = int (*)(const wchar_t* domain_name);

afu::Logger g_logger;
afu::RuntimeConfig g_config;
std::wstring g_gameDirW;
std::atomic<bool> g_shuttingDown{false};
std::atomic<bool> g_initStarted{false};
std::atomic<bool> g_hooksInstalled{false};

afu::il2cpp::Il2CppApi g_api;
afu::il2cpp::ResolvedUnityMembers g_members;
afu::il2cpp::Il2CppRuntimeInspector g_inspector;
afu::il2cpp::Il2CppTmpPatcher g_tmpPatcher;
afu::il2cpp::Il2CppLegacyPatcher g_legacyPatcher;
afu::il2cpp::Il2CppTextCorePatcher g_textCorePatcher;
afu::il2cpp::Il2CppNguiPatcher g_nguiPatcher;
afu::il2cpp::Il2CppTexturePatcher g_texturePatcher;

Il2CppInit_t oIl2CppInit = nullptr;
Il2CppInitUtf16_t oIl2CppInitUtf16 = nullptr;

VoidMethod_t oUguiOnEnable = nullptr;
VoidMethod_t oUguiAwake = nullptr;
VoidMethod_t oUguiOnPreRenderCanvas = nullptr;
VoidMethod_t oTmp3dOnEnable = nullptr;
VoidMethod_t oTmp3dAwake = nullptr;
VoidMethod_t oTmp3dOnPreRenderObject = nullptr;
SetterMethod_t oTmpSetFont = nullptr;
SetterMethod_t oTmpSetSharedMaterial = nullptr;
SetterMethod_t oTmpSetFontMaterial = nullptr;
VoidMethod_t oTmpFontReadDef = nullptr;
VoidMethod_t oTextCoreFontReadDef = nullptr;
StaticFn1Ret_t oUitkGetFontAsset = nullptr;
StaticFn2Ret_t oResourcesLoad2 = nullptr;
StaticFn1Ret_t oResourcesLoad1 = nullptr;
VoidMethod_t oUiTextOnEnable = nullptr;
Arg1VoidMethod_t oUiTextOnPopulateMesh = nullptr;
SetterMethod_t oUiTextSetFont = nullptr;
SetterMethod_t oTextMeshSetFont = nullptr;
SetterMethod_t oTextMeshSetText = nullptr;
VoidMethod_t oUiLabelOnInit = nullptr;
UiLabelProcessText_t oUiLabelProcessText2 = nullptr;
SetterMethod_t oUiLabelSetBitmapFont = nullptr;
SetterMethod_t oUiLabelSetTrueTypeFont = nullptr;
StaticVoidMethod_t oCanvasSendWillRenderCanvases = nullptr;
VoidMethod_t oUiImageOnEnable = nullptr;
SetterMethod_t oUiImageSetSprite = nullptr;
VoidMethod_t oUiRawImageOnEnable = nullptr;
SetterMethod_t oUiRawImageSetTexture = nullptr;
VoidMethod_t oUiSpriteOnInit = nullptr;
VoidMethod_t oUiTextureOnInit = nullptr;
VoidMethod_t oUiPanelLateUpdate = nullptr;

std::string GetHostProcessExeName() {
    wchar_t buf[MAX_PATH]{};
    DWORD len = GetModuleFileNameW(nullptr, buf, MAX_PATH);
    if (len == 0) {
        return "Game.exe";
    }
    std::wstring full(buf, len);
    size_t pos = full.find_last_of(L"\\/");
    std::wstring base = (pos == std::wstring::npos) ? full : full.substr(pos + 1);
    return afu::WideToUtf8(base);
}

void HandleTmpComponentLifecycle(void* __this, bool allowForceMeshUpdate, const char* hookTag) {
    g_inspector.OnTmpTextComponent(__this);
    if (g_tmpPatcher.IsEnabled()) {
        g_tmpPatcher.PatchTmpTextComponent(__this, allowForceMeshUpdate, hookTag);
    }
}

void hkUguiOnEnable(void* __this, void* method_info) {
    if (oUguiOnEnable) oUguiOnEnable(__this, method_info);
    HandleTmpComponentLifecycle(__this, true, "UGUI.OnEnable");
    if (!g_shuttingDown.load()) g_texturePatcher.SweepLoadedTexturesIfNeeded(false);
}

void hkUguiAwake(void* __this, void* method_info) {
    if (oUguiAwake) oUguiAwake(__this, method_info);
    HandleTmpComponentLifecycle(__this, false, "UGUI.Awake");
}

void hkUguiOnPreRenderCanvas(void* __this, void* method_info) {
    bool didPatch = false;
    if (!afu::il2cpp::Il2CppTmpPatcher::IsInPatcherCallback()) {
        g_inspector.OnTmpTextComponent(__this);
        if (g_tmpPatcher.IsEnabled()) {
            didPatch = g_tmpPatcher.EnsurePatchedBeforeRender(__this, "UGUI.OnPreRenderCanvas");
        }
    }
    if (oUguiOnPreRenderCanvas) oUguiOnPreRenderCanvas(__this, method_info);
    if (didPatch) {
        g_tmpPatcher.FlushMaterialToRenderer(__this);
    }
}

void hkTmp3dOnEnable(void* __this, void* method_info) {
    if (oTmp3dOnEnable) oTmp3dOnEnable(__this, method_info);
    HandleTmpComponentLifecycle(__this, true, "TMP3D.OnEnable");
}

void hkTmp3dAwake(void* __this, void* method_info) {
    if (oTmp3dAwake) oTmp3dAwake(__this, method_info);
    HandleTmpComponentLifecycle(__this, false, "TMP3D.Awake");
}

void hkTmp3dOnPreRenderObject(void* __this, void* method_info) {
    bool didPatch = false;
    if (!afu::il2cpp::Il2CppTmpPatcher::IsInPatcherCallback()) {
        g_inspector.OnTmpTextComponent(__this);
        if (g_tmpPatcher.IsEnabled()) {
            didPatch = g_tmpPatcher.EnsurePatchedBeforeRender(__this, "TMP3D.OnPreRenderObject");
        }
    }
    if (oTmp3dOnPreRenderObject) oTmp3dOnPreRenderObject(__this, method_info);
    if (didPatch) {
        g_tmpPatcher.FlushMaterialToRenderer(__this);
    }
}

void hkTmpSetFont(void* __this, void* value, void* method_info) {
    if (afu::il2cpp::Il2CppTmpPatcher::IsInPatcherCallback() || g_tmpPatcher.IsOurFont(value)) {
        if (oTmpSetFont) oTmpSetFont(__this, value, method_info);
        return;
    }

    g_inspector.OnTmpFontAsset(value, "tmp");

    if (g_tmpPatcher.IsEnabled() && value) {
        void* origSharedMat = nullptr;
        if (g_members.mTmpTextGetSharedMaterial &&
            (!g_members.klassTmpText || g_api.IsInstanceOf(__this, g_members.klassTmpText))) {
            void* mExc = nullptr;
            if (!g_api.SafeRuntimeInvoke(g_members.mTmpTextGetSharedMaterial, __this, nullptr, origSharedMat, mExc) || mExc) {
                origSharedMat = nullptr;
            }
        }

        if (void* replacement = g_tmpPatcher.ResolveReplacementForSetFont(value)) {
            if (oTmpSetFont) oTmpSetFont(__this, replacement, method_info);
            g_tmpPatcher.ApplyMaterialPresetIfNeeded(__this, origSharedMat, value, replacement);
            return;
        }
    }

    if (oTmpSetFont) oTmpSetFont(__this, value, method_info);
}

void hkTmpSetSharedMaterial(void* __this, void* value, void* method_info) {
    if (!afu::il2cpp::Il2CppTmpPatcher::IsInPatcherCallback() && g_tmpPatcher.IsEnabled() && value) {
        if (void* sub = g_tmpPatcher.ResolveReplacementMaterialForText(__this, value)) {
            if (oTmpSetSharedMaterial) oTmpSetSharedMaterial(__this, sub, method_info);
            return;
        }
    }
    if (oTmpSetSharedMaterial) oTmpSetSharedMaterial(__this, value, method_info);
}

void hkTmpSetFontMaterial(void* __this, void* value, void* method_info) {
    if (!afu::il2cpp::Il2CppTmpPatcher::IsInPatcherCallback() && g_tmpPatcher.IsEnabled() && value) {
        if (void* sub = g_tmpPatcher.ResolveReplacementMaterialForText(__this, value)) {
            if (oTmpSetFontMaterial) oTmpSetFontMaterial(__this, sub, method_info);
            return;
        }
    }
    if (oTmpSetFontMaterial) oTmpSetFontMaterial(__this, value, method_info);
}

void hkTmpFontReadDef(void* __this, void* method_info) {
    if (oTmpFontReadDef) oTmpFontReadDef(__this, method_info);
    if (!g_tmpPatcher.IsOurFont(__this) && !g_textCorePatcher.IsOurFont(__this)) {
        g_inspector.OnTmpFontAsset(__this, "tmp");
    }
}

void hkTextCoreFontReadDef(void* __this, void* method_info) {
    if (oTextCoreFontReadDef) oTextCoreFontReadDef(__this, method_info);
    if (!g_tmpPatcher.IsOurFont(__this) && !g_textCorePatcher.IsOurFont(__this)) {
        g_inspector.OnTmpFontAsset(__this, "textcore");
        if (g_textCorePatcher.IsEnabled()) {
            g_textCorePatcher.OnTextCoreFontAssetLoaded(__this);
        }
    }
}

void* hkUitkGetFontAsset(void* visualElement, void* method_info) {
    void* origFont = oUitkGetFontAsset ? oUitkGetFontAsset(visualElement, method_info) : nullptr;
    if (!origFont || afu::il2cpp::Il2CppTextCorePatcher::IsInPatcherCallback() || g_textCorePatcher.IsOurFont(origFont)) {
        return origFont;
    }

    g_inspector.OnTmpFontAsset(origFont, "textcore");

    if (g_textCorePatcher.IsEnabled()) {
        if (void* rep = g_textCorePatcher.ResolveReplacementForUitkFontAsset(origFont)) {
            return rep;
        }
    }
    return origFont;
}

thread_local bool t_inResourcesLoad = false;

struct ScopedResourcesLoadGuard {
    bool entered = false;
    ScopedResourcesLoadGuard() {
        if (!t_inResourcesLoad) {
            t_inResourcesLoad = true;
            entered = true;
        }
    }
    ~ScopedResourcesLoadGuard() {
        if (entered) {
            t_inResourcesLoad = false;
        }
    }
};

void* MaybeSwapResourceLoadedTmpFont(void* obj) {
    if (!obj || t_inResourcesLoad || g_shuttingDown.load() ||
        !g_tmpPatcher.IsEnabled() || !g_members.klassTmpFontAsset ||
        afu::il2cpp::Il2CppTmpPatcher::IsInPatcherCallback()) {
        return obj;
    }
    if (!g_api.IsInstanceOf(obj, g_members.klassTmpFontAsset) || g_tmpPatcher.IsOurFont(obj)) {
        return obj;
    }
    ScopedResourcesLoadGuard guard;
    g_inspector.OnTmpFontAsset(obj, "tmp");
    void* rep = g_tmpPatcher.ResolveReplacementForResourceLoad(obj);
    return rep ? rep : obj;
}

void* hkResourcesLoad2(void* path, void* systemType, void* method_info) {
    void* obj = oResourcesLoad2 ? oResourcesLoad2(path, systemType, method_info) : nullptr;
    return MaybeSwapResourceLoadedTmpFont(obj);
}

void* hkResourcesLoad1(void* path, void* method_info) {
    void* obj = oResourcesLoad1 ? oResourcesLoad1(path, method_info) : nullptr;
    return MaybeSwapResourceLoadedTmpFont(obj);
}

void HandleLegacyUiTextLifecycle(void* __this) {
    if (afu::il2cpp::Il2CppLegacyPatcher::IsInPatcherCallback()) {
        return;
    }
    g_inspector.OnLegacyUiTextComponent(__this);
    if (g_legacyPatcher.IsEnabled()) {
        g_legacyPatcher.PatchUiTextComponent(__this);
    }
}

void hkUiTextOnEnable(void* __this, void* method_info) {
    if (oUiTextOnEnable) oUiTextOnEnable(__this, method_info);
    HandleLegacyUiTextLifecycle(__this);
    if (!g_shuttingDown.load()) g_texturePatcher.SweepLoadedTexturesIfNeeded(false);
}

void hkUiTextOnPopulateMesh(void* __this, void* toFill, void* method_info) {
    if (!afu::il2cpp::Il2CppLegacyPatcher::IsInPatcherCallback()) {
        g_inspector.OnLegacyUiTextComponent(__this);
        if (g_legacyPatcher.IsEnabled()) {
            g_legacyPatcher.EnsureUiTextPatchedBeforeRender(__this);
        }
    }
    if (oUiTextOnPopulateMesh) oUiTextOnPopulateMesh(__this, toFill, method_info);
}

void hkUiTextSetFont(void* __this, void* value, void* method_info) {
    if (afu::il2cpp::Il2CppLegacyPatcher::IsInPatcherCallback() || g_legacyPatcher.IsOurFont(value)) {
        if (oUiTextSetFont) oUiTextSetFont(__this, value, method_info);
        return;
    }
    g_inspector.OnLegacyFont(value);
    if (g_legacyPatcher.IsEnabled() && value) {
        if (void* replacement = g_legacyPatcher.ResolveReplacementForUiTextSetFont(__this, value)) {
            if (oUiTextSetFont) oUiTextSetFont(__this, replacement, method_info);
            return;
        }
    }
    if (oUiTextSetFont) oUiTextSetFont(__this, value, method_info);
}

void hkTextMeshSetFont(void* __this, void* value, void* method_info) {
    if (afu::il2cpp::Il2CppLegacyPatcher::IsInPatcherCallback() || g_legacyPatcher.IsOurFont(value)) {
        if (oTextMeshSetFont) oTextMeshSetFont(__this, value, method_info);
        return;
    }
    g_inspector.OnLegacyFont(value);
    if (g_legacyPatcher.IsEnabled() && value) {
        if (void* replacement = g_legacyPatcher.ResolveReplacementForTextMeshSetFont(__this, value)) {
            if (oTextMeshSetFont) oTextMeshSetFont(__this, replacement, method_info);
            return;
        }
    }
    if (oTextMeshSetFont) oTextMeshSetFont(__this, value, method_info);
}

void hkTextMeshSetText(void* __this, void* value, void* method_info) {
    if (!afu::il2cpp::Il2CppLegacyPatcher::IsInPatcherCallback()) {
        g_inspector.OnLegacyTextMeshComponent(__this);
        if (g_legacyPatcher.IsEnabled()) {
            g_legacyPatcher.EnsureTextMeshPatched(__this);
        }
    }
    if (oTextMeshSetText) oTextMeshSetText(__this, value, method_info);
}

void InspectAndPatchUiLabel(void* __this, const char* hookTag) {
    if (afu::il2cpp::Il2CppNguiPatcher::IsInPatcherCallback()) {
        return;
    }
    if (g_members.mUiLabelGetBitmapFont) {
        void* bf = nullptr;
        void* exc = nullptr;
        if (g_api.SafeRuntimeInvoke(g_members.mUiLabelGetBitmapFont, __this, nullptr, bf, exc) && !exc && bf) {
            g_inspector.OnNguiFont(bf);
        }
    }
    if (g_nguiPatcher.IsEnabled()) {
        g_nguiPatcher.PatchUiLabel(__this, hookTag);
    }
}

void hkUiLabelOnInit(void* __this, void* method_info) {
    if (oUiLabelOnInit) oUiLabelOnInit(__this, method_info);
    InspectAndPatchUiLabel(__this, "UILabel.OnInit");
    if (!g_shuttingDown.load()) g_texturePatcher.SweepLoadedTexturesIfNeeded(false);
}

void hkUiLabelProcessText2(void* __this, uint8_t legacyMode, uint8_t full, void* method_info) {
    InspectAndPatchUiLabel(__this, "UILabel.ProcessText");
    if (oUiLabelProcessText2) oUiLabelProcessText2(__this, legacyMode, full, method_info);
}

void hkUiLabelSetBitmapFont(void* __this, void* value, void* method_info) {
    if (afu::il2cpp::Il2CppNguiPatcher::IsInPatcherCallback()) {
        if (oUiLabelSetBitmapFont) oUiLabelSetBitmapFont(__this, value, method_info);
        return;
    }
    if (value) {
        g_inspector.OnNguiFont(value);
        if (g_nguiPatcher.IsEnabled()) {
            float scale = 1.0f;
            float lhScale = 1.0f;
            if (g_nguiPatcher.PatchNguiFontIfNeeded(value, &scale, &lhScale)) {
                g_nguiPatcher.CalibrateUiLabelOnce(__this, scale, lhScale);
            }
        }
    }
    if (oUiLabelSetBitmapFont) oUiLabelSetBitmapFont(__this, value, method_info);
}

void hkUiLabelSetTrueTypeFont(void* __this, void* value, void* method_info) {
    if (afu::il2cpp::Il2CppNguiPatcher::IsInPatcherCallback() || g_nguiPatcher.IsOurFont(value)) {
        if (oUiLabelSetTrueTypeFont) oUiLabelSetTrueTypeFont(__this, value, method_info);
        return;
    }
    if (value) {
        g_inspector.OnLegacyFont(value);
    }
    if (g_nguiPatcher.IsEnabled() && value) {
        float scale = 1.0f;
        float lhScale = 1.0f;
        if (void* replacement = g_nguiPatcher.ResolveReplacementForTrueTypeFont(value, &scale, &lhScale)) {
            if (oUiLabelSetTrueTypeFont) oUiLabelSetTrueTypeFont(__this, replacement, method_info);
            g_nguiPatcher.CalibrateUiLabelOnce(__this, scale, lhScale);
            return;
        }
    }
    if (oUiLabelSetTrueTypeFont) oUiLabelSetTrueTypeFont(__this, value, method_info);
}

void hkCanvasSendWillRenderCanvases(void* method_info) {
    if (!g_shuttingDown.load()) g_texturePatcher.SweepLoadedTexturesIfNeeded(false);
    if (oCanvasSendWillRenderCanvases) oCanvasSendWillRenderCanvases(method_info);
}

void hkUiImageOnEnable(void* __this, void* method_info) {
    if (oUiImageOnEnable) oUiImageOnEnable(__this, method_info);
    if (!g_shuttingDown.load()) {
        g_texturePatcher.PatchUiImageIfMatched(__this);
        g_texturePatcher.PatchUiRawImageIfMatched(__this);
        g_texturePatcher.SweepLoadedTexturesIfNeeded(false);
    }
}

void hkUiImageSetSprite(void* __this, void* value, void* method_info) {
    if (!g_shuttingDown.load() && value) {
        g_texturePatcher.PatchSpriteTextureIfMatched(value);
    }
    if (oUiImageSetSprite) oUiImageSetSprite(__this, value, method_info);
}

void hkUiRawImageOnEnable(void* __this, void* method_info) {
    if (oUiRawImageOnEnable) oUiRawImageOnEnable(__this, method_info);
    if (!g_shuttingDown.load()) {
        g_texturePatcher.PatchUiRawImageIfMatched(__this);
        g_texturePatcher.SweepLoadedTexturesIfNeeded(false);
    }
}

void hkUiRawImageSetTexture(void* __this, void* value, void* method_info) {
    if (!g_shuttingDown.load() && value) {
        g_texturePatcher.PatchTextureIfMatched(value);
    }
    if (oUiRawImageSetTexture) oUiRawImageSetTexture(__this, value, method_info);
}

void hkUiSpriteOnInit(void* __this, void* method_info) {
    if (oUiSpriteOnInit) oUiSpriteOnInit(__this, method_info);
    if (!g_shuttingDown.load()) {
        g_texturePatcher.PatchNguiWidgetIfMatched(__this, false);
        g_texturePatcher.PatchNguiWidgetIfMatched(__this, true);
        g_texturePatcher.SweepLoadedTexturesIfNeeded(false);
    }
}

void hkUiTextureOnInit(void* __this, void* method_info) {
    if (oUiTextureOnInit) oUiTextureOnInit(__this, method_info);
    if (!g_shuttingDown.load()) {
        g_texturePatcher.PatchNguiWidgetIfMatched(__this, true);
        g_texturePatcher.SweepLoadedTexturesIfNeeded(false);
    }
}

void hkUiPanelLateUpdate(void* __this, void* method_info) {
    if (oUiPanelLateUpdate) oUiPanelLateUpdate(__this, method_info);
    if (!g_shuttingDown.load()) g_texturePatcher.SweepLoadedTexturesIfNeeded(false);
}

bool IsTrivialRetStub(void* targetPtr) {
    if (!targetPtr) {
        return true;
    }
    __try {
        const auto* b = reinterpret_cast<const unsigned char*>(targetPtr);
        if (b[0] == 0xC3 || b[0] == 0xC2) {
            return true;
        }
        if (b[0] == 0xF3 && b[1] == 0xC3) {
            return true;
        }
        return false;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return true;
    }
}

template <typename Fn>
bool TryInstallMethodHook(
    const char* label,
    void* methodInfo,
    Fn detour,
    Fn* originalOut,
    std::unordered_set<void*>& hookedPtrs) {
    if (!methodInfo) {
        return false;
    }

    void* targetPtr = g_api.ResolveExecutableMethodPointer(methodInfo);
    if (!targetPtr) {
        g_logger.Warn("HOOK", std::string("Skipped non-executable or invalid MethodInfo for ") + label);
        return false;
    }

    if (IsTrivialRetStub(targetPtr)) {
        char rvaBuf[32]{};
        std::snprintf(rvaBuf, sizeof(rvaBuf), "0x%llX", static_cast<unsigned long long>(g_api.GetRva(targetPtr)));
        g_logger.Warn("HOOK", std::string("Skipped empty/ICF-folded ret stub for ") + label + " @ RVA " + rvaBuf);
        return false;
    }

    if (!hookedPtrs.insert(targetPtr).second) {
        g_logger.Debug("HOOK", std::string("Skipped duplicate/ICF-folded target for ") + label);
        return false;
    }

    MH_STATUS st = MH_CreateHook(targetPtr, reinterpret_cast<LPVOID>(detour), reinterpret_cast<LPVOID*>(originalOut));
    if (st != MH_OK) {
        g_logger.Warn("HOOK", std::string("MH_CreateHook failed for ") + label + ": " + MH_StatusToString(st));
        return false;
    }

    MH_STATUS enSt = MH_EnableHook(targetPtr);
    if (enSt != MH_OK) {
        g_logger.Warn("HOOK", std::string("MH_EnableHook failed for ") + label + ": " + MH_StatusToString(enSt));
        return false;
    }

    char rvaBuf[32]{};
    std::snprintf(rvaBuf, sizeof(rvaBuf), "0x%llX", static_cast<unsigned long long>(g_api.GetRva(targetPtr)));
    g_logger.Info("HOOK", std::string("Installed hook: ") + label + " @ RVA " + rvaBuf);
    return true;
}

void InstallInspectorHooksOnDomain(void* domain, const char* triggerSource) {
    bool expected = false;
    if (!g_hooksInstalled.compare_exchange_strong(expected, true)) {
        return;
    }
    if (!domain) {
        return;
    }

    size_t asmCount = 0;
    if (g_api.domain_get_assemblies) {
        g_api.domain_get_assemblies(domain, &asmCount);
    }

    g_logger.Info("CORE_IL2CPP", std::string("Installing hooks via ") + triggerSource + " (" + std::to_string(asmCount) + " assemblies, mode=" + g_config.mode + ").");

    afu::il2cpp::ResolveUnityMembers(g_api, domain, g_members, g_logger);

    std::wstring inspectPath = g_gameDirW + L"\\" + afu::kGameSubdirNameW + L"\\" + afu::Utf8ToWide("inspect.json");
    g_inspector.Initialize(&g_api, &g_members, &g_logger, inspectPath, GetHostProcessExeName());
    g_tmpPatcher.Initialize(&g_api, &g_members, &g_logger, &g_config, g_gameDirW);
    g_legacyPatcher.Initialize(&g_api, &g_members, &g_logger, &g_config, g_gameDirW);
    g_textCorePatcher.Initialize(&g_api, &g_members, &g_logger, &g_config, g_gameDirW);
    g_nguiPatcher.Initialize(&g_api, &g_members, &g_logger, &g_config, g_gameDirW);
    g_texturePatcher.Initialize(&g_api, &g_members, &g_logger, &g_config, g_gameDirW);

    std::unordered_set<void*> hookedPtrs;
    int hookCount = 0;

    if (g_config.global_options.enable_tmp) {
        if (TryInstallMethodHook("TextMeshProUGUI.OnEnable", g_members.mUguiOnEnable, &hkUguiOnEnable, &oUguiOnEnable, hookedPtrs)) ++hookCount;
        if (TryInstallMethodHook("TextMeshProUGUI.Awake", g_members.mUguiAwake, &hkUguiAwake, &oUguiAwake, hookedPtrs)) ++hookCount;
        if (TryInstallMethodHook("TextMeshProUGUI.OnPreRenderCanvas", g_members.mUguiOnPreRenderCanvas, &hkUguiOnPreRenderCanvas, &oUguiOnPreRenderCanvas, hookedPtrs)) ++hookCount;
        if (TryInstallMethodHook("TextMeshPro.OnEnable", g_members.mTmp3dOnEnable, &hkTmp3dOnEnable, &oTmp3dOnEnable, hookedPtrs)) ++hookCount;
        if (TryInstallMethodHook("TextMeshPro.Awake", g_members.mTmp3dAwake, &hkTmp3dAwake, &oTmp3dAwake, hookedPtrs)) ++hookCount;
        if (TryInstallMethodHook("TextMeshPro.OnPreRenderObject", g_members.mTmp3dOnPreRenderObject, &hkTmp3dOnPreRenderObject, &oTmp3dOnPreRenderObject, hookedPtrs)) ++hookCount;
        if (TryInstallMethodHook("TMP_Text.set_font", g_members.mTmpTextSetFont, &hkTmpSetFont, &oTmpSetFont, hookedPtrs)) ++hookCount;
        if (TryInstallMethodHook("TMP_Text.set_fontSharedMaterial", g_members.mTmpTextSetSharedMaterial, &hkTmpSetSharedMaterial, &oTmpSetSharedMaterial, hookedPtrs)) ++hookCount;
        if (TryInstallMethodHook("TMP_Text.set_fontMaterial", g_members.mTmpTextSetFontMaterial, &hkTmpSetFontMaterial, &oTmpSetFontMaterial, hookedPtrs)) ++hookCount;
        if (TryInstallMethodHook("TMP_FontAsset.ReadFontAssetDefinition", g_members.mTmpFontReadDef, &hkTmpFontReadDef, &oTmpFontReadDef, hookedPtrs)) ++hookCount;
        if (g_members.klassTmpFontAsset) {
            if (g_members.mResourcesLoad2) {
                if (TryInstallMethodHook("UnityEngine.Resources.Load(String,Type)", g_members.mResourcesLoad2, &hkResourcesLoad2, &oResourcesLoad2, hookedPtrs)) ++hookCount;
            } else if (g_members.mResourcesLoad1) {
                if (TryInstallMethodHook("UnityEngine.Resources.Load(String)", g_members.mResourcesLoad1, &hkResourcesLoad1, &oResourcesLoad1, hookedPtrs)) ++hookCount;
            }
        }
    }

    if (g_config.global_options.enable_textcore) {
        if (TryInstallMethodHook("TextCore.FontAsset.ReadFontAssetDefinition", g_members.mTextCoreFontReadDef, &hkTextCoreFontReadDef, &oTextCoreFontReadDef, hookedPtrs)) ++hookCount;
        if (TryInstallMethodHook("UIElements.TextUtilities.GetFontAsset", g_members.mUitkGetFontAsset, &hkUitkGetFontAsset, &oUitkGetFontAsset, hookedPtrs)) ++hookCount;
    }

    if (g_config.global_options.enable_legacy_ui) {
        if (TryInstallMethodHook("UnityEngine.UI.Text.OnEnable", g_members.mUiTextOnEnable, &hkUiTextOnEnable, &oUiTextOnEnable, hookedPtrs)) ++hookCount;
        if (TryInstallMethodHook("UnityEngine.UI.Text.OnPopulateMesh", g_members.mUiTextOnPopulateMesh, &hkUiTextOnPopulateMesh, &oUiTextOnPopulateMesh, hookedPtrs)) ++hookCount;
        if (TryInstallMethodHook("UnityEngine.UI.Text.set_font", g_members.mUiTextSetFont, &hkUiTextSetFont, &oUiTextSetFont, hookedPtrs)) ++hookCount;
        if (TryInstallMethodHook("UnityEngine.TextMesh.set_font", g_members.mTextMeshSetFont, &hkTextMeshSetFont, &oTextMeshSetFont, hookedPtrs)) ++hookCount;
        if (TryInstallMethodHook("UnityEngine.TextMesh.set_text", g_members.mTextMeshSetText, &hkTextMeshSetText, &oTextMeshSetText, hookedPtrs)) ++hookCount;
        if (TryInstallMethodHook("NGUI.UILabel.OnInit", g_members.mUiLabelOnInit, &hkUiLabelOnInit, &oUiLabelOnInit, hookedPtrs)) ++hookCount;
        if (TryInstallMethodHook("NGUI.UILabel.ProcessText", g_members.mUiLabelProcessText2, &hkUiLabelProcessText2, &oUiLabelProcessText2, hookedPtrs)) ++hookCount;
        if (TryInstallMethodHook("NGUI.UILabel.set_bitmapFont", g_members.mUiLabelSetBitmapFont, &hkUiLabelSetBitmapFont, &oUiLabelSetBitmapFont, hookedPtrs)) ++hookCount;
        if (TryInstallMethodHook("NGUI.UILabel.set_trueTypeFont", g_members.mUiLabelSetTrueTypeFont, &hkUiLabelSetTrueTypeFont, &oUiLabelSetTrueTypeFont, hookedPtrs)) ++hookCount;
    }

    if (g_texturePatcher.IsEnabled()) {
        if (TryInstallMethodHook("UnityEngine.Canvas.SendWillRenderCanvases", g_members.mCanvasSendWillRenderCanvases, &hkCanvasSendWillRenderCanvases, &oCanvasSendWillRenderCanvases, hookedPtrs)) ++hookCount;
        if (TryInstallMethodHook("UnityEngine.UI.Image.OnEnable", g_members.mUiImageOnEnable, &hkUiImageOnEnable, &oUiImageOnEnable, hookedPtrs)) ++hookCount;
        if (TryInstallMethodHook("UnityEngine.UI.Image.set_sprite", g_members.mUiImageSetSprite, &hkUiImageSetSprite, &oUiImageSetSprite, hookedPtrs)) ++hookCount;
        if (TryInstallMethodHook("UnityEngine.UI.RawImage.OnEnable", g_members.mUiRawImageOnEnable, &hkUiRawImageOnEnable, &oUiRawImageOnEnable, hookedPtrs)) ++hookCount;
        if (TryInstallMethodHook("UnityEngine.UI.RawImage.set_texture", g_members.mUiRawImageSetTexture, &hkUiRawImageSetTexture, &oUiRawImageSetTexture, hookedPtrs)) ++hookCount;
        if (TryInstallMethodHook("NGUI.UISprite.OnInit", g_members.mUiSpriteOnInit, &hkUiSpriteOnInit, &oUiSpriteOnInit, hookedPtrs)) ++hookCount;
        if (TryInstallMethodHook("NGUI.UITexture.OnInit", g_members.mUiTextureOnInit, &hkUiTextureOnInit, &oUiTextureOnInit, hookedPtrs)) ++hookCount;
        if (TryInstallMethodHook("NGUI.UIPanel.LateUpdate", g_members.mUiPanelLateUpdate, &hkUiPanelLateUpdate, &oUiPanelLateUpdate, hookedPtrs)) ++hookCount;
    }

    g_logger.Info(
        "CORE_IL2CPP",
        "Enabled " + std::to_string(hookCount) + " MinHook detours (Inspector=ON, TMP=" +
        (g_tmpPatcher.IsEnabled() ? "ON" : "OFF") +
        ", LegacyUI=" + (g_legacyPatcher.IsEnabled() ? "ON" : "OFF") +
        ", TextCore=" + (g_textCorePatcher.IsEnabled() ? "ON" : "OFF") +
        ", NGUI=" + (g_nguiPatcher.IsEnabled() ? "ON" : "OFF") +
        ", Textures=" + (g_texturePatcher.IsEnabled() ? "ON" : "OFF") + ").");
}

int hkIl2CppInit(const char* domainName) {
    int res = oIl2CppInit ? oIl2CppInit(domainName) : 0;
    if (!g_shuttingDown.load() && g_api.domain_get) {
        if (void* domain = g_api.domain_get()) {
            InstallInspectorHooksOnDomain(domain, "il2cpp_init");
        }
    }
    return res;
}

int hkIl2CppInitUtf16(const wchar_t* domainName) {
    int res = oIl2CppInitUtf16 ? oIl2CppInitUtf16(domainName) : 0;
    if (!g_shuttingDown.load() && g_api.domain_get) {
        if (void* domain = g_api.domain_get()) {
            InstallInspectorHooksOnDomain(domain, "il2cpp_init_utf16");
        }
    }
    return res;
}

bool HookExportFn(const char* label, void* targetPtr, LPVOID detour, LPVOID* originalOut) {
    if (!targetPtr) {
        return false;
    }
    MH_STATUS st = MH_CreateHook(targetPtr, detour, originalOut);
    if (st != MH_OK) {
        g_logger.Warn("HOOK", std::string("MH_CreateHook failed for ") + label + ": " + MH_StatusToString(st));
        return false;
    }
    MH_STATUS enSt = MH_EnableHook(targetPtr);
    if (enSt != MH_OK) {
        g_logger.Warn("HOOK", std::string("MH_EnableHook failed for ") + label + ": " + MH_StatusToString(enSt));
        return false;
    }
    char rvaBuf[32]{};
    std::snprintf(rvaBuf, sizeof(rvaBuf), "0x%llX", static_cast<unsigned long long>(g_api.GetRva(targetPtr)));
    g_logger.Info("HOOK", std::string("Armed init hook: ") + label + " @ RVA " + rvaBuf);
    return true;
}

DWORD WINAPI Il2CppInitThread(LPVOID /*lpParam*/) {
    HMODULE hGameAssembly = nullptr;
    for (int elapsed = 0; elapsed < 30000 && !g_shuttingDown.load(); elapsed += 5) {
        hGameAssembly = GetModuleHandleW(L"GameAssembly.dll");
        if (hGameAssembly) {
            break;
        }
        Sleep(5);
    }

    if (g_shuttingDown.load()) {
        return 0;
    }
    if (!hGameAssembly) {
        g_logger.Warn("CORE_IL2CPP", "Timed out waiting for GameAssembly.dll; IL2CPP hooks skipped.");
        return 0;
    }

    std::string missing;
    if (!g_api.Resolve(hGameAssembly, missing)) {
        g_logger.Error("CORE_IL2CPP", "Missing required GameAssembly exports: " + missing);
        return 0;
    }
    g_logger.Info("CORE_IL2CPP", "Resolved GameAssembly.dll IL2CPP exports.");

    MH_STATUS mhInit = MH_Initialize();
    if (mhInit != MH_OK && mhInit != MH_ERROR_ALREADY_INITIALIZED) {
        g_logger.Error("CORE_IL2CPP", std::string("MH_Initialize failed: ") + MH_StatusToString(mhInit));
        return 0;
    }

    bool initHooked = false;
    if (HookExportFn("il2cpp_init", reinterpret_cast<void*>(g_api.init), reinterpret_cast<LPVOID>(&hkIl2CppInit), reinterpret_cast<LPVOID*>(&oIl2CppInit))) {
        initHooked = true;
    }
    if (HookExportFn("il2cpp_init_utf16", reinterpret_cast<void*>(g_api.init_utf16), reinterpret_cast<LPVOID>(&hkIl2CppInitUtf16), reinterpret_cast<LPVOID*>(&oIl2CppInitUtf16))) {
        initHooked = true;
    }

    const char* fallbackSource = "fallback_worker";
    if (initHooked) {
        size_t lastAsmCount = 0;
        int stableTicks = 0;
        for (int elapsed = 0; elapsed < 3000 && !g_shuttingDown.load() && !g_hooksInstalled.load(); elapsed += 50) {
            Sleep(50);
            if (g_hooksInstalled.load() || g_shuttingDown.load()) {
                break;
            }
            // If winhttp.dll attached after il2cpp_init already finished, attach early once assemblies settle
            if (g_api.domain_get && g_api.domain_get_assemblies) {
                if (void* d = g_api.domain_get()) {
                    size_t asmCount = 0;
                    g_api.domain_get_assemblies(d, &asmCount);
                    if (asmCount > 0) {
                        if (asmCount == lastAsmCount) {
                            ++stableTicks;
                        } else {
                            lastAsmCount = asmCount;
                            stableTicks = 1;
                        }
                        if (stableTicks >= 2) {
                            fallbackSource = "fallback_worker_early";
                            break;
                        }
                    }
                }
            }
        }
        if (g_hooksInstalled.load()) {
            g_logger.Info("CORE_IL2CPP", "Init completed cleanly on Unity Main Thread.");
            return 0;
        }
    }

    if (g_shuttingDown.load() || g_hooksInstalled.load()) {
        return 0;
    }

    void* domain = g_api.domain_get ? g_api.domain_get() : nullptr;
    if (!domain) {
        g_logger.Warn("CORE_IL2CPP", "Fallback worker: il2cpp_domain_get returned null.");
        return 0;
    }

    void* attachedThread = g_api.thread_attach ? g_api.thread_attach(domain) : nullptr;
    InstallInspectorHooksOnDomain(domain, fallbackSource);
    if (attachedThread && g_api.thread_detach) {
        g_api.thread_detach(attachedThread);
        g_logger.Debug("CORE_IL2CPP", "Detached fallback worker thread from IL2CPP GC.");
    }

    return 0;
}

} // namespace

extern "C" __declspec(dllexport) int __cdecl AFU_InitializeCore(const wchar_t* gameDir, const wchar_t* configPath) {
    g_gameDirW = gameDir ? gameDir : L"";
    std::wstring configPathW = configPath ? configPath : L"";
    std::wstring logPath = g_gameDirW + L"\\" + afu::kGameSubdirNameW + L"\\logs\\core.log";

    std::string cfgErr;
    bool hasConfig = !configPathW.empty() && afu::LoadRuntimeConfigFromFile(configPathW, g_config, cfgErr);
    if (!hasConfig) {
        g_config = afu::RuntimeConfig{};
        g_config.mode = "auto";
    }

    bool enabled = hasConfig ? g_config.logging.enabled : true;
    afu::LogLevel level = hasConfig ? afu::ParseLogLevel(g_config.logging.level) : afu::LogLevel::Info;
    g_logger.Init(logPath, level, enabled, true);
    g_logger.Info("CORE_IL2CPP", std::string("Handshake OK | arch=") + afu::GetArchName() + " | mode=" + g_config.mode + " | gameDir=" + afu::WideToUtf8(g_gameDirW));

    if (afu::RegisterVirtualOsFontsFromGame(g_gameDirW, g_config, &g_logger) > 0) {
        afu::InstallVirtualOsFontHooks(&g_logger);
    }

    bool expected = false;
    if (g_initStarted.compare_exchange_strong(expected, true)) {
        HANDLE hThread = CreateThread(nullptr, 0, Il2CppInitThread, nullptr, 0, nullptr);
        if (hThread) {
            CloseHandle(hThread);
        }
    }
    return 1;
}

extern "C" __declspec(dllexport) const char* AFU_CoreIl2CppInfo() {
    (void)MH_StatusToString(MH_OK);
    return afu::GetArchName();
}

BOOL APIENTRY DllMain(HMODULE hModule, DWORD ul_reason_for_call, LPVOID /*lpReserved*/) {
    if (ul_reason_for_call == DLL_PROCESS_ATTACH) {
        DisableThreadLibraryCalls(hModule);
    } else if (ul_reason_for_call == DLL_PROCESS_DETACH) {
        g_shuttingDown.store(true);
    }
    return TRUE;
}
