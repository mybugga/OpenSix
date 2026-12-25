// The game's peds, vehicles and objects (larp_entities.h). Natives and their arguments as GTA VI's own scripts call them
// (game_scarlett_master 930.048.020). Entities built by a native come back through the task object it returns: the
// entity's handle appears at task +0x28 once the game has built it. The task has to be held until then (larp_objects.h).
#include "larp_entities.h"

#include <windows.h>

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <cstring>
#include <memory>
#include <utility>

#include "../opensix_asi/mods_redirect.h"
#include "larp_console.h"
#include "larp_console_text.h"
#include "larp_marks.h"
#include "larp_names.h"
#include "larp_objects.h"
#include "larp_script.h"
#include "larp_shv_world.h"

namespace
{
constexpr uint64_t kIsModelInCdimage = 0x8E930071290C4928ull, kIsModelValid = 0xF848F103C6D37271ull,
    kIsModelAPed = 0x292E82253C0F6216ull, kIsModelAVehicle = 0xD21824F5CAB09D98ull, kRequestModel = 0x9DB903CF05D701C5ull,
    kHasModelLoaded = 0x622A2E49ED7C4747ull, kModelNoLongerNeeded = 0xD742B065B5269106ull, kGetModelDimensions = 0x2FAB58182347222Aull;
constexpr uint64_t kDoesEntityExist = 0xD1F0E9882BD42914ull, kGetEntityModel = 0x6DEF2C9A2589560Cull,
    kIsEntityAPed = 0xD225B15A307E896Eull, kIsEntityAVehicle = 0xA03313B33C26950Bull, kGetEntityCoords = 0x6C660BB25792A0F9ull,
    kGetEntityHeading = 0x91D0AAF83DCF226Aull, kSetMissionEntity = 0xF7D1A79123E63D77ull, kGetGroundZ = 0xE1CEBD1DD4CBAE05ull,
    kLookAlong = 0x5CE1AA79C886F927ull, kGetWhatIsSeen = 0xAEF704E212175383ull;
constexpr uint64_t kGetPlayerPed = 0x2DFE46C8D8A0DAA1ull, kGetPlayerIndex = 0x26A8372BB81C7A4Full,
    kGetVehiclePedIsUsing = 0xE5D157829F6B52FEull, kAimedAt = 0xF47CF152597E83EEull;
constexpr uint64_t kDeletePed = 0x066C9A3A33F10EBFull, kDeleteObject = 0x78DD3D9C6CE6EBD9ull, kDeleteVehicle = 0x73B58F071DF56F62ull;
constexpr uint64_t kCreatePed = 0xC3A8018F37C83A00ull, kCreateObject = 0x62D7F2A8EC299D67ull, kCreateVehicle = 0xE964952958DEF7B3ull;

// The class of the task object each building native returns, a type id of the game's "native" script module.
constexpr int kPedTask = 1303, kObjectTask = 1443, kVehicleTask = 2810;
constexpr unsigned kLateSpawnMs = 600000;

// The vehicle request VI_CREATE_VEHICLE_ASYNC takes, as six 16-byte arguments, with the values the game's story scripts
// use for a scripted vehicle. +0x46 and +0x47 both 0: +0x00 is the 64-bit model hash itself (1 would make it a key
// into a vehicle config table, and every model hash would be refused).
struct alignas(16) VehicleRequest
{
    uint64_t model = 0;
    uint64_t unknown08 = 0;
    uint64_t unknown10 = 0;
    int32_t unknown18 = 0;
    int32_t unknown1C = -1;
    Vec3 position;
    float heading = 0;
    int32_t unknown34 = 0;
    uint8_t networked = 0;
    uint8_t unknown39 = 0;
    uint8_t unknown3A = 1;
    uint8_t unknown3B = 0;
    int32_t unknown3C = -1;
    int32_t unknown40 = 0;
    uint8_t unknown44 = 0;
    uint8_t unknown45 = 1;
    uint8_t modelIsKey = 0;
    uint8_t keyTable = 0;
    uint8_t unknown48 = 0;
    uint8_t unknown49[5] = {};
    uint8_t pad4E[2] = {};
    int32_t unknown50 = 0;
    float unknown54 = -1.0f;
    int32_t unknown58 = 0;
    int32_t pad5C = 0;
};
static_assert(sizeof(VehicleRequest) == 0x60 && offsetof(VehicleRequest, position) == 0x20 && offsetof(VehicleRequest, networked) == 0x38 &&
    offsetof(VehicleRequest, modelIsKey) == 0x46 && offsetof(VehicleRequest, unknown54) == 0x54);

std::vector<Spawned> g_spawned;
// Counts DropLateSpawns: what was asked for before one and is built after it goes again.
int g_drops = 0;

bool ReadTaskEntity(uint64_t task, Guid& entity)
{
    __try
    {
        std::memcpy(&entity, reinterpret_cast<const void*>(task + 0x28), sizeof(entity));
        return true;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return false;
    }
}

bool Claimed(const Guid& entity)
{
    for (const Spawned& spawned : g_spawned)
        if (spawned.entity == entity)
            return true;
    return false;
}

// Forgets what no longer exists: the game may give a new entity a gone one's handle, which then counted as claimed.
void ForgetGone()
{
    std::erase_if(g_spawned, [](const Spawned& spawned) { return !Exists(spawned.entity); });
}

uint64_t Create(Kind kind, uint64_t model, const Vec3& at, float heading)
{
    if (kind == Kind::Ped)
        return Native<uint64_t>(kCreatePed, model, at, heading, false, 0, uint64_t(0), uint64_t(0), 0, 0, Guid{}, kPedTask);
    if (kind == Kind::Object)
        return Native<uint64_t>(kCreateObject, model, at, false, false, 1, 0, 0, uint64_t(0), kObjectTask);
    VehicleRequest request;
    request.model = model;
    request.position = at;
    request.heading = heading;
    Guid slots[6];
    std::memcpy(slots, &request, sizeof(request));
    return Native<uint64_t>(kCreateVehicle, slots[0], slots[1], slots[2], slots[3], slots[4], slots[5], uint64_t(0), kVehicleTask);
}

// The entity a building task gave, when it is a new one of `model`; else `why` says what was wrong with it.
Guid BuiltBy(uint64_t task, uint64_t model, const wchar_t*& why)
{
    Guid entity;
    why = !ReadTaskEntity(task, entity) ? L"its task is gone" : !entity.Valid() ? L"its task has no entity" :
        Claimed(entity) ? L"its task gave an entity spawned before" : !Exists(entity) ? L"its task's entity doesn't exist" :
        ModelOf(entity) != model ? L"its task's entity is of another model" : nullptr;
    return why ? Guid{} : entity;
}
} // namespace

