cmake_minimum_required(VERSION 3.20)
cmake_policy(SET CMP0091 NEW)

project(AnyFontUnityNative LANGUAGES C CXX ASM_MASM)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

# Force static CRT (/MT in Release, /MTd in Debug) so DLLs have zero external vcruntime dependencies
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

add_compile_definitions(
    UNICODE
    _UNICODE
    WIN32_LEAN_AND_MEAN
    NOMINMAX
)

set(THIRD_PARTY_DIR "${CMAKE_CURRENT_SOURCE_DIR}/../../third_party")
set(MINHOOK_DIR "${THIRD_PARTY_DIR}/minhook")

if(CMAKE_SIZEOF_VOID_P EQUAL 8)
    set(MINHOOK_HDE_SRC "${MINHOOK_DIR}/src/hde/hde64.c")
    set(PROXY_DEF_FILE "${CMAKE_CURRENT_SOURCE_DIR}/proxy_version/version.def")
    set(WINHTTP_THUNKS_ASM "${CMAKE_CURRENT_SOURCE_DIR}/proxy_winhttp/winhttp_thunks_x64.asm")
else()
    set(MINHOOK_HDE_SRC "${MINHOOK_DIR}/src/hde/hde32.c")
    set(PROXY_DEF_FILE "${CMAKE_CURRENT_SOURCE_DIR}/proxy_version/version_x86.def")
    set(WINHTTP_THUNKS_ASM "${CMAKE_CURRENT_SOURCE_DIR}/proxy_winhttp/winhttp_thunks_x86.asm")
endif()

add_library(minhook STATIC
    "${MINHOOK_DIR}/src/buffer.c"
    "${MINHOOK_DIR}/src/hook.c"
    "${MINHOOK_DIR}/src/trampoline.c"
    "${MINHOOK_HDE_SRC}"
)
target_include_directories(minhook PUBLIC "${MINHOOK_DIR}/include")

add_library(afu_common STATIC
    common/afu_common.h
    common/afu_common.cpp
    common/afu_utf8.h
    common/afu_utf8.cpp
    common/afu_logger.h
    common/afu_logger.cpp
    common/afu_contracts.h
    common/afu_contracts.cpp
    common/afu_png_decoder.h
    common/afu_png_decoder.cpp
    common/afu_proxy_bootstrap.h
    common/afu_proxy_bootstrap.cpp
)
target_include_directories(afu_common PUBLIC
    "${CMAKE_CURRENT_SOURCE_DIR}/common"
    "${THIRD_PARTY_DIR}"
)
target_link_libraries(afu_common PUBLIC windowscodecs ole32)
if(MSVC)
    target_compile_options(afu_common PRIVATE /W4 /utf-8)
endif()

add_library(proxy_version SHARED
    proxy_version/dllmain.cpp
    proxy_version/version_exports.cpp
    "${PROXY_DEF_FILE}"
)
set_target_properties(proxy_version PROPERTIES OUTPUT_NAME "version")
target_link_libraries(proxy_version PRIVATE afu_common)
if(MSVC)
    target_compile_options(proxy_version PRIVATE /W4 /utf-8)
endif()

add_library(proxy_winhttp SHARED
    proxy_winhttp/dllmain.cpp
    proxy_winhttp/winhttp_exports.cpp
    "${WINHTTP_THUNKS_ASM}"
    proxy_winhttp/winhttp.def
)
set_target_properties(proxy_winhttp PROPERTIES OUTPUT_NAME "winhttp")
target_link_libraries(proxy_winhttp PRIVATE afu_common)
if(MSVC)
    target_compile_options(proxy_winhttp PRIVATE $<$<COMPILE_LANGUAGE:CXX>:/W4;/utf-8>)
endif()

add_library(core_il2cpp SHARED
    common/afu_sdf_baker.h
    common/afu_sdf_baker.cpp
    common/afu_virtual_os_fonts.h
    common/afu_virtual_os_fonts.cpp
    core_il2cpp/dllmain.cpp
    core_il2cpp/il2cpp_api.h
    core_il2cpp/il2cpp_api.cpp
    core_il2cpp/il2cpp_inspector.h
    core_il2cpp/il2cpp_inspector.cpp
    core_il2cpp/il2cpp_font_factory.h
    core_il2cpp/il2cpp_font_factory.cpp
    core_il2cpp/il2cpp_tmp_patcher.h
    core_il2cpp/il2cpp_tmp_patcher.cpp
    core_il2cpp/il2cpp_legacy_patcher.h
    core_il2cpp/il2cpp_legacy_patcher.cpp
    core_il2cpp/il2cpp_textcore_patcher.h
    core_il2cpp/il2cpp_textcore_patcher.cpp
    core_il2cpp/il2cpp_ngui_patcher.h
    core_il2cpp/il2cpp_ngui_patcher.cpp
    core_il2cpp/il2cpp_texture_patcher.h
    core_il2cpp/il2cpp_texture_patcher.cpp
)
set_target_properties(core_il2cpp PROPERTIES OUTPUT_NAME "afu_core_il2cpp")
target_link_libraries(core_il2cpp PRIVATE afu_common minhook gdi32)
if(MSVC)
    target_compile_options(core_il2cpp PRIVATE /W4 /utf-8)
endif()

add_library(core_mono SHARED
    common/afu_sdf_baker.h
    common/afu_sdf_baker.cpp
    common/afu_virtual_os_fonts.h
    common/afu_virtual_os_fonts.cpp
    core_mono/dllmain.cpp
    core_mono/mono_api.h
    core_mono/mono_api.cpp
    core_mono/mono_inspector.h
    core_mono/mono_inspector.cpp
    core_mono/mono_font_factory.h
    core_mono/mono_font_factory.cpp
    core_mono/mono_tmp_patcher.h
    core_mono/mono_tmp_patcher.cpp
    core_mono/mono_legacy_patcher.h
    core_mono/mono_legacy_patcher.cpp
    core_mono/mono_textcore_patcher.h
    core_mono/mono_textcore_patcher.cpp
    core_mono/mono_ngui_patcher.h
    core_mono/mono_ngui_patcher.cpp
    core_mono/mono_texture_patcher.h
    core_mono/mono_texture_patcher.cpp
)
set_target_properties(core_mono PROPERTIES OUTPUT_NAME "afu_core_mono")
target_link_libraries(core_mono PRIVATE afu_common minhook gdi32)
if(MSVC)
    target_compile_options(core_mono PRIVATE /W4 /utf-8)
endif()

add_executable(afu_contract_test
    common/afu_sdf_baker.h
    common/afu_sdf_baker.cpp
    common/afu_virtual_os_fonts.h
    common/afu_virtual_os_fonts.cpp
    tests/afu_contract_test.cpp
)
target_link_libraries(afu_contract_test PRIVATE afu_common minhook gdi32)
if(MSVC)
    target_compile_options(afu_contract_test PRIVATE /W4 /utf-8)
endif()

add_executable(afu_proxy_test
    tests/afu_proxy_test.cpp
)
target_link_libraries(afu_proxy_test PRIVATE afu_common)
if(MSVC)
    target_compile_options(afu_proxy_test PRIVATE /W4 /utf-8)
endif()
