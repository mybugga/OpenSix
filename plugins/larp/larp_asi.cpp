// ASI plugins for GTA VI (see larp_asi.h). GTA V's loader (loader/asi_loader.cpp) loads its plugins from the game's
// start-up code through the game's import table; under larp the game is not the process's executable but an image larp
// maps later (as a module whose name starts with "larp-image-"), so the plugins load as soon as
// that module is in the process. This does not depend on the game build. Should the image not appear within a minute
// (another runner, or one that names it otherwise), the plugins load anyway.
#include "larp_asi.h"

#include <windows.h>

#include <cstdarg>
#include <cstdio>
#include <cwchar>

#include "../loader/loader.h"
#include "larp_image.h"
#include "larp_input.h"

namespace
{
std::wstring g_folder;
std::wstring g_scriptHook;
FILE* g_log;
SRWLOCK g_logLock = SRWLOCK_INIT;
HANDLE g_loaded;
HMODULE g_scriptHookModule;

// The game image larp has mapped, or null while there is none yet.
HMODULE FindGameImage(std::wstring& name)
{
    return FindModule([&](HMODULE, const std::wstring& module)
    {
        if (!IsLarpImageName(module))
            return false;
        name = module;
        return true;
    });
}

// Our ScriptHookVI.dll only forwards its functions to this DLL, so a function it exports lies in this DLL's code;
// another ScriptHookVI.dll (one that runs scripts itself) is left to do so.
void LoadScriptHook()
{
    if (g_scriptHookModule || GetFileAttributesW(g_scriptHook.c_str()) == INVALID_FILE_ATTRIBUTES)
        return;
    HMODULE scriptHook = LoadLibraryW(g_scriptHook.c_str());
    if (!scriptHook)
    {
        AsiLog(L"\"%s\" failed to load (error %lu): plugins written for ScriptHookVI will not load", g_scriptHook.c_str(), GetLastError());
        return;
    }
    HMODULE self = nullptr, owner = nullptr;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
        reinterpret_cast<LPCWSTR>(&LoadScriptHook), &self);
    if (FARPROC registered = GetProcAddress(scriptHook, "scriptRegister"))
        GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
            reinterpret_cast<LPCWSTR>(registered), &owner);
    AsiLog(L"Loaded \"%s\" (%s)", g_scriptHook.c_str(), owner == self ? L"OpenSix's, runs ScriptHookVI scripts" : L"not OpenSix's");
    g_scriptHookModule = scriptHook;
}

// Loads the plugins of the folder that aren't loaded: all of them at start, later the new ones and those unloaded.
int LoadFolder()
{
    int loaded = 0;
    WIN32_FIND_DATAW found;
    HANDLE search = FindFirstFileW((g_folder + L"\\*.asi").c_str(), &found);
    if (search == INVALID_HANDLE_VALUE)
        return 0;
    do
    {
        std::wstring path = g_folder + L"\\" + found.cFileName;
        if ((found.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) || GetModuleHandleW(path.c_str()))
            continue;
        HMODULE module = LoadLibraryW(path.c_str());
        if (module)
        {
            AsiLog(L"Loaded \"%s\" at %p", path.c_str(), static_cast<void*>(module));
            AnswerForKeys(module);
            loaded++;
        }
        else
            AsiLog(L"\"%s\" failed to load (error %lu)", path.c_str(), GetLastError());
    } while (FindNextFileW(search, &found));
    FindClose(search);
    return loaded;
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
        AsiLog(L"Game image %s at %p", image.c_str(), static_cast<void*>(game));
    else
        AsiLog(L"The game image was not loaded within 60 seconds: loading the plugins anyway");

    LoadScriptHook();
    AsiLog(L"Loading *.asi plugins from %s", g_folder.c_str());
    // larp's own program looks at every key each frame, before the plugins do.
    AnswerForKeys(GetModuleHandleW(nullptr));
    LoadFolder();
    AsiLog(L"Finished loading *.asi plugins");
    SetEvent(g_loaded);
    return 0;
}
} // namespace

void StartAsiLoader(const std::wstring& folder, const std::wstring& log, const std::wstring& scriptHook)
{
    g_folder = folder;
    g_scriptHook = scriptHook;
    g_log = _wfsopen(log.c_str(), L"w, ccs=UTF-8", _SH_DENYWR);
    g_loaded = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    AsiLog(L"OpenSix ASI loader for larp %d.%d.%d", OPENSIX_VERSION_MAJOR, OPENSIX_VERSION_MINOR, OPENSIX_VERSION_PATCH);
    HANDLE thread = CreateThread(nullptr, 0, AsiWorker, nullptr, 0, nullptr);
    if (thread)
        CloseHandle(thread);
    else
    {
        AsiLog(L"Unable to start the loader (error %lu): no plugins will be loaded", GetLastError());
        SetEvent(g_loaded);
    }
}

int LoadNewAsiPlugins()
{
    WaitForAsiPlugins();
    LoadScriptHook();
    return g_folder.empty() ? 0 : LoadFolder();
}

void ReleaseScriptHook()
{
    WaitForAsiPlugins();
    if (!g_scriptHookModule)
        return;
    FreeLibrary(g_scriptHookModule);
    g_scriptHookModule = nullptr;
    AsiLog(L"Let go of \"%s\"", g_scriptHook.c_str());
}

void WaitForAsiPlugins()
{
    if (g_loaded)
        WaitForSingleObject(g_loaded, INFINITE);
}

void AsiLog(const wchar_t* format, ...)
{
    if (!g_log)
        return;
    SYSTEMTIME t;
    GetLocalTime(&t);
    AcquireSRWLockExclusive(&g_logLock);
    fwprintf(g_log, L"%02u/%02u/%04u %02u:%02u:%02u.%03u ", t.wDay, t.wMonth, t.wYear, t.wHour, t.wMinute, t.wSecond, t.wMilliseconds);
    va_list args;
    va_start(args, format);
    vfwprintf(g_log, format, args);
    va_end(args);
    fputwc(L'\n', g_log);
    fflush(g_log);
    ReleaseSRWLockExclusive(&g_logLock);
}
