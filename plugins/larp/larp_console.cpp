#include "larp_console.h"

#include <algorithm>
#include <atomic>
#include <cstdarg>
#include <cstdio>
#include <cstring>
#include <deque>
#include <map>

#include "../opensix_asi/mods_redirect.h"
#include "larp_asi.h"
#include "larp_commands.h"
#include "larp_console_text.h"
#include "larp_crash.h"
#include "larp_game_commands.h"
#include "larp_input.h"
#include "larp_names.h"
#include "larp_natives.h"
#include "larp_objects.h"
#include "larp_overlay.h"
#include "larp_script.h"
#include "larp_status.h"

namespace
{
constexpr size_t kMaxLines = 1000;
constexpr size_t kMaxLog = 500;
constexpr size_t kMaxHistory = 100;
constexpr int kMaxAliasDepth = 8;
constexpr ULONGLONG kLockoutAfterClose = 350;  // the key that closes it is still down for a moment, and Esc would pause
constexpr uint64_t kDisableControl = 0xF863094301664992ull;  // (group, action hash, disable) for this frame
constexpr uint64_t kGetPlayerPed = 0x2DFE46C8D8A0DAA1ull;
// Every control action of the game (858 hashes in game_scarlett_master 930.048.020), checked before use.
constexpr size_t kActionListRva = 0x6191240;
constexpr int kActionCount = 858;

struct Line
{
    Tone tone;
    std::wstring text;
};

CRITICAL_SECTION g_lock;
std::deque<Line> g_lines;
std::deque<std::wstring> g_log;
size_t g_scroll;
std::wstring g_input;
size_t g_caret;
std::vector<std::wstring> g_history;
size_t g_historyAt;
std::map<UINT, std::wstring> g_binds;
std::map<std::wstring, std::wstring> g_aliases;
std::wstring g_gameProblem;
Hints g_hints;
HANDLE g_hintsWanted;       // an event
std::wstring g_summary;

std::wstring g_game, g_logs, g_folder;
UINT g_key;
std::atomic<bool> g_open;
std::atomic<ULONGLONG> g_closedAt;
std::atomic<bool> g_gameHooked;
const uint32_t* g_actions;

class Lock
{
public:
    Lock() { EnterCriticalSection(&g_lock); }
    ~Lock() { LeaveCriticalSection(&g_lock); }
    Lock(const Lock&) = delete;
    Lock& operator=(const Lock&) = delete;
};

std::string ReadFileText(const std::wstring& path)
{
    std::string text;
    HANDLE file = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, 0, nullptr);
    if (file == INVALID_HANDLE_VALUE)
        return text;
    LARGE_INTEGER size = {};
    if (GetFileSizeEx(file, &size) && size.QuadPart < (16 << 20))
    {
        text.resize(static_cast<size_t>(size.QuadPart));
        DWORD read = 0;
        ReadFile(file, text.data(), static_cast<DWORD>(text.size()), &read, nullptr);
        text.resize(read);
    }
    CloseHandle(file);
    return text;
}

void WriteFileText(const std::wstring& path, const std::wstring& text)
{
    CreateDirectoryW(g_folder.c_str(), nullptr);
    std::string bytes = ToUtf8(text);
    HANDLE file = CreateFileW(path.c_str(), GENERIC_WRITE, FILE_SHARE_READ, nullptr, CREATE_ALWAYS, 0, nullptr);
    if (file == INVALID_HANDLE_VALUE)
        return;
    DWORD written = 0;
    WriteFile(file, bytes.data(), static_cast<DWORD>(bytes.size()), &written, nullptr);
    CloseHandle(file);
}

std::vector<std::wstring> FileLines(const std::wstring& path)
{
    std::wstring text = FromUtf8(ReadFileText(path));
    if (!text.empty() && text[0] == 0xFEFF)
        text.erase(0, 1);
    return SplitLines(text);
}

void AddLine(Tone tone, std::wstring text)
{
    Lock lock;
    g_lines.push_back({tone, std::move(text)});
    if (g_lines.size() > kMaxLines)
        g_lines.pop_front();
    else if (g_scroll > 0)
        g_scroll++;
}

// Every line of the loader's log shows in the console as it comes (problems in red), and is kept for `log`.
void LogSink(const wchar_t* line)
{
    {
        Lock lock;
        g_log.push_back(line);
        if (g_log.size() > kMaxLog)
            g_log.pop_front();
    }
    AddLine(wcsncmp(line, L"PROBLEM", 7) == 0 ? Tone::Error : Tone::Log, std::wstring(L"[mods] ") + line);
}

