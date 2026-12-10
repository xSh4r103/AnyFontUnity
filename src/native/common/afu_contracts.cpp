#include "afu_contracts.h"
#include "afu_utf8.h"

#include <windows.h>
#include <nlohmann/json.hpp>
#include <cctype>
#include <string_view>

namespace afu {

namespace {

std::string TrimWhitespace(std::string_view sv) {
    size_t start = 0;
    while (start < sv.size() && (sv[start] == ' ' || sv[start] == '\t' || sv[start] == '\r' || sv[start] == '\n')) {
        ++start;
    }
    size_t end = sv.size();
    while (end > start && (sv[end - 1] == ' ' || sv[end - 1] == '\t' || sv[end - 1] == '\r' || sv[end - 1] == '\n')) {
        --end;
    }
    return std::string(sv.substr(start, end - start));
}

void TrimTrailingSeparators(std::string& s) {
    while (!s.empty() && (s.back() == ' ' || s.back() == '\t' || s.back() == '-' || s.back() == '_')) {
        s.pop_back();
    }
}

bool EndsWithIgnoreCaseAscii(std::string_view str, std::string_view suffix) {
    if (str.size() < suffix.size()) {
        return false;
    }
    size_t offset = str.size() - suffix.size();
    for (size_t i = 0; i < suffix.size(); ++i) {
        auto c1 = static_cast<unsigned char>(std::tolower(static_cast<unsigned char>(str[offset + i])));
        auto c2 = static_cast<unsigned char>(std::tolower(static_cast<unsigned char>(suffix[i])));
        if (c1 != c2) {
            return false;
        }
    }
    return true;
}

bool IsBoundaryChar(char ch) {
    return ch == ' ' || ch == '\t' || ch == '_' || ch == '-' || ch == '.';
}

bool ReadWholeFileUtf8(const std::wstring& filePath, std::string& outContent, std::string& outError) {
    HANDLE hFile = CreateFileW(
        filePath.c_str(),
        GENERIC_READ,
        FILE_SHARE_READ | FILE_SHARE_WRITE,
        nullptr,
        OPEN_EXISTING,
        FILE_ATTRIBUTE_NORMAL,
        nullptr);
    if (hFile == INVALID_HANDLE_VALUE) {
        outError = "Failed to open file (Win32 error " + std::to_string(GetLastError()) + ")";
        return false;
    }

    LARGE_INTEGER fileSize{};
    if (!GetFileSizeEx(hFile, &fileSize) || fileSize.QuadPart < 0 || fileSize.QuadPart > 64LL * 1024 * 1024) {
        CloseHandle(hFile);
        outError = "Invalid file size";
        return false;
    }

    std::string buf(static_cast<size_t>(fileSize.QuadPart), '\0');
    size_t totalRead = 0;
    while (totalRead < buf.size()) {
        DWORD toRead = static_cast<DWORD>(buf.size() - totalRead);
        DWORD readNow = 0;
        if (!ReadFile(hFile, buf.data() + totalRead, toRead, &readNow, nullptr) || readNow == 0) {
            CloseHandle(hFile);
            outError = "Failed to read file completely";
            return false;
        }
        totalRead += readNow;
    }
    CloseHandle(hFile);

    // Strip UTF-8 BOM if present
    if (buf.size() >= 3 &&
        static_cast<unsigned char>(buf[0]) == 0xEF &&
        static_cast<unsigned char>(buf[1]) == 0xBB &&
        static_cast<unsigned char>(buf[2]) == 0xBF) {
        buf.erase(0, 3);
    }

    outContent = std::move(buf);
    return true;
}

template <typename T>
T ReadOr(const nlohmann::json& j, const char* key, const T& fallback) {
    auto it = j.find(key);
    if (it == j.end() || it->is_null()) {
        return fallback;
    }
    return it->get<T>();
}

} // namespace

bool EqualsIgnoreCaseAscii(const std::string& a, const std::string& b) {
    if (a.size() != b.size()) {
        return false;
    }
    for (size_t i = 0; i < a.size(); ++i) {
        auto c1 = static_cast<unsigned char>(std::tolower(static_cast<unsigned char>(a[i])));
        auto c2 = static_cast<unsigned char>(std::tolower(static_cast<unsigned char>(b[i])));
        if (c1 != c2) {
            return false;
        }
    }
    return true;
}

std::string NormalizeFontName(const std::string& rawName) {
    std::string current = TrimWhitespace(rawName);
    if (current.empty()) {
        return {};
    }

    const std::string_view unconditionalSuffixes[] = {
        "(clone)",
        "(instance)",
        ".ttf",
        ".otf"
    };
    const std::string_view boundedSuffixes[] = {
        "material",
        "sdf"
    };

    bool changed = true;
    while (changed && !current.empty()) {
        changed = false;

        for (std::string_view suffix : unconditionalSuffixes) {
            if (EndsWithIgnoreCaseAscii(current, suffix)) {
                current.resize(current.size() - suffix.size());
                current = TrimWhitespace(current);
                changed = true;
                break;
            }
        }
        if (changed) {
            continue;
        }

        for (std::string_view suffix : boundedSuffixes) {
            if (EndsWithIgnoreCaseAscii(current, suffix)) {
                size_t prefixLen = current.size() - suffix.size();
                if (prefixLen == 0 || IsBoundaryChar(current[prefixLen - 1])) {
                    current.resize(prefixLen);
                    TrimTrailingSeparators(current);
                    current = TrimWhitespace(current);
                    changed = true;
                    break;
                }
            }
        }
    }

    return current;
}

bool LoadRuntimeConfigFromFile(const std::wstring& filePath, RuntimeConfig& outConfig, std::string& outError) {
    std::string content;
    if (!ReadWholeFileUtf8(filePath, content, outError)) {
        return false;
    }

    try {
        nlohmann::json root = nlohmann::json::parse(content);
        if (!root.is_object()) {
            outError = "Config root must be a JSON object";
            return false;
        }

        RuntimeConfig cfg;
        cfg.schema_version = ReadOr<int>(root, "schema_version", 0);
        if (cfg.schema_version != kContractSchemaVersion) {
            outError = "Unsupported schema_version: " + std::to_string(cfg.schema_version);
            return false;
        }

        cfg.mode = ReadOr<std::string>(root, "mode", "patch");

        if (root.contains("game_info") && root["game_info"].is_object()) {
            const auto& gi = root["game_info"];
            cfg.game_info.name = ReadOr<std::string>(gi, "name", "");
            cfg.game_info.unity_version = ReadOr<std::string>(gi, "unity_version", "");
            cfg.game_info.backend = ReadOr<std::string>(gi, "backend", "auto");
            cfg.game_info.arch = ReadOr<std::string>(gi, "arch", "x64");
            cfg.game_info.text_engine = ReadOr<std::string>(gi, "text_engine", "auto");
        }

        if (root.contains("logging") && root["logging"].is_object()) {
            const auto& lg = root["logging"];
            cfg.logging.enabled = ReadOr<bool>(lg, "enabled", true);
            cfg.logging.level = ReadOr<std::string>(lg, "level", "info");
        }

        if (root.contains("global_options") && root["global_options"].is_object()) {
            const auto& go = root["global_options"];
            cfg.global_options.reverse_fallback = ReadOr<bool>(go, "reverse_fallback", true);
            cfg.global_options.clone_material_properties = ReadOr<bool>(go, "clone_material_properties", true);
            cfg.global_options.enable_tmp = ReadOr<bool>(go, "enable_tmp", true);
            cfg.global_options.enable_textcore = ReadOr<bool>(go, "enable_textcore", true);
            cfg.global_options.enable_legacy_ui = ReadOr<bool>(go, "enable_legacy_ui", true);
            cfg.global_options.tmp_sampling_size = ReadOr<int>(go, "tmp_sampling_size", 90);
            cfg.global_options.tmp_padding = ReadOr<int>(go, "tmp_padding", 9);
            cfg.global_options.tmp_atlas_width = ReadOr<int>(go, "tmp_atlas_width", 1024);
            cfg.global_options.tmp_atlas_height = ReadOr<int>(go, "tmp_atlas_height", 1024);
        }

        if (root.contains("default_font") && root["default_font"].is_object()) {
            const auto& df = root["default_font"];
            cfg.default_font.enabled = ReadOr<bool>(df, "enabled", true);
            cfg.default_font.font_file = ReadOr<std::string>(df, "font_file", "AnyFontUnity/fonts/default.ttf");
            cfg.default_font.scale = ReadOr<float>(df, "scale", 1.0f);
            cfg.default_font.line_height_scale = ReadOr<float>(df, "line_height_scale", 1.0f);
        }

        if (root.contains("font_mappings") && root["font_mappings"].is_array()) {
            for (const auto& item : root["font_mappings"]) {
                if (!item.is_object()) {
                    continue;
                }
                FontMappingEntry entry;
                entry.original_name = ReadOr<std::string>(item, "original_name", "");
                entry.match_mode = ReadOr<std::string>(item, "match_mode", "normalized");
                entry.font_file = ReadOr<std::string>(item, "font_file", "");
                entry.scale = ReadOr<float>(item, "scale", 1.0f);
                entry.line_height_scale = ReadOr<float>(item, "line_height_scale", 1.0f);
                entry.reverse_fallback = ReadOr<bool>(item, "reverse_fallback", cfg.global_options.reverse_fallback);
                entry.clone_material_properties = ReadOr<bool>(item, "clone_material_properties", cfg.global_options.clone_material_properties);
                entry.enabled = ReadOr<bool>(item, "enabled", true);
                cfg.font_mappings.push_back(std::move(entry));
            }
        }

        if (root.contains("texture_mappings") && root["texture_mappings"].is_array()) {
            for (const auto& item : root["texture_mappings"]) {
                if (!item.is_object()) {
                    continue;
                }
                TextureMappingEntry entry;
                entry.texture_name = ReadOr<std::string>(item, "texture_name", "");
                entry.orig_width = ReadOr<int>(item, "orig_width", 0);
                entry.orig_height = ReadOr<int>(item, "orig_height", 0);
                entry.image_file = ReadOr<std::string>(item, "image_file", "");
                entry.enabled = ReadOr<bool>(item, "enabled", true);
                cfg.texture_mappings.push_back(std::move(entry));
            }
        }

        outConfig = std::move(cfg);
        return true;
    } catch (const std::exception& ex) {
        outError = std::string("JSON parse error: ") + ex.what();
        return false;
    }
}

const FontMappingEntry* FindFontMapping(const RuntimeConfig& config, const std::string& runtimeFontName) {
    if (runtimeFontName.empty()) {
        return nullptr;
    }

    // Pass 1: Exact (case-insensitive)
    for (const auto& entry : config.font_mappings) {
        if (!entry.enabled) {
            continue;
        }
        if (EqualsIgnoreCaseAscii(entry.match_mode, "exact_ci") &&
            EqualsIgnoreCaseAscii(entry.original_name, runtimeFontName)) {
            return &entry;
        }
    }

    // Pass 2: Normalized name match
    std::string normRuntime = NormalizeFontName(runtimeFontName);
    if (normRuntime.empty()) {
        return nullptr;
    }

    for (const auto& entry : config.font_mappings) {
        if (!entry.enabled) {
            continue;
        }
        if (!EqualsIgnoreCaseAscii(entry.match_mode, "exact_ci")) {
            std::string normEntry = NormalizeFontName(entry.original_name);
            if (!normEntry.empty() && EqualsIgnoreCaseAscii(normEntry, normRuntime)) {
                return &entry;
            }
        }
    }

    return nullptr;
}

const TextureMappingEntry* FindTextureMapping(const RuntimeConfig& config, const std::string& textureName, int width, int height) {
    if (textureName.empty()) {
        return nullptr;
    }

    // Pass 1: Exact name (case-insensitive) + exact original dimensions
    for (const auto& entry : config.texture_mappings) {
        if (!entry.enabled || entry.image_file.empty()) {
            continue;
        }
        if (entry.orig_width > 0 && entry.orig_height > 0 &&
            entry.orig_width == width && entry.orig_height == height &&
            EqualsIgnoreCaseAscii(entry.texture_name, textureName)) {
            return &entry;
        }
    }

    // Pass 2: Wildcard dimensions (orig_width <= 0 || orig_height <= 0)
    for (const auto& entry : config.texture_mappings) {
        if (!entry.enabled || entry.image_file.empty()) {
            continue;
        }
        if ((entry.orig_width <= 0 || entry.orig_height <= 0) &&
            EqualsIgnoreCaseAscii(entry.texture_name, textureName)) {
            return &entry;
        }
    }

    return nullptr;
}

bool WriteInspectReportAtomic(const std::wstring& filePath, const InspectReport& report, std::string& outError) {
    std::wstring parent = GetParentDirectory(filePath);
    if (!EnsureDirectoryTree(parent)) {
        outError = "Failed to create parent directory for inspect report";
        return false;
    }

    nlohmann::json fontsJson = nlohmann::json::array();
    for (const auto& f : report.detected_fonts) {
        fontsJson.push_back({
            {"name", f.name},
            {"normalized_name", f.normalized_name},
            {"engine", f.engine},
            {"atlas_mode", f.atlas_mode},
            {"point_size", f.point_size},
            {"scale", f.scale},
            {"line_height", f.line_height},
            {"glyph_count", f.glyph_count},
            {"material_shader", f.material_shader}
        });
    }

    nlohmann::json root = {
        {"schema_version", report.schema_version},
        {"process_name", report.process_name},
        {"backend", report.backend},
        {"arch", report.arch},
        {"detected_fonts", std::move(fontsJson)}
    };

    std::string payload = root.dump(2);
    std::wstring tmpPath = filePath + L".tmp";

    HANDLE hFile = CreateFileW(
        tmpPath.c_str(),
        GENERIC_WRITE,
        0,
        nullptr,
        CREATE_ALWAYS,
        FILE_ATTRIBUTE_NORMAL,
        nullptr);
    if (hFile == INVALID_HANDLE_VALUE) {
        outError = "Failed to create temp inspect file (Win32 error " + std::to_string(GetLastError()) + ")";
        return false;
    }

    size_t totalWritten = 0;
    while (totalWritten < payload.size()) {
        DWORD toWrite = static_cast<DWORD>(payload.size() - totalWritten);
        DWORD writtenNow = 0;
        if (!WriteFile(hFile, payload.data() + totalWritten, toWrite, &writtenNow, nullptr) || writtenNow == 0) {
            CloseHandle(hFile);
            DeleteFileW(tmpPath.c_str());
            outError = "Failed to write temp inspect file";
            return false;
        }
        totalWritten += writtenNow;
    }

    FlushFileBuffers(hFile);
    CloseHandle(hFile);

    if (!MoveFileExW(tmpPath.c_str(), filePath.c_str(), MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH)) {
        DWORD err = GetLastError();
        DeleteFileW(tmpPath.c_str());
        outError = "MoveFileExW failed (Win32 error " + std::to_string(err) + ")";
        return false;
    }

    return true;
}

} // namespace afu
