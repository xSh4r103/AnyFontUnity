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
#include "mono_api.h"
#include "mono_inspector.h"
#include "mono_tmp_patcher.h"
#include "mono_legacy_patcher.h"
#include "mono_textcore_patcher.h"
#include "mono_ngui_patcher.h"
#include "mono_texture_patcher.h"

namespace {

using MonoVoidMethod_t = void (__cdecl*)(void* __this);
using MonoStaticVoidMethod_t = void (__cdecl*)();
using MonoSetterMethod_t = void (__cdecl*)(void* __this, void* value);
using MonoUiLabelProcessText_t = void (__cdecl*)(void* __this, uint8_t legacyMode, uint8_t full);
using MonoStaticFn1Ret_t = void* (__cdecl*)(void* arg0);
using MonoStaticFn2Ret_t = void* (__cdecl*)(void* arg0, void* arg1);
using MonoJitInit_t = void* (__cdecl*)(const char* file);
using MonoJitInitVersion_t = void* (__cdecl*)(const char* root_domain_name, const char* runtime_version);

afu::Logger g_logger;
afu::RuntimeConfig g_config;
std::wstring g_gameDirW;
std::atomic<bool> g_shuttingDown{false};
std::atomic<bool> g_initStarted{false};
std::atomic<bool> g_monoJitInitDone{false};
std::atomic<bool> g_hooksInstalled{false};

afu::mono::MonoApi g_api;
afu::mono::ResolvedMonoUnityMembers g_members;
afu::mono::MonoRuntimeInspector g_inspector;
afu::mono::MonoTmpPatcher g_tmpPatcher;
afu::mono::MonoLegacyPatcher g_legacyPatcher;
afu::mono::MonoTextCorePatcher g_textCorePatcher;
afu::mono::MonoNguiPatcher g_nguiPatcher;
afu::mono::MonoTexturePatcher g_texturePatcher;

MonoJitInit_t oMonoJitInit = nullptr;
MonoJitInitVersion_t oMonoJitInitVersion = nullptr;

MonoVoidMethod_t oUguiOnEnable = nullptr;
MonoVoidMethod_t oUguiAwake = nullptr;
MonoVoidMethod_t oUguiOnPreRenderCanvas = nullptr;
MonoVoidMethod_t oTmp3dOnEnable = nullptr;
MonoVoidMethod_t oTmp3dAwake = nullptr;
MonoVoidMethod_t oTmp3dOnPreRenderObject = nullptr;
MonoSetterMethod_t oTmpSetFont = nullptr;
MonoSetterMethod_t oTmpSetSharedMaterial = nullptr;
MonoSetterMethod_t oTmpSetFontMaterial = nullptr;
MonoVoidMethod_t oTmpFontReadDef = nullptr;
MonoVoidMethod_t oTextCoreFontReadDef = nullptr;
MonoStaticFn1Ret_t oUitkGetFontAsset = nullptr;
MonoStaticFn2Ret_t oResourcesLoad2 = nullptr;
MonoStaticFn1Ret_t oResourcesLoad1 = nullptr;
MonoVoidMethod_t oUiTextOnEnable = nullptr;
MonoSetterMethod_t oUiTextOnPopulateMesh = nullptr;
MonoSetterMethod_t oUiTextSetFont = nullptr;
MonoSetterMethod_t oTextMeshSetFont = nullptr;
MonoSetterMethod_t oTextMeshSetText = nullptr;
MonoVoidMethod_t oUiLabelOnInit = nullptr;
MonoUiLabelProcessText_t oUiLabelProcessText2 = nullptr;
MonoSetterMethod_t oUiLabelSetBitmapFont = nullptr;
MonoSetterMethod_t oUiLabelSetTrueTypeFont = nullptr;
MonoStaticVoidMethod_t oCanvasSendWillRenderCanvases = nullptr;
MonoVoidMethod_t oUiImageOnEnable = nullptr;
MonoSetterMethod_t oUiImageSetSprite = nullptr;
MonoVoidMethod_t oUiRawImageOnEnable = nullptr;
MonoSetterMethod_t oUiRawImageSetTexture = nullptr;
MonoVoidMethod_t oUiSpriteOnInit = nullptr;
MonoVoidMethod_t oUiTextureOnInit = nullptr;
MonoVoidMethod_t oUiPanelLateUpdate = nullptr;

struct ScopedMonoThreadAttach {
    const afu::mono::MonoApi* api = nullptr;
    void* thread = nullptr;

    ScopedMonoThreadAttach(const afu::mono::MonoApi* monoApi, void* domain) : api(monoApi) {
        if (api && domain) {
            thread = api->SafeThreadAttach(domain);
        }
    }

    ~ScopedMonoThreadAttach() {
        if (api && thread) {
            api->SafeThreadDetach(thread);
            thread = nullptr;
        }
    }

