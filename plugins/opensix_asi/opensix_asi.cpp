// OpenSix.asi - makes GTA V prefer the copies of its archives in the game's "mods" folder.
//
// Whenever the game opens or queries a path that contains ".rpf" and lies inside the game folder, and
// <game>\mods\<the same relative path> exists, the mods copy is used instead.
// Loose files are never redirected. Instead of patching the game's own file code, which changes with
// every game update, the Windows file functions are hooked, so this works with any game build, with GTA V Legacy
// and Enhanced, and with DirectStorage.
//
// Archives that OpenSix edits keep the game's encryption, so no further patching is needed for them. OpenIV's
// unencrypted "OPEN" archives are not handled here: OpenSix can re-encrypt them.
#include <windows.h>

#include <MinHook.h>

#include <cstdarg>
#include <cstdio>
#include <mutex>
#include <set>
#include <string>

namespace
{
std::wstring g_root;        // game folder, no trailing backslash
std::wstring g_modsPrefix;  // g_root + L"\\mods\\"
FILE* g_log;
std::mutex g_logLock;
std::set<std::wstring> g_logged;

void Log(const wchar_t* format, ...)
{
    if (!g_log)
        return;
    SYSTEMTIME t;
    GetLocalTime(&t);
    std::lock_guard lock(g_logLock);
    fwprintf(g_log, L"%02u/%02u/%04u %02u:%02u:%02u.%03u [%lu] ", t.wDay, t.wMonth, t.wYear, t.wHour, t.wMinute, t.wSecond,
        t.wMilliseconds, GetCurrentThreadId());
    va_list args;
    va_start(args, format);
    vfwprintf(g_log, format, args);
    va_end(args);
    fputwc(L'\n', g_log);
    fflush(g_log);
}

// Originals (trampolines) of the hooked functions.
decltype(&CreateFileW) g_CreateFileW;
decltype(&CreateFileA) g_CreateFileA;
decltype(&CreateFile2) g_CreateFile2;
decltype(&GetFileAttributesW) g_GetFileAttributesW;
decltype(&GetFileAttributesA) g_GetFileAttributesA;
decltype(&GetFileAttributesExW) g_GetFileAttributesExW;
decltype(&GetFileAttributesExA) g_GetFileAttributesExA;

bool ContainsRpf(const wchar_t* path)
{
    for (const wchar_t* p = path; *p; p++)
        if (p[0] == L'.' && (p[1] | 0x20) == L'r' && (p[2] | 0x20) == L'p' && (p[3] | 0x20) == L'f')
            return true;
    return false;
}

// The mods copy to use instead of path, if any.
bool Redirect(const wchar_t* path, std::wstring& target)
{
    if (!path || !ContainsRpf(path))
        return false;
    wchar_t full[1024];
    DWORD length = GetFullPathNameW(path, ARRAYSIZE(full), full, nullptr);
    if (length == 0 || length >= ARRAYSIZE(full))
        return false;
    const wchar_t* normal = full;
    if (wcsncmp(normal, L"\\\\?\\", 4) == 0)
        normal += 4;
    size_t rootLength = g_root.size();
    if (_wcsnicmp(normal, g_root.c_str(), rootLength) != 0 || normal[rootLength] != L'\\')
        return false;
    const wchar_t* relative = normal + rootLength + 1;
    if (_wcsnicmp(relative, L"mods\\", 5) == 0)
        return false;
    std::wstring candidate = g_modsPrefix + relative;
    DWORD attributes = g_GetFileAttributesW(candidate.c_str());
    if (attributes == INVALID_FILE_ATTRIBUTES || (attributes & FILE_ATTRIBUTE_DIRECTORY))
        return false;
    {
        std::lock_guard lock(g_logLock);
        if (!g_logged.insert(relative).second)
        {
            target = std::move(candidate);
            return true;
        }
    }
    Log(L"mods\\%s", relative);
    target = std::move(candidate);
    return true;
}

bool Redirect(const char* path, std::wstring& target)
{
    if (!path)
        return false;
    wchar_t wide[1024];
    if (!MultiByteToWideChar(CP_ACP, 0, path, -1, wide, ARRAYSIZE(wide)))
        return false;
    return Redirect(wide, target);
}

// Only plain reads are redirected; anything that could change a file goes to the original.
bool IsReadOnlyOpen(DWORD access, DWORD disposition)
{
    const DWORD writes = GENERIC_WRITE | GENERIC_ALL | FILE_WRITE_DATA | FILE_APPEND_DATA | FILE_WRITE_ATTRIBUTES | FILE_WRITE_EA | DELETE;
    return (access & writes) == 0 && disposition == OPEN_EXISTING;
}

HANDLE WINAPI HookCreateFileW(LPCWSTR name, DWORD access, DWORD share, LPSECURITY_ATTRIBUTES security, DWORD disposition,
    DWORD flags, HANDLE templateFile)
{
    std::wstring target;
    if (IsReadOnlyOpen(access, disposition) && Redirect(name, target))
        return g_CreateFileW(target.c_str(), access, share, security, disposition, flags, templateFile);
    return g_CreateFileW(name, access, share, security, disposition, flags, templateFile);
}

HANDLE WINAPI HookCreateFileA(LPCSTR name, DWORD access, DWORD share, LPSECURITY_ATTRIBUTES security, DWORD disposition,
    DWORD flags, HANDLE templateFile)
{
    std::wstring target;
    if (IsReadOnlyOpen(access, disposition) && Redirect(name, target))
        return g_CreateFileW(target.c_str(), access, share, security, disposition, flags, templateFile);
    return g_CreateFileA(name, access, share, security, disposition, flags, templateFile);
}

HANDLE WINAPI HookCreateFile2(LPCWSTR name, DWORD access, DWORD share, DWORD disposition, LPCREATEFILE2_EXTENDED_PARAMETERS parameters)
{
    std::wstring target;
    if (IsReadOnlyOpen(access, disposition) && Redirect(name, target))
        return g_CreateFile2(target.c_str(), access, share, disposition, parameters);
    return g_CreateFile2(name, access, share, disposition, parameters);
}

DWORD WINAPI HookGetFileAttributesW(LPCWSTR name)
{
    std::wstring target;
    return g_GetFileAttributesW(Redirect(name, target) ? target.c_str() : name);
}

DWORD WINAPI HookGetFileAttributesA(LPCSTR name)
{
    std::wstring target;
    return Redirect(name, target) ? g_GetFileAttributesW(target.c_str()) : g_GetFileAttributesA(name);
}

BOOL WINAPI HookGetFileAttributesExW(LPCWSTR name, GET_FILEEX_INFO_LEVELS level, LPVOID info)
{
    std::wstring target;
    return g_GetFileAttributesExW(Redirect(name, target) ? target.c_str() : name, level, info);
}

BOOL WINAPI HookGetFileAttributesExA(LPCSTR name, GET_FILEEX_INFO_LEVELS level, LPVOID info)
{
    std::wstring target;
    return Redirect(name, target) ? g_GetFileAttributesExW(target.c_str(), level, info) : g_GetFileAttributesExA(name, level, info);
}

template <typename T>
bool Hook(const char* name, T* detour, T** original)
{
    MH_STATUS status = MH_CreateHookApi(L"kernelbase", name, reinterpret_cast<LPVOID>(detour), reinterpret_cast<LPVOID*>(original));
    if (status != MH_OK)
        status = MH_CreateHookApi(L"kernel32", name, reinterpret_cast<LPVOID>(detour), reinterpret_cast<LPVOID*>(original));
    if (status != MH_OK)
    {
        Log(L"Unable to hook %S (%S)", name, MH_StatusToString(status));
        return false;
    }
    return true;
}

void Start(HMODULE self)
{
    wchar_t exe[MAX_PATH * 2];
    DWORD length = GetModuleFileNameW(nullptr, exe, ARRAYSIZE(exe));
    if (length == 0 || length >= ARRAYSIZE(exe))
        return;
    std::wstring path(exe, length);
    g_root = path.substr(0, path.find_last_of(L"\\/"));
    g_modsPrefix = g_root + L"\\mods\\";
    g_log = _wfsopen((g_root + L"\\OpenSix.log").c_str(), L"w, ccs=UTF-8", _SH_DENYWR);
    Log(L"OpenSix.asi %d.%d.%d in %s", OPENSIX_VERSION_MAJOR, OPENSIX_VERSION_MINOR, OPENSIX_VERSION_PATCH, path.c_str());

    if (MH_Initialize() != MH_OK)
    {
        Log(L"Unable to start the hooking library; archives in the \"mods\" folder are not used");
        return;
    }
    bool ok = Hook("GetFileAttributesW", &HookGetFileAttributesW, &g_GetFileAttributesW)
        & Hook("GetFileAttributesA", &HookGetFileAttributesA, &g_GetFileAttributesA)
        & Hook("GetFileAttributesExW", &HookGetFileAttributesExW, &g_GetFileAttributesExW)
        & Hook("GetFileAttributesExA", &HookGetFileAttributesExA, &g_GetFileAttributesExA)
        & Hook("CreateFileW", &HookCreateFileW, &g_CreateFileW)
        & Hook("CreateFileA", &HookCreateFileA, &g_CreateFileA)
        & Hook("CreateFile2", &HookCreateFile2, &g_CreateFile2);
    // Redirect needs the original GetFileAttributesW; without it nothing may be enabled.
    if (!g_GetFileAttributesW || MH_EnableHook(MH_ALL_HOOKS) != MH_OK)
    {
        Log(L"Unable to enable the hooks; archives in the \"mods\" folder are not used");
        return;
    }
    DWORD attributes = g_GetFileAttributesW((g_root + L"\\mods").c_str());
    bool hasMods = attributes != INVALID_FILE_ATTRIBUTES && (attributes & FILE_ATTRIBUTE_DIRECTORY);
    Log(ok ? L"Ready; redirected archives are listed below%s" : L"Partly ready (some hooks failed)%s",
        hasMods ? L"" : L" (there is no \"mods\" folder yet)");
}
} // namespace

BOOL WINAPI DllMain(HMODULE module, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        DisableThreadLibraryCalls(module);
        Start(module);
    }
    return TRUE;
}
