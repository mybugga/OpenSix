// Test plugin for the larp ASI loader (see run.ps1). Loaded as a *.asi it prints "asi <its file name> (image: yes|no)",
// saying whether the stand-in game image (larp-image-test.dll) was in the process when it attached. Under any other
// name (the stand-in image is a copy of it) it does nothing. Asked by the stand-in (fake_larp), it prints which DLL
// answers when it asks for a key.
#include <windows.h>

#include <cstdio>
#include <cwchar>

extern "C" __declspec(dllexport) void WhoAnswersForKeys()
{
    HMODULE module = nullptr;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
        reinterpret_cast<LPCWSTR>(&GetAsyncKeyState), &module);
    wchar_t path[MAX_PATH];
    GetModuleFileNameW(module, path, ARRAYSIZE(path));
    const wchar_t* name = wcsrchr(path, L'\\');
    char line[MAX_PATH + 32];
    int size = sprintf_s(line, "asi keys => %ls\r\n", name ? name + 1 : path);
    DWORD written;
    WriteFile(GetStdHandle(STD_OUTPUT_HANDLE), line, size, &written, nullptr);
}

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