// How the key reads on screen.
std::wstring KeyLabel()
{
    return g_key == VK_OEM_3 ? L"`" : KeyName(g_key);
}

void SaveBinds()
{
    std::wstring text;
    for (const auto& [vk, line] : ConsoleBinds())
        text += L"bind " + KeyName(vk) + L" " + QuoteWord(line) + L"\r\n";
    WriteFileText(g_folder + L"\\binds.cfg", text);
}

void LoadBinds()
{
    for (const std::wstring& line : FileLines(g_folder + L"\\binds.cfg"))
    {
        std::vector<std::wstring> words = SplitWords(line);
        if (words.size() == 3 && SameText(words[0], L"bind") && KeyFromName(words[1]))
        {
            Lock lock;
            g_binds[KeyFromName(words[1])] = words[2];
        }
    }
}

void Remember(const std::wstring& line)
{
    std::wstring text;
    {
        Lock lock;
        if (g_history.empty() || g_history.back() != line)
            g_history.push_back(line);
        if (g_history.size() > kMaxHistory)
            g_history.erase(g_history.begin());
        g_historyAt = g_history.size();
        for (const std::wstring& entry : g_history)
            text += entry + L"\r\n";
    }
    WriteFileText(g_folder + L"\\history.txt", text);
}

void LoadHistory()
{
    for (const std::wstring& line : FileLines(g_folder + L"\\history.txt"))
        if (!line.empty())
            g_history.push_back(line);
    if (g_history.size() > kMaxHistory)
        g_history.erase(g_history.begin(), g_history.end() - kMaxHistory);
    g_historyAt = g_history.size();
}

std::wstring FindAlias(const std::wstring& name)
{
    Lock lock;
    auto found = g_aliases.find(Lower(name));
    return found == g_aliases.end() ? std::wstring() : found->second;
}

void RunLine(const std::wstring& line, int depth)
{
    for (const std::wstring& command : SplitCommands(line))
    {
        std::vector<std::wstring> words = SplitWords(command);
        if (words.empty())
            continue;
        if (std::wstring alias = FindAlias(words[0]); !alias.empty())
        {
            if (depth >= kMaxAliasDepth)
                ConsolePrint(Tone::Error, L"The alias %s runs itself, so it was stopped.", words[0].c_str());
            else
                RunLine(alias, depth + 1);
            continue;
        }
        if (!RunCommand(words))
            ConsolePrint(Tone::Error, L"There is no command \"%s\". Type help for the list.", words[0].c_str());
    }
}

// --- keys (input worker) ---

void SetOpen(bool open)
{
    ModsLogLine(open ? L"Console: opened" : L"Console: closed");
    g_open = open;
    SetTyping(open);
    if (!open)
        g_closedAt = GetTickCount64();
}

bool IsWordChar(wchar_t c)
{
    return c != L' ' && c != L';' && c != L'"';
}

// The command line up to the caret, cut where Tab and the hints need it: the words of the command being typed before
// the word at the caret, that word, and where it starts.
struct AtCaret
{
    std::wstring before;
    std::wstring after;
    std::vector<std::wstring> words;
    std::wstring typed;
    size_t wordStart = 0;
};

AtCaret ReadAtCaret()
{
    AtCaret at;
    {
        Lock lock;
        at.before = g_input.substr(0, g_caret);
        at.after = g_input.substr(g_caret);
    }
    size_t commandStart = 0;
    bool quoted = false;
    for (size_t i = 0; i < at.before.size(); i++)
    {
        if (at.before[i] == L'"')
            quoted = !quoted;
        else if (at.before[i] == L';' && !quoted)
            commandStart = i + 1;
    }
    at.wordStart = at.before.size();
    while (at.wordStart > commandStart && IsWordChar(at.before[at.wordStart - 1]))
        at.wordStart--;
    at.typed = at.before.substr(at.wordStart);
    at.words = SplitWords(at.before.substr(commandStart, at.wordStart - commandStart));
    return at;
}

void WantHints()
{
    {
        Lock lock;
        g_hints.rest.clear();   // it belongs to the word as it was
    }
    SetEvent(g_hintsWanted);
}

// Works the hints out on a thread of its own: a long list of names takes a moment, and the keys pressed in it would be missed.
DWORD WINAPI HintsWorker(LPVOID)
{
    while (WaitForSingleObject(g_hintsWanted, INFINITE) == WAIT_OBJECT_0)
    {
        AtCaret at = ReadAtCaret();
        Hints hints = HintsFor(at.words, at.typed);
        Lock lock;
        // (Else more was typed, and they are wanted anew already.)
        if (g_input.compare(0, g_caret, at.before) == 0)
            g_hints = std::move(hints);
    }
    return 0;
}

