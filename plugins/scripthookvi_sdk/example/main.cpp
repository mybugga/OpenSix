// MyScript: a ScriptHookVI script for GTA VI under larp, run by OpenSix's mod loader. Start your own script from here.
//
// Build it with build.bat (or CMake, see CMakeLists.txt) and copy MyScript.asi into the game's asi folder. OpenSix's
// xinput1_4.dll and ScriptHookVI.dll must be beside larp.exe (OpenSix installs both). What shviLog writes goes to
// larp's logs\opensix-asi.log.
//
//   - DllMain registers the script and a keyboard handler, and takes both away again when the script is unloaded.
//   - ScriptMain runs once per game frame, up to each WAIT; it must never return (return and the script stops).
//   - Call natives (natives.h) only from ScriptMain: from DllMain, the keyboard handler or another thread they do
//     nothing and return zero. The keyboard handler only sets flags that ScriptMain acts on.
//
// Keys: F7 heals the player and logs where they are, F11 turns invincibility on and off. (VODKA uses F5, F6, F8, F10, and Tequila also F3, F7, F9, F11.)
#include <windows.h>

#include <atomic>
#include <cstdio>

#include "natives.h"

using namespace shvi::natives;

namespace
{
std::atomic<bool> g_heal;
std::atomic<bool> g_toggleInvincible;

// Called for every key that goes down or up while the game window has the focus.
void OnKey(shvi_dword_t key, shvi_word_t repeats, shvi_byte_t scanCode, shvi_bool_t isExtended, shvi_bool_t isWithAlt,
    shvi_bool_t wasDownBefore, shvi_bool_t isUpNow)
{
    if (isUpNow || wasDownBefore)
        return;
    if (key == VK_F7)
        g_heal = true;
    if (key == VK_F11)
        g_toggleInvincible = true;
}

void ScriptMain()
{
    shviLog("MyScript started");
    bool invincible = false;
    while (true)
    {
        shvi::Ped player = PLAYER::PLAYER_PED_ID();
        if (player && g_heal.exchange(false))
        {
            ENTITY::SET_ENTITY_HEALTH(player, ENTITY::GET_ENTITY_MAX_HEALTH(player));
            shvi::Vec3 at = ENTITY::GET_ENTITY_COORDS(player);
            char line[128];
            snprintf(line, sizeof(line), "MyScript: healed the player at %.1f %.1f %.1f", at.x, at.y, at.z);
            shviLog(line);
        }
        if (player && g_toggleInvincible.exchange(false))
        {
            invincible = !invincible;
            PLAYER::SET_PLAYER_INVINCIBLE(player, invincible);
            shviLog(invincible ? "MyScript: invincible" : "MyScript: not invincible");
        }
        WAIT(0);
    }
}
} // namespace

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID)
{
    switch (reason)
    {
    case DLL_PROCESS_ATTACH:
        scriptRegister(module, &ScriptMain);
        keyboardHandlerRegister(&OnKey);
        break;
    case DLL_PROCESS_DETACH:
        keyboardHandlerUnregister(&OnKey);
        scriptUnregister(module);
        break;
    }
    return TRUE;
}
