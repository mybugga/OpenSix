// The game's weapons for scenes (larp_guns.h). The natives and their arguments as GTA VI's own scripts call them
// (game_scarlett_master 930.048.020).
#include "larp_guns.h"

#include "larp_give.h"
#include "larp_script.h"

namespace
{
constexpr uint64_t kSetVisible = 0x37B27ED0E86B4B03ull, kFreezePosition = 0x294E68AB82610485ull, kSetCollision = 0xF6BAC47309907DF6ull,
    kBlockEvents = 0x9268240B607556B2ull, kSetConfigFlag = 0x40BE3B9CE6EC01B3ull, kGetWeaponEntity = 0x650F4A03C4C6F56Cull,
    kTakeWeaponObject = 0x4BFA2EE339598764ull, kSetWeaponObject = 0xF293FF178DF6CD4Bull, kGetCurrentWeapon = 0x465FE2ABC5781BB4ull,
    kHideWeapons = 0x21C39C1303337791ull, kSetCurrentWeapon = 0xAB6883F352096D4Dull, kOffsetInWorld = 0x4F1ED7B7E7660CD7ull,
    kShootBullet = 0x389F90D37989AB34ull;

// Flags of a ped that the scripts set and clear before they take its weapon's object. What they are isn't known.
constexpr int kSetBefore = 648, kClearedBefore = 609;
constexpr uint32_t kUnarmed = 0x5595784F;
constexpr unsigned kDrawMs = 5000;
constexpr float kBelow = 5.0f, kBulletRange = 200.0f;

// The weapon that a ped has drawn, as an object of its own. Not valid until there is one.
Guid TakeFrom(const Guid& ped)
{
    if (!Exists(Native<Guid>(kGetWeaponEntity, ped, 0)))
        return {};
    Native(kSetConfigFlag, ped, kSetBefore, true);
    Native(kSetConfigFlag, ped, kClearedBefore, false);
    Guid gun = Native<Guid>(kTakeWeaponObject, ped);
    if (!Exists(gun))
        return {};
    Native(kSetWeaponObject, gun, false);
    Native(kSetVisible, gun, true);
    return gun;
}
} // namespace

void BringWeapon(uint32_t weapon, const std::wstring& helper, const Place& place, std::function<void(const Guid&, Kind)> then, std::function<void()> failed)
{
    // (Below the place, where it stands in nobody's way.)
    Place below = place;
    below.at.z -= kBelow;
    Spawn(Kind::Ped, helper, [below](Kind, uint64_t) { return below; }, [=](const Guid& ped, Kind)
    {
        Native(kSetVisible, ped, false);
        Native(kFreezePosition, ped, true);
        Native(kSetCollision, ped, false, true, false);
        Native(kBlockEvents, ped, true);
        GiveWeapon(ped, weapon, true);
        PostJob([=]
        {
            Guid gun = TakeFrom(ped);
            if (!gun.Valid())
                return false;
            Delete(ped, Kind::Ped);
            then(gun, Kind::Object);
            return true;
        }, kDrawMs, [=]
        {
            Delete(ped, Kind::Ped);
            failed();
        });
    }, failed, false);
}

uint32_t PutWeaponAway(const Guid& ped)
{
    alignas(16) uint64_t weapon = 0;
    Native<bool>(kGetCurrentWeapon, ped, reinterpret_cast<uint64_t>(&weapon), 0, 0);
    uint32_t hash = static_cast<uint32_t>(weapon);
    if (!hash || hash == kUnarmed)
        return 0;
    Native(kHideWeapons, ped, 2, true);
    return hash;
}

void DrawWeapon(const Guid& ped, uint32_t weapon)
{
    Native(kSetCurrentWeapon, ped, static_cast<int>(weapon), true, 0, 0, 0, 4);
}

void FireBullet(const Guid& gun, uint32_t weapon, const Vec3& muzzle, int damage, const Guid& by)
{
    Vec3 end = muzzle;
    end.x += kBulletRange;
    Native(kShootBullet, Native<Vec3>(kOffsetInWorld, gun, muzzle), Native<Vec3>(kOffsetInWorld, gun, end), damage, true, static_cast<int>(weapon), by, true, -1.0f, false);
}
