// ASI plugins for GTA VI (see larp_asi.h). GTA V's loader (loader/asi_loader.cpp) loads its plugins from the game's
// start-up code through the game's import table; under larp the game is not the process's executable but an image larp
// maps later (as a module whose name starts with "larp-image-"), so the plugins load as soon as
// that module is in the process. This does not depend on the game build. Should the image not appear within a minute
// (another runner, or one that names it otherwise), the plugins load anyway.
#include "larp_asi.h"

#include <windows.h>

#include <psapi.h>

#include <cstdarg>
#include <cstdio>
#include <cwchar>

#include "../loader/loader.h"

namespace
{
std::wstring g_folder;
FILE* g_log;

void Log(const wchar_t* format, ...)
{
    if (!g_log)
        return;
    SYSTEMTIME t;
    GetLocalTime(&t);
    fwprintf(g_log, L"%02u/%02u/%04u %02u:%02u:%02u.%03u ", t.wDay, t.wMonth, t.wYear, t.wHour, t.wMinute, t.wSecond, t.wMilliseconds);
    va_list args;
    va_start(args, format);
    vfwprintf(g_log, format, args);
    va_end(args);
    fputwc(L'\n', g_log);
    fflush(g_log);
}

// The game image larp has mapped, or null while there is none yet.
HMODULE FindGameImage(std::wstring& name)
{
    HMODULE modules[1024];
    DWORD needed = 0;
    if (!EnumProcessModules(GetCurrentProcess(), modules, sizeof(modules), &needed))
        return nullptr;
    size_t count = needed / sizeof(HMODULE);
    if (count > ARRAYSIZE(modules))
        count = ARRAYSIZE(modules);
    for (size_t i = 0; i < count; i++)
    {
        wchar_t base[MAX_PATH];
        if (GetModuleBaseNameW(GetCurrentProcess(), modules[i], base, ARRAYSIZE(base)) && _wcsnicmp(base, L"larp-image-", 11) == 0)
        {
            name = base;
            return modules[i];
        }
    }
    return nullptr;
}

DWORD WINAPI AsiWorker(LPVOID)
{
    std::wstring image;
    HMODULE game = nullptr;
    for (int attempt = 0; attempt < 1200 && !game; attempt++)
    {
        game = FindGameImage(image);
        if (!game)
            Sleep(50);
    }
    if (game)
        Log(L"Game image %s at %p", image.c_str(), static_cast<void*>(game));
    else
        Log(L"The game image was not loaded within 60 seconds: loading the plugins anyway");

    Log(L"Loading *.asi plugins from %s", g_folder.c_str());
    WIN32_FIND_DATAW found;
    HANDLE search = FindFirstFileW((g_folder + L"\\*.asi").c_str(), &found);
    if (search != INVALID_HANDLE_VALUE)
    {
        do
        {
            if (found.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY)
                continue;
            std::wstring path = g_folder + L"\\" + found.cFileName;
            HMODULE module = LoadLibraryW(path.c_str());
            if (module)
                Log(L"Loaded \"%s\" at %p", path.c_str(), static_cast<void*>(module));
            else
                Log(L"\"%s\" failed to load (error %lu)", path.c_str(), GetLastError());
        } while (FindNextFileW(search, &found));
        FindClose(search);
    }
    Log(L"Finished loading *.asi plugins");
    return 0;
}
} // namespace

void StartAsiLoader(const std::wstring& folder, const std::wstring& log)
{
    g_folder = folder;
    g_log = _wfsopen(log.c_str(), L"w, ccs=UTF-8", _SH_DENYWR);
    Log(L"OpenSix ASI loader for larp %d.%d.%d", OPENSIX_VERSION_MAJOR, OPENSIX_VERSION_MINOR, OPENSIX_VERSION_PATCH);
    HANDLE thread = CreateThread(nullptr, 0, AsiWorker, nullptr, 0, nullptr);
    if (thread)
        CloseHandle(thread);
    else
        Log(L"Unable to start the loader (error %lu): no plugins will be loaded", GetLastError());
}
