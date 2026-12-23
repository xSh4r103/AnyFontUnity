<div align="center">
  <img src="src/dotnet/AnyFontUnity.UI/Assets/anyfontunity-512.png" alt="AnyFontUnity Logo" width="112" />
  <h1>AnyFontUnity</h1>
  <p><strong>Runtime font and image replacement tool for Unity PC games (Unity 5.3 to 6.4+)</strong></p>

  <p>
    <a href="https://github.com/xSh4r103/AnyFontUnity/releases">
      <img src="https://img.shields.io/github/v/release/xSh4r103/AnyFontUnity?include_prereleases&style=flat-square&color=3B82F6" alt="Release" />
    </a>
    <a href="LICENSE">
      <img src="https://img.shields.io/badge/License-GPLv3-34D399?style=flat-square" alt="License: GPLv3" />
    </a>
    <img src="https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011-0EA5E9?style=flat-square" alt="Platform: Windows 10 / 11" />
    <img src="https://img.shields.io/badge/Unity-5.x%20to%206.x%20(IL2CPP%20%26%20Mono)-6366F1?style=flat-square" alt="Unity 5.x to 6.x" />
  </p>
</div>

---

## Overview

AnyFontUnity replaces fonts and UI images in Unity games in memory while the game runs, leaving original `.assets`, `.bundle`, and `globalgamemanagers` files untouched on disk.

Most Unity games ship with static TextMeshPro atlases covering only ASCII or a limited character set, which show `□` boxes when translated into Vietnamese, Russian, Chinese, Japanese, or Korean. AnyFontUnity loads alongside the game via a small proxy DLL, hooks Unity's font and texture APIs after startup, and swaps in your `.ttf`/`.otf` fonts or edited PNG buttons directly in RAM.

## Screenshots

### In-Game Result (*Solateria*, Vietnamese translation)

| Before (missing glyphs) | After (patched in RAM) |
| :---: | :---: |
| <img src="assets/screenshots/ingame-before.png" alt="Solateria Before" width="480" /> | <img src="assets/screenshots/ingame-after.png" alt="Solateria After" width="480" /> |

### Tool UI

<p align="center">
  <strong>Visual Font Matcher</strong><br/>
  <img src="assets/screenshots/font-matcher.png" alt="AnyFontUnity Replace Fonts Matcher" width="880" />
</p>

<p align="center">
  <strong>Unity Game Library</strong><br/>
  <img src="assets/screenshots/game-library.png" alt="AnyFontUnity Game Library" width="880" />
</p>

### Replace Images (PNG & UI Sprites)

| UI Button Sprite (`NGUI UIAtlas`) | Title / Banner Texture (`Texture2D`) |
| :---: | :---: |
| <img src="assets/screenshots/replace-images-button.png" alt="Replace Images - UI Button Sprite" width="480" /> | <img src="assets/screenshots/replace-images-chapter-title.png" alt="Replace Images - Chapter Title Texture" width="480" /> |

| Character / Scene Texture (`DXT5`) | Map / Environment Texture (`RGBA32`) |
| :---: | :---: |
| <img src="assets/screenshots/replace-images-artwork.png" alt="Replace Images - Scene Texture2D" width="480" /> | <img src="assets/screenshots/replace-images-map.png" alt="Replace Images - Map Texture2D" width="480" /> |

## What It Supports

- **Non-destructive patching:** Everything lives in a single `AnyFontUnity/` folder and one proxy DLL next to the game `.exe`. Click *Remove Patch* to revert the game folder cleanly.
- **Image & UI sprite swapping (`Replace Images`):** Scans `Texture2D`, `Sprite`, `SpriteAtlas`, `NGUI UIAtlas`, `StreamingAssets`, and external `AssetBundles/` folders (including extensionless `UnityFS` bundles). Includes `Text / Buttons` and `Atlases` filters, transparent PNG export/import, automatic atlas recompositing, and GPU RAM swaps on Mono and IL2CPP (with a Win32 WIC fallback).
- **Wide Unity coverage:** Works on **IL2CPP** and **Mono** (`mono.dll` legacy and `mono-2.0-bdwgc.dll`) in **x64** and **x86**, tested from Unity `5.3` through `6.4+` (`6000.x`).
- **Multiple text engines:** Supports **TextMeshPro**, **Unity 6 TextCore / UI Toolkit**, **NGUI** (`UIFont` / `UILabel`), and **Legacy `UI.Text` / `TextMesh`**, including hybrid setups on the same screen.
- **Per-font tuning:** Scale and line-height sliders, material cloning (keeps original outlines, shadows, and glow), reverse fallback for controller icons, and a built-in SDF atlas baker (`402` EN/VI/RU glyphs, up to `2048x2048`).
- **Dual-proxy loader:** Deploys either `winhttp.dll` or `version.dll` to avoid conflicts with existing third-party DLLs or Windows compatibility shims.
- **Static scanner & runtime merge:** Scans `.assets`, `data.unity3d`, `StreamingAssets`, and external `AssetBundles/` folders, automatically merges runtime-detected fonts from `inspect.json` / `core.log` (helpful when mods force built-in fonts like `Arial`), and checks glyph coverage (`?`), Cap-Height, and Baseline alignment before launching.
- **Virtual OS font lookup:** Lets legacy `UI.Text` and OS font fallbacks load `.ttf`/`.otf` files straight from `AnyFontUnity/fonts/` without installing them into Windows.
- **Optional OFL font packs:** 8 curated packs (`Latin/VI/RU`, `RPG & Fantasy`, `Pixel/Retro`, `Sci-Fi`, `Handwritten/Horror`, `ZH-CN`, `JA`, `KO`) downloadable from Google Fonts inside the app.
- **Portable Windows app:** Self-contained win-x64 build (no `.NET Runtime` install needed) with 6 UI languages (`EN`, `VI`, `ZH-CN`, `RU`, `JA`, `KO`).

