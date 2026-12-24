// Tests the console's `wear` command (larp/larp_clothes.cpp) on a made-up game: outfits are lists of kits, and frames and
// the clock are run by hand. Prints "ok"/"FAIL" lines for run.ps1 and exits non-zero on a failure.
#include <windows.h>

#include <cstdarg>
#include <cstdio>
#include <cstring>
#include <functional>
#include <map>
#include <memory>
#include <set>
#include <string>
#include <vector>

namespace
{
ULONGLONG g_clock = 1000;
}
#define GetTickCount64() g_clock
#include "../larp/larp_clothes.cpp"

namespace
{
int g_failures;

void Check(const char* name, bool condition)
{
    std::printf("%s %s\n", condition ? "ok  " : "FAIL", name);
    if (!condition)
        g_failures++;
}

struct Job
{
    std::function<bool()> step;
    std::function<void()> expired;
    ULONGLONG deadline;
};

using Outfit = std::set<uint32_t>;
constexpr uint32_t kShirt = Joaat("game_shirt"), kAddon = Joaat("loose_shirt__uppr_004_u_a"), kJeans = Joaat("zipper_jeans__lowr_000_u_a");

// The game: who the player is, what they wear, the kits it knows and the outfits given out.
uint64_t g_player = 1, g_model = 7;
std::set<uint64_t> g_gone;
bool g_loading = false;
Vec3 g_at;
int g_asked = 0;
Outfit g_worn = {kShirt};
std::map<int, Outfit> g_outfits;
int g_nextOutfit = 1, g_captures = 0, g_failCapture = 0, g_applies = 0;
bool g_canBuild = true, g_ready = true, g_badHandle = false;
std::vector<Job> g_jobs;
std::vector<std::wstring> g_lines;

// Frames of 100 ms.
void Run(int milliseconds)
{
    for (int at = 0; at < milliseconds; at += 100)
    {
        g_clock += 100;
        OutfitFrame();
        std::vector<Job> jobs;
        jobs.swap(g_jobs);
        for (auto& job : jobs)
        {
            if (job.step())
                continue;
            if (g_clock < job.deadline)
                g_jobs.push_back(job);
            else if (job.expired)
                job.expired();
        }
    }
}

bool Said(const wchar_t* text)
{
    return !g_lines.empty() && g_lines.back().find(text) != std::wstring::npos;
}

void Type(const wchar_t* word, int milliseconds = 12000)
{
    WearCommand({word});
    Run(milliseconds);
}

void Reset()
{
    Type(L"off");
    g_player = 1;
    g_model = 7;
    g_worn = {kShirt};
    g_lines.clear();
    g_applies = g_captures = g_failCapture = 0;
}
}

bool NativeCall::Invoke(uint64_t hash)
{
    int outfit = static_cast<int>(m_args[0]);
    auto known = [](int handle)
    {
        g_badHandle |= !g_outfits.contains(handle);
        return g_outfits.contains(handle);
    };
    switch (hash)
    {
    case kGetPlayerPed:
        m_result[0] = g_player;
        break;
    case kCreateOutfit:
        g_outfits[g_nextOutfit] = {};
        m_result[0] = g_nextOutfit++;
        break;
    case kReleaseOutfit:
        known(outfit);
        g_outfits.erase(outfit);
        break;
    case kCaptureOutfit:
        if (++g_captures == g_failCapture || m_args[0] != g_player || !known(static_cast<int>(m_args[2])))
            break;
        g_outfits[static_cast<int>(m_args[2])] = g_worn;
        m_result[0] = 1;
        break;
    case kAddItem:
    {
        uint32_t kit = static_cast<uint32_t>(m_args[1]);
        if (!known(outfit) || (kit != kAddon && kit != kJeans) || m_args[1] >> 32 != Joaat("base"))
            break;
        if (kit == kAddon)
            g_outfits[outfit].erase(kShirt);
        g_outfits[outfit].insert(kit);
        m_result[0] = 1;
        break;
    }
    case kPreloadOutfit:
        known(outfit);
        break;
    case kApplyOutfit:
        g_applies++;
        if (known(static_cast<int>(m_args[2])) && m_args[0] == g_player)
            g_worn = g_outfits[static_cast<int>(m_args[2])];
        break;
    case kDoesEntityExist:
        m_result[0] = m_args[0] != 0 && !g_gone.contains(m_args[0]);
        break;
    case kGetEntityModel:
        m_result[0] = g_model;
        break;
    case kGetEntityCoords:
        std::memcpy(m_result, &g_at, sizeof(g_at));
        break;
    case kIsLoadingScreenActive:
        m_result[0] = g_loading;
        break;
    case kIsWearing:
        g_asked++;
        m_result[0] = g_worn.contains(static_cast<uint32_t>(m_args[2]));
        break;
    default:
        std::printf("FAIL a native the test doesn't know: %016llX\n", hash);
        g_failures++;
    }
    return true;
}

