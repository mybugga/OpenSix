// Test plugin for the larp ASI loader (see run.ps1). Loaded as a *.asi it prints "asi <its file name> (image: yes|no)",
// saying whether the stand-in game image (larp-image-test.dll) was in the process when it attached. Under any other
// name (the stand-in image is a copy of it) it does nothing.
#include <windows.h>

#include <cstdio>
#include <cwchar>

BOOL WINAPI DllMain(HMODULE module, DWORD reason, LPVOID)
{
    if (reason != DLL_PROCESS_ATTACH)
        return TRUE;
    wchar_t path[MAX_PATH];
    DWORD length = GetModuleFileNameW(module, path, ARRAYSIZE(path));
    const wchar_t* name = wcsrchr(path, L'\\');
    name = name ? name + 1 : path;
    if (length < 4 || _wcsicmp(path + length - 4, L".asi") != 0)
        return TRUE;
    char line[MAX_PATH + 32];
    int size = sprintf_s(line, "asi %ls (image: %s)\r\n", name, GetModuleHandleW(L"larp-image-test.dll") ? "yes" : "no");
    DWORD written;
    WriteFile(GetStdHandle(STD_OUTPUT_HANDLE), line, size, &written, nullptr);
    return TRUE;
}