// Tab: completes the word before the caret (a command name first, then what that command takes), and lists the
// choices when more than one fits.
void Complete()
{
    AtCaret at = ReadAtCaret();
    const std::wstring& typed = at.typed;
    const std::vector<std::wstring>& words = at.words;
    std::vector<std::wstring> candidates;
    if (words.empty())
    {
        candidates = CommandNames();
        for (const auto& alias : ConsoleAliases())
            candidates.push_back(alias.first);
    }
    else
        candidates = CompletionsFor(words);
    std::vector<std::wstring> found = Matches(typed, candidates);
    if (found.empty())
        return;
    std::wstring common = CommonStart(found);
    if (found.size() == 1)
        common += L" ";
    else if (common.size() <= typed.size())
    {
        std::wstring list;
        for (size_t i = 0; i < found.size() && i < 120; i++)
        {
            if (!list.empty() && list.size() + found[i].size() > 110)
            {
                AddLine(Tone::Dim, list);
                list.clear();
            }
            list += (list.empty() ? L"" : L"  ") + found[i];
        }
        if (found.size() > 120)
            list += L"  (and " + std::to_wstring(found.size() - 120) + L" more)";
        AddLine(Tone::Dim, list);
        return;
    }
    Lock lock;
    g_input = at.before.substr(0, at.wordStart) + common + at.after;
    g_caret = at.wordStart + common.size();
}

void Submit()
{
    std::wstring line;
    {
        Lock lock;
        line = g_input;
        g_input.clear();
        g_caret = 0;
        g_scroll = 0;
    }
    AddLine(Tone::Echo, L"> " + line);
    if (line.find_first_not_of(L' ') == std::wstring::npos)
        return;
    Remember(line);
    RunLine(line, 0);
}

void Edit(UINT vk, const std::wstring& text)
{
    bool control = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
    Lock lock;
    auto wordLeft = [&]
    {
        size_t at = g_caret;
        while (at > 0 && g_input[at - 1] == L' ')
            at--;
        while (at > 0 && g_input[at - 1] != L' ')
            at--;
        return at;
    };
    auto wordRight = [&]
    {
        size_t at = g_caret;
        while (at < g_input.size() && g_input[at] != L' ')
            at++;
        while (at < g_input.size() && g_input[at] == L' ')
            at++;
        return at;
    };
    size_t page = 10;
    switch (vk)
    {
    case VK_BACK:
    {
        size_t from = control ? wordLeft() : g_caret > 0 ? g_caret - 1 : 0;
        g_input.erase(from, g_caret - from);
        g_caret = from;
        break;
    }
    case VK_DELETE:
        if (g_caret < g_input.size())
            g_input.erase(g_caret, control ? wordRight() - g_caret : 1);
        break;
    case VK_LEFT:
        g_caret = control ? wordLeft() : g_caret > 0 ? g_caret - 1 : 0;
        break;
    case VK_RIGHT:
        g_caret = control ? wordRight() : std::min(g_caret + 1, g_input.size());
        break;
    case VK_HOME:
        g_caret = 0;
        break;
    case VK_END:
        g_caret = g_input.size();
        break;
    case VK_UP:
    case VK_DOWN:
        if (vk == VK_UP && g_historyAt > 0)
            g_historyAt--;
        else if (vk == VK_DOWN && g_historyAt < g_history.size())
            g_historyAt++;
        g_input = g_historyAt < g_history.size() ? g_history[g_historyAt] : std::wstring();
        g_caret = g_input.size();
        break;
    case VK_PRIOR:
        g_scroll = std::min(g_scroll + page, g_lines.size());
        break;
    case VK_NEXT:
        g_scroll = g_scroll > page ? g_scroll - page : 0;
        break;
    default:
        g_input.insert(g_caret, text);
        g_caret += text.size();
        break;
    }
}

void OnKey(UINT vk, const std::wstring& text, bool repeat)
{
    if (vk == g_key && !repeat)
    {
        SetOpen(!g_open.load());
        return;
    }
    if (!g_open.load())
    {
        std::wstring bound;
        if (!repeat)
        {
            Lock lock;
            auto found = g_binds.find(vk);
            if (found != g_binds.end())
                bound = found->second;
        }
        if (!bound.empty())
            RunLine(bound, 0);
        return;
    }
    if (vk == VK_ESCAPE)
        SetOpen(false);
    else if (vk == VK_RETURN)
        Submit();
    else if (vk == VK_TAB)
        Complete();
    else
        Edit(vk, text);
    WantHints();
}

