#pragma once

#include <cstdint>

#include "larp_natives.h"

// Asks the game to give a ped a weapon, by the hash of its name or its spec, with the ammunition it comes with. It is there
// some frames later, and with `inHand` the ped draws it at once. Nothing is said when it doesn't come. Inside a game script
// that can build things (CanBuildThings).
void GiveWeapon(const Guid& ped, uint32_t weapon, bool inHand);
