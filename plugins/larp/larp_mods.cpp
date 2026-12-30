// xinput1_4.dll for larp, which runs GTA VI (Xbox Series) on PC: put beside bin\larp.exe, it stands in for the
// system's xinput1_4.dll (loader/proxy.cpp) and makes the game use the files in its "mods" folder. larp itself is not
// changed: it opens the game's files through the Windows file functions, which are hooked (mods_redirect.cpp), so any
// file of the game folder with a copy at <game>\mods\<the same relative path> is read from there, loose files too.
//
// The game folder is larp's: the game_dir line of the options.ini one folder above larp.exe, or the folder the
// OPENSIX_GAME_DIR environment variable names. Without a "mods" folder in it nothing is hooked. The log goes to
// larp's logs folder as opensix-mods.log, always; what the user must fix also shows in one message box and in
// opensix-status.txt there, which OpenSix reads (larp_status.cpp).
//
// It is also the ASI loader for GTA VI: the *.asi plugins in <game>\asi load once larp has mapped the game image
// (larp_asi.cpp), with or without a "mods" folder, and runs the ones written for ScriptHookVI (larp_shv.cpp, with
// ScriptHookVI.dll beside this DLL). Their log is opensix-asi.log beside the mods log.
#include <windows.h>

#include "../loader/loader.h"
#include "../opensix_asi/mods_redirect.h"
#include "larp_addons.h"
#include "larp_asi.h"
#include "larp_console.h"
#include "larp_overlay_files.h"
#include "larp_redirects.h"
#include "larp_status.h"
#include "larp_vehicles.h"
#include "larp_watch.h"

#include <algorithm>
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

bool IsFile(const std::wstring& path)
{
    DWORD attributes = GetFileAttributesW(path.c_str());
    return attributes != INVALID_FILE_ATTRIBUTES && !(attributes & FILE_ATTRIBUTE_DIRECTORY);
}

// The manifest files OpenSix writes, one per owner (mods\opensix\redirects\*.txt), in the order they load: by name, so
// a later line wins (the user's own edits load last). A mods folder an older OpenSix wrote has one opensix-redirects.txt
// instead, used only while the folder has no manifest files.
std::vector<std::wstring> ManifestFiles(const std::wstring& mods)
{
    std::vector<std::wstring> files;
    std::wstring folder = mods + L"\\opensix\\redirects\\";
    WIN32_FIND_DATAW found;
    HANDLE find = FindFirstFileExW((folder + L"*.txt").c_str(), FindExInfoBasic, &found, FindExSearchNameMatch, nullptr, 0);
    if (find != INVALID_HANDLE_VALUE)
    {
        do
        {
            std::wstring name = found.cFileName;
            if ((found.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) || name.empty() || name[0] == L'.' || name.size() < 5 ||
                _wcsicmp(name.c_str() + name.size() - 4, L".txt") != 0)
                continue;
            files.push_back(name);
        } while (FindNextFileW(find, &found));
        FindClose(find);
    }
    std::sort(files.begin(), files.end(), [](const std::wstring& a, const std::wstring& b) { return _wcsicmp(a.c_str(), b.c_str()) < 0; });
    for (auto& name : files)
        name = folder + name;
    std::wstring legacy = mods + L"\\opensix-redirects.txt";
    if (files.empty() && IsFile(legacy))
        files.push_back(legacy);
    else if (IsFile(legacy))
        ModsLogLine(L"Manifests: %s is from an older OpenSix and is ignored (OpenSix splits it the next time it opens the folder)", legacy.c_str());
    for (const auto& file : files)
        ModsLogLine(L"Manifest: %s", file.c_str());
    return files;
}

// The current place of one of OpenSix's files, or its place in a folder an older OpenSix wrote.
std::wstring PickExisting(const std::wstring& current, const std::wstring& legacy)
{
    return !IsFile(current) && IsFile(legacy) ? legacy : current;
}

// What the log starts with. OpenSix looks for this text in the DLL to know its version (ModsFolder.LoaderVersionOf).
constexpr wchar_t kLoader[] = L"OpenSix mod loader " OPENSIX_LOADER_VERSION;

