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
#elif defined(PROXY_XINPUT)
// The named exports, then those xinput1_4.dll exports by ordinal only (the guide button and the like).
static const char* const g_names[] = {
    "XInputGetState", "XInputSetState", "XInputGetCapabilities", "XInputEnable", "XInputGetBatteryInformation",
    "XInputGetKeystroke", "XInputGetAudioDeviceIds", MAKEINTRESOURCEA(100), MAKEINTRESOURCEA(101), MAKEINTRESOURCEA(102),
    MAKEINTRESOURCEA(103), MAKEINTRESOURCEA(104), MAKEINTRESOURCEA(108), MAKEINTRESOURCEA(109),
};
#else
#error "Define PROXY_DINPUT8, PROXY_VERSION or PROXY_XINPUT"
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
#if defined(PROXY_XINPUT)
        ModsAttach();
#else
        AsiLoaderAttach();
#endif
    }
    return TRUE;
}
