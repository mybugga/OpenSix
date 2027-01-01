# OpenSix game plugins for GTA V (x64, MSVC):
#   dinput8.dll / version.dll - ASI loader (dinput8 for GTA V Legacy, version for GTA V Enhanced)
#   OpenSix.asi              - makes the game prefer archives in the "mods" folder
# and for GTA VI under larp (artifacts/plugins/gta6-larp):
#   xinput1_4.dll            - mods folder, ASI loader, console and ScriptHookVI scripts
#   ScriptHookVI.dll         - forwards ScriptHookVI's functions to xinput1_4.dll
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
# The GTA VI mod loader's own version, which OpenSix reads out of the DLL (ModsFolder.LoaderVersionOf): every build that isn't a
# release is stamped 1.0.0, whatever it can do. Mod packages name the lowest one they need (Gta6LoaderNeeds). Raise it with
# each new ability, to the number of the release that will bring it, and ModsFolder.LoaderVersion with it.
set(OPENSIX_LOADER_VERSION "0.10.0")
if(OPENSIX_VERSION VERSION_GREATER_EQUAL "0.1.0" AND OPENSIX_LOADER_VERSION VERSION_GREATER OPENSIX_VERSION)
    message(FATAL_ERROR "Release ${OPENSIX_VERSION} can't bring mod loader ${OPENSIX_LOADER_VERSION}: change the number here and in ModsFolder.LoaderVersion")
endif()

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
    larp/larp_addons.cpp larp/larp_asi.cpp larp/larp_image.cpp larp/larp_keeper.cpp larp/larp_manifest.cpp larp/larp_mods.cpp larp/larp_overlay_files.cpp larp/larp_redirects.cpp larp/larp_status.cpp larp/larp_stores.cpp larp/larp_vehicles.cpp larp/larp_watch.cpp opensix_asi/mods_redirect.cpp
    larp/larp_animations.cpp larp/larp_camera.cpp larp/larp_clothes.cpp larp/larp_commands.cpp larp/larp_console.cpp larp/larp_console_text.cpp larp/larp_crash.cpp larp/larp_entities.cpp larp/larp_game_commands.cpp larp/larp_give.cpp larp/larp_guns.cpp larp/larp_input.cpp larp/larp_marks.cpp larp/larp_names.cpp larp/larp_natives.cpp larp/larp_objects.cpp larp/larp_overlay.cpp larp/larp_particles.cpp larp/larp_pools.cpp larp/larp_scene.cpp larp/larp_scene_file.cpp larp/larp_script.cpp larp/larp_seat.cpp larp/larp_walk.cpp larp/larp_weapon.cpp
    larp/larp_shv.cpp larp/larp_shv_ui.cpp larp/larp_shv_world.cpp)
# It also runs ScriptHookVI scripts, exporting ScriptHookVI's functions (larp/larp_shv.cpp).
target_compile_definitions(larp_xinput PRIVATE PROXY_XINPUT PROXY_FILE_NAME="xinput1_4.dll" SHVI_BUILD_DLL
    OPENSIX_LOADER_VERSION=L"${OPENSIX_LOADER_VERSION}")
target_include_directories(larp_xinput PRIVATE third_party/scripthookvi)
# The console's graphics DLLs load on first use (delay-load): larp.exe loads this DLL at start-up, and the game must be
# the one that brings Direct3D 12 into the process.
target_link_libraries(larp_xinput PRIVATE minhook psapi d3d11 d3d12 dxgi d2d1 dwrite shell32 delayimp)
target_link_options(larp_xinput PRIVATE /DELAYLOAD:d3d11.dll /DELAYLOAD:d3d12.dll /DELAYLOAD:dxgi.dll /DELAYLOAD:d2d1.dll /DELAYLOAD:dwrite.dll
    /DELAYLOAD:shell32.dll)

# ScriptHookVI.dll beside larp.exe: no code of its own, its functions forward to xinput1_4.dll (loader/scripthookvi_forwards.cpp).
add_library(larp_scripthookvi SHARED loader/scripthookvi_forwards.cpp larp/scripthookvi.rc)
set_target_properties(larp_scripthookvi PROPERTIES
    OUTPUT_NAME ScriptHookVI
    RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_SOURCE_DIR}/../artifacts/plugins/gta6-larp"
    RUNTIME_OUTPUT_DIRECTORY_DEBUG "${CMAKE_BINARY_DIR}/debug")
