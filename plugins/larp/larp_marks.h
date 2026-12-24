#pragma once

#include "larp_natives.h"

// The game remembers a vehicle when the player gets behind its wheel, and builds it again within a minute once it is
// deleted. It leaves out vehicles that carry a mark, as those of its own missions do. It asks for that mark as the player
// gets in, and at times while they drive. But a Pay 'n' Spray doesn't register a vehicle with the mark, and mod shops
// take only registered ones. Both work on a vehicle indoors, so the vehicles made here carry the mark except while the
// player sits behind the wheel in an interior.
//
// Inside a game script only, like the natives themselves.

// Marks a new vehicle and watches it from now on.
void MarkVehicle(const Guid& vehicle);
// Puts the mark back on a watched vehicle that is about to be deleted.
void MarkBeforeDelete(const Guid& vehicle);
// Every game frame; `now` in milliseconds.
void MarksFrame(const Guid& player, uint64_t now);
// Whether the game remembers the vehicle: it is registered as the player's, or was noted as they got in.
bool RememberedByGame(const Guid& vehicle);