void ModsLogLine(const wchar_t*, ...) {}

bool CanBuildThings() { return g_canBuild; }

bool GameReady(std::wstring& why)
{
    why = L"no game";
    return g_ready;
}

void PostJob(std::function<bool()> step, unsigned timeoutMs, std::function<void()> expired)
{
    g_jobs.push_back({std::move(step), std::move(expired), g_clock + timeoutMs});
}

std::wstring g_kitsFile;

std::wstring ConsoleFolder() { return L"console"; }

std::wstring ReadText(const std::wstring& path) { return path == L"console\\kits.txt" ? g_kitsFile : L""; }

std::vector<std::wstring> NamesOf(NameKind) { return {L"loose_shirt__uppr_004_u_a"}; }

void ConsolePrint(Tone, const wchar_t* format, ...)
{
    wchar_t line[512];
    va_list args;
    va_start(args, format);
    _vsnwprintf_s(line, _TRUNCATE, format, args);
    va_end(args);
    g_lines.push_back(line);
}

int main()
{
    const Outfit own = {kShirt}, addon = {kAddon}, both = {kAddon, kJeans};

    g_ready = false;
    Type(L"loose_shirt__uppr_004_u_a");
    Check("wear: says when the game isn't ready", Said(L"isn't ready") && g_worn == own);
    g_ready = true;

    for (const wchar_t* word : {L"0x", L"0x0", L"0xzz", L"0x123456789", L"0x12 4"})
        Type(word);
    Check("wear: a hash that isn't one changes nothing", g_lines.size() == 6 && Said(L"is no kit") && g_captures == 0 && g_worn == own);
    Type(L"not_a_shirt");
    Check("wear: clothes the game doesn't have change nothing", Said(L"isn't clothes the game knows") && g_applies == 0 && g_worn == own);
    Type(L"off");
    Check("wear: clothes that weren't put on leave nothing to go back to", Said(L"Nothing to go back to") && g_applies == 0 && g_outfits.empty());
    Reset();
    Type(L"off");
    Check("wear: off with nothing put on changes nothing", Said(L"Nothing to go back to") && g_applies == 0 && g_worn == own && g_outfits.empty());

    Type(L"loose_shirt__uppr_004_u_a");
    Check("wear: puts addon clothes on by name", Said(L"You wear") && Said(L"wear off") && g_worn == addon);
    wchar_t hash[16];
    swprintf_s(hash, L"0x%08X", kJeans);
    Type(hash);
    Check("wear: puts clothes on by hash, over the others", Said(L"You wear") && g_worn == both);
    Type(L"off");
    Check("wear: off gives back what was worn first", Said(L"Back to") && g_worn == own);
    Check("wear: every outfit is released", g_outfits.empty());

    Reset();
    WearCommand({L"loose_shirt__uppr_004_u_a"});
    Run(500);
    Type(hash, 500);
    Check("wear: a second change waits for the first", Said(L"still being changed"));
    Run(12000);
    Check("wear: the first change still lands", g_worn == addon);

    Reset();
    WearCommand({L"loose_shirt__uppr_004_u_a"});
    Run(500);
    g_player = 2;
    Run(12000);
    Check("wear: another player is left alone", Said(L"someone else") && g_applies == 0 && g_worn == own);
    g_player = 1;

    // Dressed, then another player (`setmodel`) and back: each gets their own clothes back.
    Reset();
    const Outfit theirs = {kShirt, kJeans};
    Type(L"loose_shirt__uppr_004_u_a");
    g_player = 2;
    g_worn = theirs;
    Type(L"loose_shirt__uppr_004_u_a");
    Type(L"off");
    Check("wear: off gives another player their own clothes back", Said(L"Back to") && g_worn == theirs);
    Type(L"loose_shirt__uppr_004_u_a");
    g_player = 1;
    g_worn = addon;
    Type(hash);
    Type(L"off");
    Check("wear: off still knows the first player's clothes", Said(L"Back to") && g_worn == own);
    Guid second{};
    std::memcpy(&second, &(g_player = 2), sizeof(g_player));
    ForgetOutfit(second);
    Type(L"off");
    Check("wear: a deleted player's clothes are forgotten", Said(L"Nothing to go back to") && g_outfits.empty());
    g_player = 1;

    Reset();
    Type(L"loose_shirt__uppr_004_u_a");
    WearCommand({L"off"});
    Run(500);
    ForgetOutfit(Player());
    Run(12000);
    Check("wear: clothes forgotten while going back on are released once", Said(L"Back to") && g_worn == own && g_outfits.empty());

    Reset();
    Type(L"loose_shirt__uppr_004_u_a");
    WearCommand({L"off"});
    Run(500);
    g_canBuild = false;
    Run(25000);
    Check("wear: says when the scripts don't get to it", Said(L"didn't get to") && g_worn == addon);
    g_canBuild = true;
    Type(L"off");
    Check("wear: off still works after a timeout", Said(L"Back to") && g_worn == own && g_outfits.empty());

    Reset();
    g_canBuild = false;
    WearCommand({L"loose_shirt__uppr_004_u_a"});
    Run(17000);
    g_canBuild = true;
    Run(20000);
    Check("wear: a late change is seen through", Said(L"You wear") && g_lines.size() == 1 && g_worn == addon);

    for (int failing : {1, 2})
    {
        Reset();
        g_failCapture = failing;
        Type(L"loose_shirt__uppr_004_u_a");
        Check(failing == 1 ? "wear: what is worn can't be kept: nothing changes" : "wear: what is worn can't be copied: nothing changes",
            Said(L"didn't give what you wear") && g_applies == 0 && g_worn == own);
    }
    // The ped the clothes were remembered for is no more: its handle can be another's, so nothing is put on.
    struct Ending
    {
        const char* name;
        std::function<void()> happen;
        bool forgets;
    };
    const Ending endings[] = {
        {"wear: off puts nothing on another model with the same handle", [] { g_model = 8; Run(100); }, true},
        {"wear: off puts nothing on when the ped was gone", [] { g_gone = {1}; Run(100); g_gone.clear(); }, true},
        {"wear: off puts nothing on after a loading screen", [] { g_loading = true; Run(100); g_loading = false; }, true},
        {"wear: off puts nothing on after a gap that ends elsewhere", [] { g_clock += 9000; g_at.x += 3; }, true},
        {"wear: off still works after a pause", [] { g_clock += 9000; }, false},
        {"wear: off still works after a pause while driving", [] { for (int i = 0; i < 3; i++) { g_at.x += 1; Run(100); } g_clock += 9000; g_at.x += 1.5f; }, false},
        {"wear: off puts nothing on after a gap that ends far from the drive", [] { for (int i = 0; i < 3; i++) { g_at.x += 1; Run(100); } g_clock += 9000; g_at.x += 9; }, true},
    };
    for (const Ending& ending : endings)
    {
        Reset();
        Type(L"loose_shirt__uppr_004_u_a");
        g_applies = 0;
        ending.happen();
        Type(L"off");
        Check(ending.name, ending.forgets ? Said(L"Nothing to go back to") && g_applies == 0 && g_worn == addon : Said(L"Back to") && g_worn == own);
        // Handles from before a load are left alone, so they stay behind here.
        g_outfits.clear();
    }
    Reset();
    WearCommand({L"loose_shirt__uppr_004_u_a"});
    Run(500);
    size_t held = g_outfits.size();
    g_loading = true;
    Run(100);
    g_loading = false;
    Run(5000);
    Check("wear: a save loaded during a change stops it and releases nothing", Said(L"someone else") && g_applies == 0 && held == 2 && g_outfits.size() == held);
    for (const auto& happen : std::vector<std::function<void()>>{[] { g_model = 8; }, [] { g_gone = {1}; }})
    {
        g_outfits.clear();
        Reset();
        WearCommand({L"loose_shirt__uppr_004_u_a"});
        Run(500);
        happen();
        Run(12000);
        Check("wear: a change stops when its ped is another or gone", Said(L"someone else") && g_applies == 0 && g_worn == own && g_outfits.size() == 2);
        g_gone.clear();
    }
    Reset();
    g_outfits.clear();

    // The clothes worn, out of more than are asked about in a frame; the one worn is the last.
    Reset();
    g_kitsFile = L"# comment\r\n";
    for (int kit = 1; kit <= 1000; kit++)
        g_kitsFile += std::to_wstring(kit) + L" other\r\n";
    wchar_t shirt[32];
    swprintf_s(shirt, L"%08X game_shirt", kShirt);
    g_kitsFile += shirt;
    WearCommand({L"list"});
    Run(500);
    Check("wear: list spreads its questions over frames", g_lines.empty());
    Run(200);
    Check("wear: list names what is worn", g_lines.size() == 2 && g_lines[0].find(L"game_shirt") != std::wstring::npos && Said(L"You wear 1 of the 1002"));
    Check("wear: list changes nothing", g_applies == 0 && g_captures == 0 && g_worn == own && g_outfits.empty());
    WearCommand({L"list"});
    Run(200);
    g_player = 2;
    Run(500);
    Check("wear: list stops when the player changes", Said(L"isn't complete"));
    g_player = 1;
    for (const auto& happen : std::vector<std::function<void()>>{[] { g_model = 8; }, [] { g_gone = {1}; }, [] { g_clock += 9000; g_at.x += 3; }, [] { g_loading = true; }})
    {
        g_asked = 0;
        WearCommand({L"list"});
        Run(200);
        happen();
        Run(500);
        Check("wear: list stops when the ped changes or a save is loaded", Said(L"isn't complete") && g_asked == 400);
        g_model = 7;
        g_gone.clear();
        g_loading = false;
    }
    g_player = 0;
    g_asked = 0;
    WearCommand({L"list"});
    Run(500);
    Check("wear: list asks nothing without a player", Said(L"no player") && g_asked == 0);
    g_player = 1;
    WearCommand({L"loose_shirt__uppr_004_u_a"});
    Run(200);
    WearCommand({L"list"});
    Run(200);
    Check("wear: list waits for a change", Said(L"still being changed"));
    Run(12000);
    g_kitsFile = shirt + std::wstring(L"\n") + shirt;
    Type(L"off");
    Type(L"list", 200);
    Check("wear: list asks about each clothes once", Said(L"You wear 1 of the 2"));

    Reset();
    Check("wear: no outfit was used after its release or left behind", !g_badHandle && g_outfits.empty());
    return g_failures ? 1 : 0;
}