target_link_options(larp_scripthookvi PRIVATE /NOENTRY /NODEFAULTLIB)

# The ScriptHookVI SDK for script authors, ready to download: headers, ScriptHookVI.lib and the example script
# (scripthookvi_sdk), put together in artifacts/plugins/ScriptHookVI-SDK. The example is also built here, so it keeps
# building.
set(SHVI_SDK_DIR "${CMAKE_SOURCE_DIR}/../artifacts/plugins/ScriptHookVI-SDK")
add_custom_target(scripthookvi_sdk ALL
    COMMAND ${CMAKE_COMMAND} -E make_directory "${SHVI_SDK_DIR}/inc" "${SHVI_SDK_DIR}/lib" "${SHVI_SDK_DIR}/example"
    COMMAND ${CMAKE_COMMAND} -E copy_if_different third_party/scripthookvi/scripthook_vi.h third_party/scripthookvi/native_caller.h
        third_party/scripthookvi/natives.h third_party/scripthookvi/nod_renderer.h "${SHVI_SDK_DIR}/inc"
    COMMAND ${CMAKE_COMMAND} -E copy_if_different third_party/scripthookvi/LICENSE "${SHVI_SDK_DIR}/inc/LICENSE-ScriptHookVI.txt"
    COMMAND ${CMAKE_COMMAND} -E copy_if_different $<TARGET_LINKER_FILE:larp_scripthookvi> "${SHVI_SDK_DIR}/lib/ScriptHookVI.lib"
    COMMAND ${CMAKE_COMMAND} -E copy_if_different scripthookvi_sdk/README.md "${SHVI_SDK_DIR}"
    COMMAND ${CMAKE_COMMAND} -E copy_if_different scripthookvi_sdk/example/main.cpp scripthookvi_sdk/example/CMakeLists.txt
        scripthookvi_sdk/example/build.bat "${SHVI_SDK_DIR}/example"
    WORKING_DIRECTORY "${CMAKE_SOURCE_DIR}"
    DEPENDS larp_scripthookvi)
add_library(scripthookvi_example SHARED scripthookvi_sdk/example/main.cpp)
target_include_directories(scripthookvi_example PRIVATE third_party/scripthookvi)
target_link_libraries(scripthookvi_example PRIVATE larp_scripthookvi)
set_target_properties(scripthookvi_example PROPERTIES OUTPUT_NAME MyScript SUFFIX .asi RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_BINARY_DIR}/test")

# Test host for the console's text handling (command lines, key names, console.ini, Tab completion).
add_executable(console_test tests/console_test.cpp larp/larp_console_text.cpp larp/larp_names.cpp)
set_target_properties(console_test PROPERTIES RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_BINARY_DIR}/test")
set_target_properties(larp_xinput PROPERTIES
    OUTPUT_NAME xinput1_4
    RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_SOURCE_DIR}/../artifacts/plugins/gta6-larp"
    RUNTIME_OUTPUT_DIRECTORY_DEBUG "${CMAKE_BINARY_DIR}/debug")

# Test host: imports VERSION.dll, DINPUT8.dll and GetSystemTimeAsFileTime like the game does (see tests/run.ps1).
add_executable(fake_game tests/fake_game.cpp)
target_link_libraries(fake_game PRIVATE version dinput8 dxguid)
set_target_properties(fake_game PROPERTIES RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_BINARY_DIR}/test")

# Test host for the note about known crashes, on a made-up image.
add_executable(crash_test tests/crash_test.cpp larp/larp_crash.cpp)
set_target_properties(crash_test PROPERTIES RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_BINARY_DIR}/test")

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

# Test script for ScriptHookVI under larp: says when it loads and registers; in the game it logs what natives return.
add_library(test_shv SHARED tests/test_shv.cpp)
target_include_directories(test_shv PRIVATE third_party/scripthookvi)
target_link_libraries(test_shv PRIVATE larp_scripthookvi)
set_target_properties(test_shv PROPERTIES SUFFIX .asi RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_BINARY_DIR}/test")