    ScopedMonoThreadAttach(const ScopedMonoThreadAttach&) = delete;
    ScopedMonoThreadAttach& operator=(const ScopedMonoThreadAttach&) = delete;
};

std::string PtrToHex(void* ptr) {
    char buf[32]{};
    std::snprintf(buf, sizeof(buf), "0x%p", ptr);
    return std::string(buf);
}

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

void __cdecl hkUguiOnEnable(void* __this) {
    if (oUguiOnEnable) oUguiOnEnable(__this);
    HandleTmpComponentLifecycle(__this, true, "UGUI.OnEnable");
    if (!g_shuttingDown.load()) g_texturePatcher.SweepLoadedTexturesIfNeeded(false);
}

void __cdecl hkUguiAwake(void* __this) {
    if (oUguiAwake) oUguiAwake(__this);
    HandleTmpComponentLifecycle(__this, false, "UGUI.Awake");
}

void __cdecl hkUguiOnPreRenderCanvas(void* __this) {
    bool didPatch = false;
    if (!afu::mono::MonoTmpPatcher::IsInPatcherCallback()) {
        g_inspector.OnTmpTextComponent(__this);
        if (g_tmpPatcher.IsEnabled()) {
            didPatch = g_tmpPatcher.EnsurePatchedBeforeRender(__this, "UGUI.OnPreRenderCanvas");
        }
    }
    if (oUguiOnPreRenderCanvas) oUguiOnPreRenderCanvas(__this);
    if (didPatch) {
        g_tmpPatcher.FlushMaterialToRenderer(__this);
    }
}

void __cdecl hkTmp3dOnEnable(void* __this) {
    if (oTmp3dOnEnable) oTmp3dOnEnable(__this);
    HandleTmpComponentLifecycle(__this, true, "TMP3D.OnEnable");
}

void __cdecl hkTmp3dAwake(void* __this) {
    if (oTmp3dAwake) oTmp3dAwake(__this);
    HandleTmpComponentLifecycle(__this, false, "TMP3D.Awake");
}

void __cdecl hkTmp3dOnPreRenderObject(void* __this) {
    bool didPatch = false;
    if (!afu::mono::MonoTmpPatcher::IsInPatcherCallback()) {
        g_inspector.OnTmpTextComponent(__this);
        if (g_tmpPatcher.IsEnabled()) {
            didPatch = g_tmpPatcher.EnsurePatchedBeforeRender(__this, "TMP3D.OnPreRenderObject");
        }
    }
    if (oTmp3dOnPreRenderObject) oTmp3dOnPreRenderObject(__this);
    if (didPatch) {
        g_tmpPatcher.FlushMaterialToRenderer(__this);
    }
}

void __cdecl hkTmpSetFont(void* __this, void* value) {
    if (afu::mono::MonoTmpPatcher::IsInPatcherCallback() || g_tmpPatcher.IsOurFont(value)) {
        if (oTmpSetFont) oTmpSetFont(__this, value);
        return;
    }

    if (value) {
        g_inspector.OnTmpFontAsset(value, "tmp");
    }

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
            if (oTmpSetFont) oTmpSetFont(__this, replacement);
            g_tmpPatcher.ApplyMaterialPresetIfNeeded(__this, origSharedMat, value, replacement);
            return;
        }
    }

    if (oTmpSetFont) oTmpSetFont(__this, value);
}

void __cdecl hkTmpSetSharedMaterial(void* __this, void* value) {
    if (!afu::mono::MonoTmpPatcher::IsInPatcherCallback() && g_tmpPatcher.IsEnabled() && value) {
        if (void* sub = g_tmpPatcher.ResolveReplacementMaterialForText(__this, value)) {
            if (oTmpSetSharedMaterial) oTmpSetSharedMaterial(__this, sub);
            return;
        }
    }
    if (oTmpSetSharedMaterial) oTmpSetSharedMaterial(__this, value);
}

void __cdecl hkTmpSetFontMaterial(void* __this, void* value) {
    if (!afu::mono::MonoTmpPatcher::IsInPatcherCallback() && g_tmpPatcher.IsEnabled() && value) {
        if (void* sub = g_tmpPatcher.ResolveReplacementMaterialForText(__this, value)) {
            if (oTmpSetFontMaterial) oTmpSetFontMaterial(__this, sub);
            return;
        }
    }
    if (oTmpSetFontMaterial) oTmpSetFontMaterial(__this, value);
}

void __cdecl hkTmpFontReadDef(void* __this) {
    if (oTmpFontReadDef) oTmpFontReadDef(__this);
    if (!g_tmpPatcher.IsOurFont(__this) && !g_textCorePatcher.IsOurFont(__this)) {
        g_inspector.OnTmpFontAsset(__this, "tmp");
    }
}

void __cdecl hkTextCoreFontReadDef(void* __this) {
    if (oTextCoreFontReadDef) oTextCoreFontReadDef(__this);
    if (!g_tmpPatcher.IsOurFont(__this) && !g_textCorePatcher.IsOurFont(__this)) {
        g_inspector.OnTmpFontAsset(__this, "textcore");
        if (g_textCorePatcher.IsEnabled()) {
            g_textCorePatcher.OnTextCoreFontAssetLoaded(__this);
        }
    }
}

