// ASI loader for GTA V. The game loads this DLL in place of a system DLL (dinput8.dll for GTA V Legacy,
// version.dll for GTA V Enhanced; see proxy.cpp). Once the game's own start-up code runs - the first call of
// GetSystemTimeAsFileTime through the game's import table - every *.asi in the game folder and then in its asi
// subfolder is loaded. In any other process the DLL is only a transparent proxy.
#include <windows.h>

#include "loader.h"

#include <cstdarg>
#include <cstdio>
#include <string>

namespace
{
std::wstring g_gameDir;
FILE* g_log;
CRITICAL_SECTION g_logLock;

void Log(const wchar_t* format, ...)
{
    if (!g_log)
        return;
    SYSTEMTIME t;
    GetLocalTime(&t);
    EnterCriticalSection(&g_logLock);
    fwprintf(g_log, L"%02u/%02u/%04u %02u:%02u:%02u.%03u ", t.wDay, t.wMonth, t.wYear, t.wHour, t.wMinute, t.wSecond, t.wMilliseconds);
    va_list args;
    va_start(args, format);
    vfwprintf(g_log, format, args);
    va_end(args);
    fputwc(L'\n', g_log);
    fflush(g_log);
    LeaveCriticalSection(&g_logLock);
}

void LoadFolder(const std::wstring& folder)
{
    WIN32_FIND_DATAW found;
    HANDLE search = FindFirstFileW((folder + L"\\*.asi").c_str(), &found);
    if (search == INVALID_HANDLE_VALUE)
        return;
    do
    {
        if (found.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY)
            continue;
        std::wstring path = folder + L"\\" + found.cFileName;
        HMODULE module = LoadLibraryW(path.c_str());
        if (module)
            Log(L"Loaded \"%s\" at %p", path.c_str(), static_cast<void*>(module));
        else
            Log(L"\"%s\" failed to load (error %lu)", path.c_str(), GetLastError());
    } while (FindNextFileW(search, &found));
    FindClose(search);
}

void LoadPlugins()
{
    // Two loaders in one game folder (say dinput8.dll and version.dll) must not both load the plugins.
    wchar_t name[64];
    swprintf_s(name, L"Local\\OpenSix.AsiLoader.%lu", GetCurrentProcessId());
    HANDLE once = CreateMutexW(nullptr, FALSE, name);
    if (!once || GetLastError() == ERROR_ALREADY_EXISTS)
    {
        Log(L"Another ASI loader already loaded the plugins");
        return;
    }
    Log(L"Loading *.asi plugins");
    LoadFolder(g_gameDir);
    LoadFolder(g_gameDir + L"\\asi");
    Log(L"Finished loading *.asi plugins");
}

// The plugins load on the first call of either function from the game's code: both run early in the game's own
// start-up (after any unpacking), outside the loader lock.
volatile LONG g_loaded;

void EnsureLoaded()
{
    if (InterlockedExchange(&g_loaded, 1) == 0)
        LoadPlugins();
}

decltype(&GetSystemTimeAsFileTime) g_originalGetSystemTimeAsFileTime;
decltype(&GetStartupInfoW) g_originalGetStartupInfoW;

void WINAPI HookedGetSystemTimeAsFileTime(LPFILETIME time)
{
    EnsureLoaded();
    g_originalGetSystemTimeAsFileTime(time);
}

void WINAPI HookedGetStartupInfoW(LPSTARTUPINFOW info)
{
    EnsureLoaded();
    g_originalGetStartupInfoW(info);
}

// Replaces one function in a module's import address table, matching the DLL name without regard to case.
bool PatchImport(HMODULE module, const char* dll, const char* function, void* replacement, void** original)
{
    auto base = reinterpret_cast<BYTE*>(module);
    auto dos = reinterpret_cast<IMAGE_DOS_HEADER*>(base);
    auto nt = reinterpret_cast<IMAGE_NT_HEADERS*>(base + dos->e_lfanew);
    auto& directory = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if (!directory.VirtualAddress)
        return false;
    for (auto import = reinterpret_cast<IMAGE_IMPORT_DESCRIPTOR*>(base + directory.VirtualAddress); import->Name; import++)
    {
        if (_stricmp(reinterpret_cast<char*>(base + import->Name), dll) != 0 || !import->OriginalFirstThunk)
            continue;
        auto names = reinterpret_cast<IMAGE_THUNK_DATA*>(base + import->OriginalFirstThunk);
        auto slots = reinterpret_cast<IMAGE_THUNK_DATA*>(base + import->FirstThunk);
        for (; names->u1.AddressOfData; names++, slots++)
        {
            if (IMAGE_SNAP_BY_ORDINAL(names->u1.Ordinal))
                continue;
            auto byName = reinterpret_cast<IMAGE_IMPORT_BY_NAME*>(base + names->u1.AddressOfData);
            if (strcmp(byName->Name, function) != 0)
                continue;
            DWORD protection;
            if (!VirtualProtect(&slots->u1.Function, sizeof(void*), PAGE_READWRITE, &protection))
                return false;
            *original = reinterpret_cast<void*>(slots->u1.Function);
            slots->u1.Function = reinterpret_cast<ULONGLONG>(replacement);
            VirtualProtect(&slots->u1.Function, sizeof(void*), protection, &protection);
            return true;
        }
    }
    return false;
}

bool IsGameProcess(std::wstring& exeDir)
{
    wchar_t path[MAX_PATH * 2];
    DWORD length = GetModuleFileNameW(nullptr, path, ARRAYSIZE(path));
    if (length == 0 || length >= ARRAYSIZE(path))
        return false;
    std::wstring full(path, length);
    size_t slash = full.find_last_of(L"\\/");
    std::wstring file = full.substr(slash + 1);
    exeDir = full.substr(0, slash);
    return _wcsicmp(file.c_str(), L"GTA5.exe") == 0 || _wcsicmp(file.c_str(), L"GTA5_Enhanced.exe") == 0;
}
} // namespace

// Called from DllMain (proxy.cpp). Only hooks; plugins are loaded later, outside the loader lock.
void AsiLoaderAttach()
{
    if (!IsGameProcess(g_gameDir))
        return;
    InitializeCriticalSection(&g_logLock);
    g_log = _wfsopen((g_gameDir + L"\\asiloader.log").c_str(), L"w, ccs=UTF-8", _SH_DENYWR);
    Log(L"OpenSix ASI loader %d.%d.%d (" PROXY_FILE_NAME_W L")", OPENSIX_VERSION_MAJOR, OPENSIX_VERSION_MINOR, OPENSIX_VERSION_PATCH);
    HMODULE game = GetModuleHandleW(nullptr);
    bool time = PatchImport(game, "kernel32.dll", "GetSystemTimeAsFileTime",
        reinterpret_cast<void*>(&HookedGetSystemTimeAsFileTime), reinterpret_cast<void**>(&g_originalGetSystemTimeAsFileTime));
    bool startup = PatchImport(game, "kernel32.dll", "GetStartupInfoW",
        reinterpret_cast<void*>(&HookedGetStartupInfoW), reinterpret_cast<void**>(&g_originalGetStartupInfoW));
    if (!time && !startup)
        Log(L"Unable to hook the game's start-up: no plugins will be loaded");
}