# Test host for the larp plugin's table copies (new entries, redirects with longer chunk lists), on a made-up table, and
# for the room it makes in the game's stores and how it keeps its changes to the game's code.
add_executable(tables_test tests/tables_test.cpp larp/larp_addons.cpp larp/larp_redirects.cpp larp/larp_manifest.cpp larp/larp_stores.cpp larp/larp_keeper.cpp)
target_link_libraries(tables_test PRIVATE minhook psapi)
set_target_properties(tables_test PROPERTIES RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_BINARY_DIR}/test")

# Test host for the mods' data read straight from their files, on a made-up game folder.
add_executable(overlay_files_test tests/overlay_files_test.cpp larp/larp_overlay_files.cpp larp/larp_manifest.cpp opensix_asi/mods_redirect.cpp)
target_link_libraries(overlay_files_test PRIVATE minhook)
set_target_properties(overlay_files_test PROPERTIES RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_BINARY_DIR}/test")

# Test host for the console's wear command, on a made-up game.
add_executable(wear_test tests/wear_test.cpp larp/larp_console_text.cpp)
set_target_properties(wear_test PROPERTIES RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_BINARY_DIR}/test")

# Test host for the console's seat command, on a made-up game.
add_executable(seat_test tests/seat_test.cpp)
set_target_properties(seat_test PROPERTIES RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_BINARY_DIR}/test")

# Test host for the holder of the game's script objects, on a made-up game.
add_executable(objects_test tests/objects_test.cpp larp/larp_objects.cpp)
set_target_properties(objects_test PROPERTIES RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_BINARY_DIR}/test")

# Test host for when the plugin's work gets its turn among the game's scripts, with other mods (other_mod.dll) on top.
add_executable(script_test tests/script_test.cpp larp/larp_script.cpp)
target_link_libraries(script_test PRIVATE minhook)
add_library(other_mod SHARED tests/other_mod.cpp)
set_target_properties(script_test other_mod PROPERTIES RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_BINARY_DIR}/test")

# Test host for how key presses are kept for everybody who follows them, on a made-up keyboard.
add_executable(keys_test tests/keys_test.cpp)
set_target_properties(keys_test PROPERTIES RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_BINARY_DIR}/test")

# Test host for the lists of the game's entities, on made-up pools.
add_executable(pools_test tests/pools_test.cpp larp/larp_pools.cpp)
target_include_directories(pools_test PRIVATE third_party/scripthookvi)
set_target_properties(pools_test PROPERTIES RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_BINARY_DIR}/test")

# Test host for the mark on the console's vehicles, on a made-up game.
add_executable(marks_test tests/marks_test.cpp larp/larp_marks.cpp)
set_target_properties(marks_test PROPERTIES RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_BINARY_DIR}/test")

# Test host for the console's weapon command, on a made-up game.
add_executable(weapon_test tests/weapon_test.cpp larp/larp_weapon.cpp larp/larp_give.cpp larp/larp_console_text.cpp)
set_target_properties(weapon_test PROPERTIES RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_BINARY_DIR}/test")

# Test host for the console's particle command, on a made-up game.
add_executable(particles_test tests/particles_test.cpp larp/larp_particles.cpp larp/larp_console_text.cpp)
set_target_properties(particles_test PROPERTIES RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_BINARY_DIR}/test")

# Test host for the console's animation commands, on a made-up game.
add_executable(anim_test tests/anim_test.cpp tests/scene_test.cpp tests/walk_test.cpp tests/made_up_game.cpp larp/larp_animations.cpp larp/larp_scene.cpp larp/larp_scene_file.cpp
    larp/larp_walk.cpp larp/larp_game_commands.cpp larp/larp_entities.cpp larp/larp_particles.cpp larp/larp_camera.cpp larp/larp_guns.cpp larp/larp_give.cpp
    larp/larp_console_text.cpp)
target_include_directories(anim_test PRIVATE third_party/scripthookvi)
set_target_properties(anim_test PROPERTIES RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_BINARY_DIR}/test")

# Test plugin for the larp ASI loader: says when it loads and whether the game image was there.
add_library(test_asi SHARED tests/test_asi.cpp)
set_target_properties(test_asi PROPERTIES RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_BINARY_DIR}/test")
