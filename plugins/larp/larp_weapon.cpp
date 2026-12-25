// The console's `weapon` command. The natives and the request as GTA VI's own scripts use them (game_scarlett_master
// 930.048.020). The game says nothing when it has no slot for a weapon, so whether the player has it is asked afterwards.
#include "larp_game_commands.h"

#include <windows.h>

#include <memory>

#include "larp_console.h"
#include "larp_console_text.h"
#include "larp_give.h"
#include "larp_names.h"
#include "larp_natives.h"
#include "larp_script.h"

namespace
{
constexpr uint64_t kGetPlayerPed = 0x2DFE46C8D8A0DAA1ull, kIsWeaponValid = 0xA30CCB4C6C838EE9ull, kHasPedGotWeapon = 0x770BD74372134FD0ull;
constexpr unsigned kArrivalMs = 5000;

Guid Player()
{
    return Native<Guid>(kGetPlayerPed, false);
}

bool IsWeapon(uint32_t hash)
{
    return Native<bool>(kIsWeaponValid, static_cast<int>(hash));
}

// What the player's inventory lists a weapon under: its default spec, not its name. Most are named alike
// (weapon_pistol44 is WEAPONSPEC_PISTOL44_DEFAULT); 0 for a weapon whose spec can't be told from its name.
uint32_t SpecOf(const std::string& weapon)
{
    constexpr std::string_view kPrefix = "weapon_";
    if (_strnicmp(weapon.c_str(), kPrefix.data(), kPrefix.size()) != 0)
        return 0;
    uint32_t spec = Joaat("weaponspec_" + weapon.substr(kPrefix.size()) + "_default");
    return IsWeapon(spec) ? spec : 0;
}

bool Has(uint32_t spec)
{
    return Native<bool>(kHasPedGotWeapon, Player(), static_cast<int>(spec), -1, false);
}
}

void WeaponCommand(const Args& args)
{
    if (!GameNow())
        return;
    std::wstring word = args[0];
    uint32_t hash = 0;
    std::wstring label = word;
    if (word.size() > 2 && word[0] == L'0' && (word[1] == L'x' || word[1] == L'X'))
        hash = static_cast<uint32_t>(wcstoul(word.c_str() + 2, nullptr, 16));
    else if (const Name* weapon = FindWeapon(word))
    {
        hash = weapon->hash;
        label = weapon->name;
    }
    else
        hash = Joaat(ToUtf8(word));
    auto asked = std::make_shared<bool>(false);
    auto spec = std::make_shared<uint32_t>(0);
    PostJob([hash, label, asked, spec]
    {
        if (*asked)
        {
            if (!Has(*spec))
                return false;
            ConsolePrint(Tone::Good, L"Gave you %s.", label.c_str());
            return true;
        }
        if (!IsWeapon(hash))
        {
            ConsolePrint(Tone::Error, L"%s (0x%08X) isn't a weapon of the game.", label.c_str(), hash);
            return true;
        }
        if (!CanBuildThings())
        {
            ConsolePrint(Tone::Error, L"The game's scripts can't give weapons yet.");
            return true;
        }
        *spec = SpecOf(ToUtf8(label));
        bool had = *spec && Has(*spec);
        GiveWeapon(Player(), hash, false);
        *asked = true;
        if (had)
            ConsolePrint(Tone::Good, L"You already have %s.", label.c_str());
        else if (!*spec)
            ConsolePrint(Tone::Text, L"Asked the game for %s. Hold Tab to see whether it arrived.", label.c_str());
        return had || !*spec;
    }, kArrivalMs, [label, asked]
    {
        if (!*asked)
        {
            ConsolePrint(Tone::Error, L"The game's scripts can't give weapons yet.");
            return;
        }
        ConsolePrint(Tone::Error, L"%s didn't arrive. You probably have no free slot for it: drop a weapon first (hold Tab, then hold R as well) and try again. If it still doesn't arrive, the game doesn't give this one out.",
            label.c_str());
    });
}
