#pragma once

#include <cstdint>
#include <string>

#include "larp_pools.h"
#include "scripthook_vi.h"

// The game functions and data behind ScriptHookVI's world calls (entity pools, the control lock, the render camera,
// the entity mask colours), found by their code. The ways to find them are ScriptHookVI 1.0's (MIT, see
// third_party/scripthookvi/LICENSE). Each is optional: a call whose part was not found does nothing and returns zero.
// Every call into the game is guarded, so a game build where one is wrong faults no further than that call.

// Looks for every part, the first time it is called. Call after NativesInit; says which parts were found ("entity pools
// found, control lock not found, ...").
std::wstring FindWorld();

// Handles of the live entities of an entity type (2 vehicles, 3 peds, 4 objects), up to `count`, as far as the game has
// handles to spare (see larp_pools). Script thread.
int32_t WorldEntities(uint32_t type, ShviGuid* out, int32_t count);
// Those around a place, whether they have a handle or not, and the handle of one of them: none when the game has none left.
int32_t WorldNearby(uint32_t type, const Around& around, Nearby* out, int32_t count);
ShviGuid WorldHandle(const Nearby& entity);
// How many entities of a type are alive.
int32_t WorldLiveCount(uint32_t type);
bool WorldPoolsFound();

// The entity pools' lock depth before a native call, and putting it back after one faulted, so a native that faulted
// while holding the lock doesn't leave the game waiting on it.
uint32_t PoolLockDepth();
void RestorePoolLock(uint32_t depth);

// Disables every control for `ms`, or clears what is left of that.
void DisableAllControls(uint32_t ms);
void ClearControlLocks();

// The render camera: view times projection, or its matrix and field of view.
bool RenderViewProjection(float out[16]);
bool RenderCameraFrame(float out[16], float* fov);

// The colour of an entity mask layer (0-5).
bool SetEntityMaskColor(int32_t layer, float r, float g, float b, float a, float intensity, float weight);