// --- drawing (render thread) ---

// The look (laid out for a 1600 x 900 frame, scaled to the game's): a panel over the top 47% of the screen with a
// header of key and status chips, the lines, and the command line; under it, the hints for what is being typed.
constexpr uint32_t kAccent = 0xFF4F8EF7, kPanel = 0xED0B0E13, kRule = 0xFF1F2632, kChip = 0xFF1A2029, kChipEdge = 0xFF2A3240,
    kText = 0xFFE8ECF2, kMuted = 0xFF8B95A5, kChipText = 0xFFAAB3C0, kInputBar = 0xFF161C25, kRest = 0xFF5F6B7C,
    kHintBox = 0xF511161E, kHintEdge = 0xFF263040, kPicked = 0xFF233250, kChoice = 0xFFD0D6DF;

struct Scale
{
    float unit;
    float operator()(float px) const { return px * unit; }
};

uint32_t ToneColor(Tone tone)
{
    switch (tone)
    {
    case Tone::Echo:
        return 0xFF9FB4CC;
    case Tone::Good:
        return 0xFF86D993;
    case Tone::Error:
        return 0xFFFF8A7A;
    case Tone::Log:
        return 0xFF7F8896;
    case Tone::Dim:
        return kMuted;
    default:
        return kText;
    }
}

bool WantsPaint()
{
    return g_open.load();
}

// A chip: a key in bold, then what it does. Returns its width.
float PaintChip(float x, float y, const Scale& s, const wchar_t* key, const wchar_t* label)
{
    TextStyle bold{false, s(12), true}, plain{false, s(12)};
    float keyWidth = TextWidth(key, bold), width = s(16) + keyWidth + s(4) + TextWidth(label, plain);
    PaintRoundRect(x, y, width, s(22), s(6), kChipEdge);
    PaintRoundRect(x + s(1), y + s(1), width - s(2), s(20), s(5), kChip);
    PaintText(x + s(8), y, keyWidth + s(2), s(22), key, kText, bold);
    PaintText(x + s(8) + keyWidth + s(4), y, width, s(22), label, kChipText, plain);
    return width;
}

// A status chip, right-aligned at `right`. Returns its width.
float PaintStatus(float right, float y, const Scale& s, const std::wstring& text, uint32_t color, uint32_t background)
{
    TextStyle style{false, s(12)};
    float width = TextWidth(text, style) + s(20);
    PaintRoundRect(right - width, y, width, s(22), s(6), background);
    PaintText(right - width + s(10), y, width, s(22), text, color, style);
    return width;
}

void PaintHeader(const Scale& s, float width, bool ready, const std::wstring& summary)
{
    float y = s(11);
    float x = s(20);
    PaintText(x, y, s(200), s(22), L"OpenSix console", kText, {false, s(15), true});
    x += TextWidth(L"OpenSix console", {false, s(15), true}) + s(10);
    std::wstring version = std::to_wstring(OPENSIX_VERSION_MAJOR) + L"." + std::to_wstring(OPENSIX_VERSION_MINOR) + L"." + std::to_wstring(OPENSIX_VERSION_PATCH);
    PaintText(x, y, s(60), s(22), version, kMuted, {false, s(12)});
    x += TextWidth(version, {false, s(12)}) + s(24);
    x += PaintChip(x, y, s, KeyLabel().c_str(), L"close") + s(8);
    x += PaintChip(x, y, s, L"Tab", L"complete") + s(8);
    x += PaintChip(x, y, s, L"Up / Down", L"history") + s(8);
    PaintChip(x, y, s, L"PgUp", L"scroll");
    float right = width - s(20);
    if (!summary.empty())
        right -= PaintStatus(right, y, s, summary, kChipText, kChip) + s(8);
    PaintStatus(right, y, s, ready ? L"Game ready" : L"Game not ready", ready ? 0xFF86D993 : 0xFFFFB070, ready ? 0xFF13261A : 0xFF2A1D10);
    PaintRect(0, s(44), width, s(1), kRule);
}

