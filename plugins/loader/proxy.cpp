// Stands in for a system DLL: every export jumps (see *_stubs.asm) to the same export of the real DLL in the
// system folder. The real DLL is loaded by full path, so this module never forwards to itself.
#include <windows.h>

#include "loader.h"

#include <cwchar>

#if defined(PROXY_DINPUT8)
static const char* const g_names[] = {
    "DirectInput8Create", "DllCanUnloadNow", "DllGetClassObject", "DllRegisterServer", "DllUnregisterServer", "GetdfDIJoystick",
};
#elif defined(PROXY_VERSION)
static const char* const g_names[] = {
    "GetFileVersionInfoA", "GetFileVersionInfoByHandle", "GetFileVersionInfoExA", "GetFileVersionInfoExW",
    "GetFileVersionInfoSizeA", "GetFileVersionInfoSizeExA", "GetFileVersionInfoSizeExW", "GetFileVersionInfoSizeW",
    "GetFileVersionInfoW", "VerFindFileA", "VerFindFileW", "VerInstallFileA", "VerInstallFileW", "VerLanguageNameA",
    "VerLanguageNameW", "VerQueryValueA", "VerQueryValueW",
};
#else
#error "Define PROXY_DINPUT8 or PROXY_VERSION"
#endif

// Filled before anything can call an export; read by the jump stubs.
extern "C" void* g_real[ARRAYSIZE(g_names)] = {};

static bool LoadRealDll()
{
    wchar_t path[MAX_PATH];
    UINT length = GetSystemDirectoryW(path, MAX_PATH);
    if (length == 0 || length >= MAX_PATH - 16)
        return false;
    wcscat_s(path, L"\\" PROXY_FILE_NAME_W);
    HMODULE real = LoadLibraryW(path);
    if (!real)
        return false;
    for (size_t i = 0; i < ARRAYSIZE(g_names); i++)
        g_real[i] = reinterpret_cast<void*>(GetProcAddress(real, g_names[i]));
    return true;
}

BOOL WINAPI DllMain(HMODULE module, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        DisableThreadLibraryCalls(module);
        if (!LoadRealDll())
            return FALSE;
        AsiLoaderAttach();
    }
    return TRUE;
}