## Compatibility

| Component | Support | Notes |
| :--- | :--- | :--- |
| Unity versions | `5.3` to `6.4+` (`6000.x`) | Legacy, LTS (`2018`, `2020`, `2022`), and Unity 6 |
| Scripting backends | `Mono`, `MonoBleedingEdge`, `IL2CPP` | IL2CPP metadata `v24` to `v39+` |
| CPU architectures | `x64`, `x86` | Native C++ cores compiled with `/MT` |
| Text systems | `TextMeshPro`, `TextCore` / `UI Toolkit`, `UI.Text`, `TextMesh`, `NGUI` | Hybrid combinations supported |
| Images / textures | `Texture2D`, `Sprite`, `SpriteAtlas`, `NGUI UIAtlas` | Loose `.assets`, `data.unity3d`, `StreamingAssets`, and external `AssetBundles/` |
| Third-party text plugins | Flagged on scan | `2D Toolkit (tk2d)`, `SuperTextMesh`, `FairyGUI`, and `NoesisGUI` use custom pipelines |
| Kernel anti-cheat | Not supported | `EasyAntiCheat` and `BattlEye` block unsigned proxy DLLs |

## Quick Start

1. Grab the latest archive from [GitHub Releases](https://github.com/xSh4r103/AnyFontUnity/releases) (`AnyFontUnity-v...-win-x64-portable.zip`).
2. Extract it anywhere and run `AnyFontUnity.exe`.
3. Drag a game `.exe` or shortcut into **Game Library**, then click **Scan Fonts** (or **Replace Images** for PNGs).
4. In **Replace Fonts**, assign `.ttf`/`.otf` replacements (or in **Replace Images**, export PNGs, edit them externally, and import them back), then click **Apply Patch**.
5. Run the game. Use **Remove Patch** in Game Library to revert everything.

All settings, scanned font caches, profiles, imported fonts, and logs stay inside `config/`, `cache/`, `profiles/`, `fonts/`, and `logs/` next to `AnyFontUnity.exe`.

## How It Works

1. **Desktop UI & Core (`src/dotnet/AnyFontUnity.UI`, `AnyFontUnity.Core`):** Detects Unity version, architecture, backend, and text engines; scans `.assets`, `data.unity3d`, `StreamingAssets`, and external `AssetBundles/` via `AssetsTools.NET`; renders previews, merges runtime font logs, composites sub-sprite atlases, and deploys patch configs.
2. **Proxy Bootstrappers (`src/native/proxy_winhttp`, `src/native/proxy_version`):** Thin DLL proxies that forward Windows exports while loading the matching `x64`/`x86` core module from `<GameDir>/AnyFontUnity/`.
3. **Runtime Cores (`src/native/core_il2cpp`, `src/native/core_mono`, `src/native/common`):** MinHook detours for `TMP_FontAsset`, `TMP_Settings`, `TextUtilities`, `UI.Text`, `TextMesh`, `UIFont`/`UILabel`, and UI texture sweeps, backed by runtime font asset creation, virtual OS font hooks, an internal SDF baker, and `Texture2D` pixel replacement (`ImageConversion.LoadImage` + Win32 WIC fallback).

## Building from Source

You need **Windows 10/11 (x64)**, **Visual Studio 2022 or 2026** (with *Desktop development with C++* and CMake), and the **.NET 10 SDK**.

```powershell
# Build native x64/x86 DLLs, run .NET tests, and publish self-contained win-x64 to dist/
powershell -ExecutionPolicy Bypass -File .\build.ps1

# Also create a clean release .zip and .sha256 in dist/
powershell -ExecutionPolicy Bypass -File .\build.ps1 -PackageZip

# Framework-dependent build (smaller output, requires .NET 10 Desktop Runtime)
powershell -ExecutionPolicy Bypass -File .\build.ps1 -FrameworkDependent

# Run .NET test suite only
dotnet test .\src\dotnet\AnyFontUnity.sln -c Release
```

## Translations

UI locales live as plain UTF-8 JSON files under `locales/`. Copy `locales/en.json` to `<code>.json`, translate the `"strings"` object, put your name in `_meta.author`, and select it under **Settings -> Display Language** without recompiling.

## Antivirus Note

Because AnyFontUnity drops an unsigned `winhttp.dll` or `version.dll` proxy into a game folder to hook font calls in memory, heuristic AV engines can raise false positives. The full C++ and C# source is open under GPLv3 if you want to inspect the hooks or build the binaries yourself with `.\build.ps1`.

## Bug Reports

Click **Report Bug** in the bottom-left author panel to fill out an issue form, optionally attach technical specs plus `afu.log` and `core.log` tails for a specific game, save a `.txt` report, and submit it on [GitHub Issues](https://github.com/xSh4r103/AnyFontUnity/issues) or Discord (`sh4r103`).

## Credits

- [MinHook](https://github.com/TsudaKageyu/minhook) by Tsuda Kageyu
- [nlohmann/json](https://github.com/nlohmann/json)
- [AssetsTools.NET](https://github.com/nesrak1/AssetsTools.NET)
- [Google Fonts](https://fonts.google.com/) (SIL Open Font License font packs)

## License

Copyright (c) 2026 **Sh4r**. Released under the [GNU General Public License v3.0](LICENSE).
