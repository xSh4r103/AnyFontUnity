#include "afu_proxy_bootstrap.h"
#include "afu_common.h"
#include "afu_contracts.h"
#include "afu_logger.h"
#include "afu_utf8.h"

#include <atomic>
#include <cwctype>
#include <string>

namespace afu {

namespace {

struct BootstrapParams {
    HMODULE selfModule = nullptr;
    std::string proxyName;
};

std::atomic<bool> g_bootstrapStarted{false};

std::wstring GetModulePathSafe(HMODULE mod) {
    std::wstring buf(1024, L'\0');
    for (;;) {
        DWORD len = GetModuleFileNameW(mod, buf.data(), static_cast<DWORD>(buf.size()));
        if (len == 0) {
            return {};
        }
        if (len < buf.size() - 1) {
            buf.resize(len);
            return buf;
        }
        if (buf.size() >= 32768) {
            buf.resize(len);
            return buf;
        }
        buf.resize(buf.size() * 2);
    }
}

bool ContainsIgnoreCaseWide(const std::wstring& haystack, const wchar_t* needle) {
    if (!needle || needle[0] == L'\0') {
        return false;
    }
    std::wstring lowerHay = haystack;
    for (wchar_t& ch : lowerHay) {
        ch = static_cast<wchar_t>(std::towlower(ch));
    }
    std::wstring lowerNeedle = needle;
    for (wchar_t& ch : lowerNeedle) {
        ch = static_cast<wchar_t>(std::towlower(ch));
    }
    return lowerHay.find(lowerNeedle) != std::wstring::npos;
}

bool FileExists(const std::wstring& path) {
    DWORD attrs = GetFileAttributesW(path.c_str());
    return attrs != INVALID_FILE_ATTRIBUTES && !(attrs & FILE_ATTRIBUTE_DIRECTORY);
}

bool DirectoryExists(const std::wstring& path) {
    DWORD attrs = GetFileAttributesW(path.c_str());
    return attrs != INVALID_FILE_ATTRIBUTES && (attrs & FILE_ATTRIBUTE_DIRECTORY);
}

bool IsIgnoredHostProcess(const std::wstring& hostExePath) {
    return ContainsIgnoreCaseWide(hostExePath, L"UnityCrashHandler") ||
           ContainsIgnoreCaseWide(hostExePath, L"CrashReport") ||
           ContainsIgnoreCaseWide(hostExePath, L"BugReporter");
}

std::string AutoDetectBackend(const std::wstring& gameDir) {
    if (FileExists(gameDir + L"\\GameAssembly.dll")) {
        return "il2cpp";
    }

    if (FileExists(gameDir + L"\\mono-2.0-bdwgc.dll") ||
        FileExists(gameDir + L"\\mono.dll") ||
        FileExists(gameDir + L"\\MonoBleedingEdge\\EmbedRuntime\\mono-2.0-bdwgc.dll") ||
        FileExists(gameDir + L"\\Mono\\EmbedRuntime\\mono.dll")) {
        return "mono";
    }

    WIN32_FIND_DATAW fd{};
    std::wstring pattern = gameDir + L"\\*_Data";
    HANDLE hFind = FindFirstFileW(pattern.c_str(), &fd);
    if (hFind != INVALID_HANDLE_VALUE) {
        do {
            if (fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) {
                std::wstring dataDir = gameDir + L"\\" + fd.cFileName;
                if (DirectoryExists(dataDir + L"\\il2cpp_data")) {
                    FindClose(hFind);
                    return "il2cpp";
                }
                if (DirectoryExists(dataDir + L"\\Managed")) {
                    FindClose(hFind);
                    return "mono";
                }
            }
        } while (FindNextFileW(hFind, &fd));
        FindClose(hFind);
    }

    return {};
}

DWORD WINAPI BootstrapThread(LPVOID lpParam) {
    auto* params = static_cast<BootstrapParams*>(lpParam);
    HMODULE selfModule = params ? params->selfModule : nullptr;
    std::string proxyName = (params && !params->proxyName.empty()) ? params->proxyName : "proxy.dll";
    delete params;

    std::wstring hostExePath = GetModulePathSafe(nullptr);
    if (IsIgnoredHostProcess(hostExePath)) {
        return 0;
    }

    std::wstring selfPath = GetModulePathSafe(selfModule);
    std::wstring gameDir = GetParentDirectory(selfPath);
    if (gameDir.empty()) {
        return 0;
    }

    std::wstring afuDir = gameDir + L"\\" + kGameSubdirNameW;
    std::wstring configPath = afuDir + L"\\config.json";
    std::wstring logPath = afuDir + L"\\logs\\loader.log";

    Logger logger;
    logger.Init(logPath, LogLevel::Info, true, true);
    logger.Info("LOADER", std::string("AnyFontUnity Proxy Loader v") + GetBuildVersion() + " (" + GetArchName() + ", via " + proxyName + ")");
    logger.Info("LOADER", "Host Process: " + WideToUtf8(hostExePath));
    logger.Info("LOADER", "Game Directory: " + WideToUtf8(gameDir));

    RuntimeConfig cfg;
    std::string cfgErr;
    bool hasConfig = LoadRuntimeConfigFromFile(configPath, cfg, cfgErr);
    if (hasConfig) {
        logger.SetLevel(ParseLogLevel(cfg.logging.level));
        logger.Info("LOADER", "Loaded config.json (mode=" + cfg.mode + ", backend=" + cfg.game_info.backend + ")");
        if (EqualsIgnoreCaseAscii(cfg.mode, "disabled")) {
            logger.Info("LOADER", "Mode is disabled. Skipping core load.");
            logger.Info("LOADER", "Proxy bootstrap finished.");
            return 0;
        }
        logger.SetEnabled(cfg.logging.enabled);
    } else {
        logger.Warn("LOADER", "config.json unavailable (" + cfgErr + "). Falling back to auto-detect.");
        cfg.game_info.backend = "auto";
    }

    std::string backend;
    if (EqualsIgnoreCaseAscii(cfg.game_info.backend, "il2cpp")) {
        backend = "il2cpp";
    } else if (EqualsIgnoreCaseAscii(cfg.game_info.backend, "mono")) {
        backend = "mono";
    } else {
        backend = AutoDetectBackend(gameDir);
        logger.Info("LOADER", "Auto-detected backend: " + (backend.empty() ? std::string("none") : backend));
    }

    if (backend.empty()) {
        logger.Error("LOADER", "Unable to detect Unity backend (neither IL2CPP nor Mono found).");
        logger.Info("LOADER", "Proxy bootstrap finished.");
        return 0;
    }

    const wchar_t* coreFileName = (backend == "il2cpp") ? L"afu_core_il2cpp.dll" : L"afu_core_mono.dll";
    std::wstring corePath = afuDir + L"\\" + coreFileName;
    if (!FileExists(corePath)) {
        logger.Error("LOADER", "Core DLL not found: " + WideToUtf8(corePath));
        logger.Info("LOADER", "Proxy bootstrap finished.");
        return 0;
    }

    HMODULE hCore = LoadLibraryW(corePath.c_str());
    if (!hCore) {
        DWORD err = GetLastError();
        std::string extra = (err == ERROR_BAD_EXE_FORMAT)
            ? " (ERROR_BAD_EXE_FORMAT: architecture mismatch between game/proxy and core DLL)"
            : "";
        logger.Error("LOADER", "LoadLibraryW failed for " + WideToUtf8(corePath) + " | Win32=" + std::to_string(err) + extra);
        logger.Info("LOADER", "Proxy bootstrap finished.");
        return 0;
    }

    auto initFn = reinterpret_cast<AFU_InitializeCore_t>(GetProcAddress(hCore, kCoreInitExportName));
    if (!initFn) {
        logger.Error("LOADER", "Core DLL missing export AFU_InitializeCore.");
        logger.Info("LOADER", "Proxy bootstrap finished.");
        return 0;
    }

    int initResult = initFn(gameDir.c_str(), hasConfig ? configPath.c_str() : L"");
    logger.Info("LOADER", std::string("Loaded ") + WideToUtf8(coreFileName) + " | AFU_InitializeCore returned " + std::to_string(initResult));
    logger.Info("LOADER", "Proxy bootstrap finished.");
    return 0;
}

} // namespace

void StartProxyBootstrap(HMODULE selfModule, const char* proxyName) {
    bool expected = false;
    if (g_bootstrapStarted.compare_exchange_strong(expected, true)) {
        auto* params = new BootstrapParams{selfModule, proxyName ? proxyName : "proxy.dll"};
        HANDLE hThread = CreateThread(nullptr, 0, BootstrapThread, params, 0, nullptr);
        if (hThread) {
            CloseHandle(hThread);
        } else {
            delete params;
        }
    }
}

} // namespace afu