void PaintLine(const Line& line, float x, float y, float width, const Scale& s)
{
    TextStyle mono{true, s(15)};
    float height = s(23);
    size_t tab = line.text.find(L'\t');
    if ((line.tone == Tone::Group || line.tone == Tone::Usage) && tab != std::wstring::npos)
    {
        float column = line.tone == Tone::Group ? s(104) : s(330);
        PaintText(x, y, column, height, std::wstring_view(line.text).substr(0, tab), line.tone == Tone::Group ? kAccent : kText, mono);
        PaintText(x + column, y, width - column, height, std::wstring_view(line.text).substr(tab + 1), line.tone == Tone::Group ? kText : kMuted, mono);
        return;
    }
    if (line.tone == Tone::Echo && line.text.rfind(L"> ", 0) == 0)
    {
        float prompt = TextWidth(L"> ", mono);
        PaintText(x, y, prompt, height, L">", 0xFF5D6A7C, mono);
        PaintText(x + prompt, y, width - prompt, height, std::wstring_view(line.text).substr(2), ToneColor(line.tone), mono);
        return;
    }
    PaintText(x, y, width, height, line.text, ToneColor(line.tone), mono);
}

void PaintInput(const Scale& s, float top, float width, const std::wstring& input, size_t caret, const std::wstring& rest)
{
    TextStyle mono{true, s(16)}, prompt{true, s(16), true};
    float height = s(44);
    PaintRect(0, top, width, height, kInputBar);
    PaintText(s(20), top, s(20), height, L">", kAccent, prompt);
    float left = s(42), room = width - left - s(20);
    size_t first = 0;
    while (first < caret && TextWidth(std::wstring_view(input).substr(first, caret - first), mono) > room - s(20))
        first++;
    std::wstring shown = input.substr(first);
    PaintText(left, top, room, height, shown, 0xFFFFFFFF, mono);
    float caretX = left + TextWidth(std::wstring_view(input).substr(first, caret - first), mono);
    if (caret == input.size() && !rest.empty())
        PaintText(caretX + s(2), top, room - (caretX - left), height, rest, kRest, mono);
    if ((GetTickCount64() / 500) % 2 == 0)
        PaintRect(caretX, top + s(12), s(2), s(20), 0xFFFFFFFF);
}

// The hints box under the panel: the matching commands while a name is typed, else the command's use (the word being
// typed underlined in the accent) and what the word can be.
void PaintHints(const Hints& hints, const Scale& s, float top)
{
    TextStyle mono{true, s(14)}, small{false, s(13)}, chip{true, s(13)}, tag{false, s(11)};
    float width = s(760), x = s(20), row = s(24);
    bool listing = !hints.commands.empty();
    if (!listing && hints.usage.empty() && hints.note.empty())
        return;
    size_t rows = listing ? hints.commands.size() + (hints.total > hints.commands.size() ? 1 : 0) : 1 + (hints.choices.empty() ? 0 : 1);
    float height = s(14) + rows * row + (listing || hints.choices.empty() ? 0 : s(8)) + s(10);
    PaintRoundRect(0, top - s(10), width, height + s(10), s(10), kHintEdge);
    PaintRoundRect(0, top - s(10), width - s(1), height + s(9), s(10), kHintBox);
    PaintRect(0, top - s(10), width, s(10), kHintBox);
    float y = top + s(10);
    if (!hints.note.empty())
    {
        PaintText(x, y, width - x * 2, row, hints.note, 0xFFFF8A7A, small);
        return;
    }
    if (listing)
    {
        float column = 0;
        for (const auto& command : hints.commands)
            column = std::max(column, TextWidth(command.first, mono));
        for (const auto& [usage, help] : hints.commands)
        {
            PaintText(x, y, column, row, usage, kText, mono);
            PaintText(x + column + s(16), y, width - column - x * 2, row, help, 0xFFA9B0BA, small);
            y += row;
        }
        if (hints.total > hints.commands.size())
            PaintText(x, y, width, row, std::to_wstring(hints.total - hints.commands.size()) + L" more: Tab lists them", kMuted, small);
        return;
    }
    std::wstring_view usage = hints.usage;
    float before = TextWidth(usage.substr(0, hints.argumentFrom), mono);
    PaintText(x, y, width, row, usage, kText, mono);
    if (hints.argumentLength)
    {
        std::wstring_view argument = usage.substr(hints.argumentFrom, hints.argumentLength);
        float argumentWidth = TextWidth(argument, mono);
        PaintRect(x + before, y, argumentWidth, row, kHintBox);
        PaintText(x + before, y, argumentWidth + s(2), row, argument, kAccent, mono);
        PaintRect(x + before, y + row - s(3), argumentWidth, s(1), kAccent);
    }
    float usageWidth = TextWidth(usage, mono);
    PaintText(x + usageWidth + s(16), y, width - usageWidth - x * 2 - s(16), row, hints.help, 0xFFA9B0BA, small);
    if (hints.choices.empty())
        return;
    y += row + s(8);
    float cx = x;
    for (size_t i = 0; i < hints.choices.size(); i++)
    {
        const auto& [name, addon] = hints.choices[i];
        float nameWidth = TextWidth(name, chip), tagWidth = addon ? TextWidth(L"addon", tag) + s(6) : 0;
        float chipWidth = nameWidth + tagWidth + s(20);
        if (cx + chipWidth > width - x - s(150))
            break;
        PaintRoundRect(cx, y, chipWidth, row, s(6), i == 0 ? kPicked : kChip);
        PaintText(cx + s(10), y, nameWidth + s(2), row, name, i == 0 ? 0xFFFFFFFF : kChoice, chip);
        if (addon)
            PaintText(cx + s(10) + nameWidth + s(6), y, tagWidth, row, L"addon", i == 0 ? 0xFF8FB0E0 : kMuted, tag);
        cx += chipWidth + s(8);
        if (i + 1 == hints.choices.size() && hints.total > hints.choices.size())
            break;
    }
    if (hints.total > 1)
        PaintText(cx + s(2), y, width - cx - x, row,
            (hints.total > hints.choices.size() ? L"+ " + std::to_wstring(hints.total - hints.choices.size()) + L" more \x00B7 " : std::wstring()) + L"Tab completes",
            kMuted, {false, s(12)});
}

