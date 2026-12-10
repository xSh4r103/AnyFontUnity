#pragma once

#include <string>
#include <vector>

namespace afu {

inline constexpr int kContractSchemaVersion = 1;
inline constexpr wchar_t kGameSubdirNameW[] = L"AnyFontUnity";
inline constexpr char kGameSubdirNameA[] = "AnyFontUnity";

struct GameInfoConfig {
    std::string name;
    std::string unity_version;
    std::string backend = "auto";
    std::string arch = "x64";
    std::string text_engine = "auto";
};

struct LoggingConfig {
    bool enabled = true;
    std::string level = "info";
};

struct GlobalOptionsConfig {
    bool reverse_fallback = true;
    bool clone_material_properties = true;
    bool enable_tmp = true;
    bool enable_textcore = true;
    bool enable_legacy_ui = true;
    int tmp_sampling_size = 90;
    int tmp_padding = 9;
    int tmp_atlas_width = 1024;
    int tmp_atlas_height = 1024;
};

struct DefaultFontConfig {
    bool enabled = true;
    std::string font_file = "AnyFontUnity/fonts/default.ttf";
    float scale = 1.0f;
    float line_height_scale = 1.0f;
};

struct FontMappingEntry {
    std::string original_name;
    std::string match_mode = "normalized";
    std::string font_file;
    float scale = 1.0f;
    float line_height_scale = 1.0f;
    bool reverse_fallback = true;
    bool clone_material_properties = true;
    bool enabled = true;
};

struct TextureMappingEntry {
    std::string texture_name;
    int orig_width = 0;
    int orig_height = 0;
    std::string image_file;
    bool enabled = true;
};

struct RuntimeConfig {
    int schema_version = kContractSchemaVersion;
    std::string mode = "patch";
    GameInfoConfig game_info;
    LoggingConfig logging;
    GlobalOptionsConfig global_options;
    DefaultFontConfig default_font;
    std::vector<FontMappingEntry> font_mappings;
    std::vector<TextureMappingEntry> texture_mappings;
};

struct DetectedRuntimeFont {
    std::string name;
    std::string normalized_name;
    std::string engine = "tmp";
    std::string atlas_mode = "unknown";
    float point_size = 0.0f;
    float scale = 1.0f;
    float line_height = 0.0f;
    int glyph_count = 0;
    std::string material_shader;
};

struct InspectReport {
    int schema_version = kContractSchemaVersion;
    std::string process_name;
    std::string backend;
    std::string arch;
    std::vector<DetectedRuntimeFont> detected_fonts;
};

bool EqualsIgnoreCaseAscii(const std::string& a, const std::string& b);
std::string NormalizeFontName(const std::string& rawName);

bool LoadRuntimeConfigFromFile(const std::wstring& filePath, RuntimeConfig& outConfig, std::string& outError);
const FontMappingEntry* FindFontMapping(const RuntimeConfig& config, const std::string& runtimeFontName);
const TextureMappingEntry* FindTextureMapping(const RuntimeConfig& config, const std::string& textureName, int width, int height);
bool WriteInspectReportAtomic(const std::wstring& filePath, const InspectReport& report, std::string& outError);

} // namespace afu