uint64_t ParseModel(const std::wstring& word)
{
    if (word.size() > 2 && word[0] == L'0' && (word[1] == L'x' || word[1] == L'X'))
        return wcstoull(word.c_str() + 2, nullptr, 16);
    return ModelHash(ToUtf8(word));
}

bool InGame(uint64_t model)
{
    return Native<bool>(kIsModelInCdimage, model) || Native<bool>(kIsModelValid, model);
}

const wchar_t* KindName(Kind kind)
{
    return kind == Kind::Ped ? L"ped" : kind == Kind::Vehicle ? L"vehicle" : L"object";
}

Kind KindOfModel(uint64_t model)
{
    return Native<bool>(kIsModelAPed, model) ? Kind::Ped : Native<bool>(kIsModelAVehicle, model) ? Kind::Vehicle : Kind::Object;
}

Kind KindOfEntity(const Guid& entity)
{
    return Native<bool>(kIsEntityAPed, entity) ? Kind::Ped : Native<bool>(kIsEntityAVehicle, entity) ? Kind::Vehicle : Kind::Object;
}

float BottomOf(uint64_t model)
{
    Vec3 low, high;
    Native(kGetModelDimensions, model, reinterpret_cast<uint64_t>(&low), reinterpret_cast<uint64_t>(&high));
    return low.z;
}

int PlayerIndex()
{
    return Native<int>(kGetPlayerIndex);
}

Guid Player()
{
    return Native<Guid>(kGetPlayerPed, false);
}

bool Exists(const Guid& entity)
{
    return entity.Valid() && Native<bool>(kDoesEntityExist, entity);
}

