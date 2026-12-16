#include <windows.h>
#include <nlohmann/json.hpp>
#include <cstdio>
#include <cstring>
#include <string>
#include <vector>

#include "afu_common.h"
#include "afu_contracts.h"
#include "afu_logger.h"
#include "afu_png_decoder.h"
#include "afu_sdf_baker.h"
#include "afu_utf8.h"
#include "afu_virtual_os_fonts.h"

namespace {

int RunVirtualOsFontVfsTest() {
    wchar_t tempDir[MAX_PATH]{};
    DWORD n = GetTempPathW(MAX_PATH, tempDir);
    if (n == 0 || n >= MAX_PATH) {
        std::fprintf(stderr, "GetTempPathW failed\n");
        return 10;
    }

    std::wstring tempSubDir = std::wstring(tempDir) + L"Th\u1EED Nghi\u1EC7m VFS Ti\u1EBFng Vi\u1EC7t & Test_" + std::to_wstring(GetCurrentProcessId());
    if (!CreateDirectoryW(tempSubDir.c_str(), nullptr) && GetLastError() != ERROR_ALREADY_EXISTS) {
        std::fprintf(stderr, "Failed to create Unicode temp directory (err=%lu)\n", GetLastError());
        return 11;
    }

    std::wstring tempFontPath = tempSubDir + L"\\Font Ti\u1EBFng Vi\u1EC7t (M\u1EABu).ttf";
    const char kPayload[] = "AFU_VFS_TEST_PAYLOAD_123456";
    constexpr DWORD kPayloadLen = static_cast<DWORD>(sizeof(kPayload) - 1);

    {
        HANDLE hCreate = CreateFileW(
            tempFontPath.c_str(),
            GENERIC_WRITE,
            0,
            nullptr,
            CREATE_ALWAYS,
            FILE_ATTRIBUTE_NORMAL,
            nullptr);
        if (hCreate == INVALID_HANDLE_VALUE) {
            RemoveDirectoryW(tempSubDir.c_str());
            std::fprintf(stderr, "Failed to create temp font file (err=%lu)\n", GetLastError());
            return 11;
        }
        DWORD written = 0;
        BOOL ok = WriteFile(hCreate, kPayload, kPayloadLen, &written, nullptr);
        CloseHandle(hCreate);
        if (!ok || written != kPayloadLen) {
            DeleteFileW(tempFontPath.c_str());
            RemoveDirectoryW(tempSubDir.c_str());
            std::fprintf(stderr, "Failed to write temp font payload\n");
            return 12;
        }
    }

    auto cleanup = [&](int code) -> int {
        afu::UninstallVirtualOsFontHooks();
        DeleteFileW(tempFontPath.c_str());
        RemoveDirectoryW(tempSubDir.c_str());
        return code;
    };

    std::wstring virtualNameW;
    if (!afu::RegisterVirtualOsFontFile(tempFontPath, &virtualNameW) || virtualNameW.empty()) {
        std::fprintf(stderr, "RegisterVirtualOsFontFile failed\n");
        return cleanup(13);
    }

    if (!afu::InstallVirtualOsFontHooks(nullptr)) {
        std::fprintf(stderr, "InstallVirtualOsFontHooks failed\n");
        return cleanup(14);
    }

    // 1. Enumerate C:\Windows\Fonts\* via FindFirstFileW + FindNextFileW + FindClose
    bool foundInEnumeration = false;
    WIN32_FIND_DATAW fd{};
    HANDLE hFind = FindFirstFileW(L"C:\\Windows\\Fonts\\*", &fd);
    if (hFind == INVALID_HANDLE_VALUE) {
        std::fprintf(stderr, "FindFirstFileW(C:\\Windows\\Fonts\\*) failed (err=%lu)\n", GetLastError());
        return cleanup(15);
    }
    do {
        if (_wcsicmp(fd.cFileName, virtualNameW.c_str()) == 0) {
            foundInEnumeration = true;
            break;
        }
    } while (FindNextFileW(hFind, &fd));
    FindClose(hFind);

    if (!foundInEnumeration) {
        std::fprintf(stderr, "Virtual font was NOT yielded during C:\\Windows\\Fonts\\* enumeration\n");
        return cleanup(16);
    }

    // 2. Check GetFileAttributesW & GetFileAttributesExW on C:\Windows\Fonts\<virtualName>
    std::wstring virtualFullPath = L"C:\\Windows\\Fonts\\" + virtualNameW;
    DWORD attrs = GetFileAttributesW(virtualFullPath.c_str());
    if (attrs == INVALID_FILE_ATTRIBUTES) {
        std::fprintf(stderr, "GetFileAttributesW on virtual font path failed\n");
        return cleanup(17);
    }

    WIN32_FILE_ATTRIBUTE_DATA attrData{};
    if (!GetFileAttributesExW(virtualFullPath.c_str(), GetFileExInfoStandard, &attrData) ||
        attrData.nFileSizeLow != kPayloadLen) {
        std::fprintf(stderr, "GetFileAttributesExW size mismatch\n");
        return cleanup(18);
    }

    // 3. Open C:\Windows\Fonts\<virtualName> via CreateFileW and verify payload bytes
    HANDLE hRead = CreateFileW(
        virtualFullPath.c_str(),
        GENERIC_READ,
        FILE_SHARE_READ,
        nullptr,
        OPEN_EXISTING,
        FILE_ATTRIBUTE_NORMAL,
        nullptr);
    if (hRead == INVALID_HANDLE_VALUE) {
        std::fprintf(stderr, "CreateFileW on virtual font path failed (err=%lu)\n", GetLastError());
        return cleanup(19);
    }

    char readBuf[64]{};
    DWORD bytesRead = 0;
    BOOL readOk = ReadFile(hRead, readBuf, kPayloadLen, &bytesRead, nullptr);
    CloseHandle(hRead);
    if (!readOk || bytesRead != kPayloadLen || std::memcmp(readBuf, kPayload, kPayloadLen) != 0) {
        std::fprintf(stderr, "Virtual font payload byte mismatch\n");
        return cleanup(20);
    }

    // 3b. Verify ANSI enumeration & open path (CreateFileA / FindFirstFileA / GetFileAttributesA)
    std::string virtualNameA = afu::WideToUtf8(virtualNameW);
    std::string virtualFullPathA = "C:\\Windows\\Fonts\\" + virtualNameA;
    bool foundInEnumA = false;
    WIN32_FIND_DATAA fdA{};
    HANDLE hFindA = FindFirstFileA("C:\\Windows\\Fonts\\*", &fdA);
    if (hFindA == INVALID_HANDLE_VALUE) {
        std::fprintf(stderr, "FindFirstFileA(C:\\Windows\\Fonts\\*) failed (err=%lu)\n", GetLastError());
        return cleanup(22);
    }
    do {
        if (_stricmp(fdA.cFileName, virtualNameA.c_str()) == 0) {
            foundInEnumA = true;
            break;
        }
    } while (FindNextFileA(hFindA, &fdA));
    FindClose(hFindA);

    if (!foundInEnumA) {
        std::fprintf(stderr, "Virtual font was NOT yielded during FindFirstFileA enumeration\n");
        return cleanup(23);
    }

    if (GetFileAttributesA(virtualFullPathA.c_str()) == INVALID_FILE_ATTRIBUTES) {
        std::fprintf(stderr, "GetFileAttributesA on virtual font path failed\n");
        return cleanup(24);
    }

    HANDLE hReadA = CreateFileA(
        virtualFullPathA.c_str(),
        GENERIC_READ,
        FILE_SHARE_READ,
        nullptr,
        OPEN_EXISTING,
        FILE_ATTRIBUTE_NORMAL,
        nullptr);
    if (hReadA == INVALID_HANDLE_VALUE) {
        std::fprintf(stderr, "CreateFileA on virtual font path failed (err=%lu)\n", GetLastError());
        return cleanup(25);
    }

    char readBufA[64]{};
    DWORD bytesReadA = 0;
    BOOL readOkA = ReadFile(hReadA, readBufA, kPayloadLen, &bytesReadA, nullptr);
    CloseHandle(hReadA);
    if (!readOkA || bytesReadA != kPayloadLen || std::memcmp(readBufA, kPayload, kPayloadLen) != 0) {
        std::fprintf(stderr, "Virtual font CreateFileA payload byte mismatch\n");
        return cleanup(26);
    }

    // 4. Uninstall hooks and confirm nothing exists in C:\Windows\Fonts
    afu::UninstallVirtualOsFontHooks();
    DeleteFileW(tempFontPath.c_str());
    RemoveDirectoryW(tempSubDir.c_str());

    if (GetFileAttributesW(virtualFullPath.c_str()) != INVALID_FILE_ATTRIBUTES) {
        std::fprintf(stderr, "Virtual font unexpectedly exists after uninstall\n");
        return 21;
    }

    std::printf(
        "[VFS TEST PASS] arch=%s virtualName=%s bytes=%lu\n",
        afu::GetArchName(),
        afu::WideToUtf8(virtualNameW).c_str(),
        static_cast<unsigned long>(bytesRead));
    return 0;
}

int RunPureCppSdfBakerTest() {
    afu::BakedSdfAtlas atlas;
    std::string err;
    if (!afu::BakeTrueTypeSdfAtlas(L"C:\\Windows\\Fonts\\arial.ttf", 1024, 1024, 5, atlas, err)) {
        std::fprintf(stderr, "BakeTrueTypeSdfAtlas failed: %s\n", err.c_str());
        return 30;
    }

    if (atlas.glyphs.size() < 350) {
        std::fprintf(stderr, "Expected >= 350 baked glyphs (EN+VI+RU), got %zu\n", atlas.glyphs.size());
        return 31;
    }

    bool hasA = false;
    bool hasVietCapD = false;
    bool hasVietEe = false;
    bool hasCyrCapA = false;
    bool hasCyrCapYa = false;
    bool hasCyrSmallYa = false;
    for (const afu::BakedSdfGlyph& g : atlas.glyphs) {
        if (g.unicode == 65 && g.width > 0.0f && g.height > 0.0f) hasA = true;
        if (g.unicode == 0x0110 && g.width > 0.0f) hasVietCapD = true;
        if (g.unicode == 0x1EC7 && g.width > 0.0f) hasVietEe = true;
        if (g.unicode == 0x0410 && g.width > 0.0f) hasCyrCapA = true;
        if (g.unicode == 0x042F && g.width > 0.0f) hasCyrCapYa = true;
        if (g.unicode == 0x044F && g.width > 0.0f) hasCyrSmallYa = true;
    }
    if (!hasA || !hasVietCapD || !hasVietEe || !hasCyrCapA || !hasCyrCapYa || !hasCyrSmallYa) {
        std::fprintf(
            stderr,
            "Missing expected glyphs (A=%d, D=%d, ee=%d, CyrA=%d, CyrYa=%d, Cyrya=%d)\n",
            hasA ? 1 : 0,
            hasVietCapD ? 1 : 0,
            hasVietEe ? 1 : 0,
            hasCyrCapA ? 1 : 0,
            hasCyrCapYa ? 1 : 0,
            hasCyrSmallYa ? 1 : 0);
        return 32;
    }

    static constexpr uint8_t kPngSig[8] = {137, 80, 78, 71, 13, 10, 26, 10};
    if (atlas.rgbaPngBytes.size() < 64 || std::memcmp(atlas.rgbaPngBytes.data(), kPngSig, 8) != 0) {
        std::fprintf(stderr, "Baked PNG does not start with valid PNG signature\n");
        return 33;
    }

    if (atlas.minSdfValue >= 40 || atlas.maxSdfValue <= 215) {
        std::fprintf(stderr, "Unexpected SDF dynamic range: min=%u max=%u\n", atlas.minSdfValue, atlas.maxSdfValue);
        return 34;
    }

    std::printf(
        "[SDF BAKER TEST PASS] arch=%s family=%s glyphs=%zu pt=%.1f pad=%d pngBytes=%zu range=[%u..%u]\n",
        afu::GetArchName(),
        atlas.familyName.c_str(),
        atlas.glyphs.size(),
        atlas.pointSize,
        atlas.padding,
        atlas.rgbaPngBytes.size(),
        atlas.minSdfValue,
        atlas.maxSdfValue);
    return 0;
}

int RunPngDecoderAndTextureMappingTest() {
    // Verified 1x2 RGBA PNG:
    // Top row (y=0 in PNG):    RGBA(255, 10, 20, 255)
    // Bottom row (y=1 in PNG): RGBA(30, 40, 255, 255)
    static constexpr uint8_t kPng1x2Rgba[] = {
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x02, 0x08, 0x06, 0x00, 0x00, 0x00, 0x99, 0x81, 0xB6,
        0x27, 0x00, 0x00, 0x00, 0x01, 0x73, 0x52, 0x47, 0x42, 0x00, 0xAE, 0xCE, 0x1C, 0xE9, 0x00, 0x00,
        0x00, 0x04, 0x67, 0x41, 0x4D, 0x41, 0x00, 0x00, 0xB1, 0x8F, 0x0B, 0xFC, 0x61, 0x05, 0x00, 0x00,
        0x00, 0x09, 0x70, 0x48, 0x59, 0x73, 0x00, 0x00, 0x0E, 0xC3, 0x00, 0x00, 0x0E, 0xC3, 0x01, 0xC7,
        0x6F, 0xA8, 0x64, 0x00, 0x00, 0x00, 0x12, 0x49, 0x44, 0x41, 0x54, 0x18, 0x57, 0x63, 0xF8, 0xCF,
        0x25, 0xF2, 0x9F, 0x41, 0x4E, 0xE3, 0xFF, 0x7F, 0x00, 0x13, 0xC4, 0x04, 0x61, 0x59, 0xB5, 0x65,
        0x9E, 0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82
    };

    std::vector<uint8_t> rgba;
    int w = 0;
    int h = 0;
    std::string err;
    if (!afu::DecodePngToUnityBottomUpRgba32(kPng1x2Rgba, sizeof(kPng1x2Rgba), rgba, w, h, err)) {
        std::fprintf(stderr, "DecodePngToUnityBottomUpRgba32 failed: %s\n", err.c_str());
        return 40;
    }

    if (w != 1 || h != 2 || rgba.size() != 8) {
        std::fprintf(stderr, "Unexpected decoded PNG geometry: %dx%d size=%zu\n", w, h, rgba.size());
        return 41;
    }

    // Unity bottom-up: row 0 = bottom (30, 40, 255, 255), row 1 = top (255, 10, 20, 255)
    if (rgba[0] != 30 || rgba[1] != 40 || rgba[2] != 255 || rgba[3] != 255 ||
        rgba[4] != 255 || rgba[5] != 10 || rgba[6] != 20 || rgba[7] != 255) {
        std::fprintf(stderr, "Unexpected decoded bottom-up RGBA pixels: [%u,%u,%u,%u | %u,%u,%u,%u]\n",
            rgba[0], rgba[1], rgba[2], rgba[3], rgba[4], rgba[5], rgba[6], rgba[7]);
        return 42;
    }

    afu::RuntimeConfig cfg;
    cfg.texture_mappings.push_back(afu::TextureMappingEntry{"3", 2048, 1432, "AnyFontUnity/textures/tex_a.png", true});
    cfg.texture_mappings.push_back(afu::TextureMappingEntry{"3", 2048, 1433, "AnyFontUnity/textures/tex_b.png", true});
    cfg.texture_mappings.push_back(afu::TextureMappingEntry{"WildcardBtn", 0, 0, "AnyFontUnity/textures/wild.png", true});
    cfg.texture_mappings.push_back(afu::TextureMappingEntry{"DisabledTex", 100, 100, "AnyFontUnity/textures/dis.png", false});

    const auto* m1 = afu::FindTextureMapping(cfg, "3", 2048, 1432);
    const auto* m2 = afu::FindTextureMapping(cfg, "3", 2048, 1433);
    const auto* m3 = afu::FindTextureMapping(cfg, "3", 1024, 1024);
    const auto* m4 = afu::FindTextureMapping(cfg, "wildcardbtn", 512, 128);
    const auto* m5 = afu::FindTextureMapping(cfg, "DisabledTex", 100, 100);

    if (!m1 || m1->image_file != "AnyFontUnity/textures/tex_a.png" ||
        !m2 || m2->image_file != "AnyFontUnity/textures/tex_b.png" ||
        m3 != nullptr ||
        !m4 || m4->image_file != "AnyFontUnity/textures/wild.png" ||
        m5 != nullptr) {
        std::fprintf(stderr, "FindTextureMapping disambiguation assertion failed\n");
        return 43;
    }

    std::printf("[PNG DECODER TEST PASS] arch=%s w=%d h=%d bytes=%zu mappingDisambig=OK\n",
        afu::GetArchName(), w, h, rgba.size());
    return 0;
}

} // namespace

