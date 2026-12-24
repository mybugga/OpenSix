// Tests the console's `weapon` command (larp/larp_weapon.cpp) on a made-up game: a player with two sidearm slots, weapons
// that take a few frames to arrive, and a game that says nothing when no slot is free. Weapons are given by their name, but
// the inventory lists them under their spec, as in the real game.
#include "../larp/larp_game_commands.h"

#include <algorithm>
#include <cstdarg>
#include <cstdio>
#include <functional>
#include <vector>

#include "../larp/larp_console.h"
#include "../larp/larp_names.h"
#include "../larp/larp_script.h"

namespace
{
int g_failures;

void Check(const char* name, bool condition)
{
    std::printf("%s %s\n", condition ? "ok  " : "FAIL", name);
    if (!condition)
        g_failures++;
}

struct Weapon
{
    uint32_t name, spec;
};
constexpr Weapon kGold{Joaat("weapon_gold"), Joaat("weaponspec_gold_default")},
    kFirst{Joaat("weapon_first"), Joaat("weaponspec_first_default")}, kSecond{Joaat("weapon_second"), Joaat("weaponspec_second_default")},
    kCrowbar{Joaat("weapon_crowbar"), Joaat("weaponspec_melee_crowbar")};
constexpr Weapon kWeapons[] = {kGold, kFirst, kSecond, kCrowbar};
constexpr size_t kSlots = 2;

bool g_ready = true, g_canBuild = true, g_scriptsRun = true;
std::vector<uint32_t> g_carried;  // specs
uint32_t g_coming;
int g_framesToArrive, g_given;
std::vector<std::wstring> g_lines;
Tone g_tone;

bool Carried(uint32_t spec) { return std::find(g_carried.begin(), g_carried.end(), spec) != g_carried.end(); }

void Frame()
{
    if (g_coming && --g_framesToArrive <= 0)
    {
        if (!Carried(g_coming) && g_carried.size() < kSlots)
            g_carried.push_back(g_coming);
        g_coming = 0;
    }
}

bool Said(const wchar_t* text, Tone tone)
{
    return g_lines.size() == 1 && g_lines[0].find(text) != std::wstring::npos && g_tone == tone;
}

void Run(const wchar_t* weapon)
{
    g_lines.clear();
    g_given = 0;
    WeaponCommand({weapon});
}
}

bool GameReady(std::wstring& why)
{
    why = L"no game";
    return g_ready;
}

bool CanBuildThings() { return g_canBuild; }

const Name* FindWeapon(const std::wstring& typed)
{
    static const Name gold{NameKind::Weapon, L"weapon_gold", {}, {}, kGold.name};
    return typed == L"gold" ? &gold : nullptr;
}

// Runs the job to its end: its step once per frame, or `expired` after the time given.
void PostJob(std::function<bool()> step, unsigned timeoutMs, std::function<void()> expired)
{
    for (unsigned passed = 0; passed < timeoutMs; passed += 20)
    {
        if (g_scriptsRun && step())
            return;
        Frame();
    }
    if (expired)
        expired();
}

void ConsolePrint(Tone tone, const wchar_t* format, ...)
{
    wchar_t line[512];
    va_list args;
    va_start(args, format);
    _vsnwprintf_s(line, _TRUNCATE, format, args);
    va_end(args);
    g_lines.push_back(line);
    g_tone = tone;
}

bool NativeCall::Invoke(uint64_t hash)
{
    m_result[0] = m_result[1] = 0;
    switch (hash)
    {
    case 0x2DFE46C8D8A0DAA1ull: m_result[0] = 7; break;
    case 0xA30CCB4C6C838EE9ull:
    {
        auto hash = static_cast<uint32_t>(m_args[0]);
        m_result[0] = std::ranges::any_of(kWeapons, [hash](const Weapon& weapon) { return hash == weapon.name || hash == weapon.spec; });
        break;
    }
    case 0x770BD74372134FD0ull:
        if (m_args[0] != 7 || static_cast<int32_t>(m_args[3]) != -1 || m_args[4] != 0)
            Check("weapon: asked as the game's scripts ask", false);
        m_result[0] = Carried(static_cast<uint32_t>(m_args[2]));
        break;
    case 0xF6B90B9A3B4F8493ull:
        for (const Weapon& weapon : kWeapons)
            if (static_cast<uint32_t>(m_args[4]) == weapon.name)
                g_coming = weapon.spec;
        g_framesToArrive = 10;
        g_given++;
        break;
    default: Check("weapon: only known natives", false); return false;
    }
    return true;
}

int main()
{
    Run(L"gold");
    Check("weapon: one that arrives after a few frames was given", Said(L"Gave you weapon_gold.", Tone::Good) && g_given == 1);

    Run(L"gold");
    Check("weapon: one already carried is said so, not called missing", Said(L"You already have weapon_gold.", Tone::Good) && g_given == 1);

    g_carried = {kFirst.spec, kSecond.spec};
    Run(L"gold");
    Check("weapon: with both slots taken it didn't arrive", Said(L"weapon_gold didn't arrive.", Tone::Error) && g_given == 1);
    Check("weapon: and what to do is said", g_lines[0].find(L"hold Tab, then hold R as well") != std::wstring::npos);

    Run(L"weapon_first");
    Check("weapon: a carried one is no missing slot", Said(L"You already have weapon_first.", Tone::Good));

    Run(L"weapon_crowbar");
    Check("weapon: one whose spec isn't named alike is given, without a guess whether it arrived",
        Said(L"Asked the game for weapon_crowbar.", Tone::Text) && g_given == 1);

    g_carried = {kFirst.spec};
    Run(L"0x7FFFFFFF");
    Check("weapon: an unknown number isn't asked for", Said(L"isn't a weapon of the game", Tone::Error) && g_given == 0);
    Run(L"gold");
    Check("weapon: with a slot free again it was given", Said(L"Gave you weapon_gold.", Tone::Good));

    Run(L"nothing");
    Check("weapon: an unknown one isn't asked for", Said(L"isn't a weapon of the game", Tone::Error) && g_given == 0);

    g_scriptsRun = false;
    Run(L"gold");
    Check("weapon: scripts that don't run aren't a missing slot", Said(L"can't give weapons yet", Tone::Error) && g_given == 0);
    g_scriptsRun = true;

    g_canBuild = false;
    Run(L"gold");
    Check("weapon: not before the game's scripts can give one", Said(L"can't give weapons yet", Tone::Error) && g_given == 0);

    g_ready = false;
    Run(L"gold");
    Check("weapon: not without the game", Said(L"isn't ready: no game", Tone::Error) && g_given == 0);

    std::printf("%s\n", g_failures ? "FAILED" : "all weapon tests passed");
    return g_failures ? 1 : 0;
}