uint64_t ModelOf(const Guid& entity)
{
    return Native<uint64_t>(kGetEntityModel, entity);
}

Place PlaceOf(const Guid& entity)
{
    return {Native<Vec3>(kGetEntityCoords, entity, false), Native<float>(kGetEntityHeading, entity)};
}

Guid VehicleOf(const Guid& ped)
{
    Guid vehicle = Native<Guid>(kGetVehiclePedIsUsing, ped, 0);
    return Exists(vehicle) ? vehicle : Guid{};
}

Guid AimedAt()
{
    alignas(16) Guid aimed;
    Native<bool>(kAimedAt, PlayerIndex(), reinterpret_cast<uint64_t>(&aimed));
    return Exists(aimed) ? aimed : Guid{};
}

std::optional<float> GroundAt(const Vec3& at)
{
    alignas(16) float ground[4] = {};
    return Native<int>(kGetGroundZ, at, 1, reinterpret_cast<uint64_t>(ground)) == 1 ? std::optional(ground[0]) : std::nullopt;
}

std::optional<Met> FirstOnWay(const Vec3& from, const Vec3& to)
{
    // The world, vehicles and objects; of these not what the player sits in, or has with them.
    constexpr int kStopsPeople = 1 | 2 | 16, kSeen = 2;
    Guid player = Player(), vehicle = VehicleOf(player);
    int look = Native<int>(kLookAlong, from, to, kStopsPeople, vehicle.Valid() ? vehicle : player, 0);
    // (The game keeps what was seen until it is asked for.)
    alignas(16) int any[4] = {};
    Met met;
    alignas(16) Guid what;
    int state = Native<int>(kGetWhatIsSeen, look, reinterpret_cast<uint64_t>(any), reinterpret_cast<uint64_t>(&met.at), reinterpret_cast<uint64_t>(&met.side),
        reinterpret_cast<uint64_t>(&what), false);
    return state == kSeen && any[0] ? std::optional(met) : std::nullopt;
}

std::vector<NearEntity> EntitiesNear(float within)
{
    std::vector<NearEntity> entities;
    Guid player = Player();
    Vec3 here = PlaceOf(player).at;
    // The game's numbers of its entity types.
    for (auto [type, kind] : {std::pair(2u, Kind::Vehicle), std::pair(3u, Kind::Ped), std::pair(4u, Kind::Object)})
    {
        std::vector<Nearby> found(std::max(WorldLiveCount(type), 0));
        found.resize(WorldNearby(type, Around{here.x, here.y, here.z, within}, found.data(), static_cast<int32_t>(found.size())));
        for (const Nearby& entity : found)
            if (entity.model && !(Guid{entity.handle.lo, entity.handle.hi} == player))
                entities.push_back({entity, kind, std::hypot(entity.x - here.x, entity.y - here.y, entity.z - here.z)});
    }
    std::sort(entities.begin(), entities.end(), [](const NearEntity& one, const NearEntity& other) { return one.distance < other.distance; });
    return entities;
}

Guid HandleOf(const NearEntity& there)
{
    ShviGuid handle = WorldHandle(there.entity);
    Guid entity{handle.lo, handle.hi};
    return Exists(entity) ? entity : Guid{};
}

void Delete(const Guid& entity, Kind kind)
{
    if (!Exists(entity))
        return;
    if (kind == Kind::Vehicle)
        MarkBeforeDelete(entity);
    Native(kSetMissionEntity, entity, true, true);
    alignas(16) Guid handle = entity;
    uint64_t pointer = reinterpret_cast<uint64_t>(&handle);
    Native(kind == Kind::Ped ? kDeletePed : kind == Kind::Vehicle ? kDeleteVehicle : kDeleteObject, pointer);
}

std::vector<Spawned>& SpawnedList()
{
    ForgetGone();
    return g_spawned;
}

void DropLateSpawns()
{
    g_drops++;
}

