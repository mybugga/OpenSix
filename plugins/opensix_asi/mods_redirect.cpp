// The "mods" folder redirect shared by OpenSix's game plugins: OpenSix.asi in GTA V, and xinput1_4.dll beside
// larp.exe, which runs GTA VI. Whenever the process opens or queries a path inside the game folder and
// <game>\mods\<the same relative path> exists, the mods copy is used instead. Instead of patching the game's own file
// code, which changes with every build, the Windows file functions are hooked; only plain reads are redirected.
#include "mods_redirect.h"

#include <windows.h>

#include <MinHook.h>

#include <atomic>
#include <cstdarg>
#include <cstdio>
#include <cwctype>
#include <mutex>
#include <set>
#include <string>
#include <unordered_map>

namespace
{
std::wstring g_root;        // game folder, no trailing backslash
bool g_archivesOnly;        // only paths containing ".rpf"
std::wstring g_modsPrefix;  // g_root + L"\\mods\\"
FILE* g_log;
std::mutex g_logLock;
std::atomic<void (*)(const wchar_t*)> g_logSink;
std::set<std::wstring> g_logged;

// noexcept: these logging paths acquire std::mutex, which throws std::system_error
// when the OS mutex op fails. A throw escaping out of our hook into game code aborts
// larp via the Rust wrapper, so logging must swallow every exception.
void LogV(const wchar_t* format, va_list args) noexcept
try {
    if (!g_log)
        return;
    SYSTEMTIME t;
    GetLocalTime(&t);
    {
        std::lock_guard lock(g_logLock);
        fwprintf(g_log, L"%02u/%02u/%04u %02u:%02u:%02u.%03u [%lu] ", t.wDay, t.wMonth, t.wYear, t.wHour, t.wMinute, t.wSecond,
            t.wMilliseconds, GetCurrentThreadId());
        va_list fileArgs;
        va_copy(fileArgs, args);
        vfwprintf(g_log, format, fileArgs);
        va_end(fileArgs);
        fputwc(L'\n', g_log);
        fflush(g_log);
    }
    if (auto sink = g_logSink.load())
    {
        wchar_t line[1024];
        if (_vsnwprintf_s(line, _TRUNCATE, format, args) != 0)
            sink(line);
    }
} catch (...) { /* swallow — logging must never affect the game */ }

void Log(const wchar_t* format, ...) noexcept
try {
    va_list args;
    va_start(args, format);
    LogV(format, args);
    va_end(args);
} catch (...) { /* swallow */ }

// Originals (trampolines) of the hooked functions.
decltype(&CreateFileW) g_CreateFileW;
decltype(&CreateFileA) g_CreateFileA;
decltype(&CreateFile2) g_CreateFile2;
decltype(&GetFileAttributesW) g_GetFileAttributesW;
decltype(&GetFileAttributesA) g_GetFileAttributesA;
decltype(&GetFileAttributesExW) g_GetFileAttributesExW;
decltype(&GetFileAttributesExA) g_GetFileAttributesExA;
decltype(&ReadFile) g_ReadFile;
decltype(&ReadFileEx) g_ReadFileEx;
decltype(&SetFilePointer) g_SetFilePointer;
decltype(&SetFilePointerEx) g_SetFilePointerEx;

// Per-read tracer state (opt-in via StartReadTrace).
bool g_trace;
std::wstring g_traceFragment;   // lowercase substring that the opened path must contain to be traced
FILE* g_traceLog;
std::mutex g_traceLock;
std::unordered_map<HANDLE, std::wstring> g_tracedHandles;  // handle -> opened path

void TraceLogV(const wchar_t* format, va_list args) noexcept
try {
    if (!g_traceLog)
        return;
    SYSTEMTIME t;
    GetLocalTime(&t);
    std::lock_guard lock(g_traceLock);
    fwprintf(g_traceLog, L"%02u:%02u:%02u.%03u [%lu] ", t.wHour, t.wMinute, t.wSecond, t.wMilliseconds, GetCurrentThreadId());
    vfwprintf(g_traceLog, format, args);
    fputwc(L'\n', g_traceLog);
    fflush(g_traceLog);
} catch (...) { /* swallow */ }

void TraceLog(const wchar_t* format, ...) noexcept
try {
    va_list args;
    va_start(args, format);
    TraceLogV(format, args);
    va_end(args);
} catch (...) { /* swallow */ }

// Lowercase ASCII substring match (archive paths are ASCII; path separators are compared literally).
bool ContainsCI(const wchar_t* path, const std::wstring& needle)
{
    if (!path || needle.empty())
        return false;
    for (const wchar_t* p = path; *p; p++)
    {
        size_t i = 0;
        for (; i < needle.size(); i++)
        {
            wchar_t a = p[i];
            if (!a) break;
            wchar_t b = needle[i];
            if (std::towlower(a) != std::towlower(b))
                break;
        }
        if (i == needle.size())
            return true;
    }
    return false;
}

// Remembers an opened handle when its path matches the trace filter.
// noexcept: a C++ throw escaping into game code aborts larp via the Rust wrapper.
void TraceCreate(HANDLE handle, const wchar_t* path) noexcept
try {
    if (!g_trace || handle == INVALID_HANDLE_VALUE || !ContainsCI(path, g_traceFragment))
        return;
    std::lock_guard lock(g_traceLock);
    g_tracedHandles[handle] = path ? path : L"";
    TraceLog(L"open  handle=%p path=%s", handle, path ? path : L"(null)");
} catch (...) { /* swallow — tracing must never affect the game */ }

// Returns the opened path for a handle we are tracing, or empty string if not tracked.
std::wstring TracedPath(HANDLE handle) noexcept
try {
    std::lock_guard lock(g_traceLock);
    auto it = g_tracedHandles.find(handle);
    return it == g_tracedHandles.end() ? std::wstring() : it->second;
} catch (...) { return std::wstring(); }

void TraceForget(HANDLE handle) noexcept
try {
    std::lock_guard lock(g_traceLock);
    g_tracedHandles.erase(handle);
} catch (...) { /* swallow */ }

// Returns a 0-terminated hex preview of up to 32 bytes read.
std::wstring Preview(const void* data, DWORD read) noexcept
try {
    static const wchar_t hex[] = L"0123456789ABCDEF";
    DWORD n = read < 32 ? read : 32;
    std::wstring s;
    s.reserve(n * 3);
    for (DWORD i = 0; i < n; i++)
    {
        uint8_t b = static_cast<const uint8_t*>(data)[i];
        if (i) s.push_back(L' ');
        s.push_back(hex[b >> 4]);
        s.push_back(hex[b & 0xF]);
    }
    return s;
} catch (...) { return std::wstring(); }

bool ContainsRpf(const wchar_t* path)
{
    for (const wchar_t* p = path; *p; p++)
        if (p[0] == L'.' && (p[1] | 0x20) == L'r' && (p[2] | 0x20) == L'p' && (p[3] | 0x20) == L'f')
            return true;
    return false;
}

// Only plain reads are redirected; anything that could change a file goes to the original.
bool IsReadOnlyOpen(DWORD access, DWORD disposition)
{
    const DWORD writes = GENERIC_WRITE | GENERIC_ALL | FILE_WRITE_DATA | FILE_APPEND_DATA | FILE_WRITE_ATTRIBUTES | FILE_WRITE_EA | DELETE;
    return (access & writes) == 0 && disposition == OPEN_EXISTING;
}

std::atomic<void (*)(HANDLE, const wchar_t*)> g_openedSink;
std::atomic<void (*)(const wchar_t*, WIN32_FILE_ATTRIBUTE_DATA*)> g_describedSink;

// The path inside the game folder a path names; false outside it and in its mods folder.
bool GamePath(const wchar_t* path, std::wstring& relative) noexcept
try {
    wchar_t full[1024];
    DWORD length = path ? GetFullPathNameW(path, ARRAYSIZE(full), full, nullptr) : 0;
    if (length == 0 || length >= ARRAYSIZE(full))
        return false;
    const wchar_t* normal = wcsncmp(full, L"\\\\?\\", 4) == 0 ? full + 4 : full;
    if (_wcsnicmp(normal, g_root.c_str(), g_root.size()) != 0 || normal[g_root.size()] != L'\\')
        return false;
    relative = normal + g_root.size() + 1;
    return _wcsnicmp(relative.c_str(), L"mods\\", 5) != 0;
} catch (...) { return false; }

void TellOpened(HANDLE handle, const wchar_t* path, DWORD access, DWORD disposition)
{
    auto sink = g_openedSink.load();
    if (!sink || handle == INVALID_HANDLE_VALUE || !IsReadOnlyOpen(access, disposition))
        return;
    DWORD error = GetLastError();
    std::wstring relative;
    if (GamePath(path, relative))
        sink(handle, relative.c_str());
    SetLastError(error);
}

void TellDescribed(BOOL ok, const wchar_t* path, GET_FILEEX_INFO_LEVELS level, LPVOID info)
{
    auto sink = g_describedSink.load();
    std::wstring relative;
    if (ok && sink && level == GetFileExInfoStandard && GamePath(path, relative))
        sink(relative.c_str(), static_cast<WIN32_FILE_ATTRIBUTE_DATA*>(info));
}

// The mods copy to use instead of path, if any.
// noexcept: any STL exception here would otherwise propagate up through larp's
// Rust-wrapped Windows call sites and abort the process.
bool Redirect(const wchar_t* path, std::wstring& target) noexcept
try {
    if (!path || (g_archivesOnly && !ContainsRpf(path)))
        return false;
    std::wstring relative;
    if (!GamePath(path, relative))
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
    Log(L"mods\\%s", relative.c_str());
    target = std::move(candidate);
    return true;
} catch (...) { return false; }

bool Redirect(const char* path, std::wstring& target) noexcept
try {
    if (!path)
        return false;
    wchar_t wide[1024];
    if (!MultiByteToWideChar(CP_ACP, 0, path, -1, wide, ARRAYSIZE(wide)))
        return false;
    return Redirect(wide, target);
} catch (...) { return false; }

HANDLE WINAPI HookCreateFileW(LPCWSTR name, DWORD access, DWORD share, LPSECURITY_ATTRIBUTES security, DWORD disposition,
    DWORD flags, HANDLE templateFile)
{
    std::wstring target;
    HANDLE h = IsReadOnlyOpen(access, disposition) && Redirect(name, target)
        ? g_CreateFileW(target.c_str(), access, share, security, disposition, flags, templateFile)
        : g_CreateFileW(name, access, share, security, disposition, flags, templateFile);
    TraceCreate(h, name);
    TellOpened(h, name, access, disposition);
    return h;
}

HANDLE WINAPI HookCreateFileA(LPCSTR name, DWORD access, DWORD share, LPSECURITY_ATTRIBUTES security, DWORD disposition,
    DWORD flags, HANDLE templateFile)
{
    std::wstring target;
    HANDLE h = IsReadOnlyOpen(access, disposition) && Redirect(name, target)
        ? g_CreateFileW(target.c_str(), access, share, security, disposition, flags, templateFile)
        : g_CreateFileA(name, access, share, security, disposition, flags, templateFile);
    if ((g_trace || g_openedSink.load()) && h != INVALID_HANDLE_VALUE)
    {
        wchar_t wide[1024];
        if (name && MultiByteToWideChar(CP_ACP, 0, name, -1, wide, ARRAYSIZE(wide)))
        {
            TraceCreate(h, wide);
            TellOpened(h, wide, access, disposition);
        }
    }
    return h;
}

HANDLE WINAPI HookCreateFile2(LPCWSTR name, DWORD access, DWORD share, DWORD disposition, LPCREATEFILE2_EXTENDED_PARAMETERS parameters)
{
    std::wstring target;
    HANDLE h = IsReadOnlyOpen(access, disposition) && Redirect(name, target)
        ? g_CreateFile2(target.c_str(), access, share, disposition, parameters)
        : g_CreateFile2(name, access, share, disposition, parameters);
    TraceCreate(h, name);
    TellOpened(h, name, access, disposition);
    return h;
}

// Reads the handle's position via SetFilePointerEx(0, SEEK_CUR). Used to log where each ReadFile starts.
long long CurrentPosition(HANDLE handle)
{
    LARGE_INTEGER zero = {}, now = {};
    if (!g_SetFilePointerEx || !g_SetFilePointerEx(handle, zero, &now, FILE_CURRENT))
        return -1;
    return now.QuadPart;
}

BOOL WINAPI HookReadFile(HANDLE handle, LPVOID buffer, DWORD bytes, LPDWORD read, LPOVERLAPPED overlapped)
{
    std::wstring path = g_trace ? TracedPath(handle) : std::wstring();
    long long before = -1;
    if (!path.empty())
    {
        if (overlapped)
            before = (static_cast<long long>(overlapped->OffsetHigh) << 32) | overlapped->Offset;
        else
            before = CurrentPosition(handle);
    }
    BOOL ok = g_ReadFile(handle, buffer, bytes, read, overlapped);
    if (!path.empty())
    {
        DWORD n = ok && read ? *read : 0;
        auto preview = Preview(buffer, n);
        TraceLog(L"read  handle=%p off=0x%llx len=0x%x got=0x%x ok=%d bytes=[%s]%s",
            handle, before, bytes, n, ok ? 1 : 0, preview.c_str(), overlapped ? L" (async)" : L"");
    }
    return ok;
}

BOOL WINAPI HookReadFileEx(HANDLE handle, LPVOID buffer, DWORD bytes, LPOVERLAPPED overlapped,
    LPOVERLAPPED_COMPLETION_ROUTINE routine)
{
    std::wstring path = g_trace ? TracedPath(handle) : std::wstring();
    long long before = -1;
    if (!path.empty() && overlapped)
        before = (static_cast<long long>(overlapped->OffsetHigh) << 32) | overlapped->Offset;
    BOOL ok = g_ReadFileEx(handle, buffer, bytes, overlapped, routine);
    if (!path.empty())
        TraceLog(L"readEx handle=%p off=0x%llx len=0x%x ok=%d", handle, before, bytes, ok ? 1 : 0);
    return ok;
}

DWORD WINAPI HookSetFilePointer(HANDLE handle, LONG moveLow, PLONG moveHigh, DWORD method)
{
    DWORD r = g_SetFilePointer(handle, moveLow, moveHigh, method);
    if (g_trace)
    {
        std::wstring path = TracedPath(handle);
        if (!path.empty())
        {
            long long now = static_cast<long long>(r) | (moveHigh ? (static_cast<long long>(*moveHigh) << 32) : 0);
            TraceLog(L"seek  handle=%p method=%u off=0x%llx", handle, method, now);
        }
    }
    return r;
}

BOOL WINAPI HookSetFilePointerEx(HANDLE handle, LARGE_INTEGER move, PLARGE_INTEGER out, DWORD method)
{
    BOOL ok = g_SetFilePointerEx(handle, move, out, method);
    if (g_trace)
    {
        std::wstring path = TracedPath(handle);
        if (!path.empty())
            TraceLog(L"seekEx handle=%p method=%u move=0x%llx now=0x%llx ok=%d",
                handle, method, move.QuadPart, out ? out->QuadPart : -1LL, ok ? 1 : 0);
    }
    return ok;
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
    BOOL ok = g_GetFileAttributesExW(Redirect(name, target) ? target.c_str() : name, level, info);
    TellDescribed(ok, name, level, info);
    return ok;
}

BOOL WINAPI HookGetFileAttributesExA(LPCSTR name, GET_FILEEX_INFO_LEVELS level, LPVOID info)
{
    std::wstring target;
    BOOL ok = Redirect(name, target) ? g_GetFileAttributesExW(target.c_str(), level, info) : g_GetFileAttributesExA(name, level, info);
    wchar_t wide[1024];
    if (ok && g_describedSink.load() && MultiByteToWideChar(CP_ACP, 0, name, -1, wide, ARRAYSIZE(wide)))
        TellDescribed(ok, wide, level, info);
    return ok;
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

} // namespace

bool StartModsRedirect(const std::wstring& root, const std::wstring& logPath, const wchar_t* title, bool archivesOnly)
{
    g_root = root;
    while (!g_root.empty() && (g_root.back() == L'\\' || g_root.back() == L'/'))
        g_root.pop_back();
    g_modsPrefix = g_root + L"\\mods\\";
    g_archivesOnly = archivesOnly;
    OpenModsLog(logPath);
    Log(L"%s %d.%d.%d for %s", title, OPENSIX_VERSION_MAJOR, OPENSIX_VERSION_MINOR, OPENSIX_VERSION_PATCH, g_root.c_str());

    if (MH_Initialize() != MH_OK)
    {
        Log(L"Unable to start the hooking library; files in the \"mods\" folder are not used");
        return false;
    }
    bool ok = Hook("GetFileAttributesW", &HookGetFileAttributesW, &g_GetFileAttributesW)
        & Hook("GetFileAttributesA", &HookGetFileAttributesA, &g_GetFileAttributesA)
        & Hook("GetFileAttributesExW", &HookGetFileAttributesExW, &g_GetFileAttributesExW)
        & Hook("GetFileAttributesExA", &HookGetFileAttributesExA, &g_GetFileAttributesExA)
        & Hook("CreateFileW", &HookCreateFileW, &g_CreateFileW)
        & Hook("CreateFileA", &HookCreateFileA, &g_CreateFileA)
        & Hook("CreateFile2", &HookCreateFile2, &g_CreateFile2)
        & Hook("ReadFile", &HookReadFile, &g_ReadFile)
        & Hook("SetFilePointerEx", &HookSetFilePointerEx, &g_SetFilePointerEx);
    // Redirect needs the original GetFileAttributesW; without it nothing may be enabled.
    if (!g_GetFileAttributesW || MH_EnableHook(MH_ALL_HOOKS) != MH_OK)
    {
        Log(L"Unable to enable the hooks; files in the \"mods\" folder are not used");
        return false;
    }
    DWORD attributes = g_GetFileAttributesW((g_root + L"\\mods").c_str());
    bool hasMods = attributes != INVALID_FILE_ATTRIBUTES && (attributes & FILE_ATTRIBUTE_DIRECTORY);
    Log(ok ? L"Ready; redirected files are listed below%s" : L"Partly ready (some hooks failed)%s",
        hasMods ? L"" : L" (there is no \"mods\" folder yet)");
    return true;
}

void OpenModsLog(const std::wstring& logPath)
{
    if (!g_log)
        g_log = _wfsopen(logPath.c_str(), L"w, ccs=UTF-8", _SH_DENYWR);
}

void ModsLogLine(const wchar_t* format, ...)
{
    va_list args;
    va_start(args, format);
    LogV(format, args);
    va_end(args);
}

void SetModsLogSink(void (*sink)(const wchar_t* line))
{
    g_logSink = sink;
}

void SetModsFileSinks(void (*opened)(HANDLE handle, const wchar_t* relative),
    void (*described)(const wchar_t* relative, WIN32_FILE_ATTRIBUTE_DATA* data))
{
    g_openedSink = opened;
    g_describedSink = described;
}

bool StartReadTrace(const std::wstring& nameFragment, const std::wstring& tracePath)
{
    if (!g_ReadFile || !g_CreateFileW)
        return false;
    g_traceFragment = nameFragment;
    g_traceLog = _wfsopen(tracePath.c_str(), L"w, ccs=UTF-8", _SH_DENYWR);
    if (!g_traceLog)
        return false;
    g_trace = true;
    TraceLog(L"tracing reads whose path contains \"%s\"", nameFragment.c_str());
    return true;
}
