// xinput1_4.dll for larp, which runs GTA VI (Xbox Series) on PC: put beside bin\larp.exe, it stands in for the
// system's xinput1_4.dll (loader/proxy.cpp) and makes the game use the files in its "mods" folder. larp itself is not
// changed: it opens the game's files through the Windows file functions, which are hooked (mods_redirect.cpp), so any
// file of the game folder with a copy at <game>\mods\<the same relative path> is read from there, loose files too.
//
// The game folder is larp's: the game_dir line of the options.ini one folder above larp.exe, or the folder the
// OPENSIX_GAME_DIR environment variable names. Without a "mods" folder in it nothing is hooked. The log goes to
// larp's logs folder as opensix-mods.log.
//
// It is also the ASI loader for GTA VI: the *.asi plugins in <game>\asi load once larp has mapped the game image
// (larp_asi.cpp), with or without a "mods" folder. Their log is opensix-asi.log beside the mods log.
#include <windows.h>

#include "../loader/loader.h"
#include "../opensix_asi/mods_redirect.h"
#include "larp_addons.h"
#include "larp_asi.h"
#include "larp_redirects.h"
#include "larp_vehicles.h"
#include "larp_watch.h"

#include <cwctype>
#include <string>
#include <vector>

namespace
{
std::wstring Parent(const std::wstring& path)
{
    size_t slash = path.find_last_of(L"\\/");
    return slash == std::wstring::npos ? std::wstring() : path.substr(0, slash);
}

std::wstring Trim(const std::wstring& text)
{
    size_t start = 0, end = text.size();
    while (start < end && (std::iswspace(text[start]) || text[start] == 0xFEFF))
        start++;
    while (end > start && std::iswspace(text[end - 1]))
        end--;
    return text.substr(start, end - start);
}

// The value of "game_dir = ..." in larp's options.ini (UTF-8, ';' starts a comment line).
std::wstring GameDirFromOptions(const std::wstring& file)
{
    HANDLE handle = CreateFileW(file.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, 0, nullptr);
    if (handle == INVALID_HANDLE_VALUE)
        return {};
    std::vector<char> bytes(64 * 1024);
    DWORD read = 0;
    ReadFile(handle, bytes.data(), static_cast<DWORD>(bytes.size()), &read, nullptr);
    CloseHandle(handle);
    int length = MultiByteToWideChar(CP_UTF8, 0, bytes.data(), static_cast<int>(read), nullptr, 0);
    std::wstring text(length, L'\0');
    MultiByteToWideChar(CP_UTF8, 0, bytes.data(), static_cast<int>(read), text.data(), length);
    for (size_t at = 0; at < text.size();)
    {
        size_t end = text.find(L'\n', at);
        std::wstring line = Trim(text.substr(at, end == std::wstring::npos ? std::wstring::npos : end - at));
        at = end == std::wstring::npos ? text.size() : end + 1;
        if (line.empty() || line[0] == L';')
            continue;
        size_t equals = line.find(L'=');
        if (equals != std::wstring::npos && _wcsicmp(Trim(line.substr(0, equals)).c_str(), L"game_dir") == 0)
            return Trim(line.substr(equals + 1));
    }
    return {};
}

std::wstring FirstLine(const std::wstring& file)
{
    HANDLE handle = CreateFileW(file.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, 0, nullptr);
    if (handle == INVALID_HANDLE_VALUE)
        return {};
    char bytes[4096];
    DWORD read = 0;
    ReadFile(handle, bytes, sizeof(bytes), &read, nullptr);
    CloseHandle(handle);
    int length = MultiByteToWideChar(CP_UTF8, 0, bytes, static_cast<int>(read), nullptr, 0);
    std::wstring text(length, L'\0');
    MultiByteToWideChar(CP_UTF8, 0, bytes, static_cast<int>(read), text.data(), length);
    if (!text.empty() && text[0] == 0xFEFF)
        text.erase(0, 1);
    return Trim(text.substr(0, text.find_first_of(L"\r\n")));
}

bool IsFolder(const std::wstring& path)
{
    DWORD attributes = GetFileAttributesW(path.c_str());
    return attributes != INVALID_FILE_ATTRIBUTES && (attributes & FILE_ATTRIBUTE_DIRECTORY);
}
} // namespace

void ModsAttach()
{
    wchar_t exe[MAX_PATH * 2];
    DWORD length = GetModuleFileNameW(nullptr, exe, ARRAYSIZE(exe));
    if (length == 0 || length >= ARRAYSIZE(exe))
        return;
    std::wstring bin = Parent(std::wstring(exe, length));
    std::wstring home = Parent(bin);

    auto variable = [](const wchar_t* name)
    {
        wchar_t value[MAX_PATH * 2];
        DWORD length = GetEnvironmentVariableW(name, value, ARRAYSIZE(value));
        return length > 0 && length < ARRAYSIZE(value) ? std::wstring(value, length) : std::wstring();
    };
    std::wstring game = variable(L"OPENSIX_GAME_DIR");
    if (game.empty())
        game = GameDirFromOptions(home + L"\\options.ini");
    if (game.empty())
        game = FirstLine(home + L"\\game-dir.txt");   // larp 1.3 keeps the game folder there (configure.cmd)
    // VODKA (a larp fork: vodka.exe, game-dir.txt and logs\ in one folder) also names it in LARP_GAME_DIR.
    if (game.empty())
        game = variable(L"LARP_GAME_DIR");
    if (game.empty())
        game = FirstLine(bin + L"\\game-dir.txt");
    if (game.empty())
        return;
    std::wstring logs = IsFolder(home + L"\\logs") ? home + L"\\logs" : IsFolder(bin + L"\\logs") ? bin + L"\\logs" : bin;
    if (IsFolder(game + L"\\asi"))
        StartAsiLoader(game + L"\\asi", logs + L"\\opensix-asi.log");
    if (!IsFolder(game + L"\\mods"))
        return;
    StartModsRedirect(game, logs + L"\\opensix-mods.log", L"OpenSix mods for larp", false);
    // Entries read from data appended to an archive, of any size (see larp_redirects.cpp).
    StartArchiveRedirects(game + L"\\mods\\opensix-redirects.txt");
    // New entries (addon models' own kits and parts), added to the mounted tables and registered (see larp_addons.cpp).
    StartArchiveAdditions(game + L"\\mods\\opensix-redirects.txt");
    // Addon vehicles: model infos for new vehicle names, from their donors' (mods\opensix-vehicles.txt).
    StartAddonVehicles(game + L"\\mods\\opensix-vehicles.txt");
    // Research aid, off unless mods\opensix-watch.txt names a model: who writes that model's slot of the model directory.
    StartModelWatch(game + L"\\mods\\opensix-watch.txt");
    // Optional per-read tracer: OPENSIX_TRACE_READS=packs.rpf logs every ReadFile/SetFilePointer on files
    // whose path contains that substring to <logs>\opensix-reads.log.
    wchar_t trace[256];
    DWORD traceLength = GetEnvironmentVariableW(L"OPENSIX_TRACE_READS", trace, ARRAYSIZE(trace));
    if (traceLength > 0 && traceLength < ARRAYSIZE(trace))
        StartReadTrace(std::wstring(trace, traceLength), logs + L"\\opensix-reads.log");
}