void Paint()
{
    Scale s{FrameHeight() / 900.0f};
    float width = FrameWidth(), height = s(420), inputTop = height - s(44) - s(2);
    float linesTop = s(45) + s(10), lineHeight = s(23);
    size_t rows = static_cast<size_t>((inputTop - linesTop - s(10)) / lineHeight);
    std::vector<Line> shown;
    std::wstring input, summary;
    size_t caret = 0, scroll = 0;
    Hints hints;
    {
        Lock lock;
        scroll = std::min(g_scroll, g_lines.size());
        size_t end = g_lines.size() - scroll;
        size_t start = end > rows ? end - rows : 0;
        shown.assign(g_lines.begin() + start, g_lines.begin() + end);
        input = g_input;
        caret = g_caret;
        hints = g_hints;
        summary = g_summary;
    }
    PaintRect(0, 0, width, height, kPanel);
    PaintRect(0, height - s(2), width, s(2), kAccent);
    PaintHeader(s, width, g_gameHooked.load() && ScriptsRunning(), summary);
    float y = inputTop - s(10) - lineHeight;
    for (auto it = shown.rbegin(); it != shown.rend(); ++it, y -= lineHeight)
        PaintLine(*it, s(20), y, width - s(40), s);
    if (scroll > 0)
        PaintText(width - s(260), inputTop - s(10) - lineHeight, s(240), lineHeight, L"PageDown for newer lines", kMuted, {false, s(12)});
    PaintInput(s, inputTop, width, input, caret, hints.rest);
    PaintHints(hints, s, height);
}
// --- game side (script thread) ---

bool ReadActions(const uint32_t* list, bool& phone, bool& jump)
{
    __try
    {
        for (int i = 0; i < kActionCount; i++)
        {
            phone |= list[i] == Joaat("INPUT_PHONE");
            jump |= list[i] == Joaat("INPUT_JUMP");
        }
        return true;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return false;
    }
}

// The game's list of every control action, when it is where it is in the supported build.
const uint32_t* FindActions()
{
    if (!GameBase() || GameSize() < kActionListRva + kActionCount * 4)
        return nullptr;
    auto* list = reinterpret_cast<const uint32_t*>(GameBase() + kActionListRva);
    bool phone = false, jump = false;
    return ReadActions(list, phone, jump) && phone && jump ? list : nullptr;
}

// Every game frame: while the console is open (and a moment after) no key reaches the game as a control, whatever
// path larp hands it on by; the commands' own per-frame work after.
void FrameWork()
{
    if (ConsoleHasKeys())
    {
        if (g_actions)
            for (int i = 0; i < kActionCount; i++)
                Native(kDisableControl, 0, static_cast<int>(g_actions[i]), true);
        else
            for (const char* action : {"INPUT_PHONE", "INPUT_FRONTEND_PAUSE", "INPUT_JUMP", "INPUT_SPRINT", "INPUT_ATTACK", "INPUT_AIM",
                     "INPUT_ENTER", "INPUT_MOVE_LR", "INPUT_MOVE_UD", "INPUT_LOOK_LR", "INPUT_LOOK_UD", "INPUT_DUCK", "INPUT_RELOAD",
                     "INPUT_VEH_ACCELERATE", "INPUT_VEH_BRAKE", "INPUT_VEH_EXIT", "INPUT_VEH_HANDBRAKE", "INPUT_VEH_HORN"})
                Native(kDisableControl, 0, static_cast<int>(Joaat(action)), true);
    }
    GameCommandsFrame();
}

