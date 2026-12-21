# OpenSix game plugins for GTA V (x64, MSVC):
#   dinput8.dll / version.dll - ASI loader (dinput8 for GTA V Legacy, version for GTA V Enhanced)
#   OpenSix.asi              - makes the game prefer archives in the "mods" folder
#
#   cmake -S plugins -B artifacts/plugins-build -A x64
#   cmake --build artifacts/plugins-build --config Release
# The DLLs end up in artifacts/plugins/gtav, where the app build picks them up.
# The same build makes artifacts/native/xmem.dll from src/OpenSix.Core/Media/Native/xmem.c, which OpenSix.Core
# embeds so the user's own GTA VI Bink 2 library can load on Windows.
cmake_minimum_required(VERSION 3.20)
# CI passes the app's version (-DOPENSIX_VERSION=1.2.0), so OpenSix can tell an older plugin from its own.
set(OPENSIX_VERSION "1.0.0" CACHE STRING "Version stamped into the plugins")
project(OpenSixPlugins VERSION ${OPENSIX_VERSION} LANGUAGES C CXX ASM_MASM RC)

if(NOT CMAKE_SIZEOF_VOID_P EQUAL 8)
    message(FATAL_ERROR "GTA V is 64-bit: configure with -A x64")
endif()

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
# Static runtime: the plugins must not depend on a redistributable being installed.
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
set(OUTPUT_DIR "${CMAKE_SOURCE_DIR}/../artifacts/plugins/gtav")
add_compile_definitions(UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX
    OPENSIX_VERSION_MAJOR=${PROJECT_VERSION_MAJOR} OPENSIX_VERSION_MINOR=${PROJECT_VERSION_MINOR}
    OPENSIX_VERSION_PATCH=${PROJECT_VERSION_PATCH})
configure_file(version.h.in "${CMAKE_BINARY_DIR}/opensix_version.h")
include_directories("${CMAKE_BINARY_DIR}")

add_library(minhook STATIC
    third_party/minhook/src/buffer.c
    third_party/minhook/src/hook.c
    third_party/minhook/src/trampoline.c
    third_party/minhook/src/hde/hde64.c)
target_include_directories(minhook PUBLIC third_party/minhook/include)

function(opensix_plugin target output suffix)
    set_target_properties(${target} PROPERTIES
        OUTPUT_NAME ${output}
        SUFFIX ${suffix}
        RUNTIME_OUTPUT_DIRECTORY_RELEASE "${OUTPUT_DIR}"
        RUNTIME_OUTPUT_DIRECTORY_DEBUG "${CMAKE_BINARY_DIR}/debug")
endfunction()

add_library(loader_dinput8 SHARED loader/asi_loader.cpp loader/proxy.cpp loader/dinput8_stubs.asm loader/dinput8.def loader/loader.rc)
target_compile_definitions(loader_dinput8 PRIVATE PROXY_DINPUT8 PROXY_FILE_NAME="dinput8.dll")
opensix_plugin(loader_dinput8 dinput8 .dll)

add_library(loader_version SHARED loader/asi_loader.cpp loader/proxy.cpp loader/version_stubs.asm loader/version.def loader/loader.rc)
target_compile_definitions(loader_version PRIVATE PROXY_VERSION PROXY_FILE_NAME="version.dll")
opensix_plugin(loader_version version .dll)

add_library(opensix_asi SHARED opensix_asi/opensix_asi.cpp opensix_asi/mods_redirect.cpp opensix_asi/opensix_asi.rc)
target_link_libraries(opensix_asi PRIVATE minhook)
opensix_plugin(opensix_asi OpenSix .asi)

# GTA VI through larp: xinput1_4.dll beside larp.exe, standing in for the system's and using the game's "mods" folder.
add_library(larp_xinput SHARED loader/proxy.cpp loader/xinput_stubs.asm loader/xinput1_4.def larp/larp.rc
    larp/larp_addons.cpp larp/larp_asi.cpp larp/larp_image.cpp larp/larp_manifest.cpp larp/larp_mods.cpp larp/larp_redirects.cpp larp/larp_status.cpp larp/larp_vehicles.cpp larp/larp_watch.cpp opensix_asi/mods_redirect.cpp
    larp/larp_commands.cpp larp/larp_console.cpp larp/larp_console_text.cpp larp/larp_game_commands.cpp larp/larp_input.cpp larp/larp_names.cpp larp/larp_natives.cpp larp/larp_overlay.cpp larp/larp_script.cpp)
target_compile_definitions(larp_xinput PRIVATE PROXY_XINPUT PROXY_FILE_NAME="xinput1_4.dll")
# The console's graphics DLLs load on first use (delay-load): larp.exe loads this DLL at start-up, and the game must be
# the one that brings Direct3D 12 into the process.
target_link_libraries(larp_xinput PRIVATE minhook psapi d3d11 d3d12 dxgi d2d1 dwrite shell32 delayimp)
target_link_options(larp_xinput PRIVATE /DELAYLOAD:d3d11.dll /DELAYLOAD:d3d12.dll /DELAYLOAD:dxgi.dll /DELAYLOAD:d2d1.dll /DELAYLOAD:dwrite.dll
    /DELAYLOAD:shell32.dll)

# Test host for the console's text handling (command lines, key names, console.ini, Tab completion).
add_executable(console_test tests/console_test.cpp larp/larp_console_text.cpp)
set_target_properties(console_test PROPERTIES RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_BINARY_DIR}/test")
set_target_properties(larp_xinput PROPERTIES
    OUTPUT_NAME xinput1_4
    RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_SOURCE_DIR}/../artifacts/plugins/gta6-larp"
    RUNTIME_OUTPUT_DIRECTORY_DEBUG "${CMAKE_BINARY_DIR}/debug")

# Test host: imports VERSION.dll, DINPUT8.dll and GetSystemTimeAsFileTime like the game does (see tests/run.ps1).
add_executable(fake_game tests/fake_game.cpp)
target_link_libraries(fake_game PRIVATE version dinput8 dxguid)
set_target_properties(fake_game PROPERTIES RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_BINARY_DIR}/test")

# Test host for the larp plugin: imports XINPUT1_4.dll as larp.exe does.
add_executable(fake_larp tests/fake_larp.cpp)
target_link_libraries(fake_larp PRIVATE xinput)
set_target_properties(fake_larp PROPERTIES RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_BINARY_DIR}/test")

# Stand-in for the Xbox GDK's xmem.dll (src/OpenSix.Core/Media/Native/xmem.c): no C runtime, kernel32 only.
add_library(xmem SHARED ../src/OpenSix.Core/Media/Native/xmem.c)
target_compile_options(xmem PRIVATE /GS-)
target_link_options(xmem PRIVATE /NODEFAULTLIB /ENTRY:DllMain)
target_link_libraries(xmem PRIVATE kernel32)
set_target_properties(xmem PROPERTIES
    RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_SOURCE_DIR}/../artifacts/native"
    RUNTIME_OUTPUT_DIRECTORY_DEBUG "${CMAKE_BINARY_DIR}/debug")

# Test plugin for the larp ASI loader: says when it loads and whether the game image was there.
add_library(test_asi SHARED tests/test_asi.cpp)
set_target_properties(test_asi PROPERTIES RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_BINARY_DIR}/test")
