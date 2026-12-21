// The GTA VI plugin's report to the user (larp_status.h). The message box shows on its own thread once the start-up
// checks are done, so it never holds up the loader lock or the game.
#include "larp_status.h"

#include <windows.h>

#include "../opensix_asi/mods_redirect.h"

#include <cstdarg>
#include <cstdio>
#include <string>
#include <utility>
#include <vector>

namespace
{
CRITICAL_SECTION g_lock;
bool g_ready;
std::wstring g_logs;
std::vector<std::pair<std::wstring, std::wstring>> g_values;
std::vector<std::wstring> g_problems;
volatile LONG g_pending;
HANDLE g_checksDone;

std::string Utf8(const std::wstring& text)
{
    int length = WideCharToMultiByte(CP_UTF8, 0, text.c_str(), static_cast<int>(text.size()), nullptr, 0, nullptr, nullptr);
    std::string bytes(length, '\0');
    WideCharToMultiByte(CP_UTF8, 0, text.c_str(), static_cast<int>(text.size()), bytes.data(), length, nullptr, nullptr);
    return bytes;
}

// Called with g_lock held.
void WriteStatusFile()
{
    if (g_logs.empty())
        return;
    std::wstring text = L"plugin=" + std::to_wstring(OPENSIX_VERSION_MAJOR) + L"." + std::to_wstring(OPENSIX_VERSION_MINOR) + L"." +
        std::to_wstring(OPENSIX_VERSION_PATCH) + L"\r\n";
    for (const auto& [key, value] : g_values)
        text += key + L"=" + value + L"\r\n";
    for (const auto& problem : g_problems)
        text += L"problem=" + problem + L"\r\n";
    std::string bytes = Utf8(text);
    HANDLE file = CreateFileW((g_logs + L"\\opensix-status.txt").c_str(), GENERIC_WRITE, FILE_SHARE_READ, nullptr, CREATE_ALWAYS, 0, nullptr);
    if (file == INVALID_HANDLE_VALUE)
        return;
    DWORD written = 0;
    WriteFile(file, bytes.data(), static_cast<DWORD>(bytes.size()), &written, nullptr);
    CloseHandle(file);
}

bool MessagesOff()
{
    wchar_t value[8];
    DWORD length = GetEnvironmentVariableW(L"OPENSIX_NO_MESSAGES", value, ARRAYSIZE(value));
    return length > 0 && length < ARRAYSIZE(value) && value[0] != L'0';
}

DWORD WINAPI ReportWorker(LPVOID)
{
    if (g_pending > 0)
        WaitForSingleObject(g_checksDone, 2 * 60 * 1000);
    std::wstring text;
    EnterCriticalSection(&g_lock);
    for (const auto& problem : g_problems)
        text += L"\x2022 " + problem + L"\n\n";
    std::wstring logs = g_logs;
    LeaveCriticalSection(&g_lock);
    if (text.empty() || MessagesOff())
        return 0;
    text = L"OpenSix could not set up your GTA VI mods as expected:\n\n" + text + L"Details are in " + logs + L"\\opensix-mods.log";
    MessageBoxW(nullptr, text.c_str(), L"OpenSix mods for GTA VI", MB_OK | MB_ICONWARNING | MB_TOPMOST | MB_SETFOREGROUND);
    return 0;
}
} // namespace

void StatusInit(const std::wstring& logs)
{
    InitializeCriticalSection(&g_lock);
    g_checksDone = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    g_logs = logs;
    g_ready = true;
    EnterCriticalSection(&g_lock);
    WriteStatusFile();
    LeaveCriticalSection(&g_lock);
}

void StatusSet(const wchar_t* key, const std::wstring& value)
{
    if (!g_ready)
        return;
    EnterCriticalSection(&g_lock);
    bool found = false;
    for (auto& entry : g_values)
        if (entry.first == key)
        {
            entry.second = value;
            found = true;
        }
    if (!found)
        g_values.emplace_back(key, value);
    WriteStatusFile();
    LeaveCriticalSection(&g_lock);
}

void StatusProblem(const wchar_t* format, ...)
{
    wchar_t text[1024];
    va_list args;
    va_start(args, format);
    _vsnwprintf_s(text, _TRUNCATE, format, args);
    va_end(args);
    ModsLogLine(L"PROBLEM: %s", text);
    if (!g_ready)
        return;
    EnterCriticalSection(&g_lock);
    g_problems.emplace_back(text);
    WriteStatusFile();
    LeaveCriticalSection(&g_lock);
}

std::vector<std::wstring> StatusLines()
{
    std::vector<std::wstring> lines;
    if (!g_ready)
        return lines;
    EnterCriticalSection(&g_lock);
    for (const auto& [key, value] : g_values)
        lines.push_back(key + L": " + value);
    for (const auto& problem : g_problems)
        lines.push_back(L"problem: " + problem);
    LeaveCriticalSection(&g_lock);
    return lines;
}

void StatusExpect()
{
    InterlockedIncrement(&g_pending);
}

void StatusDone()
{
    if (InterlockedDecrement(&g_pending) == 0 && g_checksDone)
        SetEvent(g_checksDone);
}

void StartStatusReport()
{
    if (!g_ready)
        return;
    HANDLE thread = CreateThread(nullptr, 0, ReportWorker, nullptr, 0, nullptr);
    if (thread)
        CloseHandle(thread);
}