// The header's "N mods, N addons" chip: the redirect owners in mods\opensix\redirects and the addons OpenSix lists.
void MakeSummary()
{
    size_t owners = 0, addons = 0;
    WIN32_FIND_DATAW found;
    HANDLE search = FindFirstFileW((g_game + L"\\mods\\opensix\\redirects\\*.txt").c_str(), &found);
    if (search != INVALID_HANDLE_VALUE)
    {
        do
            owners += !(found.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY);
        while (FindNextFileW(search, &found));
        FindClose(search);
    }
    for (const Name& name : KnownNames())
        addons += !name.source.empty();
    std::wstring summary = std::to_wstring(owners) + (owners == 1 ? L" mod \x00B7 " : L" mods \x00B7 ") + std::to_wstring(addons) + L" addons";
    Lock lock;
    g_summary = summary;
}

void RunAutoexec()
{
    if (GetFileAttributesW((g_folder + L"\\autoexec.cfg").c_str()) == INVALID_FILE_ATTRIBUTES)
        return;
    PostJob([]
    {
        if (!Native<Guid>(kGetPlayerPed, false).Valid())
            return false;
        ConsolePrint(Tone::Dim, L"Running autoexec.cfg");
        ConsoleExec(L"autoexec.cfg");
        return true;
    }, 10 * 60 * 1000);
}

// Hooks go in after the ASI plugins have put theirs in, once the game shows its window; the script hooks once it draws
// its first frame, when larp has finished setting the game up.
DWORD WINAPI ConsoleWorker(LPVOID)
{
    WaitForAsiPlugins();
    std::wstring problem;
    if (!StartOverlay(problem))
    {
        ModsLogLine(L"Console: off, %s", problem.c_str());
        StatusSet(L"console", L"off: " + problem);
        return 0;
    }
    AddOverlayPainter(1, &WantsPaint, &Paint);
    HWND window = nullptr;
    while (!(window = GameWindow()))
        Sleep(100);
    if (!StartInput(window, problem))
    {
        ModsLogLine(L"Console: off, %s", problem.c_str());
        StatusSet(L"console", L"off: " + problem);
        return 0;
    }
    LoadBinds();
    LoadHistory();
    MakeSummary();
    g_hintsWanted = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    if (HANDLE hints = g_hintsWanted ? CreateThread(nullptr, 0, HintsWorker, nullptr, 0, nullptr) : nullptr)
        CloseHandle(hints);
    SetKeyHandler(&OnKey);
    ConsolePrint(Tone::Dim, L"OpenSix console %d.%d.%d. Type help for the commands; %s or Esc closes it.", OPENSIX_VERSION_MAJOR,
        OPENSIX_VERSION_MINOR, OPENSIX_VERSION_PATCH, KeyLabel().c_str());
    if (StartGameScripts(problem))
    {
        if (!StartCrashNotes(GameBase(), GameSize()))
            ModsLogLine(L"Crash notes: off, this isn't the build they know");
        if (std::wstring missing; !ObjectsInit(missing))
            ModsLogLine(L"Console: a spawn may lose what it built, %s", missing.c_str());
        g_actions = FindActions();
        AddFrameWork(&FrameWork);
        g_gameHooked = true;
        RunAutoexec();
    }
    else
    {
        {
            Lock lock;
            g_gameProblem = problem;
        }
        ConsolePrint(Tone::Error, L"Commands that use the game are off: %s.", problem.c_str());
    }
    ModsLogLine(L"Console: ready, %s opens it%s%s", KeyName(g_key).c_str(), problem.empty() ? L"" : L"; game commands off: ", problem.c_str());
    return 0;
}

bool ConsoleTurnedOff()
{
    wchar_t value[8];
    DWORD length = GetEnvironmentVariableW(L"OPENSIX_NO_CONSOLE", value, ARRAYSIZE(value));
    return length > 0 && length < ARRAYSIZE(value) && value[0] != L'0';
}
} // namespace

