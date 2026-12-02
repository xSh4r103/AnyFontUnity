#pragma once

#include <cstddef>
#include <string>

#include "afu_contracts.h"
#include "afu_logger.h"

namespace afu {

/// Scans <gameDir>/AnyFontUnity/fonts/ and configured mapping font files, registering each existing
/// TTF/OTF/TTC font into the in-process Virtual OS Font table. Returns total registered entries.
size_t RegisterVirtualOsFontsFromGame(
    const std::wstring& gameDirW,
    const RuntimeConfig& config,
    Logger* logger);

/// Registers a single font file path into the Virtual OS Font table.
/// Optionally outputs the virtual filename (without directory, e.g. "__AFU_FONT_00_font.ttf").
bool RegisterVirtualOsFontFile(
    const std::wstring& realPathW,
    std::wstring* outVirtualName = nullptr);

/// Installs MinHook detours on Win32 file enumeration and open APIs so Unity's Windows Fonts scan
/// transparently sees all registered portable/modded game fonts without copying anything to C:\Windows\Fonts.
bool InstallVirtualOsFontHooks(Logger* logger);

/// Removes Virtual OS Font hooks and clears all registered entries and active search handles.
void UninstallVirtualOsFontHooks();

/// Returns the number of currently registered Virtual OS Font entries.
size_t GetVirtualOsFontCount();

} // namespace afu
