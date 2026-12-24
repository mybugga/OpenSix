# Builds MyScript.asi, a ScriptHookVI script for GTA VI (see main.cpp):
#   cmake -S . -B build -A x64
#   cmake --build build --config Release
# then copy build\Release\MyScript.asi into the game's asi folder.
cmake_minimum_required(VERSION 3.20)
project(MyScript LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 20)
# Static runtime: the script then needs no Visual C++ redistributable on the player's PC.
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
set(SHVI_SDK "${CMAKE_CURRENT_SOURCE_DIR}/.." CACHE PATH "The ScriptHookVI SDK folder (with inc and lib)")

add_library(MyScript SHARED main.cpp)
set_target_properties(MyScript PROPERTIES SUFFIX ".asi")
target_include_directories(MyScript PRIVATE "${SHVI_SDK}/inc")
target_link_libraries(MyScript PRIVATE "${SHVI_SDK}/lib/ScriptHookVI.lib")