void StartConsole(const std::wstring& game, const std::wstring& logs)
{
    g_game = game;
    g_logs = logs;
    g_folder = game + L"\\mods\\opensix\\console";
    std::wstring settings = g_folder + L"\\console.ini";
    if (ConsoleTurnedOff())
    {
        ModsLogLine(L"Console: off (OPENSIX_NO_CONSOLE)");
        StatusSet(L"console", L"off");
        return;
    }
    g_key = ConsoleKeyFromSettings(ReadFileText(settings));
    if (!g_key)
    {
        ModsLogLine(L"Console: off (no key in %s)", settings.c_str());
        StatusSet(L"console", L"off");
        return;
    }
    InitializeCriticalSection(&g_lock);
    SetModsLogSink(&LogSink);
    StatusSet(L"console", KeyName(g_key));
    HANDLE thread = CreateThread(nullptr, 0, ConsoleWorker, nullptr, 0, nullptr);
    if (thread)
        CloseHandle(thread);
}

bool ConsoleOpen()
{
    return g_open.load();
}

bool ConsoleHasKeys()
{
    return g_open.load() || GetTickCount64() - g_closedAt.load() < kLockoutAfterClose;
}

// For plugins that read keys themselves: they look it up in xinput1_4.dll with GetProcAddress, and leave keys alone
// while it says 1.
extern "C" __declspec(dllexport) int opensixConsoleOpen(void)
{
    return ConsoleHasKeys();
}

void ConsolePrint(Tone tone, const wchar_t* format, ...)
{
    wchar_t text[2048];
    va_list args;
    va_start(args, format);
    _vsnwprintf_s(text, _TRUNCATE, format, args);
    va_end(args);
    AddLine(tone, text);
}

void ConsoleClear()
{
    Lock lock;
    g_lines.clear();
    g_scroll = 0;
}

void ConsoleRun(const std::wstring& line)
{
    RunLine(line, 0);
}

bool ConsoleExec(const std::wstring& name)
{
    std::wstring path = g_folder + L"\\" + name;
    if (GetFileAttributesW(path.c_str()) == INVALID_FILE_ATTRIBUTES)
        return false;
    for (const std::wstring& line : FileLines(path))
    {
        size_t start = line.find_first_not_of(L" \t");
        if (start != std::wstring::npos && line[start] != L'#' && line.compare(start, 2, L"//") != 0)
            RunLine(line, 0);
    }
    return true;
}

void CopyText(const std::wstring& text)
{
    if (!OpenClipboard(nullptr))
        return;
    EmptyClipboard();
    if (HGLOBAL memory = GlobalAlloc(GMEM_MOVEABLE, (text.size() + 1) * sizeof(wchar_t)))
    {
        std::memcpy(GlobalLock(memory), text.c_str(), (text.size() + 1) * sizeof(wchar_t));
        GlobalUnlock(memory);
        if (!SetClipboardData(CF_UNICODETEXT, memory))
            GlobalFree(memory);
    }
    CloseClipboard();
}

std::wstring ConsoleFolder()
{
    return g_folder;
}

std::wstring ConsoleGameFolder()
{
    return g_game;
}

std::wstring ConsoleLogsFolder()
{
    return g_logs;
}

bool GameReady(std::wstring& why)
{
    if (!g_gameHooked.load())
    {
        Lock lock;
        why = g_gameProblem.empty() ? L"the game is still starting" : g_gameProblem;
        return false;
    }
    if (!ScriptsRunning())
    {
        why = L"the game's scripts aren't running (still loading?)";
        return false;
    }
    return true;
}

void SetBind(UINT vk, const std::wstring& line)
{
    {
        Lock lock;
        if (line.empty())
            g_binds.erase(vk);
        else
            g_binds[vk] = line;
    }
    SaveBinds();
}

std::vector<std::pair<UINT, std::wstring>> ConsoleBinds()
{
    Lock lock;
    return {g_binds.begin(), g_binds.end()};
}

void SetAlias(const std::wstring& name, const std::wstring& line)
{
    Lock lock;
    if (line.empty())
        g_aliases.erase(Lower(name));
    else
        g_aliases[Lower(name)] = line;
}

std::vector<std::pair<std::wstring, std::wstring>> ConsoleAliases()
{
    Lock lock;
    return {g_aliases.begin(), g_aliases.end()};
}

std::vector<std::wstring> ConsoleHistory()
{
    Lock lock;
    return g_history;
}

std::vector<std::wstring> ConsoleLogLines()
{
    Lock lock;
    return {g_log.begin(), g_log.end()};
}
