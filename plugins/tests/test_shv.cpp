// Test script for ScriptHookVI under larp (see run.ps1). Loaded as a *.asi it prints "shv <its file name> registered,
// shutting down <0 or 1>" once scriptRegister (through ScriptHookVI.dll) has taken its script. In the game the script writes test_shv.log beside
// itself every two seconds: frames run, the player's ped, its position and health, the peds and vehicles around. F9 lifts
// the player ten metres, so a script calling a native that changes the world shows in the game. Unloaded in the game
// ("shv unload"), it writes "last frame" once shviIsShuttingDown says so. With OPENSIX_TEST_SHV set to reload or unload,
// the first copy loaded asks for that (shviReloadPlugins, shviRequestUnload).
#include <windows.h>

#include <atomic>
#include <cstdarg>
#include <cstdio>
#include <cwchar>

#include "native_caller.h"

namespace
{
constexpr uint64_t kPlayerPedId = 0x6471F11FF69D8A77ull;
constexpr uint64_t kGetEntityCoords = 0x6C660BB25792A0F9ull;
constexpr uint64_t kGetEntityHealth = 0x158C3F087DC97878ull;
constexpr uint64_t kSetEntityCoords = 0xF9F5FD94F97BC258ull;

HMODULE g_module;
std::atomic<bool> g_lift;
std::atomic<int> g_keys;

void Write(const char* format, ...)
{
    wchar_t path[MAX_PATH];
    DWORD length = GetModuleFileNameW(g_module, path, ARRAYSIZE(path));
    wchar_t* slash = wcsrchr(path, L'\\');
    if (!length || !slash)
        return;
    wcscpy_s(slash + 1, ARRAYSIZE(path) - (slash + 1 - path), L"test_shv.log");
    FILE* log = _wfsopen(path, L"a", _SH_DENYWR);
    if (!log)
        return;
    va_list args;
    va_start(args, format);
    vfprintf(log, format, args);
    va_end(args);
    fputc('\n', log);
    fclose(log);
}

void OnKey(shvi_dword_t key, shvi_word_t, shvi_byte_t, shvi_bool_t, shvi_bool_t, shvi_bool_t wasDownBefore, shvi_bool_t isUpNow)
{
    if (isUpNow || wasDownBefore)
        return;
    g_keys++;
    if (key == VK_F9)
        g_lift = true;
}

void ScriptMain()
{
    Write("script started, ready %d, natives %u", shviIsReady(), shviGetNativeCount());
    ULONGLONG next = 0;
    while (!shviIsShuttingDown())
    {
        shvi::Ped player = shvi::invoke<shvi::Ped>(kPlayerPedId);
        if (g_lift.exchange(false) && player)
        {
            shvi::Vec3 at = shvi::invoke<shvi::Vec3>(kGetEntityCoords, player, true);
            shvi::invoke<void>(kSetEntityCoords, player, shvi::Vec3(at.x, at.y, at.z + 10), false, false, false, false, 0.0f);
            Write("F9: lifted the player from %.1f to %.1f", at.z, at.z + 10);
        }
        if (GetTickCount64() >= next)
        {
            next = GetTickCount64() + 2000;
            shvi::Vec3 at = shvi::invoke<shvi::Vec3>(kGetEntityCoords, player, true);
            ShviGuid around[256];
            Write("frame %llu: player %016llX:%016llX at %.1f %.1f %.1f, health %d, %d peds, %d vehicles, %d keys",
                static_cast<unsigned long long>(shviGetTickCount()), static_cast<unsigned long long>(player.hi),
                static_cast<unsigned long long>(player.lo), at.x, at.y, at.z, shvi::invoke<int>(kGetEntityHealth, player),
                worldGetAllPeds(around, 256), worldGetAllVehicles(around, 256), g_keys.load());
        }
        scriptWait(0);
    }
    Write("last frame, natives still work: player %d", shvi::invoke<shvi::Ped>(kPlayerPedId).valid());
}
} // namespace

BOOL WINAPI DllMain(HMODULE module, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        g_module = module;
        scriptRegister(module, &ScriptMain);
        keyboardHandlerRegister(&OnKey);
        wchar_t path[MAX_PATH];
        GetModuleFileNameW(module, path, ARRAYSIZE(path));
        const wchar_t* name = wcsrchr(path, L'\\');
        char line[MAX_PATH + 64];
        int size = sprintf_s(line, "shv %ls registered, shutting down %d\r\n", name ? name + 1 : path, shviIsShuttingDown());
        DWORD written;
        WriteFile(GetStdHandle(STD_OUTPUT_HANDLE), line, size, &written, nullptr);
        wchar_t test[16];
        DWORD testLength = GetEnvironmentVariableW(L"OPENSIX_TEST_SHV", test, ARRAYSIZE(test));
        if (testLength && testLength < ARRAYSIZE(test) && !GetEnvironmentVariableW(L"OPENSIX_TEST_SHV_ASKED", nullptr, 0))
        {
            SetEnvironmentVariableW(L"OPENSIX_TEST_SHV_ASKED", L"1");
            if (wcscmp(test, L"reload") == 0)
                shviReloadPlugins();
            else if (wcscmp(test, L"unload") == 0)
                shviRequestUnload();
        }
    }
    else if (reason == DLL_PROCESS_DETACH)
    {
        keyboardHandlerUnregister(&OnKey);
        scriptUnregister(module);
    }
    return TRUE;
}
