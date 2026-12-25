// The request as GTA VI's own scripts make it (game_scarlett_master 930.048.020).
#include "larp_give.h"

#include <cstring>

namespace
{
constexpr uint64_t kGiveItem = 0xF6B90B9A3B4F8493ull;
// The class of the task object the native returns, a type id of the game's "native" script module.
constexpr int kGiveTask = 2244;
constexpr uint32_t kGiveReason = 0xE4DF46D5;

// The item request VI_GIVE_ITEM_TO_PED_ASYNC takes, as three 16-byte arguments.
struct alignas(16) GiveRequest
{
    uint8_t container[16] = {};  // none: the game picks
    uint32_t item = 0;
    int32_t slot = 0;            // none: the game picks
    int32_t count = 1;
    int32_t ammo = -1;
    int32_t unknown20 = 0;
    uint32_t reason = kGiveReason;
    int32_t equip = 0;
    int32_t unknown2C = 0;
};
static_assert(sizeof(GiveRequest) == 0x30);
} // namespace

void GiveWeapon(const Guid& ped, uint32_t weapon, bool inHand)
{
    GiveRequest request;
    request.item = weapon;
    request.equip = inHand;
    Guid slots[3];
    std::memcpy(slots, &request, sizeof(request));
    Native<uint64_t>(kGiveItem, ped, slots[0], slots[1], slots[2], uint64_t(0), kGiveTask);
}