void Spawn(std::optional<Kind> wanted, const std::wstring& name, std::function<Place(Kind, uint64_t model)> place,
    std::function<void(const Guid&, Kind)> then, std::function<void()> failed, bool keepLate)
{
    struct State
    {
        int stage = 0;
        Kind kind = Kind::Object;
        HeldObject task;
        bool late = false;
        bool failed = false;
        int drops = 0;
        ULONGLONG since = GetTickCount64();
    };
    auto state = std::make_shared<State>();
    uint64_t model = ParseModel(name);
    auto fail = [state, failed]
    {
        if (!std::exchange(state->failed, true))
            failed();
    };
    PostJob([=]
    {
        ULONGLONG now = GetTickCount64();
        if (state->stage == 0)
        {
            if (!InGame(model))
            {
                ConsolePrint(Tone::Error, L"%s isn't a model in the game (model hash 0x%016llX).", name.c_str(), model);
                fail();
                return true;
            }
            state->kind = KindOfModel(model);
            if (wanted && state->kind != *wanted)
            {
                ConsolePrint(Tone::Error, L"%s is a %s model, not a %s.", name.c_str(), KindName(state->kind), KindName(*wanted));
                fail();
                return true;
            }
            state->stage = 1;
            state->since = now;
        }
        Native(kRequestModel, model, 0);
        if (state->stage == 1)
        {
            if (!Native<bool>(kHasModelLoaded, model) || !CanBuildThings())
            {
                if (now - state->since < 5000)
                    return false;
                ConsolePrint(Tone::Error, CanBuildThings() ? L"%s didn't load within 5 seconds." : L"The game's scripts can't build %s yet.",
                    name.c_str());
                Native(kModelNoLongerNeeded, model);
                fail();
                return true;
            }
            ForgetGone();
            Place to = place(state->kind, model);
            state->task.Hold(Create(state->kind, model, to.at, to.heading));
            if (!state->task.Place())
            {
                ConsolePrint(Tone::Error, L"The game refused to create %s.", name.c_str());
                Native(kModelNoLongerNeeded, model);
                fail();
                return true;
            }
            ModsLogLine(L"spawn: %s ordered, its task %s", name.c_str(), state->task.State().c_str());
            state->stage = 2;
            state->since = now;
            state->drops = g_drops;
            return false;
        }
        const wchar_t* why = nullptr;
        Guid entity = BuiltBy(state->task.Place(), model, why);
        if (entity.Valid())
        {
            ModsLogLine(L"spawn: %s built after %.1f s as %016llX%016llX, its task %s", name.c_str(), (now - state->since) / 1000.0, entity.high,
                entity.low, state->task.State().c_str());
            Native(kModelNoLongerNeeded, model);
            g_spawned.push_back({entity, state->kind});
            if (state->kind == Kind::Vehicle)
                MarkVehicle(entity);
            // (Nobody is put into a late vehicle.)
            if (state->drops != g_drops)
            {
                Delete(entity, state->kind);
                ConsolePrint(Tone::Text, L"%s was built only now and is gone again: clearspawned came first.", name.c_str());
                fail();
            }
            else if (state->late && !keepLate)
            {
                Delete(entity, state->kind);
                ConsolePrint(Tone::Text, L"%s was built too late and is gone again; try once more.", name.c_str());
                fail();
            }
            else if (state->late && state->kind != Kind::Object)
                ConsolePrint(Tone::Good, L"%s was built after all; dv and clearspawned know it.", name.c_str());
            else
                then(entity, state->kind);
            return true;
        }
        // (Watched for much longer than is waited for: built later and not on the list, it would stand there for good.)
        if (now - state->since >= 10000 && !state->late)
        {
            state->late = true;
            ModsLogLine(L"spawn: %s not built after 10 s: %s; its task %s", name.c_str(), why, state->task.State().c_str());
            ConsolePrint(Tone::Text, L"The game hasn't built %s yet: %s. It may still appear (or its files are missing).", name.c_str(), why);
            fail();
        }
        if (now - state->since < kLateSpawnMs)
            return false;
        ModsLogLine(L"spawn: %s given up: %s; its task %s", name.c_str(), why, state->task.State().c_str());
        ConsolePrint(Tone::Error, L"The game never built %s: %s (its files may be missing).", name.c_str(), why);
        Native(kModelNoLongerNeeded, model);
        fail();
        return true;
    }, kLateSpawnMs + 30000, [=]
    {
        ConsolePrint(Tone::Error, L"Spawning %s took too long.", name.c_str());
        fail();
    });
}
