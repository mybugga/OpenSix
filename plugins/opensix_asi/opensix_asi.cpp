// OpenSix.asi - makes GTA V prefer the copies of its archives in the game's "mods" folder.
//
// Whenever the game opens or queries a path that contains ".rpf" and lies inside the game folder, and
// <game>\mods\<the same relative path> exists, the mods copy is used instead.
// Loose files are never redirected. Instead of patching the game's own file code, which changes with
// every game update, the Windows file functions are hooked (mods_redirect.cpp), so this works with any game build,
// with GTA V Legacy and Enhanced, and with DirectStorage.
//
// Archives that OpenSix edits keep the game's encryption, so no further patching is needed for them. OpenIV's
// unencrypted "OPEN" archives are not handled here: OpenSix can re-encrypt them.
#include "mods_redirect.h"

#include <windows.h>

#include <string>

BOOL WINAPI DllMain(HMODULE module, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        DisableThreadLibraryCalls(module);
        wchar_t exe[MAX_PATH * 2];
        DWORD length = GetModuleFileNameW(nullptr, exe, ARRAYSIZE(exe));
        if (length != 0 && length < ARRAYSIZE(exe))
        {
            std::wstring path(exe, length);
            std::wstring root = path.substr(0, path.find_last_of(L"\\/"));
            StartModsRedirect(root, root + L"\\OpenSix.log", L"OpenSix.asi", true);
        }
    }
    return TRUE;
}
