#pragma once

#include <cstddef>
#include <cstdint>

// Two crashes of the game happen while it sets up a vehicle or object from its model, and larp's crash report doesn't
// say which: from now on the mods log gets a line with that entity's kind, address and model when one of them happens.
// Nothing is changed about the crash itself. False when <image> isn't the build whose code this knows.
bool StartCrashNotes(uint8_t* image, size_t size);