int wmain(int argc, wchar_t* argv[]) {
    SetConsoleOutputCP(CP_UTF8);

    if (argc == 1 || (argc == 2 && std::wcscmp(argv[1], L"--test-vfs") == 0)) {
        return RunVirtualOsFontVfsTest();
    }
    if (argc == 2 && std::wcscmp(argv[1], L"--test-sdf") == 0) {
        return RunPureCppSdfBakerTest();
    }
    if (argc == 2 && std::wcscmp(argv[1], L"--test-png") == 0) {
        return RunPngDecoderAndTextureMappingTest();
    }

    if (argc < 5) {
        std::fprintf(stderr, "Usage: afu_contract_test [--test-vfs | --test-sdf | --test-png | <config_path> <inspect_out_path> <log_path> <query_font_name_utf8>]\n");
        return 1;
    }

    std::wstring configPath = argv[1];
    std::wstring inspectOutPath = argv[2];
    std::wstring logPath = argv[3];
    std::string queryFontName = afu::WideToUtf8(argv[4]);

    afu::RuntimeConfig cfg;
    std::string err;
    if (!afu::LoadRuntimeConfigFromFile(configPath, cfg, err)) {
        std::fprintf(stderr, "LoadRuntimeConfigFromFile failed: %s\n", err.c_str());
        return 2;
    }

    afu::Logger logger;
    logger.Init(logPath, afu::ParseLogLevel(cfg.logging.level), cfg.logging.enabled, true);
    logger.Info("CONTRACT_TEST", "Loaded config for game: " + cfg.game_info.name + ", mode=" + cfg.mode);

    const afu::FontMappingEntry* matched = afu::FindFontMapping(cfg, queryFontName);
    float activeScale = matched ? matched->scale : cfg.default_font.scale;
    std::string activeFontFile = matched ? matched->font_file : cfg.default_font.font_file;

    logger.Info("CONTRACT_TEST", "Queried font='" + queryFontName + "' -> resolved='" + activeFontFile + "'");

    afu::InspectReport report;
    report.schema_version = afu::kContractSchemaVersion;
    report.process_name = cfg.game_info.name.empty() ? "Game.exe" : (cfg.game_info.name + ".exe");
    report.backend = cfg.game_info.backend;
    report.arch = afu::GetArchName();

    afu::DetectedRuntimeFont item;
    item.name = queryFontName;
    item.normalized_name = afu::NormalizeFontName(queryFontName);
    item.engine = "tmp";
    item.atlas_mode = "static";
    item.point_size = static_cast<float>(cfg.global_options.tmp_sampling_size);
    item.scale = activeScale;
    item.line_height = 102.5f;
    item.glyph_count = 256;
    item.material_shader = "TextMeshPro/Distance Field";
    report.detected_fonts.push_back(std::move(item));

    if (!afu::WriteInspectReportAtomic(inspectOutPath, report, err)) {
        logger.Error("CONTRACT_TEST", "WriteInspectReportAtomic failed: " + err);
        std::fprintf(stderr, "WriteInspectReportAtomic failed: %s\n", err.c_str());
        return 3;
    }

    nlohmann::json summary = {
        {"matched", matched != nullptr},
        {"query", queryFontName},
        {"normalized", afu::NormalizeFontName(queryFontName)},
        {"resolved_font_file", activeFontFile},
        {"resolved_scale", activeScale},
        {"texture_mappings_count", cfg.texture_mappings.size()},
        {"arch", afu::GetArchName()}
    };
    std::printf("%s\n", summary.dump().c_str());
    return 0;
}
