#pragma once

#include <functional>
#include <optional>
#include <string>
#include <vector>

#include "larp_natives.h"
#include "larp_pools.h"

// The game's peds, vehicles and objects: finding, spawning and deleting them for the console's commands. On the script
// thread.

enum class Kind
{
    Ped,
    Vehicle,
    Object,
};

// "ped", "vehicle" or "object".
const wchar_t* KindName(Kind kind);
Kind KindOfModel(uint64_t model);
Kind KindOfEntity(const Guid& entity);
// The hash of a model's name; of 0x and digits, the hash itself.
uint64_t ParseModel(const std::wstring& word);
bool InGame(uint64_t model);
// How far the bottom of a model is above its origin (negative when it reaches below).
float BottomOf(uint64_t model);

// A place in the world; the heading in radians.
struct Place
{
    Vec3 at;
    float heading = 0;
};

int PlayerIndex();
Guid Player();
bool Exists(const Guid& entity);
uint64_t ModelOf(const Guid& entity);
Place PlaceOf(const Guid& entity);
// The vehicle a ped is in, and what the player aims at; not valid for none.
Guid VehicleOf(const Guid& ped);
Guid AimedAt();
// The height of the ground at a place or below it.
std::optional<float> GroundAt(const Vec3& at);

// Where the way from one point to another meets something, and which way the side it meets there looks.
struct Met
{
    Vec3 at;
    Vec3 side;
};
// The first thing on a way that stops people: a building, the ground, a vehicle or an object, but no ped.
std::optional<Met> FirstOnWay(const Vec3& from, const Vec3& to);

struct NearEntity
{
    Nearby entity;
    Kind kind;
    float distance;
};

// The entities within some metres of the player, the nearest first. The game's lists of them have to be found before
// (FindWorld). Not every one has a handle, and the game has few to give: ask only for the ones that are really meant, in the
// same frame. Not valid for none.
std::vector<NearEntity> EntitiesNear(float within);
Guid HandleOf(const NearEntity& there);

struct Spawned
{
    Guid entity;
    Kind kind;
};

// Spawns `name`, of `wanted` kind (any kind when there is none), over the next frames. `place` says where once its model
// is there, `then` runs with the new entity and its kind. When there is none in time, the reason is printed and
// `failed` runs. One built only later stays where it is, or goes again without `keepLate`.
void Spawn(std::optional<Kind> wanted, const std::wstring& name, std::function<Place(Kind, uint64_t model)> place,
    std::function<void(const Guid&, Kind)> then, std::function<void()> failed, bool keepLate);
// What was spawned and is still there, the newest last.
std::vector<Spawned>& SpawnedList();
// What is still being built goes again once it is there.
void DropLateSpawns();
void Delete(const Guid& entity, Kind kind);
