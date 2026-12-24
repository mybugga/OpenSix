// See larp_marks.h. Read in gamemodes.story000 of game_scarlett_master 930.048.020: func_0004EB22 asks for the mark,
// from the handlers of the player getting behind the wheel. The refusals are in shared (func_00272BE3 and others).
#include "larp_marks.h"

#include <algorithm>
#include <vector>

#include "../opensix_asi/mods_redirect.h"

namespace
{
constexpr uint64_t kDecorIsRegisteredAsType = 0x3F960D8D8DCAAD87ull, kDecorExistOn = 0xCB9B2320262E3240ull,
    kDecorGetBool = 0x8E544E68210C0E4Full, kDecorSetBool = 0x64E3C88D01D91B9Full;
constexpr uint64_t kDoesEntityExist = 0xD1F0E9882BD42914ull, kGetVehiclePedIsUsing = 0xE5D157829F6B52FEull,
    kGetSeatPedIsUsing = 0xDDD5FF1AB18934A8ull, kIsPedInVehicle = 0xD86446245C11B5F8ull,
    kGetInteriorFromEntity = 0xA89B909E4BE89767ull;
// Decorators of the game's vehicle service: whether a vehicle may be remembered as the player's (missing: yes), and the
// number a remembered one carries.
constexpr uint32_t kMayBeRemembered = 0xEFBEAB71u, kRememberedAs = 0x45EEBD7Du;
constexpr int kDecorBool = 2, kDriver = -1;
// The game asks soon after the player got in; nobody gets to a Pay 'n' Spray in this time.
constexpr uint64_t kSettleMs = 2000;
constexpr size_t kMostWatched = 32;

std::vector<Guid> g_watched;
// The watched vehicle the player is at the wheel of, since when, and whether its mark is off.
Guid g_driven;
uint64_t g_drivenSince;
bool g_open;
uint64_t g_tidiedAt;

bool Watched(const Guid& vehicle)
{
    return std::find(g_watched.begin(), g_watched.end(), vehicle) != g_watched.end();
}

bool Mark(const Guid& vehicle, bool mayBeRemembered)
{
    Native(kDecorSetBool, vehicle, kMayBeRemembered, mayBeRemembered);
    return Native<bool>(kDecorExistOn, vehicle, kMayBeRemembered)
        && Native<bool>(kDecorGetBool, vehicle, kMayBeRemembered) == mayBeRemembered;
}

// The watched vehicle `player` sits behind the wheel of (not one they are still getting into), or none.
Guid DrivenBy(const Guid& player)
{
    Guid vehicle = Native<Guid>(kGetVehiclePedIsUsing, player, 0);
    bool driving = vehicle.Valid() && Watched(vehicle) && Native<bool>(kIsPedInVehicle, player, vehicle, false, false, 0)
        && Native<int>(kGetSeatPedIsUsing, player) == kDriver;
    return driving ? vehicle : Guid{};
}

void Tidy(uint64_t now)
{
    if (now - g_tidiedAt < 1000)
        return;
    g_tidiedAt = now;
    std::erase_if(g_watched, [](const Guid& vehicle) { return !Native<bool>(kDoesEntityExist, vehicle); });
}
}

void MarkVehicle(const Guid& vehicle)
{
    if (!Native<bool>(kDecorIsRegisteredAsType, kMayBeRemembered, kDecorBool))
    {
        ModsLogLine(L"veh: the game doesn't know the mark %08X; a deleted vehicle may come back", kMayBeRemembered);
        return;
    }
    if (!Mark(vehicle, false))
    {
        ModsLogLine(L"veh: %016llX%016llX didn't take the mark; it may come back once deleted", vehicle.high, vehicle.low);
        return;
    }
    ModsLogLine(L"veh: %016llX%016llX won't be remembered by the game", vehicle.high, vehicle.low);
    // (One no longer watched keeps its mark. The one being driven stays.)
    if (g_watched.size() >= kMostWatched)
        g_watched.erase(g_watched.begin() + (g_watched.front() == g_driven ? 1 : 0));
    g_watched.push_back(vehicle);
}

void MarkBeforeDelete(const Guid& vehicle)
{
    if (!Watched(vehicle))
        return;
    Mark(vehicle, false);
    if (vehicle == g_driven)
    {
        g_driven = {};
        g_open = false;
    }
}

void MarksFrame(const Guid& player, uint64_t now)
{
    if (g_watched.empty())
        return;
    Tidy(now);
    Guid driven = DrivenBy(player);
    if (!(driven == g_driven))
    {
        if (g_open && Watched(g_driven))
            Mark(g_driven, false);
        g_driven = driven;
        g_drivenSince = now;
        g_open = false;
        return;
    }
    if (!driven.Valid())
        return;
    bool indoors = Native<int>(kGetInteriorFromEntity, driven) != 0;
    if (g_open && !indoors)
    {
        Mark(driven, false);
        g_open = false;
        ModsLogLine(L"veh: %016llX%016llX is outdoors again and won't be remembered", driven.high, driven.low);
    }
    else if (!g_open && indoors && now - g_drivenSince >= kSettleMs)
    {
        g_open = Mark(driven, true);
        if (g_open)
            ModsLogLine(L"veh: %016llX%016llX can be registered while it is indoors", driven.high, driven.low);
    }
    // Once the game has it as the player's, the mark stays off: garages and mod shops ask for it too, and what the game
    // has remembered it builds again with or without the mark.
    if (g_open && RememberedByGame(driven))
    {
        ModsLogLine(L"veh: %016llX%016llX is remembered by the game now", driven.high, driven.low);
        std::erase(g_watched, driven);
        g_driven = {};
        g_open = false;
    }
}

bool RememberedByGame(const Guid& vehicle)
{
    return Native<bool>(kDecorExistOn, vehicle, kRememberedAs);
}