void* __cdecl hkUitkGetFontAsset(void* visualElement) {
    void* origFont = oUitkGetFontAsset ? oUitkGetFontAsset(visualElement) : nullptr;
    if (!origFont || afu::mono::MonoTextCorePatcher::IsInPatcherCallback() || g_textCorePatcher.IsOurFont(origFont)) {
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
        afu::mono::MonoTmpPatcher::IsInPatcherCallback()) {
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

void* __cdecl hkResourcesLoad2(void* path, void* systemType) {
    void* obj = oResourcesLoad2 ? oResourcesLoad2(path, systemType) : nullptr;
    return MaybeSwapResourceLoadedTmpFont(obj);
}

void* __cdecl hkResourcesLoad1(void* path) {
    void* obj = oResourcesLoad1 ? oResourcesLoad1(path) : nullptr;
    return MaybeSwapResourceLoadedTmpFont(obj);
}

void HandleLegacyUiTextLifecycle(void* __this) {
    if (afu::mono::MonoLegacyPatcher::IsInPatcherCallback()) {
        return;
    }
    g_inspector.OnLegacyUiTextComponent(__this);
    if (g_legacyPatcher.IsEnabled()) {
        g_legacyPatcher.PatchUiTextComponent(__this);
    }
}

void __cdecl hkUiTextOnEnable(void* __this) {
    if (oUiTextOnEnable) oUiTextOnEnable(__this);
    HandleLegacyUiTextLifecycle(__this);
    if (!g_shuttingDown.load()) g_texturePatcher.SweepLoadedTexturesIfNeeded(false);
}

void __cdecl hkUiTextOnPopulateMesh(void* __this, void* toFill) {
    if (!afu::mono::MonoLegacyPatcher::IsInPatcherCallback()) {
        g_inspector.OnLegacyUiTextComponent(__this);
        if (g_legacyPatcher.IsEnabled()) {
            g_legacyPatcher.EnsureUiTextPatchedBeforeRender(__this);
        }
    }
    if (oUiTextOnPopulateMesh) oUiTextOnPopulateMesh(__this, toFill);
}

void __cdecl hkUiTextSetFont(void* __this, void* value) {
    if (afu::mono::MonoLegacyPatcher::IsInPatcherCallback() || g_legacyPatcher.IsOurFont(value)) {
        if (oUiTextSetFont) oUiTextSetFont(__this, value);
        return;
    }
    if (value) {
        g_inspector.OnLegacyFont(value);
    }
    if (g_legacyPatcher.IsEnabled() && value) {
        if (void* replacement = g_legacyPatcher.ResolveReplacementForUiTextSetFont(__this, value)) {
            if (oUiTextSetFont) oUiTextSetFont(__this, replacement);
            return;
        }
    }
    if (oUiTextSetFont) oUiTextSetFont(__this, value);
}

void __cdecl hkTextMeshSetFont(void* __this, void* value) {
    if (afu::mono::MonoLegacyPatcher::IsInPatcherCallback() || g_legacyPatcher.IsOurFont(value)) {
        if (oTextMeshSetFont) oTextMeshSetFont(__this, value);
        return;
    }
    if (value) {
        g_inspector.OnLegacyFont(value);
    }
    if (g_legacyPatcher.IsEnabled() && value) {
        if (void* replacement = g_legacyPatcher.ResolveReplacementForTextMeshSetFont(__this, value)) {
            if (oTextMeshSetFont) oTextMeshSetFont(__this, replacement);
            return;
        }
    }
    if (oTextMeshSetFont) oTextMeshSetFont(__this, value);
}

void __cdecl hkTextMeshSetText(void* __this, void* value) {
    if (!afu::mono::MonoLegacyPatcher::IsInPatcherCallback()) {
        g_inspector.OnLegacyTextMeshComponent(__this);
        if (g_legacyPatcher.IsEnabled()) {
            g_legacyPatcher.EnsureTextMeshPatched(__this);
        }
    }
    if (oTextMeshSetText) oTextMeshSetText(__this, value);
}

void InspectAndPatchUiLabel(void* __this, const char* hookTag) {
    if (afu::mono::MonoNguiPatcher::IsInPatcherCallback()) {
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

void __cdecl hkUiLabelOnInit(void* __this) {
    if (oUiLabelOnInit) oUiLabelOnInit(__this);
    InspectAndPatchUiLabel(__this, "UILabel.OnInit");
    if (!g_shuttingDown.load()) g_texturePatcher.SweepLoadedTexturesIfNeeded(false);
}

void __cdecl hkUiLabelProcessText2(void* __this, uint8_t legacyMode, uint8_t full) {
    InspectAndPatchUiLabel(__this, "UILabel.ProcessText");
    if (oUiLabelProcessText2) oUiLabelProcessText2(__this, legacyMode, full);
}

void __cdecl hkUiLabelSetBitmapFont(void* __this, void* value) {
    if (afu::mono::MonoNguiPatcher::IsInPatcherCallback()) {
        if (oUiLabelSetBitmapFont) oUiLabelSetBitmapFont(__this, value);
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
    if (oUiLabelSetBitmapFont) oUiLabelSetBitmapFont(__this, value);
}

void __cdecl hkUiLabelSetTrueTypeFont(void* __this, void* value) {
    if (afu::mono::MonoNguiPatcher::IsInPatcherCallback() || g_nguiPatcher.IsOurFont(value)) {
        if (oUiLabelSetTrueTypeFont) oUiLabelSetTrueTypeFont(__this, value);
        return;
    }
    if (value) {
        g_inspector.OnLegacyFont(value);
    }
    if (g_nguiPatcher.IsEnabled() && value) {
        float scale = 1.0f;
        float lhScale = 1.0f;
        if (void* replacement = g_nguiPatcher.ResolveReplacementForTrueTypeFont(value, &scale, &lhScale)) {
            if (oUiLabelSetTrueTypeFont) oUiLabelSetTrueTypeFont(__this, replacement);
            g_nguiPatcher.CalibrateUiLabelOnce(__this, scale, lhScale);
            return;
        }
    }
    if (oUiLabelSetTrueTypeFont) oUiLabelSetTrueTypeFont(__this, value);
}

void __cdecl hkCanvasSendWillRenderCanvases() {
    if (!g_shuttingDown.load()) g_texturePatcher.SweepLoadedTexturesIfNeeded(false);
    if (oCanvasSendWillRenderCanvases) oCanvasSendWillRenderCanvases();
}

void __cdecl hkUiImageOnEnable(void* __this) {
    if (oUiImageOnEnable) oUiImageOnEnable(__this);
    if (!g_shuttingDown.load()) {
        g_texturePatcher.PatchUiImageIfMatched(__this);
        g_texturePatcher.PatchUiRawImageIfMatched(__this);
        g_texturePatcher.SweepLoadedTexturesIfNeeded(false);
    }
}

void __cdecl hkUiImageSetSprite(void* __this, void* value) {
    if (!g_shuttingDown.load() && value) {
        g_texturePatcher.PatchSpriteTextureIfMatched(value);
    }
    if (oUiImageSetSprite) oUiImageSetSprite(__this, value);
}

void __cdecl hkUiRawImageOnEnable(void* __this) {
    if (oUiRawImageOnEnable) oUiRawImageOnEnable(__this);
    if (!g_shuttingDown.load()) {
        g_texturePatcher.PatchUiRawImageIfMatched(__this);
        g_texturePatcher.SweepLoadedTexturesIfNeeded(false);
    }
}

void __cdecl hkUiRawImageSetTexture(void* __this, void* value) {
    if (!g_shuttingDown.load() && value) {
        g_texturePatcher.PatchTextureIfMatched(value);
    }
    if (oUiRawImageSetTexture) oUiRawImageSetTexture(__this, value);
}

void __cdecl hkUiSpriteOnInit(void* __this) {
    if (oUiSpriteOnInit) oUiSpriteOnInit(__this);
    if (!g_shuttingDown.load()) {
        g_texturePatcher.PatchNguiWidgetIfMatched(__this, false);
        g_texturePatcher.PatchNguiWidgetIfMatched(__this, true);
        g_texturePatcher.SweepLoadedTexturesIfNeeded(false);
    }
}

void __cdecl hkUiTextureOnInit(void* __this) {
    if (oUiTextureOnInit) oUiTextureOnInit(__this);
    if (!g_shuttingDown.load()) {
        g_texturePatcher.PatchNguiWidgetIfMatched(__this, true);
        g_texturePatcher.SweepLoadedTexturesIfNeeded(false);
    }
}

void __cdecl hkUiPanelLateUpdate(void* __this) {
    if (oUiPanelLateUpdate) oUiPanelLateUpdate(__this);
    if (!g_shuttingDown.load()) g_texturePatcher.SweepLoadedTexturesIfNeeded(false);
}

void* __cdecl hkMonoJitInit(const char* file) {
    void* domain = oMonoJitInit ? oMonoJitInit(file) : nullptr;
    if (domain) {
        g_monoJitInitDone.store(true);
    }
    return domain;
}

void* __cdecl hkMonoJitInitVersion(const char* rootDomainName, const char* runtimeVersion) {
    void* domain = oMonoJitInitVersion ? oMonoJitInitVersion(rootDomainName, runtimeVersion) : nullptr;
    if (domain) {
        g_monoJitInitDone.store(true);
    }
    return domain;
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

bool HookMonoExportFn(const char* label, void* targetPtr, LPVOID detour, LPVOID* originalOut) {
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
    g_logger.Info("HOOK", std::string("Armed init hook: ") + label + " @ " + PtrToHex(targetPtr));
    return true;
}

template <typename Fn>
bool TryInstallMonoMethodHook(
    const char* label,
    void* method,
    Fn detour,
    Fn* originalOut,
    std::unordered_set<void*>& hookedPtrs) {
    if (!method) {
        return false;
    }

    void* targetPtr = g_api.SafeCompileMethod(method);
    if (!targetPtr) {
        g_logger.Warn("HOOK", std::string("Skipped non-compilable or invalid MonoMethod for ") + label);
        return false;
    }

    if (IsTrivialRetStub(targetPtr)) {
        g_logger.Warn("HOOK", std::string("Skipped empty/stub ret method for ") + label + " @ " + PtrToHex(targetPtr));
        return false;
    }

    if (!hookedPtrs.insert(targetPtr).second) {
        g_logger.Debug("HOOK", std::string("Skipped duplicate JIT target for ") + label + " @ " + PtrToHex(targetPtr));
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

    g_logger.Info("HOOK", std::string("Installed hook: ") + label + " @ " + PtrToHex(targetPtr));
    return true;
}

bool DetectLoadedMonoModule(HMODULE& outMod, std::string& outName) {
    struct Candidate {
        const wchar_t* wname;
        const char* aname;
    };
    static constexpr Candidate kCandidates[] = {
        {L"mono-2.0-bdwgc.dll", "mono-2.0-bdwgc.dll"},
        {L"mono-2.0-sgen.dll", "mono-2.0-sgen.dll"},
        {L"mono.dll", "mono.dll"},
    };
    for (const auto& c : kCandidates) {
        if (HMODULE h = GetModuleHandleW(c.wname)) {
            outMod = h;
            outName = c.aname;
            return true;
        }
    }
    return false;
}

void InstallMonoHooks(void* domain) {
    bool expected = false;
    if (!g_hooksInstalled.compare_exchange_strong(expected, true)) {
        return;
    }
    if (!domain) {
        return;
    }

    size_t asmCount = g_api.CollectLoadedImages().size();
    g_logger.Info(
        "CORE_MONO",
        "Installing Mono hooks (" + std::to_string(asmCount) +
        " images, runtime=" + g_api.runtimeDllName +
        ", mode=" + g_config.mode + ").");

    afu::mono::ResolveMonoUnityMembers(g_api, g_members, g_logger);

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
        if (TryInstallMonoMethodHook("TextMeshProUGUI.OnEnable", g_members.mUguiOnEnable, &hkUguiOnEnable, &oUguiOnEnable, hookedPtrs)) ++hookCount;
        if (TryInstallMonoMethodHook("TextMeshProUGUI.Awake", g_members.mUguiAwake, &hkUguiAwake, &oUguiAwake, hookedPtrs)) ++hookCount;
        if (TryInstallMonoMethodHook("TextMeshProUGUI.OnPreRenderCanvas", g_members.mUguiOnPreRenderCanvas, &hkUguiOnPreRenderCanvas, &oUguiOnPreRenderCanvas, hookedPtrs)) ++hookCount;
        if (TryInstallMonoMethodHook("TextMeshPro.OnEnable", g_members.mTmp3dOnEnable, &hkTmp3dOnEnable, &oTmp3dOnEnable, hookedPtrs)) ++hookCount;
        if (TryInstallMonoMethodHook("TextMeshPro.Awake", g_members.mTmp3dAwake, &hkTmp3dAwake, &oTmp3dAwake, hookedPtrs)) ++hookCount;
        if (TryInstallMonoMethodHook("TextMeshPro.OnPreRenderObject", g_members.mTmp3dOnPreRenderObject, &hkTmp3dOnPreRenderObject, &oTmp3dOnPreRenderObject, hookedPtrs)) ++hookCount;
        if (TryInstallMonoMethodHook("TMP_Text.set_font", g_members.mTmpTextSetFont, &hkTmpSetFont, &oTmpSetFont, hookedPtrs)) ++hookCount;
        if (TryInstallMonoMethodHook("TMP_Text.set_fontSharedMaterial", g_members.mTmpTextSetSharedMaterial, &hkTmpSetSharedMaterial, &oTmpSetSharedMaterial, hookedPtrs)) ++hookCount;
        if (TryInstallMonoMethodHook("TMP_Text.set_fontMaterial", g_members.mTmpTextSetFontMaterial, &hkTmpSetFontMaterial, &oTmpSetFontMaterial, hookedPtrs)) ++hookCount;
        if (TryInstallMonoMethodHook("TMP_FontAsset.ReadFontAssetDefinition", g_members.mTmpFontReadDef, &hkTmpFontReadDef, &oTmpFontReadDef, hookedPtrs)) ++hookCount;
        if (g_members.klassTmpFontAsset) {
            if (g_members.mResourcesLoad2) {
                if (TryInstallMonoMethodHook("UnityEngine.Resources.Load(String,Type)", g_members.mResourcesLoad2, &hkResourcesLoad2, &oResourcesLoad2, hookedPtrs)) ++hookCount;
            } else if (g_members.mResourcesLoad1) {
                if (TryInstallMonoMethodHook("UnityEngine.Resources.Load(String)", g_members.mResourcesLoad1, &hkResourcesLoad1, &oResourcesLoad1, hookedPtrs)) ++hookCount;
            }
        }
    }

    if (g_config.global_options.enable_textcore) {
        if (TryInstallMonoMethodHook("TextCore.FontAsset.ReadFontAssetDefinition", g_members.mTextCoreFontReadDef, &hkTextCoreFontReadDef, &oTextCoreFontReadDef, hookedPtrs)) ++hookCount;
        if (TryInstallMonoMethodHook("UIElements.TextUtilities.GetFontAsset", g_members.mUitkGetFontAsset, &hkUitkGetFontAsset, &oUitkGetFontAsset, hookedPtrs)) ++hookCount;
    }

    if (g_config.global_options.enable_legacy_ui) {
        if (TryInstallMonoMethodHook("UnityEngine.UI.Text.OnEnable", g_members.mUiTextOnEnable, &hkUiTextOnEnable, &oUiTextOnEnable, hookedPtrs)) ++hookCount;
        if (TryInstallMonoMethodHook("UnityEngine.UI.Text.OnPopulateMesh", g_members.mUiTextOnPopulateMesh, &hkUiTextOnPopulateMesh, &oUiTextOnPopulateMesh, hookedPtrs)) ++hookCount;
        if (TryInstallMonoMethodHook("UnityEngine.UI.Text.set_font", g_members.mUiTextSetFont, &hkUiTextSetFont, &oUiTextSetFont, hookedPtrs)) ++hookCount;
        if (TryInstallMonoMethodHook("UnityEngine.TextMesh.set_font", g_members.mTextMeshSetFont, &hkTextMeshSetFont, &oTextMeshSetFont, hookedPtrs)) ++hookCount;
        if (TryInstallMonoMethodHook("UnityEngine.TextMesh.set_text", g_members.mTextMeshSetText, &hkTextMeshSetText, &oTextMeshSetText, hookedPtrs)) ++hookCount;
        if (TryInstallMonoMethodHook("NGUI.UILabel.OnInit", g_members.mUiLabelOnInit, &hkUiLabelOnInit, &oUiLabelOnInit, hookedPtrs)) ++hookCount;
        if (TryInstallMonoMethodHook("NGUI.UILabel.ProcessText", g_members.mUiLabelProcessText2, &hkUiLabelProcessText2, &oUiLabelProcessText2, hookedPtrs)) ++hookCount;
        if (TryInstallMonoMethodHook("NGUI.UILabel.set_bitmapFont", g_members.mUiLabelSetBitmapFont, &hkUiLabelSetBitmapFont, &oUiLabelSetBitmapFont, hookedPtrs)) ++hookCount;
        if (TryInstallMonoMethodHook("NGUI.UILabel.set_trueTypeFont", g_members.mUiLabelSetTrueTypeFont, &hkUiLabelSetTrueTypeFont, &oUiLabelSetTrueTypeFont, hookedPtrs)) ++hookCount;
    }

    if (g_texturePatcher.IsEnabled()) {
        if (TryInstallMonoMethodHook("UnityEngine.Canvas.SendWillRenderCanvases", g_members.mCanvasSendWillRenderCanvases, &hkCanvasSendWillRenderCanvases, &oCanvasSendWillRenderCanvases, hookedPtrs)) ++hookCount;
        if (TryInstallMonoMethodHook("UnityEngine.UI.Image.OnEnable", g_members.mUiImageOnEnable, &hkUiImageOnEnable, &oUiImageOnEnable, hookedPtrs)) ++hookCount;
        if (TryInstallMonoMethodHook("UnityEngine.UI.Image.set_sprite", g_members.mUiImageSetSprite, &hkUiImageSetSprite, &oUiImageSetSprite, hookedPtrs)) ++hookCount;
        if (TryInstallMonoMethodHook("UnityEngine.UI.RawImage.OnEnable", g_members.mUiRawImageOnEnable, &hkUiRawImageOnEnable, &oUiRawImageOnEnable, hookedPtrs)) ++hookCount;
        if (TryInstallMonoMethodHook("UnityEngine.UI.RawImage.set_texture", g_members.mUiRawImageSetTexture, &hkUiRawImageSetTexture, &oUiRawImageSetTexture, hookedPtrs)) ++hookCount;
        if (TryInstallMonoMethodHook("NGUI.UISprite.OnInit", g_members.mUiSpriteOnInit, &hkUiSpriteOnInit, &oUiSpriteOnInit, hookedPtrs)) ++hookCount;
        if (TryInstallMonoMethodHook("NGUI.UITexture.OnInit", g_members.mUiTextureOnInit, &hkUiTextureOnInit, &oUiTextureOnInit, hookedPtrs)) ++hookCount;
        if (TryInstallMonoMethodHook("NGUI.UIPanel.LateUpdate", g_members.mUiPanelLateUpdate, &hkUiPanelLateUpdate, &oUiPanelLateUpdate, hookedPtrs)) ++hookCount;
    }

    g_logger.Info(
        "CORE_MONO",
        "Enabled " + std::to_string(hookCount) + " MinHook detours (Inspector=ON, TMP=" +
        (g_tmpPatcher.IsEnabled() ? "ON" : "OFF") +
        ", LegacyUI=" + (g_legacyPatcher.IsEnabled() ? "ON" : "OFF") +
        ", TextCore=" + (g_textCorePatcher.IsEnabled() ? "ON" : "OFF") +
        ", NGUI=" + (g_nguiPatcher.IsEnabled() ? "ON" : "OFF") +
        ", Textures=" + (g_texturePatcher.IsEnabled() ? "ON" : "OFF") + ").");
}

DWORD WINAPI MonoAttachAndInstallThread(LPVOID lpParam) {
    void* domain = lpParam;
    if (!domain || g_shuttingDown.load()) {
        return 0;
    }

    ScopedMonoThreadAttach attachGuard(&g_api, nullptr);
    int attachAttempts = 0;
    uint32_t lastSehCode = 0;
    for (; attachAttempts < 20 && !g_shuttingDown.load(); ++attachAttempts) {
        if (void* fresh = g_api.GetRootDomain()) {
            domain = fresh;
        }
        uint32_t sehCode = 0;
        if (void* thr = g_api.SafeThreadAttach(domain, &sehCode)) {
            attachGuard.thread = thr;
            break;
        }
        if (sehCode != 0) {
            lastSehCode = sehCode;
        }
        Sleep(150);
    }
    if (!attachGuard.thread) {
        std::string msg = "mono_thread_attach returned null after 20 attempts in post-init worker";
        if (lastSehCode != 0) {
            char hexBuf[32]{};
            std::snprintf(hexBuf, sizeof(hexBuf), "0x%08X", lastSehCode);
            msg += std::string(" (last SEH=") + hexBuf + ")";
        }
        msg += ".";
        g_logger.Warn("CORE_MONO", msg);
        return 0;
    }
    if (attachAttempts > 0) {
        g_logger.Info("CORE_MONO", "mono_thread_attach succeeded after " + std::to_string(attachAttempts + 1) + " attempts.");
    }

    // Wait for core UnityEngine assembly (loaded once first managed assemblies begin initializing)
    bool hasUnityObject = false;
    for (int elapsed = 0; elapsed < 25000 && !g_shuttingDown.load(); elapsed += 100) {
        if (g_api.FindClass({"UnityEngine"}, "Object") != nullptr) {
            hasUnityObject = true;
            break;
        }
        Sleep(100);
    }

    if (g_shuttingDown.load()) {
        return 0;
    }
    if (!hasUnityObject) {
        g_logger.Warn("CORE_MONO", "Timed out waiting for UnityEngine.Object in Mono domain; continuing with available images.");
    } else {
        // Allow lazy UnityEngine.UI / Unity.TextMeshPro / UnityEngine.TextCoreTextEngineModule assemblies to load
        int elapsedAfterFirstTextAsm = -1;
        for (int elapsed = 0; elapsed < 3000 && !g_shuttingDown.load(); elapsed += 100) {
            bool hasTmp = (g_api.FindClass({"TMPro"}, "TMP_Text") != nullptr);
            bool hasUiText = (g_api.FindClass({"UnityEngine.UI"}, "Text") != nullptr);
            bool hasNgui = (g_api.FindClass({"", "NGUI"}, "UILabel") != nullptr);
            if (hasTmp && hasUiText && hasNgui) {
                break;
            }
            if (hasTmp || hasUiText || hasNgui) {
                if (elapsedAfterFirstTextAsm < 0) {
                    elapsedAfterFirstTextAsm = 0;
                } else {
                    elapsedAfterFirstTextAsm += 100;
                }
                if (elapsedAfterFirstTextAsm >= 400) {
                    break;
                }
            }
            Sleep(100);
        }
    }

    if (g_shuttingDown.load()) {
        return 0;
    }

    InstallMonoHooks(domain);
    return 1;
}

DWORD WINAPI MonoInitThread(LPVOID /*lpParam*/) {
    HMODULE hMono = nullptr;
    std::string monoDllName;
    for (int elapsed = 0; elapsed < 30000 && !g_shuttingDown.load(); elapsed += 10) {
        if (DetectLoadedMonoModule(hMono, monoDllName)) {
            break;
        }
        Sleep(10);
    }

    if (g_shuttingDown.load()) {
        return 0;
    }
    if (!hMono) {
        g_logger.Warn("CORE_MONO", "Timed out waiting for mono-2.0-bdwgc.dll / mono-2.0-sgen.dll / mono.dll; Mono hooks skipped.");
        return 0;
    }

    std::string missing;
    if (!g_api.Resolve(hMono, monoDllName, missing)) {
        g_logger.Error("CORE_MONO", "Missing required Mono exports in " + monoDllName + ": " + missing);
        return 0;
    }
    g_logger.Info("CORE_MONO", "Resolved Mono runtime exports from " + monoDllName + ".");

    MH_STATUS mhInit = MH_Initialize();
    if (mhInit != MH_OK && mhInit != MH_ERROR_ALREADY_INITIALIZED) {
        g_logger.Error("CORE_MONO", std::string("MH_Initialize failed: ") + MH_StatusToString(mhInit));
        return 0;
    }

    void* domain = nullptr;
    bool hookedInit = false;
    {
        bool hVer = HookMonoExportFn("mono_jit_init_version", reinterpret_cast<void*>(g_api.jit_init_version), reinterpret_cast<LPVOID>(&hkMonoJitInitVersion), reinterpret_cast<LPVOID*>(&oMonoJitInitVersion));
        bool hRaw = HookMonoExportFn("mono_jit_init", reinterpret_cast<void*>(g_api.jit_init), reinterpret_cast<LPVOID>(&hkMonoJitInit), reinterpret_cast<LPVOID*>(&oMonoJitInit));
        hookedInit = hVer || hRaw;

        // Wait until BOTH root domain is non-null AND loaded assemblies exist so legacy mono.dll (Unity 5.x)
        // has finished initializing its root domain and TLS structures before we call mono_thread_attach.
        for (int elapsed = 0; elapsed < 20000 && !g_shuttingDown.load(); elapsed += 50) {
            void* dom = g_api.GetRootDomain();
            if (dom && !g_api.CollectLoadedImages().empty()) {
                if (g_monoJitInitDone.load() || !hookedInit || elapsed >= 300) {
                    Sleep(monoDllName == "mono.dll" ? 350 : 120);
                    domain = g_api.GetRootDomain();
                    if (!domain) {
                        domain = dom;
                    }
                    break;
                }
            }
            Sleep(50);
        }
        if (!domain) {
            domain = g_api.GetRootDomain();
        }
    }

    if (g_shuttingDown.load()) {
        return 0;
    }
    if (!domain) {
        g_logger.Error("CORE_MONO", "Timed out waiting for Mono root domain.");
        return 0;
    }

    // Legacy mono.dll (Boehm GC 6.x) registers Win32 threads via mono.dll!DllMain(DLL_THREAD_ATTACH).
    // Since MonoInitThread was created before mono.dll was loaded, spawn a fresh post-init worker
    // thread after Mono/Boehm GC initialization so DllMain(DLL_THREAD_ATTACH) registers the thread.
    bool installed = false;
    for (int spawnAttempt = 0; spawnAttempt < 3 && !g_shuttingDown.load(); ++spawnAttempt) {
        if (void* fresh = g_api.GetRootDomain()) {
            domain = fresh;
        }
        g_logger.Info(
            "CORE_MONO",
            "Spawning post-init Mono hook worker thread (runtime=" + monoDllName +
            ", attempt=" + std::to_string(spawnAttempt + 1) + ").");

        HANDLE hWorker = CreateThread(nullptr, 0, MonoAttachAndInstallThread, domain, 0, nullptr);
        if (hWorker) {
            WaitForSingleObject(hWorker, INFINITE);
            DWORD exitCode = 0;
            GetExitCodeThread(hWorker, &exitCode);
            CloseHandle(hWorker);
            if (exitCode != 0) {
                installed = true;
                break;
            }
            if (spawnAttempt < 2 && !g_shuttingDown.load()) {
                Sleep(500);
            }
        } else {
            installed = (MonoAttachAndInstallThread(domain) != 0);
            break;
        }
    }

    if (!installed && !g_shuttingDown.load()) {
        g_logger.Error("CORE_MONO", "mono_thread_attach failed across post-init worker threads; aborting Mono initialization.");
    }
    return 0;
}

} // namespace

extern "C" __declspec(dllexport) int __cdecl AFU_InitializeCore(const wchar_t* gameDir, const wchar_t* configPath) {
    (void)MH_StatusToString(MH_OK);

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
    g_logger.Info("CORE_MONO", std::string("Handshake OK | arch=") + afu::GetArchName() + " | mode=" + g_config.mode + " | gameDir=" + afu::WideToUtf8(g_gameDirW));

    if (afu::RegisterVirtualOsFontsFromGame(g_gameDirW, g_config, &g_logger) > 0) {
        afu::InstallVirtualOsFontHooks(&g_logger);
    }

    bool expected = false;
    if (g_initStarted.compare_exchange_strong(expected, true)) {
        HANDLE hThread = CreateThread(nullptr, 0, MonoInitThread, nullptr, 0, nullptr);
        if (hThread) {
            CloseHandle(hThread);
        }
    }
    return 1;
}

extern "C" __declspec(dllexport) const char* AFU_CoreMonoInfo() {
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