// Where this plugin runs from (beside the runner's exe) and its version, written into the mods folder at every start,
// so OpenSix finds an install it didn't make itself (mods\opensix\state\loader.txt, read by ModsFolder).
void RecordLoader(const std::wstring& mods, const std::wstring& runnerFolder)
{
    std::wstring state = mods + L"\\opensix\\state";
    CreateDirectoryW((mods + L"\\opensix").c_str(), nullptr);
    CreateDirectoryW(state.c_str(), nullptr);
    wchar_t text[MAX_PATH * 2 + 64];
    int length = swprintf_s(text, L"folder=%s\r\nversion=%s\r\n", runnerFolder.c_str(), OPENSIX_LOADER_VERSION);
    if (length <= 0)
        return;
    int bytes = WideCharToMultiByte(CP_UTF8, 0, text, length, nullptr, 0, nullptr, nullptr);
    std::string utf8(static_cast<size_t>(bytes), '\0');
    WideCharToMultiByte(CP_UTF8, 0, text, length, utf8.data(), bytes, nullptr, nullptr);
    HANDLE file = CreateFileW((state + L"\\loader.txt").c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE)
        return;
    DWORD written = 0;
    WriteFile(file, utf8.data(), static_cast<DWORD>(utf8.size()), &written, nullptr);
    CloseHandle(file);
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

    // The log goes to larp's logs folder (VODKA keeps it beside vodka.exe), made when neither exists, so even a
    // missing game folder leaves a trace.
    std::wstring logs = IsFolder(home + L"\\logs") ? home + L"\\logs" : IsFolder(bin + L"\\logs") ? bin + L"\\logs" : home + L"\\logs";
    if (!IsFolder(logs) && !CreateDirectoryW(logs.c_str(), nullptr))
        logs = bin;
    OpenModsLog(logs + L"\\opensix-mods.log");
    StatusInit(logs);
    ModsLogLine(L"%s for larp (OpenSix %d.%d.%d), larp in %s", kLoader, OPENSIX_VERSION_MAJOR, OPENSIX_VERSION_MINOR,
        OPENSIX_VERSION_PATCH, bin.c_str());

    auto variable = [](const wchar_t* name)
    {
        wchar_t value[MAX_PATH * 2];
        DWORD length = GetEnvironmentVariableW(name, value, ARRAYSIZE(value));
        return length > 0 && length < ARRAYSIZE(value) ? std::wstring(value, length) : std::wstring();
    };
    // The places that can name the game folder, first one set wins. larp 1.3 keeps it in game-dir.txt
    // (configure.cmd); VODKA (a larp fork: vodka.exe, game-dir.txt and logs\ in one folder) also in LARP_GAME_DIR.
    struct Source
    {
        std::wstring where;
        std::wstring value;
    };
    const Source sources[] = {
        {L"the OPENSIX_GAME_DIR variable", variable(L"OPENSIX_GAME_DIR")},
        {L"game_dir in " + home + L"\\options.ini", GameDirFromOptions(home + L"\\options.ini")},
        {home + L"\\game-dir.txt", FirstLine(home + L"\\game-dir.txt")},
        {L"the LARP_GAME_DIR variable", variable(L"LARP_GAME_DIR")},
        {bin + L"\\game-dir.txt", FirstLine(bin + L"\\game-dir.txt")},
    };
    std::wstring game;
    for (const Source& source : sources)
    {
        ModsLogLine(L"Game folder from %s: %s", source.where.c_str(), source.value.empty() ? L"(not set)" : source.value.c_str());
        if (game.empty() && !source.value.empty())
            game = source.value;
    }
    if (game.empty())
    {
        StatusProblem(L"No GTA VI game folder is set for larp, so no mods load. Set game_dir in %s\\options.ini to "
            L"the game folder (or run larp's configure once).", home.c_str());
        StartStatusReport();
        return;
    }
    StatusSet(L"game_dir", game);
    if (!IsFolder(game))
    {
        StatusProblem(L"The GTA VI game folder larp is set to, %s, does not exist, so no mods load.", game.c_str());
        StartStatusReport();
        return;
    }
    if (IsFolder(game + L"\\asi"))
        StartAsiLoader(game + L"\\asi", logs + L"\\opensix-asi.log", bin + L"\\ScriptHookVI.dll");
    StartConsole(game, logs);
    if (!IsFolder(game + L"\\mods"))
    {
        ModsLogLine(L"There is no mods folder at %s\\mods, so nothing is redirected", game.c_str());
        StatusSet(L"mods", L"none");
        StartStatusReport();
        return;
    }
    StatusSet(L"mods", game + L"\\mods");
    RecordLoader(game + L"\\mods", bin);
    if (!StartModsRedirect(game, logs + L"\\opensix-mods.log", L"OpenSix mods for larp", false))
        StatusProblem(L"The plugin could not hook the game's file reads, so the files in \"mods\" are not used.");
    // Prepare the additions before installing the mount hooks. Additions-only manifests also need these hooks.
    std::wstring mods = game + L"\\mods", own = mods + L"\\opensix";
    auto manifests = StartOverlayFiles(game, ManifestFiles(mods));
    bool hasAdditions = StartArchiveAdditions(manifests);
    StartArchiveRedirects(manifests, hasAdditions);
    // Addon vehicles: model infos for new vehicle names, from their donors' (mods\opensix\vehicles.txt).
    StartAddonVehicles(PickExisting(own + L"\\vehicles.txt", mods + L"\\opensix-vehicles.txt"),
        PickExisting(own + L"\\dev\\vehicles-ownlook.txt", mods + L"\\opensix-vehicles-ownlook.txt"));
    // Research aid, off unless mods\opensix\dev\watch.txt names a model: who writes that model's slot of the model directory.
    StartModelWatch(PickExisting(own + L"\\dev\\watch.txt", mods + L"\\opensix-watch.txt"));
    // Optional per-read tracer: OPENSIX_TRACE_READS=packs.rpf logs every ReadFile/SetFilePointer on files
    // whose path contains that substring to <logs>\opensix-reads.log.
    wchar_t trace[256];
    DWORD traceLength = GetEnvironmentVariableW(L"OPENSIX_TRACE_READS", trace, ARRAYSIZE(trace));
    if (traceLength > 0 && traceLength < ARRAYSIZE(trace))
        StartReadTrace(std::wstring(trace, traceLength), logs + L"\\opensix-reads.log");
    StartStatusReport();
}
