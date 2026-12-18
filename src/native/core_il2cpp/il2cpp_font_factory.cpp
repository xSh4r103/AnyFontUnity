#include "il2cpp_font_factory.h"
#include "afu_contracts.h"
#include "afu_sdf_baker.h"
#include "afu_utf8.h"
#include "afu_virtual_os_fonts.h"

#include <windows.h>
#include <algorithm>
#include <cctype>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <memory>
#include <mutex>
#include <string>
#include <unordered_map>
#include <unordered_set>
#include <vector>

namespace afu::il2cpp {

namespace {

bool FileExistsW(const std::wstring& path) {
    DWORD attrs = GetFileAttributesW(path.c_str());
    return attrs != INVALID_FILE_ATTRIBUTES && !(attrs & FILE_ATTRIBUTE_DIRECTORY);
}

std::string NormalizeForwardSlashUtf8(const std::wstring& widePath) {
    std::string utf8 = afu::WideToUtf8(widePath);
    for (char& ch : utf8) {
        if (ch == '\\') {
            ch = '/';
        }
    }
    return utf8;
}

std::string GetFileStemUtf8(const std::wstring& widePath) {
    size_t slash = widePath.find_last_of(L"\\/");
    std::wstring name = (slash == std::wstring::npos) ? widePath : widePath.substr(slash + 1);
    size_t dot = name.find_last_of(L'.');
    if (dot != std::wstring::npos) {
        name.resize(dot);
    }
    return afu::WideToUtf8(name);
}

bool ReadFileBytes(const std::wstring& filePath, std::vector<uint8_t>& outBytes) {
    HANDLE hFile = CreateFileW(
        filePath.c_str(),
        GENERIC_READ,
        FILE_SHARE_READ | FILE_SHARE_WRITE,
        nullptr,
        OPEN_EXISTING,
        FILE_ATTRIBUTE_NORMAL,
        nullptr);
    if (hFile == INVALID_HANDLE_VALUE) {
        return false;
    }

    LARGE_INTEGER sz{};
    if (!GetFileSizeEx(hFile, &sz) || sz.QuadPart <= 12 || sz.QuadPart > 64LL * 1024 * 1024) {
        CloseHandle(hFile);
        return false;
    }

    outBytes.resize(static_cast<size_t>(sz.QuadPart));
    size_t totalRead = 0;
    while (totalRead < outBytes.size()) {
        DWORD toRead = static_cast<DWORD>(outBytes.size() - totalRead);
        DWORD readNow = 0;
        if (!ReadFile(hFile, outBytes.data() + totalRead, toRead, &readNow, nullptr) || readNow == 0) {
            CloseHandle(hFile);
            return false;
        }
        totalRead += readNow;
    }
    CloseHandle(hFile);
    return true;
}

uint16_t ReadBE16(const uint8_t* p) {
    return static_cast<uint16_t>((static_cast<uint16_t>(p[0]) << 8) | p[1]);
}

uint32_t ReadBE32(const uint8_t* p) {
    return (static_cast<uint32_t>(p[0]) << 24) |
           (static_cast<uint32_t>(p[1]) << 16) |
           (static_cast<uint32_t>(p[2]) << 8) |
           static_cast<uint32_t>(p[3]);
}

std::vector<std::string> ExtractFontFamilyNamesUtf8(const std::wstring& filePath) {
    std::vector<std::string> candidates;
    std::unordered_set<std::string> seen;
    auto pushUnique = [&](const std::string& val) {
        if (!val.empty() && seen.insert(val).second) {
            candidates.push_back(val);
        }
    };

    std::vector<uint8_t> data;
    if (ReadFileBytes(filePath, data) && data.size() >= 12) {
        uint16_t numTables = ReadBE16(data.data() + 4);
        if (12ULL + static_cast<size_t>(numTables) * 16ULL <= data.size()) {
            uint32_t nameOffset = 0;
            uint32_t nameLength = 0;
            for (uint16_t i = 0; i < numTables; ++i) {
                const uint8_t* rec = data.data() + 12 + static_cast<size_t>(i) * 16;
                if (ReadBE32(rec) == 0x6E616D65u) { // 'name'
                    nameOffset = ReadBE32(rec + 8);
                    nameLength = ReadBE32(rec + 12);
                    break;
                }
            }

            if (nameOffset > 0 && static_cast<uint64_t>(nameOffset) + 6ULL <= data.size()) {
                const uint8_t* nameTbl = data.data() + nameOffset;
                size_t maxTblSize = std::min<size_t>(data.size() - nameOffset, nameLength);
                if (maxTblSize >= 6) {
                    uint16_t count = ReadBE16(nameTbl + 2);
                    uint16_t stringOffset = ReadBE16(nameTbl + 4);
                    if (6ULL + static_cast<size_t>(count) * 12ULL <= maxTblSize) {
                        std::vector<std::string> preferred1;
                        std::vector<std::string> preferred16;
                        std::vector<std::string> preferred4;
                        std::vector<std::string> macFallback;

                        for (uint16_t i = 0; i < count; ++i) {
                            const uint8_t* entry = nameTbl + 6 + static_cast<size_t>(i) * 12;
                            uint16_t platformId = ReadBE16(entry + 0);
                            uint16_t nameId = ReadBE16(entry + 6);
                            uint16_t length = ReadBE16(entry + 8);
                            uint16_t offset = ReadBE16(entry + 10);

                            if ((nameId != 1 && nameId != 16 && nameId != 4) || length == 0) {
                                continue;
                            }
                            uint64_t absStart = static_cast<uint64_t>(stringOffset) + offset;
                            if (absStart + length > maxTblSize) {
                                continue;
                            }

                            const uint8_t* strBytes = nameTbl + absStart;
                            std::string decoded;
                            if (platformId == 3 || platformId == 0) {
                                std::wstring ws;
                                ws.reserve(length / 2);
                                for (size_t j = 0; j + 1 < length; j += 2) {
                                    ws.push_back(static_cast<wchar_t>((static_cast<uint16_t>(strBytes[j]) << 8) | strBytes[j + 1]));
                                }
                                decoded = afu::WideToUtf8(ws);
                                if (!decoded.empty()) {
                                    if (nameId == 1) preferred1.push_back(std::move(decoded));
                                    else if (nameId == 16) preferred16.push_back(std::move(decoded));
                                    else preferred4.push_back(std::move(decoded));
                                }
                            } else if (platformId == 1) {
                                decoded.assign(reinterpret_cast<const char*>(strBytes), length);
                                if (!decoded.empty()) {
                                    macFallback.push_back(std::move(decoded));
                                }
                            }
                        }

                        for (const auto& s : preferred1) pushUnique(s);
                        for (const auto& s : preferred16) pushUnique(s);
                        for (const auto& s : preferred4) pushUnique(s);
                        for (const auto& s : macFallback) pushUnique(s);
                    }
                }
            }
        }
    }

    pushUnique(GetFileStemUtf8(filePath));
    return candidates;
}

void RegisterPrivateOsFont(const std::wstring& fontPathW, afu::Logger& logger) {
    HMODULE hGdi = LoadLibraryW(L"gdi32.dll");
    if (!hGdi) {
        return;
    }
    using AddFontResourceExW_t = int(WINAPI*)(LPCWSTR, DWORD, PVOID);
    auto pAddFont = reinterpret_cast<AddFontResourceExW_t>(GetProcAddress(hGdi, "AddFontResourceExW"));
    if (pAddFont) {
        constexpr DWORD kFrPrivate = 0x10;
        int added = pAddFont(fontPathW.c_str(), kFrPrivate, nullptr);
        logger.Debug("FONT_FACTORY", "AddFontResourceExW returned " + std::to_string(added));
    }
}

void KeepAliveUnityObject(const Il2CppApi& api, const ResolvedUnityMembers& members, void* obj) {
    if (!obj) {
        return;
    }
    api.PinObject(obj);
    if (members.mObjectSetHideFlags) {
        // HideFlags.DontUnloadUnusedAsset (32) | HideFlags.DontSaveInEditor/Build (61 -> use 32 safe runtime flag)
        int32_t hideFlags = 32;
        void* args[1] = {&hideFlags};
        void* res = nullptr;
        void* exc = nullptr;
        api.SafeRuntimeInvoke(members.mObjectSetHideFlags, obj, args, res, exc);
    }
}

void EnsureFontEngineInitialized(const Il2CppApi& api, const ResolvedUnityMembers& members, afu::Logger& logger) {
    static bool s_initialized = false;
    if (s_initialized || !members.mFontEngineInitialize) {
        return;
    }
    s_initialized = true;
    void* res = nullptr;
    void* exc = nullptr;
    if (api.SafeRuntimeInvoke(members.mFontEngineInitialize, nullptr, nullptr, res, exc) && !exc) {
        logger.Debug("FONT_FACTORY", "FontEngine.InitializeFontEngine() invoked.");
    }
}

bool HasValidUnityFontMaterial(const Il2CppApi& api, const ResolvedUnityMembers& members, void* fontObj) {
    if (!fontObj) {
        return false;
    }
    if (!members.mFontGetMaterial) {
        return true;
    }
    void* mat = nullptr;
    void* exc = nullptr;
    return api.SafeRuntimeInvoke(members.mFontGetMaterial, fontObj, nullptr, mat, exc) && !exc && mat != nullptr;
}

std::string NormalizeOsFontMatchKey(const std::string& raw) {
    std::string out;
    out.reserve(raw.size());
    for (unsigned char ch : raw) {
        if (std::isalnum(ch)) {
            out.push_back(static_cast<char>(std::tolower(ch)));
        }
    }
    return out;
}

std::vector<std::string> QueryUnityOsInstalledFontNames(
    const Il2CppApi& api,
    const ResolvedUnityMembers& members) {
    std::vector<std::string> names;
    if (!members.klassFont || !api.object_get_class) {
        return names;
    }

    void* mGetOs = api.FindMethod(members.klassFont, "GetOSInstalledFontNames", 0);
    if (!mGetOs) {
        return names;
    }

    void* arrObj = nullptr;
    void* exc = nullptr;
    if (!api.SafeRuntimeInvoke(mGetOs, nullptr, nullptr, arrObj, exc) || exc || !arrObj) {
        return names;
    }

    void* arrClass = api.object_get_class(arrObj);
    if (!arrClass) {
        return names;
    }

    void* mGetLen = api.FindMethod(arrClass, "get_Length", 0);
    void* mGetVal = api.FindMethodBySignature(arrClass, "GetValue", 1, "Int32");
    if (!mGetLen || !mGetVal) {
        return names;
    }

    void* lenRes = nullptr;
    if (!api.SafeRuntimeInvoke(mGetLen, arrObj, nullptr, lenRes, exc) || exc || !lenRes) {
        return names;
    }

    int32_t len = 0;
    if (!api.ReadBoxedInt32(lenRes, len) || len <= 0) {
        return names;
    }

    names.reserve(static_cast<size_t>(len));
    for (int32_t i = 0; i < len; ++i) {
        int32_t idx = i;
        void* args[1] = {&idx};
        void* elem = nullptr;
        void* elemExc = nullptr;
        if (api.SafeRuntimeInvoke(mGetVal, arrObj, args, elem, elemExc) && !elemExc && elem) {
            std::string item = api.ReadIl2CppStringUtf8(elem);
            if (!item.empty()) {
                names.push_back(std::move(item));
            }
        }
    }
    return names;
}

void* TryCreateOsBackedUnityFont(
    const Il2CppApi& api,
    const ResolvedUnityMembers& members,
    const std::wstring& fontPathW,
    int samplingSize,
    afu::Logger& logger) {
    if (!members.klassFont) {
        return nullptr;
    }

    void* mCreateOs = api.FindMethodBySignature(members.klassFont, "CreateDynamicFontFromOSFont", 2, "String");
    if (!mCreateOs) {
        mCreateOs = api.FindMethod(members.klassFont, "CreateDynamicFontFromOSFont", 2);
    }
    if (!mCreateOs) {
        return nullptr;
    }

    afu::RegisterVirtualOsFontFile(fontPathW, nullptr);
    RegisterPrivateOsFont(fontPathW, logger);
    int32_t size = samplingSize > 0 ? samplingSize : 32;
    std::vector<std::string> candidates = ExtractFontFamilyNamesUtf8(fontPathW);
    std::vector<std::string> osNames = QueryUnityOsInstalledFontNames(api, members);

    auto invokeOsCreate = [&](const std::string& familyName, bool verifiedVirtualOrOs) -> void* {
        void* familyStr = api.NewStringUtf8(familyName);
        if (!familyStr) {
            return nullptr;
        }
        void* args[2] = {familyStr, &size};
        void* res = nullptr;
        void* exc = nullptr;
        if (api.SafeRuntimeInvoke(mCreateOs, nullptr, args, res, exc) && !exc && res) {
            if (HasValidUnityFontMaterial(api, members, res)) {
                if (verifiedVirtualOrOs) {
                    logger.Info("FONT_FACTORY", "[FONT_FACTORY] Matched OS/virtual font \"" + familyName + "\" (osFontsCount=" + std::to_string(osNames.size()) + ")");
                } else {
                    logger.Debug("FONT_FACTORY", "Loaded UnityEngine.Font via CreateDynamicFontFromOSFont(\"" + familyName + "\").");
                }
                return res;
            }
            logger.Warn("FONT_FACTORY", "CreateDynamicFontFromOSFont(\"" + familyName + "\") returned Font with null material.");
        } else if (exc) {
            logger.Warn("FONT_FACTORY", "CreateDynamicFontFromOSFont(\"" + familyName + "\") threw: " + api.FormatException(exc));
        }
        return nullptr;
    };

    if (!osNames.empty()) {
        std::string matchedUnityName;
        for (const std::string& cand : candidates) {
            for (const std::string& osName : osNames) {
                if (afu::EqualsIgnoreCaseAscii(cand, osName)) {
                    matchedUnityName = osName;
                    break;
                }
            }
            if (!matchedUnityName.empty()) {
                break;
            }
        }
        if (matchedUnityName.empty()) {
            for (const std::string& cand : candidates) {
                std::string candKey = NormalizeOsFontMatchKey(cand);
                if (candKey.empty()) {
                    continue;
                }
                for (const std::string& osName : osNames) {
                    if (candKey == NormalizeOsFontMatchKey(osName)) {
                        matchedUnityName = osName;
                        break;
                    }
                }
                if (!matchedUnityName.empty()) {
                    break;
                }
            }
        }

        if (!matchedUnityName.empty()) {
            if (void* fontObj = invokeOsCreate(matchedUnityName, true)) {
                return fontObj;
            }
        } else {
            std::string candList;
            for (size_t i = 0; i < candidates.size(); ++i) {
                if (i > 0) candList += ", ";
                candList += "\"" + candidates[i] + "\"";
            }
            logger.Warn(
                "FONT_FACTORY",
                "None of candidate OS font names [" + candList + "] appeared in Unity GetOSInstalledFontNames() (osFontsCount=" +
                    std::to_string(osNames.size()) + "); skipping silent Arial fallback.");
            return nullptr;
        }
    } else {
        for (const std::string& familyName : candidates) {
            if (void* fontObj = invokeOsCreate(familyName, false)) {
                return fontObj;
            }
        }
    }

    return nullptr;
}

void* CreateUnityFontFromFile(
    const Il2CppApi& api,
    const ResolvedUnityMembers& members,
    const std::wstring& fontPathW,
    const std::string& fontPathUtf8,
    int samplingSize,
    afu::Logger& logger,
    bool requireMaterial = false) {
    if (!members.klassFont) {
        return nullptr;
    }

    void* loadedFont = nullptr;

    // For Legacy UI rendering (requireMaterial == true), OS-backed dynamic fonts guarantee a valid GUI/Text Shader material across Unity 5.x..6.3.
    if (requireMaterial) {
        loadedFont = TryCreateOsBackedUnityFont(api, members, fontPathW, samplingSize, logger);
    }

    // Strategy A: icall Internal_CreateFontFromPath
    if (!loadedFont && api.object_new && api.resolve_icall) {
        void* icall = api.resolve_icall("UnityEngine.Font::Internal_CreateFontFromPath");
        if (icall) {
            void* fontObj = api.SafeObjectNew(members.klassFont);
            void* pathStr = api.NewStringUtf8(fontPathUtf8);
            if (fontObj && pathStr && api.SafeInvokeIcall2(icall, fontObj, pathStr)) {
                if (!requireMaterial || HasValidUnityFontMaterial(api, members, fontObj)) {
                    loadedFont = fontObj;
                    logger.Debug("FONT_FACTORY", "Loaded UnityEngine.Font via icall Internal_CreateFontFromPath.");
                } else {
                    logger.Warn("FONT_FACTORY", "icall Internal_CreateFontFromPath succeeded but font.material is null.");
                }
            }
        }
    }

    // Strategy B: Managed Internal_CreateFontFromPath(Font, string)
    if (!loadedFont && api.object_new) {
        if (void* mInternal = api.FindMethod(members.klassFont, "Internal_CreateFontFromPath", 2)) {
            void* fontObj = api.SafeObjectNew(members.klassFont);
            void* pathStr = api.NewStringUtf8(fontPathUtf8);
            if (fontObj && pathStr) {
                void* args[2] = {fontObj, pathStr};
                void* res = nullptr;
                void* exc = nullptr;
                if (api.SafeRuntimeInvoke(mInternal, nullptr, args, res, exc) && !exc) {
                    if (!requireMaterial || HasValidUnityFontMaterial(api, members, fontObj)) {
                        loadedFont = fontObj;
                        logger.Debug("FONT_FACTORY", "Loaded UnityEngine.Font via managed Internal_CreateFontFromPath.");
                    } else {
                        logger.Warn("FONT_FACTORY", "Internal_CreateFontFromPath succeeded but font.material is null.");
                    }
                } else if (exc) {
                    logger.Warn("FONT_FACTORY", "Internal_CreateFontFromPath threw: " + api.FormatException(exc));
                }
            }
        }
    }

    // Strategy C: AddFontResourceExW + Font.CreateDynamicFontFromOSFont(familyName, size)
    if (!loadedFont && !requireMaterial) {
        loadedFont = TryCreateOsBackedUnityFont(api, members, fontPathW, samplingSize, logger);
    }

    // Strategy D: Last-resort Font..ctor(string) for non-Legacy TMP inputs ONLY.
    if (!loadedFont && !requireMaterial && api.object_new) {
        if (void* ctor1 = api.FindMethodBySignature(members.klassFont, ".ctor", 1, "String")) {
            void* fontObj = api.SafeObjectNew(members.klassFont);
            void* pathStr = api.NewStringUtf8(fontPathUtf8);
            if (fontObj && pathStr) {
                void* args[1] = {pathStr};
                void* res = nullptr;
                void* exc = nullptr;
                if (api.SafeRuntimeInvoke(ctor1, fontObj, args, res, exc) && !exc) {
                    loadedFont = fontObj;
                    logger.Debug("FONT_FACTORY", "Loaded UnityEngine.Font via Font..ctor(string).");
                }
            }
        }
    }

    if (loadedFont) {
        KeepAliveUnityObject(api, members, loadedFont);
    }
    return loadedFont;
}

std::vector<void*> CollectCreateFontAssetMethods(const Il2CppApi& api, void* fontAssetClass) {
    std::vector<void*> methods;
    if (!fontAssetClass || !api.class_get_methods || !api.method_get_name) {
        return methods;
    }

    void* cur = fontAssetClass;
    while (cur) {
        void* iter = nullptr;
        void* m = nullptr;
        while ((m = api.class_get_methods(cur, &iter)) != nullptr) {
            const char* mName = api.method_get_name(m);
            if (mName && std::strcmp(mName, "CreateFontAsset") == 0) {
                methods.push_back(m);
            }
        }
        cur = api.class_get_parent ? api.class_get_parent(cur) : nullptr;
    }
    return methods;
}

void LogCreateFontAssetOverloadsOnce(
    const Il2CppApi& api,
    void* fontAssetClass,
    const char* classLabel,
    const std::vector<void*>& overloads,
    afu::Logger& logger) {
    static std::mutex s_logMutex;
    static std::unordered_set<void*> s_loggedClasses;
    {
        std::lock_guard<std::mutex> lock(s_logMutex);
        if (!s_loggedClasses.insert(fontAssetClass).second) {
            return;
        }
    }
    std::string summary;
    for (size_t i = 0; i < overloads.size(); ++i) {
        void* m = overloads[i];
        int pCount = api.method_get_param_count ? static_cast<int>(api.method_get_param_count(m)) : 0;
        if (i > 0) summary += "; ";
        summary += "(";
        for (int p = 0; p < pCount; ++p) {
            if (p > 0) summary += ", ";
            const char* pName = api.GetParamClassName(m, static_cast<uint32_t>(p));
            summary += pName ? pName : "?";
        }
        summary += ")";
    }
    logger.Info("FONT_FACTORY", std::string(classLabel) + ".CreateFontAsset overloads [" + std::to_string(overloads.size()) + "]: " + summary);
}

void* FindHasCharacter3Method(const Il2CppApi& api, void* assetClass) {
    if (!assetClass || !api.class_get_methods || !api.method_get_name || !api.method_get_param_count) {
        return api.FindMethod(assetClass, "HasCharacter", 3);
    }
    void* fallback = nullptr;
    void* cur = assetClass;
    while (cur) {
        void* iter = nullptr;
        void* m = nullptr;
        while ((m = api.class_get_methods(cur, &iter)) != nullptr) {
            const char* mName = api.method_get_name(m);
            if (!mName || std::strcmp(mName, "HasCharacter") != 0) continue;
            if (api.method_get_param_count(m) != 3) continue;
            const char* p0 = api.GetParamClassName(m, 0);
            if (p0 && std::strcmp(p0, "Char") == 0) {
                return m;
            }
            if (p0 && std::strcmp(p0, "UInt32") == 0) {
                fallback = m;
            }
            if (!fallback) {
                fallback = m;
            }
        }
        cur = api.class_get_parent ? api.class_get_parent(cur) : nullptr;
    }
    return fallback;
}

bool VerifyAndWarmupSdfFontAsset(
    const Il2CppApi& api,
    const ResolvedUnityMembers& members,
    void* fallbackClass,
    const char* classLabel,
    void* asset,
    bool isFilePathMode,
    afu::Logger& logger) {
    if (!asset) {
        return false;
    }

    void* assetClass = api.object_get_class ? api.object_get_class(asset) : fallbackClass;
    if (!assetClass) {
        return false;
    }

    // 1. Preserve DynamicOS (2) on file-path assets; only upgrade Static (0) -> DynamicOS (2) or Dynamic (1).
    int32_t popMode = -1;
    if (void* mGetMode = api.FindMethod(assetClass, "get_atlasPopulationMode", 0)) {
        void* res = nullptr;
        void* exc = nullptr;
        if (api.SafeRuntimeInvoke(mGetMode, asset, nullptr, res, exc) && !exc && res) {
            api.ReadBoxedInt32(res, popMode);
        }
    }

    int32_t desiredMode = isFilePathMode ? 2 : 1;
    if (popMode == 0 || (popMode < 0 && !isFilePathMode)) {
        if (void* mSetMode = api.FindMethod(assetClass, "set_atlasPopulationMode", 1)) {
            void* args[1] = {&desiredMode};
            void* r = nullptr;
            void* e = nullptr;
            if (api.SafeRuntimeInvoke(mSetMode, asset, args, r, e) && !e) {
                popMode = desiredMode;
            }
        }
    }

    if (void* mSetMulti = api.FindMethod(assetClass, "set_isMultiAtlasTexturesEnabled", 1)) {
        bool enabled = true;
        void* args[1] = {&enabled};
        void* r = nullptr;
        void* e = nullptr;
        api.SafeRuntimeInvoke(mSetMulti, asset, args, r, e);
    }

    // 2. Inspect faceInfo metrics.
    float pointSize = 0.0f;
    float scale = 0.0f;
    float lineHeight = 0.0f;
    if (void* mGetFace = api.FindMethod(assetClass, "get_faceInfo", 0)) {
        void* boxedFace = nullptr;
        void* exc = nullptr;
        if (api.SafeRuntimeInvoke(mGetFace, asset, nullptr, boxedFace, exc) && !exc && boxedFace && api.object_unbox) {
            void* faceClass = api.object_get_class ? api.object_get_class(boxedFace) : nullptr;
            void* unboxed = api.object_unbox(boxedFace);
            if (faceClass && unboxed) {
                if (void* mPt = api.FindMethod(faceClass, "get_pointSize", 0)) {
                    void* r = nullptr;
                    void* e = nullptr;
                    if (api.SafeRuntimeInvoke(mPt, unboxed, nullptr, r, e) && !e && r) {
                        api.ReadBoxedNumberAsFloat(r, pointSize);
                    }
                }
                if (void* mScale = api.FindMethod(faceClass, "get_scale", 0)) {
                    void* r = nullptr;
                    void* e = nullptr;
                    if (api.SafeRuntimeInvoke(mScale, unboxed, nullptr, r, e) && !e && r) {
                        api.ReadBoxedNumberAsFloat(r, scale);
                    }
                }
                if (void* mLh = api.FindMethod(faceClass, "get_lineHeight", 0)) {
                    void* r = nullptr;
                    void* e = nullptr;
                    if (api.SafeRuntimeInvoke(mLh, unboxed, nullptr, r, e) && !e && r) {
                        api.ReadBoxedNumberAsFloat(r, lineHeight);
                    }
                }
            }
        }
    }

    if (pointSize <= 0.0f || scale <= 0.0f) {
        logger.Warn("FONT_FACTORY", "Created TMP_FontAsset failed FaceInfo sanity check (pt=" +
            std::to_string(pointSize) + ", scale=" + std::to_string(scale) + "); rejecting tier.");
        return false;
    }

    // 3. Warmup representative glyphs across scripts so dynamic atlas texture allocates/populates before material preset cloning.
    void* mHasChar3 = FindHasCharacter3Method(api, assetClass);
    bool hasWarmupGlyph = false;
    uint32_t warmedCodepoint = 0;
    if (mHasChar3) {
        static constexpr uint32_t kWarmupProbes[] = {
            'A', 'a', '0',
            0x0410u, 0x0430u, // Cyrillic А, а
            0x0110u,          // Vietnamese Đ
            0x3042u,          // Hiragana あ
            0x4E00u,          // CJK 一
            0xAC00u           // Hangul 가
        };
        for (uint32_t probe : kWarmupProbes) {
            uint32_t ch = probe;
            bool searchFallbacks = false;
            bool tryAdd = true;
            void* args[3] = {&ch, &searchFallbacks, &tryAdd};
            void* res = nullptr;
            void* exc = nullptr;
            bool matched = false;
            if (api.SafeRuntimeInvoke(mHasChar3, asset, args, res, exc) && !exc && res &&
                api.ReadBoxedBool(res, matched) && matched) {
                hasWarmupGlyph = true;
                warmedCodepoint = probe;
                break;
            }
        }
    }

    int32_t glyphCount = 0;
    void* mGlyphTable = api.FindMethod(assetClass, "get_glyphTable", 0);
    if (!mGlyphTable) {
        mGlyphTable = api.FindMethod(assetClass, "get_characterTable", 0);
    }
    if (mGlyphTable && api.object_get_class) {
        void* listObj = nullptr;
        void* exc = nullptr;
        if (api.SafeRuntimeInvoke(mGlyphTable, asset, nullptr, listObj, exc) && !exc && listObj) {
            if (void* listClass = api.object_get_class(listObj)) {
                if (void* mCount = api.FindMethod(listClass, "get_Count", 0)) {
                    void* cntRes = nullptr;
                    void* cntExc = nullptr;
                    if (api.SafeRuntimeInvoke(mCount, listObj, nullptr, cntRes, cntExc) && !cntExc && cntRes) {
                        api.ReadBoxedInt32(cntRes, glyphCount);
                    }
                }
            }
        }
    }

    // 4. Inspect material, shader, and atlasTexture.
    void* baseMat = nullptr;
    if (void* mGetMat = api.FindMethod(assetClass, "get_material", 0)) {
        void* exc = nullptr;
        if (!api.SafeRuntimeInvoke(mGetMat, asset, nullptr, baseMat, exc) || exc) {
            baseMat = nullptr;
        }
    }
    if (!baseMat) {
        baseMat = api.ReadObjectFieldPtr(asset, "material");
    }
    if (!baseMat) {
        baseMat = api.ReadObjectFieldPtr(asset, "m_Material");
    }

    std::string shaderName;
    if (baseMat && members.mMaterialGetShader && members.mObjectGetName) {
        void* shaderObj = nullptr;
        void* exc = nullptr;
        if (api.SafeRuntimeInvoke(members.mMaterialGetShader, baseMat, nullptr, shaderObj, exc) && !exc && shaderObj) {
            void* nameObj = nullptr;
            if (api.SafeRuntimeInvoke(members.mObjectGetName, shaderObj, nullptr, nameObj, exc) && !exc && nameObj) {
                shaderName = api.ReadIl2CppStringUtf8(nameObj);
            }
        }
    }

    void* atlasTex = nullptr;
    if (void* mGetTex = api.FindMethod(assetClass, "get_atlasTexture", 0)) {
        void* exc = nullptr;
        if (!api.SafeRuntimeInvoke(mGetTex, asset, nullptr, atlasTex, exc) || exc) {
            atlasTex = nullptr;
        }
    }

    int32_t texW = 0;
    int32_t texH = 0;
    if (atlasTex) {
        if (members.mTextureGetWidth) {
            void* wRes = nullptr;
            void* wExc = nullptr;
            if (api.SafeRuntimeInvoke(members.mTextureGetWidth, atlasTex, nullptr, wRes, wExc) && !wExc && wRes) {
                api.ReadBoxedInt32(wRes, texW);
            }
        }
        if (members.mTextureGetHeight) {
            void* hRes = nullptr;
            void* hExc = nullptr;
            if (api.SafeRuntimeInvoke(members.mTextureGetHeight, atlasTex, nullptr, hRes, hExc) && !hExc && hRes) {
                api.ReadBoxedInt32(hRes, texH);
            }
        }
    }

    char warmedDesc[32]{};
    if (hasWarmupGlyph) {
        std::snprintf(warmedDesc, sizeof(warmedDesc), "true(U+%04X)", warmedCodepoint);
    } else {
        std::snprintf(warmedDesc, sizeof(warmedDesc), "false");
    }

    char diagBuf[320]{};
    std::snprintf(
        diagBuf,
        sizeof(diagBuf),
        "Verified %s: pt=%.1f scale=%.2f lh=%.1f mode=%d warmed=%s glyphs=%d mat=0x%p shader=\"%s\" atlasTex=0x%p texSize=%dx%d",
        classLabel,
        pointSize,
        scale,
        lineHeight,
        popMode,
        warmedDesc,
        glyphCount,
        baseMat,
        shaderName.c_str(),
        atlasTex,
        texW,
        texH);
    logger.Info("FONT_FACTORY", diagBuf);

    if (!baseMat) {
        logger.Warn("FONT_FACTORY", std::string("Created ") + classLabel + " has null base material; rejecting tier.");
        return false;
    }
    if (atlasTex && members.mTextureGetWidth && members.mTextureGetHeight && (texW <= 0 || texH <= 0)) {
        logger.Warn("FONT_FACTORY", std::string("Created ") + classLabel + " has 0x0 GPU atlasTexture after warmup; rejecting tier.");
        return false;
    }
    if (mHasChar3 && !hasWarmupGlyph && glyphCount == 0) {
        logger.Warn("FONT_FACTORY", std::string("Created ") + classLabel + " failed glyph warmup (no probe glyph matched and 0 glyphs); rejecting tier.");
        return false;
    }

    return true;
}

int32_t ComputeTmpSimpleHashCode(const std::string& text) {
    uint32_t h = 0;
    for (unsigned char ch : text) {
        uint8_t upper = static_cast<uint8_t>(std::toupper(ch));
        h = ((h << 5) + h) ^ static_cast<uint32_t>(upper);
    }
    return static_cast<int32_t>(h);
}

std::shared_ptr<const afu::BakedSdfAtlas> GetOrBakeSdfAtlasCached(
    const std::wstring& fontPathW,
    int32_t atlasW,
    int32_t atlasH,
    int32_t padding,
    afu::Logger& logger) {
    static std::mutex s_cacheMutex;
    static std::unordered_map<std::wstring, std::shared_ptr<const afu::BakedSdfAtlas>> s_cache;

    std::wstring key = fontPathW + L"|" + std::to_wstring(atlasW) + L"x" + std::to_wstring(atlasH);
    {
        std::lock_guard<std::mutex> lock(s_cacheMutex);
        auto it = s_cache.find(key);
        if (it != s_cache.end()) {
            return it->second;
        }
    }

    auto baked = std::make_shared<afu::BakedSdfAtlas>();
    std::string err;
    if (!afu::BakeTrueTypeSdfAtlas(fontPathW, atlasW, atlasH, padding, *baked, err)) {
        logger.Warn("FONT_FACTORY", "Tier-5 Pure-C++ SDF bake failed: " + err);
        return nullptr;
    }

    {
        std::lock_guard<std::mutex> lock(s_cacheMutex);
        auto it = s_cache.find(key);
        if (it != s_cache.end()) {
            return it->second;
        }
        s_cache.emplace(std::move(key), baked);
    }
    return baked;
}

void* TryBakeLegacyTmp10FontAsset(
    const Il2CppApi& api,
    const ResolvedUnityMembers& members,
    void* templateOrigFontAsset,
    const std::wstring& fontPathW,
    const std::string& fontPathUtf8,
    const afu::GlobalOptionsConfig& opts,
    afu::Logger& logger) {
    if (!templateOrigFontAsset || !members.klassTmpFontAsset || !members.klassObject || !api.domain_get || !api.object_get_class) {
        return nullptr;
    }

    void* domain = api.domain_get();
    if (!domain) {
        return nullptr;
    }

    int32_t atlasW = (opts.tmp_atlas_width >= 256) ? std::clamp(opts.tmp_atlas_width, 256, 2048) : 1024;
    int32_t atlasH = (opts.tmp_atlas_height >= 256) ? std::clamp(opts.tmp_atlas_height, 256, 2048) : 1024;
    int32_t prefPad = (opts.tmp_padding > 0) ? std::clamp(opts.tmp_padding, 4, 7) : 5;

    std::shared_ptr<const afu::BakedSdfAtlas> baked = GetOrBakeSdfAtlasCached(fontPathW, atlasW, atlasH, prefPad, logger);
    if (!baked || baked->rgbaPngBytes.empty() || baked->glyphs.empty()) {
        return nullptr;
    }

    void* klassTex2D = api.FindClass(domain, {"UnityEngine"}, "Texture2D");
    if (!klassTex2D) {
        logger.Warn("FONT_FACTORY", "Tier-5 abort: UnityEngine.Texture2D class not found.");
        return nullptr;
    }
    void* mTexCtor2 = api.FindMethodBySignature(klassTex2D, ".ctor", 2, "Int32");
    if (!mTexCtor2) {
        logger.Warn("FONT_FACTORY", "Tier-5 abort: Texture2D..ctor(Int32, Int32) not found.");
        return nullptr;
    }

    void* tex = api.SafeObjectNew(klassTex2D);
    if (!tex) {
        return nullptr;
    }
    {
        int32_t initW = 2;
        int32_t initH = 2;
        void* ctorArgs[2] = {&initW, &initH};
        void* res = nullptr;
        void* exc = nullptr;
        if (!api.SafeRuntimeInvoke(mTexCtor2, tex, ctorArgs, res, exc) || exc) {
            logger.Warn("FONT_FACTORY", "Tier-5 abort: Texture2D..ctor(2,2) failed.");
            return nullptr;
        }
    }

    void* pngArray = api.CreateManagedByteArray(domain, baked->rgbaPngBytes.data(), baked->rgbaPngBytes.size());
    if (!pngArray) {
        logger.Warn("FONT_FACTORY", "Tier-5 abort: CreateManagedByteArray failed.");
        return nullptr;
    }

    bool imageLoaded = false;
    void* klassImgConv = api.FindClass(domain, {"UnityEngine"}, "ImageConversion");
    if (klassImgConv) {
        void* mLoad3 = api.FindMethodByParamTypes(klassImgConv, "LoadImage", {"Texture2D", "Byte[]", "Boolean"});
        if (!mLoad3) {
            mLoad3 = api.FindMethodBySignature(klassImgConv, "LoadImage", 3, "Texture2D");
        }
        if (mLoad3) {
            bool markNonReadable = false;
            void* args[3] = {tex, pngArray, &markNonReadable};
            void* res = nullptr;
            void* exc = nullptr;
            bool ok = false;
            if (api.SafeRuntimeInvoke(mLoad3, nullptr, args, res, exc) && !exc && res && api.ReadBoxedBool(res, ok) && ok) {
                imageLoaded = true;
            }
        }
        if (!imageLoaded) {
            void* mLoad2 = api.FindMethodByParamTypes(klassImgConv, "LoadImage", {"Texture2D", "Byte[]"});
            if (mLoad2) {
                void* args[2] = {tex, pngArray};
                void* res = nullptr;
                void* exc = nullptr;
                bool ok = false;
                if (api.SafeRuntimeInvoke(mLoad2, nullptr, args, res, exc) && !exc && res && api.ReadBoxedBool(res, ok) && ok) {
                    imageLoaded = true;
                }
            }
        }
    }
    if (!imageLoaded) {
        void* mTexLoad2 = api.FindMethodByParamTypes(klassTex2D, "LoadImage", {"Byte[]", "Boolean"});
        if (!mTexLoad2) {
            mTexLoad2 = api.FindMethodBySignature(klassTex2D, "LoadImage", 2, "Byte[]");
        }
        if (mTexLoad2) {
            bool markNonReadable = false;
            void* args[2] = {pngArray, &markNonReadable};
            void* res = nullptr;
            void* exc = nullptr;
            bool ok = false;
            if (api.SafeRuntimeInvoke(mTexLoad2, tex, args, res, exc) && !exc && res && api.ReadBoxedBool(res, ok) && ok) {
                imageLoaded = true;
            }
        }
    }
    if (!imageLoaded) {
        void* mTexLoad1 = api.FindMethodByParamTypes(klassTex2D, "LoadImage", {"Byte[]"});
        if (!mTexLoad1) {
            mTexLoad1 = api.FindMethodBySignature(klassTex2D, "LoadImage", 1, "Byte[]");
        }
        if (mTexLoad1) {
            void* args[1] = {pngArray};
            void* res = nullptr;
            void* exc = nullptr;
            bool ok = false;
            if (api.SafeRuntimeInvoke(mTexLoad1, tex, args, res, exc) && !exc && res && api.ReadBoxedBool(res, ok) && ok) {
                imageLoaded = true;
            }
        }
    }
    if (!imageLoaded) {
        logger.Warn("FONT_FACTORY", "Tier-5 abort: ImageConversion.LoadImage / Texture2D.LoadImage failed.");
        return nullptr;
    }

    int32_t texW = 0;
    int32_t texH = 0;
    if (members.mTextureGetWidth && members.mTextureGetHeight) {
        void* rW = nullptr;
        void* rH = nullptr;
        void* eW = nullptr;
        void* eH = nullptr;
        if (api.SafeRuntimeInvoke(members.mTextureGetWidth, tex, nullptr, rW, eW) && !eW && rW) {
            api.ReadBoxedInt32(rW, texW);
        }
        if (api.SafeRuntimeInvoke(members.mTextureGetHeight, tex, nullptr, rH, eH) && !eH && rH) {
            api.ReadBoxedInt32(rH, texH);
        }
    }
    if (texW <= 8 || texH <= 8) {
        logger.Warn("FONT_FACTORY", "Tier-5 abort: Loaded Texture2D has invalid size.");
        return nullptr;
    }

    if (void* mSetWrap = api.FindMethod(klassTex2D, "set_wrapMode", 1)) {
        int32_t clamp = 1; // TextureWrapMode.Clamp
        void* args[1] = {&clamp};
        void* r = nullptr;
        void* e = nullptr;
        api.SafeRuntimeInvoke(mSetWrap, tex, args, r, e);
    }
    if (void* mSetFilter = api.FindMethod(klassTex2D, "set_filterMode", 1)) {
        int32_t bilinear = 1; // FilterMode.Bilinear
        void* args[1] = {&bilinear};
        void* r = nullptr;
        void* e = nullptr;
        api.SafeRuntimeInvoke(mSetFilter, tex, args, r, e);
    }
    KeepAliveUnityObject(api, members, tex);

    // Clone template font's material so it uses the game's exact TMP 1.0 shader
    void* origMat = nullptr;
    if (void* mGetMat = api.FindMethod(members.klassTmpFontAsset, "get_material", 0)) {
        void* e = nullptr;
        if (!api.SafeRuntimeInvoke(mGetMat, templateOrigFontAsset, nullptr, origMat, e) || e) {
            origMat = nullptr;
        }
    }
    if (!origMat) {
        origMat = api.ReadObjectFieldPtr(templateOrigFontAsset, "material");
    }
    if (!origMat || !members.klassMaterial || !members.mMaterialCtorClone) {
        logger.Warn("FONT_FACTORY", "Tier-5 abort: Original TMP_FontAsset material or Material clone ctor unavailable.");
        return nullptr;
    }

    void* newMat = api.SafeObjectNew(members.klassMaterial);
    if (!newMat) {
        return nullptr;
    }
    {
        void* ctorArgs[1] = {origMat};
        void* r = nullptr;
        void* e = nullptr;
        if (!api.SafeRuntimeInvoke(members.mMaterialCtorClone, newMat, ctorArgs, r, e) || e) {
            logger.Warn("FONT_FACTORY", "Tier-5 abort: Material(Material) clone ctor threw.");
            return nullptr;
        }
    }
    KeepAliveUnityObject(api, members, newMat);

    if (members.mMaterialSetTexture) {
        if (void* sMainTex = api.NewStringUtf8("_MainTex")) {
            void* args[2] = {sMainTex, tex};
            void* r = nullptr;
            void* e = nullptr;
            api.SafeRuntimeInvoke(members.mMaterialSetTexture, newMat, args, r, e);
        }
    }
    auto setMatFloat = [&](const char* prop, float val) {
        if (!members.mMaterialSetFloat) return;
        if (members.mMaterialHasProperty) {
            if (void* sProp = api.NewStringUtf8(prop)) {
                void* hArgs[1] = {sProp};
                void* hRes = nullptr;
                void* hExc = nullptr;
                bool has = false;
                if (!api.SafeRuntimeInvoke(members.mMaterialHasProperty, newMat, hArgs, hRes, hExc) ||
                    hExc || !hRes || !api.ReadBoxedBool(hRes, has) || !has) {
                    return;
                }
            }
        }
        if (void* sProp = api.NewStringUtf8(prop)) {
            void* args[2] = {sProp, &val};
            void* r = nullptr;
            void* e = nullptr;
            api.SafeRuntimeInvoke(members.mMaterialSetFloat, newMat, args, r, e);
        }
    };
    setMatFloat("_TextureWidth", static_cast<float>(baked->atlasWidth));
    setMatFloat("_TextureHeight", static_cast<float>(baked->atlasHeight));
    setMatFloat("_GradientScale", static_cast<float>(baked->padding + 1));

    // Clone TMP_FontAsset instance from templateOrigFontAsset via UnityEngine.Object.Instantiate(Object)
    void* mInstantiate = api.FindMethodBySignature(members.klassObject, "Instantiate", 1, "Object");
    void* clonedAsset = nullptr;
    if (mInstantiate) {
        void* args[1] = {templateOrigFontAsset};
        void* e = nullptr;
        if (!api.SafeRuntimeInvoke(mInstantiate, nullptr, args, clonedAsset, e) || e) {
            clonedAsset = nullptr;
        }
    }
    if (!clonedAsset) {
        void* mCreateInst = api.FindMethodBySignature(
            api.FindClass(domain, {"UnityEngine"}, "ScriptableObject"),
            "CreateInstance",
            1,
            "Type");
        (void)mCreateInst;
        logger.Warn("FONT_FACTORY", "Tier-5 abort: UnityEngine.Object.Instantiate(Object) failed.");
        return nullptr;
    }

    KeepAliveUnityObject(api, members, clonedAsset);

    std::string assetName = "[AFU] " + GetFileStemUtf8(fontPathW);
    if (members.mObjectSetName) {
        if (void* nameStr = api.NewStringUtf8(assetName)) {
            void* args[1] = {nameStr};
            void* r = nullptr;
            void* e = nullptr;
            api.SafeRuntimeInvoke(members.mObjectSetName, clonedAsset, args, r, e);
        }
    }
    if (members.mObjectSetName) {
        std::string matName = assetName + " Material";
        if (void* matNameStr = api.NewStringUtf8(matName)) {
            void* args[1] = {matNameStr};
            void* r = nullptr;
            void* e = nullptr;
            api.SafeRuntimeInvoke(members.mObjectSetName, newMat, args, r, e);
        }
    }

    int32_t assetHash = ComputeTmpSimpleHashCode(assetName);
    int32_t matHash = ComputeTmpSimpleHashCode(assetName + " Material");
    int32_t sdfType = 1; // TMP_FontAsset.FontAssetTypes.SDF
    api.WriteObjectFieldValue(clonedAsset, "hashCode", &assetHash);
    api.WriteObjectFieldPtr(clonedAsset, "material", newMat);
    api.WriteObjectFieldValue(clonedAsset, "materialHashCode", &matHash);
    api.WriteObjectFieldPtr(clonedAsset, "atlas", tex);
    api.WriteObjectFieldValue(clonedAsset, "fontAssetType", &sdfType);

    // Populate fresh TMPro.FaceInfo (m_fontInfo)
    void* faceInfoClass = api.FindClass(domain, {"TMPro"}, "FaceInfo");
    if (!faceInfoClass) {
        if (void* origFi = api.ReadObjectFieldPtr(templateOrigFontAsset, "m_fontInfo")) {
            faceInfoClass = api.object_get_class(origFi);
        }
    }
    if (faceInfoClass) {
        void* newFaceInfo = api.SafeObjectNew(faceInfoClass);
        if (newFaceInfo) {
            if (void* fiCtor = api.FindMethod(faceInfoClass, ".ctor", 0)) {
                void* r = nullptr;
                void* e = nullptr;
                api.SafeRuntimeInvoke(fiCtor, newFaceInfo, nullptr, r, e);
            }
            if (void* famStr = api.NewStringUtf8(baked->familyName)) {
                api.WriteObjectFieldPtr(newFaceInfo, "Name", famStr);
            }
            float ptSize = baked->pointSize;
            float scaleVal = 1.0f;
            int32_t charCount = static_cast<int32_t>(baked->glyphs.size());
            float lineHeight = baked->lineHeight;
            float baseline = 0.0f;
            float ascender = baked->ascender;
            float capHeight = baked->capHeight;
            float descender = baked->descender;
            float centerLine = baked->capHeight * 0.5f;
            float supOff = baked->ascender;
            float subOff = baked->descender;
            float subSize = 0.5f;
            float underline = -2.0f;
            float underlineThick = 2.0f;
            float tabWidth = baked->tabWidth;
            float paddingF = static_cast<float>(baked->padding);
            float atlasWF = static_cast<float>(baked->atlasWidth);
            float atlasHF = static_cast<float>(baked->atlasHeight);

            api.WriteObjectFieldValue(newFaceInfo, "PointSize", &ptSize);
            api.WriteObjectFieldValue(newFaceInfo, "Scale", &scaleVal);
            api.WriteObjectFieldValue(newFaceInfo, "CharacterCount", &charCount);
            api.WriteObjectFieldValue(newFaceInfo, "LineHeight", &lineHeight);
            api.WriteObjectFieldValue(newFaceInfo, "Baseline", &baseline);
            api.WriteObjectFieldValue(newFaceInfo, "Ascender", &ascender);
            api.WriteObjectFieldValue(newFaceInfo, "CapHeight", &capHeight);
            api.WriteObjectFieldValue(newFaceInfo, "Descender", &descender);
            api.WriteObjectFieldValue(newFaceInfo, "CenterLine", &centerLine);
            api.WriteObjectFieldValue(newFaceInfo, "SuperscriptOffset", &supOff);
            api.WriteObjectFieldValue(newFaceInfo, "SubscriptOffset", &subOff);
            api.WriteObjectFieldValue(newFaceInfo, "SubSize", &subSize);
            api.WriteObjectFieldValue(newFaceInfo, "Underline", &underline);
            api.WriteObjectFieldValue(newFaceInfo, "UnderlineThickness", &underlineThick);
            api.WriteObjectFieldValue(newFaceInfo, "TabWidth", &tabWidth);
            api.WriteObjectFieldValue(newFaceInfo, "Padding", &paddingF);
            api.WriteObjectFieldValue(newFaceInfo, "AtlasWidth", &atlasWF);
            api.WriteObjectFieldValue(newFaceInfo, "AtlasHeight", &atlasHF);
            api.WriteObjectFieldPtr(clonedAsset, "m_fontInfo", newFaceInfo);
        }
    }

    // Populate fresh List<TMP_Glyph> (m_glyphInfoList)
    void* origGlyphList = api.ReadObjectFieldPtr(templateOrigFontAsset, "m_glyphInfoList");
    void* glyphListClass = origGlyphList ? api.object_get_class(origGlyphList) : nullptr;
    void* glyphClass = api.FindClass(domain, {"TMPro"}, "TMP_Glyph");
    if (!glyphListClass || !glyphClass) {
        logger.Warn("FONT_FACTORY", "Tier-5 abort: m_glyphInfoList or TMP_Glyph class unavailable.");
        return nullptr;
    }

    void* newGlyphList = api.SafeObjectNew(glyphListClass);
    if (!newGlyphList) {
        return nullptr;
    }
    if (void* listCtor = api.FindMethod(glyphListClass, ".ctor", 0)) {
        void* r = nullptr;
        void* e = nullptr;
        api.SafeRuntimeInvoke(listCtor, newGlyphList, nullptr, r, e);
    }
    void* mListAdd = api.FindMethod(glyphListClass, "Add", 1);
    void* mGlyphCtor = api.FindMethod(glyphClass, ".ctor", 0);
    if (!mListAdd) {
        logger.Warn("FONT_FACTORY", "Tier-5 abort: List<TMP_Glyph>.Add not found.");
        return nullptr;
    }

    for (const afu::BakedSdfGlyph& g : baked->glyphs) {
        void* glyphObj = api.SafeObjectNew(glyphClass);
        if (!glyphObj) continue;
        if (mGlyphCtor) {
            void* r = nullptr;
            void* e = nullptr;
            api.SafeRuntimeInvoke(mGlyphCtor, glyphObj, nullptr, r, e);
        }
        int32_t gid = g.unicode;
        float gx = g.x;
        float gy = g.y;
        float gw = g.width;
        float gh = g.height;
        float gxo = g.xOffset;
        float gyo = g.yOffset;
        float gxa = g.xAdvance;
        float gscale = 1.0f;
        api.WriteObjectFieldValue(glyphObj, "id", &gid);
        api.WriteObjectFieldValue(glyphObj, "x", &gx);
        api.WriteObjectFieldValue(glyphObj, "y", &gy);
        api.WriteObjectFieldValue(glyphObj, "width", &gw);
        api.WriteObjectFieldValue(glyphObj, "height", &gh);
        api.WriteObjectFieldValue(glyphObj, "xOffset", &gxo);
        api.WriteObjectFieldValue(glyphObj, "yOffset", &gyo);
        api.WriteObjectFieldValue(glyphObj, "xAdvance", &gxa);
        api.WriteObjectFieldValue(glyphObj, "scale", &gscale);

        void* addArgs[1] = {glyphObj};
        void* r = nullptr;
        void* e = nullptr;
        api.SafeRuntimeInvoke(mListAdd, newGlyphList, addArgs, r, e);
    }
    api.WriteObjectFieldPtr(clonedAsset, "m_glyphInfoList", newGlyphList);

    // Replace fallbackFontAssets with a clean empty List<TMP_FontAsset> so template fallbacks don't leak
    if (void* origFbList = api.ReadObjectFieldPtr(templateOrigFontAsset, "fallbackFontAssets")) {
        if (void* fbListClass = api.object_get_class(origFbList)) {
            if (void* newFbList = api.SafeObjectNew(fbListClass)) {
                if (void* fbCtor = api.FindMethod(fbListClass, ".ctor", 0)) {
                    void* r = nullptr;
                    void* e = nullptr;
                    api.SafeRuntimeInvoke(fbCtor, newFbList, nullptr, r, e);
                }
                api.WriteObjectFieldPtr(clonedAsset, "fallbackFontAssets", newFbList);
            }
        }
    }

    // Clear any cloned dictionary before calling ReadFontDefinition()
    if (void* charDict = api.ReadObjectFieldPtr(clonedAsset, "m_characterDictionary")) {
        if (void* dictCls = api.object_get_class(charDict)) {
            if (void* mClear = api.FindMethod(dictCls, "Clear", 0)) {
                void* r = nullptr;
                void* e = nullptr;
                api.SafeRuntimeInvoke(mClear, charDict, nullptr, r, e);
            }
        }
    }

    void* mReadDef = members.mTmpFontReadDef;
    if (!mReadDef) {
        mReadDef = api.FindMethod(members.klassTmpFontAsset, "ReadFontDefinition", 0);
    }
    if (mReadDef) {
        void* r = nullptr;
        void* e = nullptr;
        if (!api.SafeRuntimeInvoke(mReadDef, clonedAsset, nullptr, r, e) || e) {
            if (e) {
                logger.Warn("FONT_FACTORY", "Tier-5 ReadFontDefinition threw: " + api.FormatException(e));
            }
        }
    }

    logger.Info(
        "FONT_FACTORY",
        "[FONT_FACTORY] Tier-5 Pure-C++ SDF Baker succeeded: glyphs=" + std::to_string(baked->glyphs.size()) +
            " atlas=" + std::to_string(baked->atlasWidth) + "x" + std::to_string(baked->atlasHeight) +
            " pt=" + std::to_string(static_cast<int>(baked->pointSize)) +
            " pad=" + std::to_string(baked->padding) +
            " for \"" + fontPathUtf8 + "\"");
    return clonedAsset;
}

void* CreateDynamicSdfFontAssetForClass(
    const Il2CppApi& api,
    const ResolvedUnityMembers& members,
    void* fontAssetClass,
    const char* classLabel,
    const std::wstring& fontPathW,
    const afu::GlobalOptionsConfig& opts,
    afu::Logger& logger,
    void* templateOrigFontAsset) {
    if (!fontAssetClass) {
        logger.Error("FONT_FACTORY", std::string(classLabel) + " class not resolved.");
        return nullptr;
    }
    if (!FileExistsW(fontPathW)) {
        logger.Error("FONT_FACTORY", "Font file does not exist: " + afu::WideToUtf8(fontPathW));
        return nullptr;
    }

    EnsureFontEngineInitialized(api, members, logger);

    std::string fontPathUtf8 = NormalizeForwardSlashUtf8(fontPathW);
    int32_t faceIndex = 0;
    int32_t samplingSize = (opts.tmp_sampling_size > 0) ? opts.tmp_sampling_size : 90;
    int32_t padding = (opts.tmp_padding > 0) ? opts.tmp_padding : 9;
    int32_t renderMode = 4165; // GlyphRenderMode.SDFAA
    int32_t atlasWidth = (opts.tmp_atlas_width >= 256) ? opts.tmp_atlas_width : 1024;
    int32_t atlasHeight = (opts.tmp_atlas_height >= 256) ? opts.tmp_atlas_height : 1024;
    int32_t populationModeOs = 2;   // AtlasPopulationMode.DynamicOS (required by file-path LoadFontFace in Unity 6)
    int32_t populationModeFont = 1; // AtlasPopulationMode.Dynamic (for UnityEngine.Font source)
    bool multiAtlas = true;

    std::vector<void*> overloads = CollectCreateFontAssetMethods(api, fontAssetClass);
    LogCreateFontAssetOverloadsOnce(api, fontAssetClass, classLabel, overloads, logger);
    void* createdAsset = nullptr;

    // Tier 1: CreateFontAsset(string fontFilePath, int faceIndex, ...) -> try 7-arg public overload first, then 9, then 8
    for (int targetCount : {7, 9, 8}) {
        if (createdAsset) break;
        for (void* m : overloads) {
            if (!api.method_get_param_count) continue;
            int pCount = static_cast<int>(api.method_get_param_count(m));
            if (pCount != targetCount) continue;
            const char* p0 = api.GetParamClassName(m, 0);
            const char* p1 = api.GetParamClassName(m, 1);
            if (!p0 || std::strcmp(p0, "String") != 0) continue;
            if (!p1 || std::strcmp(p1, "Int32") != 0) continue;

            void* pathStr = api.NewStringUtf8(fontPathUtf8);
            if (!pathStr) continue;

            void* args[9] = {
                pathStr,
                &faceIndex,
                &samplingSize,
                &padding,
                &renderMode,
                &atlasWidth,
                &atlasHeight,
                &populationModeOs,
                &multiAtlas
            };
            void* res = nullptr;
            void* exc = nullptr;
            if (api.SafeRuntimeInvoke(m, nullptr, args, res, exc) && !exc && res) {
                logger.Info("FONT_FACTORY", std::string("Candidate ") + classLabel + " via CreateFontAsset(String, Int32, " + std::to_string(pCount) + " args) for \"" + fontPathUtf8 + "\"");
                if (VerifyAndWarmupSdfFontAsset(api, members, fontAssetClass, classLabel, res, true, logger)) {
                    createdAsset = res;
                    break;
                }
                logger.Warn("FONT_FACTORY", "Candidate from CreateFontAsset(String, " + std::to_string(pCount) + " args) failed verification; trying next.");
            } else if (exc) {
                logger.Warn("FONT_FACTORY", "CreateFontAsset(String, " + std::to_string(pCount) + ") threw: " + api.FormatException(exc));
            }
        }
    }

    // Tier 2 & 3: Create UnityEngine.Font first, then CreateFontAsset(Font, ...)
    void* unityFont = nullptr;
    if (!createdAsset) {
        unityFont = CreateUnityFontFromFile(api, members, fontPathW, fontPathUtf8, samplingSize, logger);
        if (unityFont) {
            for (int targetCount : {8, 7, 1}) {
                if (createdAsset) break;
                for (void* m : overloads) {
                    if (!api.method_get_param_count) continue;
                    int pCount = static_cast<int>(api.method_get_param_count(m));
                    if (pCount != targetCount) continue;
                    const char* p0 = api.GetParamClassName(m, 0);
                    if (!p0 || std::strcmp(p0, "Font") != 0) continue;

                    void* args[8] = {
                        unityFont,
                        &samplingSize,
                        &padding,
                        &renderMode,
                        &atlasWidth,
                        &atlasHeight,
                        &populationModeFont,
                        &multiAtlas
                    };
                    void* res = nullptr;
                    void* exc = nullptr;
                    if (api.SafeRuntimeInvoke(m, nullptr, args, res, exc) && !exc && res) {
                        logger.Info("FONT_FACTORY", std::string("Candidate ") + classLabel + " via CreateFontAsset(Font, " + std::to_string(pCount) + " args)");
                        if (VerifyAndWarmupSdfFontAsset(api, members, fontAssetClass, classLabel, res, false, logger)) {
                            createdAsset = res;
                            break;
                        }
                        logger.Warn("FONT_FACTORY", "Candidate from CreateFontAsset(Font, " + std::to_string(pCount) + " args) failed verification; trying next.");
                    } else if (exc) {
                        logger.Warn("FONT_FACTORY", "CreateFontAsset(Font, " + std::to_string(pCount) + ") threw: " + api.FormatException(exc));
                    }
                }
            }

            if (!createdAsset) {
                if (void* mSimple = api.FindMethod(fontAssetClass, "CreateFontAsset", 1)) {
                    const char* p0 = api.GetParamClassName(mSimple, 0);
                    if (!p0 || std::strcmp(p0, "Font") == 0) {
                        void* args[1] = {unityFont};
                        void* res = nullptr;
                        void* exc = nullptr;
                        if (api.SafeRuntimeInvoke(mSimple, nullptr, args, res, exc) && !exc && res) {
                            logger.Info("FONT_FACTORY", std::string("Candidate ") + classLabel + " via fallback CreateFontAsset(Font)");
                            if (VerifyAndWarmupSdfFontAsset(api, members, fontAssetClass, classLabel, res, false, logger)) {
                                createdAsset = res;
                            }
                        }
                    }
                }
            }
        }
    }

    // Tier 4: CreateFontAsset(String) 1-arg
    if (!createdAsset) {
        for (void* m : overloads) {
            if (!api.method_get_param_count || api.method_get_param_count(m) != 1) continue;
            const char* p0 = api.GetParamClassName(m, 0);
            if (!p0 || std::strcmp(p0, "String") != 0) continue;
            void* pathStr = api.NewStringUtf8(fontPathUtf8);
            if (!pathStr) continue;
            void* args[1] = {pathStr};
            void* res = nullptr;
            void* exc = nullptr;
            if (api.SafeRuntimeInvoke(m, nullptr, args, res, exc) && !exc && res) {
                logger.Info("FONT_FACTORY", std::string("Candidate ") + classLabel + " via CreateFontAsset(String)");
                if (VerifyAndWarmupSdfFontAsset(api, members, fontAssetClass, classLabel, res, true, logger)) {
                    createdAsset = res;
                    break;
                }
            }
        }
    }

    if (!createdAsset && templateOrigFontAsset && fontAssetClass == members.klassTmpFontAsset) {
        bool isModernTmp = (api.FindMethod(members.klassTmpFontAsset, "get_glyphTable", 0) != nullptr ||
                            api.FindMethod(members.klassTmpFontAsset, "get_characterTable", 0) != nullptr);
        if (isModernTmp) {
            logger.Warn(
                "FONT_FACTORY",
                "Skipping Tier-5 legacy TMP 1.0 baker on modern TMP 2+/Unity 6 font asset (uses glyphTable/characterTable).");
        } else {
            createdAsset = TryBakeLegacyTmp10FontAsset(api, members, templateOrigFontAsset, fontPathW, fontPathUtf8, opts, logger);
            if (createdAsset) {
                return createdAsset;
            }
        }
    }

    if (!createdAsset) {
        logger.Error("FONT_FACTORY", std::string("All 5 tiers failed to create a verified ") + classLabel + " for \"" + fontPathUtf8 + "\"");
        return nullptr;
    }

    KeepAliveUnityObject(api, members, createdAsset);

    void* assetClass = api.object_get_class ? api.object_get_class(createdAsset) : fontAssetClass;

    if (members.mObjectSetName) {
        std::string assetName = "[AFU] " + GetFileStemUtf8(fontPathW);
        if (void* nameStr = api.NewStringUtf8(assetName)) {
            void* args[1] = {nameStr};
            void* r = nullptr;
            void* e = nullptr;
            api.SafeRuntimeInvoke(members.mObjectSetName, createdAsset, args, r, e);
        }
    }

    // Keep base material and atlas texture alive across scene unloads
    void* baseMat = nullptr;
    if (void* mGetMat = api.FindMethod(assetClass, "get_material", 0)) {
        void* exc = nullptr;
        if (!api.SafeRuntimeInvoke(mGetMat, createdAsset, nullptr, baseMat, exc) || exc) {
            baseMat = nullptr;
        }
    }
    if (!baseMat) {
        baseMat = api.ReadObjectFieldPtr(createdAsset, "material");
    }
    KeepAliveUnityObject(api, members, baseMat);

    if (void* mGetTex = api.FindMethod(assetClass, "get_atlasTexture", 0)) {
        void* atlasTex = nullptr;
        void* exc = nullptr;
        if (api.SafeRuntimeInvoke(mGetTex, createdAsset, nullptr, atlasTex, exc) && !exc && atlasTex) {
            KeepAliveUnityObject(api, members, atlasTex);
        }
    }

    return createdAsset;
}

} // namespace

void* CreateDynamicUnityFont(
    const Il2CppApi& api,
    const ResolvedUnityMembers& members,
    const std::wstring& fontPathW,
    int samplingSize,
    afu::Logger& logger) {
    if (!members.klassFont) {
        logger.Error("FONT_FACTORY", "UnityEngine.Font class not resolved.");
        return nullptr;
    }
    if (!FileExistsW(fontPathW)) {
        logger.Error("FONT_FACTORY", "Font file does not exist: " + afu::WideToUtf8(fontPathW));
        return nullptr;
    }

    std::string fontPathUtf8 = NormalizeForwardSlashUtf8(fontPathW);
    int resolvedSize = (samplingSize > 0) ? samplingSize : 32;
    void* fontObj = CreateUnityFontFromFile(api, members, fontPathW, fontPathUtf8, resolvedSize, logger, /*requireMaterial=*/true);
    if (!fontObj) {
        logger.Error("FONT_FACTORY", "Failed to create Legacy UnityEngine.Font with valid material for \"" + fontPathUtf8 + "\"");
        return nullptr;
    }

    if (members.mObjectSetName) {
        std::string assetName = "[AFU] " + GetFileStemUtf8(fontPathW);
        if (void* nameStr = api.NewStringUtf8(assetName)) {
            void* args[1] = {nameStr};
            void* r = nullptr;
            void* e = nullptr;
            api.SafeRuntimeInvoke(members.mObjectSetName, fontObj, args, r, e);
        }
    }

    void* fontMat = nullptr;
    if (members.mFontGetMaterial) {
        void* mExc = nullptr;
        if (api.SafeRuntimeInvoke(members.mFontGetMaterial, fontObj, nullptr, fontMat, mExc) && !mExc && fontMat) {
            KeepAliveUnityObject(api, members, fontMat);
        }
    }

    char buf[256]{};
    std::snprintf(buf, sizeof(buf), "Created UnityEngine.Font 0x%p (mat=0x%p) for \"%s\"", fontObj, fontMat, fontPathUtf8.c_str());
    logger.Info("FONT_FACTORY", buf);
    return fontObj;
}

void* CreateDynamicTmpFontAsset(
    const Il2CppApi& api,
    const ResolvedUnityMembers& members,
    const std::wstring& fontPathW,
    const afu::GlobalOptionsConfig& opts,
    afu::Logger& logger,
    void* templateOrigFontAsset) {
    return CreateDynamicSdfFontAssetForClass(
        api,
        members,
        members.klassTmpFontAsset,
        "TMP_FontAsset",
        fontPathW,
        opts,
        logger,
        templateOrigFontAsset);
}

void* CreateDynamicTextCoreFontAsset(
    const Il2CppApi& api,
    const ResolvedUnityMembers& members,
    const std::wstring& fontPathW,
    const afu::GlobalOptionsConfig& opts,
    afu::Logger& logger) {
    return CreateDynamicSdfFontAssetForClass(
        api,
        members,
        members.klassTextCoreFontAsset,
        "TextCore.FontAsset",
        fontPathW,
        opts,
        logger,
        nullptr);
}

} // namespace afu::il2cpp
