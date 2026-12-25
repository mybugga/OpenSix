#pragma once

#include <cstdint>
#include <functional>
#include <string>

#include "larp_entities.h"

// The game's weapons for scenes: as loose objects, which are put, attached and deleted as props are, and in the player's
// hand. On the script thread.

// Has the game make a weapon, by its spec's hash. It only makes one for who draws it: a ped of the model `helper`, whom
// nobody sees, is given it, lets go of it and goes again. `then` runs with the object, `failed` when none came in time.
void BringWeapon(uint32_t weapon, const std::wstring& helper, const Place& place, std::function<void(const Guid&, Kind)> then, std::function<void()> failed);

// Puts away what a ped has in the hand, at once. Gives the weapon; 0 when the hand is empty.
uint32_t PutWeaponAway(const Guid& ped);
void DrawWeapon(const Guid& ped, uint32_t weapon);

// Fires a real bullet out of a weapon's object, from a place in it straight along its barrel. It hurts and breaks what it
// hits, and the game takes `by` for who fired.
void FireBullet(const Guid& gun, uint32_t weapon, const Vec3& muzzle, int damage, const Guid& by);
