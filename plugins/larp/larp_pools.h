#pragma once

#include <cstdint>

#include "scripthook_vi.h"

// The game's entity pools, by the parts of them that were found in its code (larp_shv_world), and lists of what lives in
// them.
//
// An entity gets its handle when somebody asks for it, and with it one of a fixed number of slots. The game asks for some
// itself, and stops (a breakpoint in its code) when none is left. A list of entities therefore leaves a quarter of the
// slots free: past that it only names those that have a handle already. In a busy street the game uses more than the rest
// itself, so what is looked for around a place is listed without handles, and only what was meant is given one.
struct EntityPools
{
    const uint8_t* table = nullptr;             // the pools' headers, by entity type
    uint8_t* lock = nullptr;                    // for all of them
    void (*enter)(void* lock) = nullptr;
    void (*leave)(void* lock) = nullptr;
    uint64_t (*handle)(uintptr_t entity, void* out, int mode) = nullptr;
    void (*place)(float* out, uintptr_t entity, int attached) = nullptr;
    uintptr_t (*model)(uint32_t index) = nullptr;   // what is known of a model
    const uint8_t* const* slots = nullptr;      // where the header of the handles' pool is
};

// What is within some metres of a place.
struct Around
{
    float x, y, z, metres;
};

// An entity around a place. The game may take it away once the scripts' turn is over.
struct Nearby
{
    uint32_t type, index, word;     // where it is in its pool, and the word of that place
    uint64_t model;                 // 0 when it has none
    float x, y, z;
    ShviGuid handle;                // none when it hasn't got one yet
};

// Handles of the live entities of an entity type (2 vehicles, 3 peds, 4 objects), up to `count`. None when the pool isn't as
// it should be.
int32_t ListEntities(const EntityPools& pools, uint32_t type, ShviGuid* out, int32_t count);
// Those around a place. It gives nothing a handle.
int32_t ListNearby(const EntityPools& pools, uint32_t type, const Around& around, Nearby* out, int32_t count);
// The handle of one of them, which it is given when it has none and the game has some to spare. None when it is gone.
ShviGuid HandleOf(const EntityPools& pools, const Nearby& entity);
// How many entities of a type are alive.
int32_t CountEntities(const EntityPools& pools, uint32_t type);
