// Stands in for a system DLL: every export jumps (see *_stubs.asm) to the same export of the real DLL in the
// system folder. The real DLL is loaded by full path, so this module never forwards to itself.
#include <windows.h>

#include "loader.h"

#include <cstdint>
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

#if defined(PROXY_XINPUT)
// Required for edited RPF9 archives whose TOC no longer matches the shipped trailer.
//
// The game engine ITSELF tolerates a mismatched trailer (verified 2026-12-09: with cdb attached
// and sxd 0xe06d7363, a corrupted-trailer archive loads past every guard and reaches the account
// picker). What kills the process without cdb is larp's own Rust wrapper: on a first-chance C++
// exception that unwinds past a Rust frame, larp prints "fatal runtime error: Rust cannot catch
// foreign exceptions" and aborts. That abort path is GATED on PEB->BeingDebugged == 0. With
// BeingDebugged = 1 larp assumes a debugger will handle the exception and skips the abort; the
// exception then propagates through SEH normally and the owning handler (D3D12Core, game engine,
// etc.) catches it. Confirmed 2026-12-09: setting PEB+0x2 = 1 at DllMain lets a corrupted-trailer
// archive load to the main menu, where without this patch larp died at ~38s every time.
//
// Side effects: anything in the process (game, larp, our plugin) that checks IsDebuggerPresent()
// will see TRUE. The game has no observable behavior change; larp's foreign-exception path is
// the one site that matters. Anti-debug checks that read PEB+0x2 (rare in single-player titles)
// may change behavior; revisit if a feature breaks.
static void SpoofDebuggerPresent()
{
    // x64: PEB pointer at [gs:0x60]. Avoid winternl.h / _TEB layout header.
    BYTE* peb = reinterpret_cast<BYTE*>(__readgsqword(0x60));
    if (peb)
        peb[2] = 1;  // PEB+0x2 = BeingDebugged = TRUE
}
#endif

BOOL WINAPI DllMain(HMODULE module, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        DisableThreadLibraryCalls(module);
        if (!LoadRealDll())
            return FALSE;
#if defined(PROXY_XINPUT)
        SpoofDebuggerPresent();
        ModsAttach();
#else
        AsiLoaderAttach();
#endif
    }
    return TRUE;
}
