// The console commands that use the game (larp_game_commands.h). Natives and their arguments as GTA VI's own scripts
// call them (game_scarlett_master 930.048.020). Entities built by a native come back through the task object it
// returns: the entity's handle appears at task +0x28 once the game has built it. The task has to be held until then
// (larp_objects.h).
#include "larp_game_commands.h"

#include <windows.h>

#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstddef>
#include <cstring>
#include <functional>
#include <memory>
#include <optional>

#include "../opensix_asi/mods_redirect.h"
#include "larp_console.h"
#include "larp_console_text.h"
#include "larp_marks.h"
#include "larp_names.h"
#include "larp_natives.h"
#include "larp_objects.h"
#include "larp_overlay.h"
#include "larp_script.h"

namespace
{
constexpr uint64_t kIsModelInCdimage = 0x8E930071290C4928ull, kIsModelValid = 0xF848F103C6D37271ull,
    kIsModelAPed = 0x292E82253C0F6216ull, kIsModelAVehicle = 0xD21824F5CAB09D98ull, kRequestModel = 0x9DB903CF05D701C5ull,
    kHasModelLoaded = 0x622A2E49ED7C4747ull, kModelNoLongerNeeded = 0xD742B065B5269106ull;
constexpr uint64_t kDoesEntityExist = 0xD1F0E9882BD42914ull, kGetEntityModel = 0x6DEF2C9A2589560Cull,
    kIsEntityAPed = 0xD225B15A307E896Eull, kIsEntityAVehicle = 0xA03313B33C26950Bull, kGetEntityCoords = 0x6C660BB25792A0F9ull,
    kGetEntityHeading = 0x91D0AAF83DCF226Aull, kGetForwardVector = 0xA44F6468DBED263Full, kSetEntityCoords = 0xF9F5FD94F97BC258ull,
    kSetEntityHeading = 0xBA3B9AE430D463F9ull, kSetEntityRotation = 0x0121BBE16337CEB2ull, kSetEntityVelocity = 0x91692E90E3664484ull,
    kSetCollision = 0xF6BAC47309907DF6ull, kFreezePosition = 0x294E68AB82610485ull, kSetVisible = 0x37B27ED0E86B4B03ull,
    kActivatePhysics = 0x0F1DF8CF8EFCEE52ull, kSetMissionEntity = 0xF7D1A79123E63D77ull,
    kSetEntityCoordsNoOffset = 0x53E25C7ADC65CCAEull, kGetModelDimensions = 0x2FAB58182347222Aull, kGetGroundZ = 0xE1CEBD1DD4CBAE05ull;
constexpr uint64_t kGetPlayersLastVehicle = 0xF4F4E615D069188Dull;
constexpr uint64_t kDeletePed = 0x066C9A3A33F10EBFull, kDeleteObject = 0x78DD3D9C6CE6EBD9ull, kDeleteVehicle = 0x73B58F071DF56F62ull;
constexpr uint64_t kGetPlayerPed = 0x2DFE46C8D8A0DAA1ull, kGetPlayerIndex = 0x26A8372BB81C7A4Full,
    kChangePlayerPed = 0x0AB768C90340657Cull, kGetVehiclePedIsUsing = 0xE5D157829F6B52FEull,
    kSetPedIntoVehicle = 0x61E3F9C208A4F29Dull, kSetPedGravity = 0x495269F5600BB849ull, kSetPedCanRagdoll = 0xA95AB1D54ED7C88Full,
    kInFreeFall = 0xF0E3EDFF82317425ull, kSkyDive = 0x1AC94F5F9FE8C930ull, kClearPedTasks = 0xE9500D321E10C3EDull;
constexpr uint64_t kSetInvincible = 0x3BD903475A3C78C9ull, kSetProofs = 0x9076F4470511F663ull, kSetHealth = 0x742054EA53D89812ull,
    kGetMaxHealth = 0x92E8F3C3EA28A89Full;
constexpr uint64_t kSetVehicleFixed = 0x562E51A9867EED7Dull, kSetVehicleFixed2 = 0xE645C63385285F13ull,
    kSetVehicleLights = 0x6AD351829D60F5F1ull, kSetVehicleExtra = 0xADABD80B915ED8C2ull,
    kSetVehicleDoorOpen = 0x5B98DBEDAAF31C6Dull, kSetVehicleDoorsShut = 0xA4EE0DA55B00329Bull, kGetNumberOfVehicleDoors = 0x187C68171888220Cull;
constexpr uint64_t kCreatePed = 0xC3A8018F37C83A00ull, kCreateObject = 0x62D7F2A8EC299D67ull, kCreateVehicle = 0xE964952958DEF7B3ull;
constexpr uint64_t kRequestAnimDict = 0xCDE06B4B579D5D52ull, kHasAnimDictLoaded = 0xFF64BF35D8009017ull,
    kTaskPlayAnim = 0xB818030E885E113Aull, kAimedAt = 0xF47CF152597E83EEull, kCamRotation = 0x7A22D9359FD97A42ull,
    kGameTimer = 0x582C0998B0981713ull, kDisableControl = 0xF863094301664992ull;
constexpr uint64_t kStartTeleport = 0xA12259A42077DD3Aull, kUpdateTeleport = 0x8D34043E3C6231B9ull,
    kTeleportActive = 0x787C014AF7A11514ull, kStopTeleport = 0xB99FE417F7A7479Eull, kIsWaypointActive = 0x3954A11BDFD4E440ull,
    kWaypointCoords = 0x3C0878C4D64CF2F8ull;
constexpr uint64_t kSetClock = 0x04D21127C5AD3A60ull, kPauseClock = 0x6D40C881B2E5A6F3ull, kSetWeather = 0x01F6A4A5A6E8B0E5ull,
    kClearWeatherPersist = 0xECE1B51627A201A3ull, kClearOverrideWeather = 0x9001C33C7F5C670Eull, kWeatherLock = 0x247EEB5028B53208ull;

// The class of the task object each building native returns, a type id of the game's "native" script module.
constexpr int kPedTask = 1303, kObjectTask = 1443, kVehicleTask = 2810, kAnimParams = 32;
constexpr int kAllProofs = 0xBF;
constexpr unsigned kLateSpawnMs = 600000;
constexpr float kRadians = 3.14159265f / 180.0f, kPlayerHeight = 1.0f;
// The game's frontend sound dispatcher, (event hash, sound set name, false), checked byte for byte.
constexpr size_t kPlaySoundRva = 0x43DD870;
constexpr uint8_t kPlaySound[] = {0x56, 0x53, 0x48, 0x83, 0xec, 0x38, 0x89, 0xce, 0x31, 0xc9, 0x44, 0x89, 0xc3, 0xe8, 0xfe, 0x48, 0xbe,
    0x00, 0x48, 0x8d, 0x0d, 0xc7, 0x5b, 0x76, 0x06, 0x89, 0xf2, 0x41, 0x89, 0xc0, 0x41, 0x89, 0xd9, 0xc7, 0x44, 0x24, 0x28, 0x00, 0x00,
    0xc8, 0xc2, 0xc6, 0x44, 0x24, 0x20, 0x00, 0xe8, 0xbd, 0xb4, 0x94, 0xfd, 0x90, 0x48, 0x83, 0xc4, 0x38, 0x5b, 0x5e, 0xc3};

struct NamedWeather
{
    const wchar_t* name;
    uint32_t hash;
};

constexpr NamedWeather kWeathers[] = {{L"sunny", 0x614A1F91}, {L"clear", 0x36A83D84}, {L"clouds", 0x30FDAF5C},
    {L"overcast", 0xBB898D2D}, {L"darkovercast", 0x19D4F1D9}, {L"misty", 0x5974E8E5}, {L"fog", 0xD61BDE01},
    {L"drizzle", 0x995C7F44}, {L"shower", 0xE72679D5}, {L"rain", 0x54A69840}, {L"thunder", 0xB677829F},
    {L"thunderstorm", 0x7C1C4A13}, {L"hurricane", 0x320D0951}, {L"sandstorm", 0xB17F6111}};

enum class Kind
{
    Ped,
    Vehicle,
    Object,
};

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

struct Spawned
{
    Guid entity;
    Kind kind;
};

// Script thread only.
std::vector<Spawned> g_spawned;
// Counts clearspawned: what was asked for before one and is built after it goes again.
int g_clears = 0;
Guid g_original;
Guid g_standIn;
Guid g_noclipEntity;
bool g_noclipVehicle;
int g_noclipLast;
int g_nextDive;
ULONGLONG g_godAt;

std::atomic<bool> g_god;
std::atomic<bool> g_godApplied;
std::atomic<bool> g_noclip;
std::atomic<bool> g_clockPaused;
std::atomic<bool> g_weatherLocked;

bool GameNow()
{
    std::wstring why;
    if (GameReady(why))
        return true;
    ConsolePrint(Tone::Error, L"That needs the game, which isn't ready: %s.", why.c_str());
    return false;
}

Guid Player()
{
    return Native<Guid>(kGetPlayerPed, false);
}

int PlayerIndex()
{
    return Native<int>(kGetPlayerIndex);
}

bool Exists(const Guid& entity)
{
    return entity.Valid() && Native<bool>(kDoesEntityExist, entity);
}

Guid VehicleOf(const Guid& ped)
{
    Guid vehicle = Native<Guid>(kGetVehiclePedIsUsing, ped, 0);
    return Exists(vehicle) ? vehicle : Guid{};
}

uint64_t ModelOf(const Guid& entity)
{
    return Native<uint64_t>(kGetEntityModel, entity);
}

uint64_t ParseModel(const std::wstring& word)
{
    if (word.size() > 2 && word[0] == L'0' && (word[1] == L'x' || word[1] == L'X'))
        return wcstoull(word.c_str() + 2, nullptr, 16);
    return ModelHash(ToUtf8(word));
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

bool OnOff(const Args& args, bool current, bool& value)
{
    if (args.empty())
        value = !current;
    else if (SameText(args[0], L"on") || args[0] == L"1")
        value = true;
    else if (SameText(args[0], L"off") || args[0] == L"0")
        value = false;
    else
    {
        ConsolePrint(Tone::Error, L"Say on or off.");
        return false;
    }
    return true;
}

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

// How far the bottom of `model` is above its origin (negative when it reaches below).
float BottomOf(uint64_t model)
{
    Vec3 low, high;
    Native(kGetModelDimensions, model, reinterpret_cast<uint64_t>(&low), reinterpret_cast<uint64_t>(&high));
    return low.z;
}

// Stands a new object on the ground at `at` (at the player's feet's height where no ground is found), turned as the
// player, and holds it there: the steps Nenyoo takes, whose props stop the player (those left as the native built them
// didn't).
void PlaceObject(const Guid& object, uint64_t model, Vec3 at)
{
    Guid player = Player();
    alignas(16) float ground[4] = {};
    Vec3 above = at;
    above.z += 3.0f;
    if (Native<int>(kGetGroundZ, above, 1, reinterpret_cast<uint64_t>(ground)) != 1)
        ground[0] = at.z + BottomOf(ModelOf(player));
    at.z = ground[0] - BottomOf(model);
    Native(kFreezePosition, object, true);
    Native(kSetEntityHeading, object, Native<float>(kGetEntityHeading, player));
    Native(kSetEntityCoordsNoOffset, object, at, true, false, false, 0.0f);
}

// How much higher than the player's own place (about kPlayerHeight over the ground) a vehicle is put for its underside to
// be clear of the ground: an airliner's wheels are metres below its origin, and jet2 was built sitting on its belly.
float VehicleLift(uint64_t model)
{
    return std::clamp(-BottomOf(model) - kPlayerHeight, 0.0f, 20.0f);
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

// Spawns `name` in front of the player, of `wanted` kind (any kind when there is none); `then` runs (script thread)
// with the new entity and its kind. One built only after the wait stays where it is, or goes again without `keepLate`.
void Spawn(std::optional<Kind> wanted, const std::wstring& name, std::function<void(const Guid&, Kind)> then, bool keepLate = true)
{
    struct State
    {
        int stage = 0;
        Kind kind = Kind::Object;
        HeldObject task;
        Vec3 at;
        bool late = false;
        int clears = 0;
        ULONGLONG since = GetTickCount64();
    };
    auto state = std::make_shared<State>();
    uint64_t model = ParseModel(name);
    PostJob([=]
    {
        ULONGLONG now = GetTickCount64();
        if (state->stage == 0)
        {
            if (!Native<bool>(kIsModelInCdimage, model) && !Native<bool>(kIsModelValid, model))
            {
                ConsolePrint(Tone::Error, L"%s isn't a model in the game (model hash 0x%016llX).", name.c_str(), model);
                return true;
            }
            state->kind = KindOfModel(model);
            if (wanted && state->kind != *wanted)
            {
                ConsolePrint(Tone::Error, L"%s is a %s model, not a %s.", name.c_str(), KindName(state->kind), KindName(*wanted));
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
                return true;
            }
            ForgetGone();
            Guid player = Player();
            Vec3 at = Native<Vec3>(kGetEntityCoords, player, false);
            Vec3 forward = Native<Vec3>(kGetForwardVector, player);
            float distance = state->kind == Kind::Vehicle ? 5.0f : 2.0f;
            at.x += forward.x * distance;
            at.y += forward.y * distance;
            if (state->kind == Kind::Vehicle)
                at.z += VehicleLift(model);
            state->at = at;
            state->task.Hold(Create(state->kind, model, at, Native<float>(kGetEntityHeading, player)));
            if (!state->task.Place())
            {
                ConsolePrint(Tone::Error, L"The game refused to create %s.", name.c_str());
                Native(kModelNoLongerNeeded, model);
                return true;
            }
            ModsLogLine(L"spawn: %s ordered, its task %s", name.c_str(), state->task.State().c_str());
            state->stage = 2;
            state->since = now;
            state->clears = g_clears;
            return false;
        }
        const wchar_t* why = nullptr;
        Guid entity = BuiltBy(state->task.Place(), model, why);
        if (entity.Valid())
        {
            ModsLogLine(L"spawn: %s built after %.1f s as %016llX%016llX, its task %s", name.c_str(), (now - state->since) / 1000.0, entity.high,
                entity.low, state->task.State().c_str());
            if (state->kind == Kind::Object)
                PlaceObject(entity, model, state->at);
            Native(kModelNoLongerNeeded, model);
            g_spawned.push_back({entity, state->kind});
            if (state->kind == Kind::Vehicle)
                MarkVehicle(entity);
            // (Nobody is put into a late vehicle.)
            if (state->clears != g_clears)
            {
                Delete(entity, state->kind);
                ConsolePrint(Tone::Text, L"%s was built only now and is gone again: clearspawned came first.", name.c_str());
            }
            else if (state->late && !keepLate)
            {
                Delete(entity, state->kind);
                ConsolePrint(Tone::Text, L"%s was built too late and is gone again; try once more.", name.c_str());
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
        }
        if (now - state->since < kLateSpawnMs)
            return false;
        ModsLogLine(L"spawn: %s given up: %s; its task %s", name.c_str(), why, state->task.State().c_str());
        ConsolePrint(Tone::Error, L"The game never built %s: %s (its files may be missing).", name.c_str(), why);
        Native(kModelNoLongerNeeded, model);
        return true;
    }, kLateSpawnMs + 30000, [name] { ConsolePrint(Tone::Error, L"Spawning %s took too long.", name.c_str()); });
}

// `empty`: the player isn't put into a vehicle.
void SpawnCommand(std::optional<Kind> wanted, const Args& args, bool empty = false)
{
    if (!GameNow())
        return;
    std::wstring name = args[0];
    Spawn(wanted, name, [name, empty](const Guid& entity, Kind kind)
    {
        if (kind == Kind::Vehicle && !empty)
            Native(kSetPedIntoVehicle, Player(), entity, -1);
        ConsolePrint(Tone::Good, L"Spawned %s.", name.c_str());
    });
}

// Runs `work` once on the script thread.
void Once(std::function<void()> work)
{
    PostJob([work]
    {
        work();
        return true;
    });
}

void Hide(const Guid& ped, bool hidden)
{
    Native(kSetVisible, ped, !hidden);
    Native(kSetCollision, ped, !hidden, !hidden, false);
    Native(kFreezePosition, ped, hidden);
}

bool SwitchTo(const Guid& ped)
{
    Native<bool>(kChangePlayerPed, PlayerIndex(), ped, false, true, 0);
    return Player() == ped;
}

void ReleaseNoclip()
{
    if (!g_noclipEntity.Valid())
        return;
    if (Exists(g_noclipEntity))
    {
        Native(kSetCollision, g_noclipEntity, true, true, false);
        if (g_noclipVehicle)
            Native(kFreezePosition, g_noclipEntity, false);
        else
        {
            Native(kSetPedGravity, g_noclipEntity, 1);
            Native(kSetPedCanRagdoll, g_noclipEntity, 1);
        }
    }
    g_noclipEntity = {};
}

// A vehicle is frozen without collision and placed each frame; the player on foot is never placed or frozen (that
// broke the game's parallel ped and physics jobs): without collision or gravity, in a sky dive, it follows a velocity.
void GrabNoclip(const Guid& entity, bool vehicle)
{
    g_noclipEntity = entity;
    g_noclipVehicle = vehicle;
    Native(kSetCollision, entity, false, true, false);
    if (vehicle)
        Native(kFreezePosition, entity, true);
    else
    {
        Native(kSetPedGravity, entity, 0);
        Native(kSetPedCanRagdoll, entity, 0);
        g_nextDive = 0;
    }
}

bool KeyDown(int vk)
{
    return (GetAsyncKeyState(vk) & 0x8000) != 0;
}

void NoclipFrame()
{
    if (!g_noclip.load() && !g_noclipEntity.Valid())
        return;
    Guid player = Player();
    if (!g_noclip.load() || !player.Valid())
    {
        ReleaseNoclip();
        return;
    }
    Guid vehicle = VehicleOf(player);
    Guid target = vehicle.Valid() ? vehicle : player;
    if (!(target == g_noclipEntity))
    {
        ReleaseNoclip();
        GrabNoclip(target, vehicle.Valid());
    }
    for (const char* control : {"INPUT_MOVE_UP_ONLY", "INPUT_MOVE_DOWN_ONLY", "INPUT_MOVE_LEFT_ONLY", "INPUT_MOVE_RIGHT_ONLY", "INPUT_MOVE_LR",
             "INPUT_MOVE_UD", "INPUT_JUMP", "INPUT_SPRINT", "INPUT_DUCK", "INPUT_COVER", "INPUT_VEH_ACCELERATE", "INPUT_VEH_BRAKE",
             "INPUT_VEH_MOVE_LR", "INPUT_VEH_MOVE_UD", "INPUT_VEH_HANDBRAKE"})
        Native(kDisableControl, 0, static_cast<int>(Joaat(control)), true);
    int now = Native<int>(kGameTimer);
    float seconds = static_cast<float>(std::clamp(now - g_noclipLast, 0, 100)) / 1000.0f;
    g_noclipLast = now;
    bool keys = GetForegroundWindow() == GameWindow() && !ConsoleOpen();
    auto axis = [&](int plus, int minus) { return keys ? (KeyDown(plus) ? 1.0f : 0.0f) - (KeyDown(minus) ? 1.0f : 0.0f) : 0.0f; };
    float forward = axis('W', 'S'), right = axis('D', 'A'), up = keys ? (KeyDown(VK_SPACE) ? 1.0f : 0.0f) - (KeyDown(VK_LCONTROL) ? 1.0f : 0.0f) : 0.0f;
    float speed = 12.0f * (keys && KeyDown(VK_LSHIFT) ? 4.0f : 1.0f) * (keys && KeyDown(VK_LMENU) ? 0.25f : 1.0f);
    Vec3 rotation = Native<Vec3>(kCamRotation, 2);
    float cp = std::cos(rotation.x), sp = std::sin(rotation.x), cy = std::cos(rotation.z), sy = std::sin(rotation.z);
    Vec3 velocity{(-sy * cp * forward + cy * right) * speed, (cy * cp * forward + sy * right) * speed, (sp * forward + up) * speed};
    if (g_noclipVehicle)
    {
        if (forward != 0 || right != 0 || up != 0)
        {
            Vec3 at = Native<Vec3>(kGetEntityCoords, target, false);
            Native(kSetEntityCoords, target, Vec3{at.x + velocity.x * seconds, at.y + velocity.y * seconds, at.z + velocity.z * seconds},
                true, false, false, false, 0.0f);
        }
        Native(kSetEntityRotation, target, Vec3{0, 0, rotation.z}, 2, true);
        return;
    }
    if (!Native<bool>(kInFreeFall, target) && now >= g_nextDive)
    {
        Native(kSkyDive, target, 1);
        g_nextDive = now + 1000;
    }
    Native(kActivatePhysics, target);
    Native(kSetEntityVelocity, target, velocity);
    Native(kSetEntityHeading, target, rotation.z);
}

void GodFrame()
{
    bool god = g_god.load();
    if (!god && !g_godApplied.load())
        return;
    ULONGLONG now = GetTickCount64();
    if (god && g_godApplied.load() && now - g_godAt < 1000)
        return;
    Guid player = Player();
    Native(kSetInvincible, player, god);
    Native(kSetProofs, player, god ? kAllProofs : 0, false);
    g_godApplied = god;
    g_godAt = now;
}

// The vehicle the player is in, for a command that needs one (script thread); prints why not otherwise.
Guid CurrentVehicle()
{
    Guid vehicle = VehicleOf(Player());
    if (!vehicle.Valid())
        ConsolePrint(Tone::Error, L"Get in a vehicle first.");
    return vehicle;
}

void Teleport(Vec3 to, bool waypoint)
{
    struct State
    {
        bool started = false;
    };
    auto state = std::make_shared<State>();
    PostJob([=]() mutable
    {
        if (!state->started)
        {
            if (waypoint)
            {
                if (!Native<bool>(kIsWaypointActive))
                {
                    ConsolePrint(Tone::Error, L"Set a waypoint on the map first.");
                    return true;
                }
                to = Native<Vec3>(kWaypointCoords);
            }
            Native(kStartTeleport, PlayerIndex(), to, Native<float>(kGetEntityHeading, Player()), 1, 1, 1, 0, 0, 1);
            state->started = true;
            return false;
        }
        if (!Native<bool>(kUpdateTeleport, PlayerIndex(), 0))
            return false;
        Vec3 at = Native<Vec3>(kGetEntityCoords, Player(), false);
        ConsolePrint(Tone::Good, L"Teleported to %.1f %.1f %.1f.", at.x, at.y, at.z);
        return true;
    }, 20000, []
    {
        if (Native<bool>(kTeleportActive))
            Native(kStopTeleport);
        ConsolePrint(Tone::Error, L"The teleport didn't finish within 20 seconds.");
    });
}

void CopyText(const std::wstring& text)
{
    if (!OpenClipboard(nullptr))
        return;
    EmptyClipboard();
    if (HGLOBAL memory = GlobalAlloc(GMEM_MOVEABLE, (text.size() + 1) * sizeof(wchar_t)))
    {
        std::memcpy(GlobalLock(memory), text.c_str(), (text.size() + 1) * sizeof(wchar_t));
        GlobalUnlock(memory);
        if (!SetClipboardData(CF_UNICODETEXT, memory))
            GlobalFree(memory);
    }
    CloseClipboard();
}

bool ParseFloat(const std::wstring& word, float& value)
{
    wchar_t* end = nullptr;
    value = wcstof(word.c_str(), &end);
    return end && *end == 0 && end != word.c_str();
}
} // namespace

void ModelCommand(const Args& args)
{
    if (!GameNow())
        return;
    std::wstring name = args[0];
    uint64_t model = ParseModel(name);
    Once([name, model]
    {
        bool inGame = Native<bool>(kIsModelInCdimage, model), valid = Native<bool>(kIsModelValid, model);
        const Name* known = FindModel(model);
        std::wstring source = known && !known->source.empty() ? L", " + known->source : L"";
        if (!inGame && !valid)
            ConsolePrint(Tone::Error, L"%s (0x%016llX) isn't in the game%s.", name.c_str(), model,
                known && !known->source.empty() ? L" though OpenSix lists it: is mods support installed and the game restarted?" : L"");
        else
            ConsolePrint(Tone::Good, L"%s (0x%016llX) is a %s model%s.", name.c_str(), model, KindName(KindOfModel(model)), source.c_str());
    });
}

void VehicleCommand(const Args& args)
{
    bool empty = args.size() > 1 && SameText(args[1], L"empty");
    if (args.size() > 1 && !empty)
    {
        ConsolePrint(Tone::Error, L"veh <model> [empty]");
        return;
    }
    SpawnCommand(Kind::Vehicle, args, empty);
}

void PedCommand(const Args& args)
{
    SpawnCommand(Kind::Ped, args);
}

// Prints where a loose object is once a second for ten seconds: one that rests, one that falls through the ground and
// one the game deletes look the same once they are out of sight.
void WatchFall(const Guid& object, const std::wstring& name)
{
    constexpr int kSeconds = 10;
    ULONGLONG start = GetTickCount64();
    uint64_t model = ModelOf(object);
    int second = 0;
    PostJob([=]() mutable
    {
        if (GetTickCount64() - start < second * 1000ull)
            return false;
        // The game gives a deleted object's handle to another one.
        if (!Exists(object) || ModelOf(object) != model)
        {
            ConsolePrint(Tone::Error, L"%s: gone after %d s.", name.c_str(), second);
            return true;
        }
        Vec3 at = Native<Vec3>(kGetEntityCoords, object, false);
        ConsolePrint(Tone::Text, L"%s: %d s, at %.2f %.2f %.2f", name.c_str(), second, at.x, at.y, at.z);
        return second++ == kSeconds;
    }, (kSeconds + 5) * 1000);
}

void ObjectCommand(const Args& args)
{
    bool loose = args.size() > 1 && SameText(args[1], L"loose");
    if (args.size() > 1 && !loose)
    {
        ConsolePrint(Tone::Error, L"obj <model> [loose]");
        return;
    }
    if (!GameNow())
        return;
    std::wstring name = args[0];
    Spawn(Kind::Object, name, [name, loose](const Guid& entity, Kind)
    {
        if (loose)
        {
            Native(kFreezePosition, entity, false);
            Native(kActivatePhysics, entity);
            WatchFall(entity, name);
        }
        ConsolePrint(Tone::Good, L"Spawned %s.", name.c_str());
    });
}

void SpawnAnyCommand(const Args& args)
{
    SpawnCommand(std::nullopt, args);
}

void DeleteCommand(const Args&)
{
    if (!GameNow())
        return;
    struct State
    {
        Spawned target;
        uint64_t model = 0;
        std::wstring name;
        bool remembered = false;
        ULONGLONG since = 0;
    };
    auto state = std::make_shared<State>();
    PostJob([state]
    {
        if (!state->since)
        {
            ForgetGone();
            if (Guid vehicle = VehicleOf(Player()); vehicle.Valid())
            {
                state->target = {vehicle, Kind::Vehicle};
                state->name = L"vehicle you were in";
            }
            else if (!g_spawned.empty())
            {
                state->target = g_spawned.back();
                state->name = std::wstring(L"last ") + KindName(state->target.kind) + L" you spawned";
            }
            else
            {
                ConsolePrint(Tone::Error, L"Nothing to delete: you aren't in a vehicle and nothing you spawned is left.");
                return true;
            }
            state->model = ModelOf(state->target.entity);
            state->remembered = state->target.kind == Kind::Vehicle && RememberedByGame(state->target.entity);
            Delete(state->target.entity, state->target.kind);
            state->since = GetTickCount64();
        }
        if (GetTickCount64() - state->since < 1000)
            return false;
        // What the game kept stays on the list, to be deleted another time.
        if (Exists(state->target.entity) && ModelOf(state->target.entity) == state->model)
            ConsolePrint(Tone::Error, L"The %s is still there: the game kept it. Try again.", state->name.c_str());
        else
        {
            std::erase_if(g_spawned, [&](const Spawned& spawned) { return spawned.entity == state->target.entity; });
            ConsolePrint(Tone::Good, L"Deleted the %s.", state->name.c_str());
            if (state->remembered)
                ConsolePrint(Tone::Text, L"The game remembers this vehicle and may bring it back within a minute.");
        }
        return true;
    });
}

void ClearSpawnedCommand(const Args&)
{
    if (!GameNow())
        return;
    struct State
    {
        std::vector<std::pair<Spawned, uint64_t>> asked;   // with its model
        ULONGLONG since = 0;
    };
    auto state = std::make_shared<State>();
    PostJob([state]
    {
        if (!state->since)
        {
            for (const Spawned& spawned : g_spawned)
                if (Exists(spawned.entity) && !(spawned.entity == g_standIn))
                {
                    state->asked.push_back({spawned, ModelOf(spawned.entity)});
                    Delete(spawned.entity, spawned.kind);
                }
            g_spawned.clear();
            g_clears++;
            state->since = GetTickCount64();
        }
        if (GetTickCount64() - state->since < 1000)
            return false;
        // What the game kept goes back on the list, to be deleted another time (not a new entity with a gone one's handle).
        int kept = 0;
        for (const auto& [spawned, model] : state->asked)
            if (Exists(spawned.entity) && !Claimed(spawned.entity) && ModelOf(spawned.entity) == model)
            {
                g_spawned.push_back(spawned);
                kept++;
            }
        ConsolePrint(Tone::Good, L"Deleted %d spawned thing(s).", static_cast<int>(state->asked.size()) - kept);
        if (kept)
            ConsolePrint(Tone::Error, L"%d still there: get in and use dv, or try again.", kept);
        return true;
    });
}

void SetModelCommand(const Args& args)
{
    if (!GameNow())
        return;
    if (args.empty())
    {
        Once([]
        {
            if (!Exists(g_original))
            {
                ConsolePrint(Tone::Error, L"You are playing as yourself already.");
                return;
            }
            Vec3 at = Native<Vec3>(kGetEntityCoords, Player(), false);
            Native(kSetEntityCoords, g_original, at, true, false, false, false, 0.0f);
            Hide(g_original, false);
            if (!SwitchTo(g_original))
            {
                Hide(g_original, true);
                ConsolePrint(Tone::Error, L"The game didn't switch you back.");
                return;
            }
            ForgetOutfit(g_standIn);
            Delete(g_standIn, Kind::Ped);
            g_original = g_standIn = {};
            ConsolePrint(Tone::Good, L"You are yourself again.");
        });
        return;
    }
    std::wstring name = args[0];
    Spawn(Kind::Ped, name, [name](const Guid& ped, Kind)
    {
        Guid player = Player();
        if (!SwitchTo(ped))
        {
            Delete(ped, Kind::Ped);
            ConsolePrint(Tone::Error, L"The game didn't let you play as %s.", name.c_str());
            return;
        }
        if (player == g_standIn)
        {
            ForgetOutfit(g_standIn);
            Delete(g_standIn, Kind::Ped);
        }
        else
        {
            g_original = player;
            Hide(g_original, true);
        }
        g_standIn = ped;
        ConsolePrint(Tone::Good, L"You are %s now (setmodel alone switches back).", name.c_str());
    }, false);
}

void AnimCommand(const Args& args)
{
    if (!GameNow())
        return;
    std::wstring dictionary = args[0], clip = args[1];
    bool loop = args.size() > 2 && SameText(args[2], L"loop");
    uint32_t dictionaryHash = Joaat(ToUtf8(dictionary)), clipHash = Joaat(ToUtf8(clip));
    PostJob([=]
    {
        Native(kRequestAnimDict, static_cast<int>(dictionaryHash));
        if (!Native<bool>(kHasAnimDictLoaded, static_cast<int>(dictionaryHash)) || !CanBuildThings())
            return false;
        void* params = NewScriptObject(kAnimParams);
        if (!params)
        {
            ConsolePrint(Tone::Error, L"The game's animation request couldn't be made.");
            return true;
        }
        SetScriptField<uint32_t>(params, 0x00, dictionaryHash);
        SetScriptField<uint32_t>(params, 0x04, clipHash);
        SetScriptField<float>(params, 0x08, 0.0f);    // start phase
        SetScriptField<float>(params, 0x0C, 1.0f);    // rate
        SetScriptField<float>(params, 0x10, 1.0f);
        SetScriptField<float>(params, 0x18, 0.125f);  // blend in and out, in seconds
        SetScriptField<float>(params, 0x1C, 0.125f);
        SetScriptField<int32_t>(params, 0x20, -1);    // the whole clip
        SetScriptField<uint64_t>(params, 0x30, loop ? 1 : 0);
        SetScriptField<int32_t>(params, 0x38, 0);     // straight to the ped, past the script ownership checks
        SetScriptField<int32_t>(params, 0x40, 0);     // whole body
        SetScriptField<float>(params, 0x48, -1.0f);
        Native(kTaskPlayAnim, Player(), reinterpret_cast<uint64_t>(ScriptObjectArg(params)));
        ConsolePrint(Tone::Good, L"Playing %s / %s%s.", dictionary.c_str(), clip.c_str(), loop ? L" (looping)" : L"");
        return true;
    }, 12000, [dictionary] { ConsolePrint(Tone::Error, L"The animation dictionary %s didn't load (is it in the game?).", dictionary.c_str()); });
}

void StopAnimCommand(const Args&)
{
    if (!GameNow())
        return;
    Once([]
    {
        Native(kClearPedTasks, Player(), false, uint64_t(0));
        ConsolePrint(Tone::Good, L"Stopped.");
    });
}

void SoundCommand(const Args& args)
{
    if (!GameNow())
        return;
    if (GameSize() < kPlaySoundRva + sizeof(kPlaySound) || std::memcmp(GameBase() + kPlaySoundRva, kPlaySound, sizeof(kPlaySound)) != 0)
    {
        ConsolePrint(Tone::Error, L"This game build's sound player isn't the one the console knows.");
        return;
    }
    auto play = reinterpret_cast<void (*)(uint32_t, const char*, bool)>(GameBase() + kPlaySoundRva);
    uint32_t event = Joaat(ToUtf8(args[0]));
    std::string soundSet = ToUtf8(args[1]);
    std::wstring label = args[0];
    Once([=]
    {
        play(event, soundSet.c_str(), false);
        ConsolePrint(Tone::Good, L"Played %s.", label.c_str());
    });
}

void InfoCommand(const Args&)
{
    if (!GameNow())
        return;
    Once([]
    {
        Guid player = Player();
        alignas(16) Guid aimed;
        Native<bool>(kAimedAt, PlayerIndex(), reinterpret_cast<uint64_t>(&aimed));
        Guid entity = Exists(aimed) ? aimed : VehicleOf(player);
        if (!entity.Valid())
        {
            ConsolePrint(Tone::Error, L"Aim at something with a weapon (or get in a vehicle) first.");
            return;
        }
        uint64_t model = ModelOf(entity);
        const Name* known = FindModel(model);
        Vec3 at = Native<Vec3>(kGetEntityCoords, entity, false);
        ConsolePrint(Tone::Good, L"%s %s, model 0x%016llX%s%s, at %.2f %.2f %.2f, heading %.1f", entity == aimed ? L"Aiming at a" : L"In a",
            KindName(KindOfEntity(entity)), model, known ? (L" (" + known->name + L")").c_str() : L"",
            known && !known->source.empty() ? (L", " + known->source).c_str() : L"", at.x, at.y, at.z,
            Native<float>(kGetEntityHeading, entity) / kRadians);
    });
}

void TeleportCommand(const Args& args)
{
    if (!GameNow())
        return;
    if (SameText(args[0], L"wp") || SameText(args[0], L"waypoint"))
    {
        Teleport({}, true);
        return;
    }
    Vec3 to;
    if (args.size() < 3 || !ParseFloat(args[0], to.x) || !ParseFloat(args[1], to.y) || !ParseFloat(args[2], to.z))
    {
        ConsolePrint(Tone::Error, L"Use: tp <x> <y> <z>, or tp wp");
        return;
    }
    Teleport(to, false);
}

void PositionCommand(const Args&)
{
    if (!GameNow())
        return;
    Once([]
    {
        Guid player = Player();
        Vec3 at = Native<Vec3>(kGetEntityCoords, player, false);
        wchar_t text[96];
        swprintf_s(text, L"%.2f %.2f %.2f", at.x, at.y, at.z);
        CopyText(text);
        ConsolePrint(Tone::Good, L"%s, heading %.1f (copied)", text, Native<float>(kGetEntityHeading, player) / kRadians);
    });
}

void TimeCommand(const Args& args)
{
    if (!GameNow())
        return;
    int hour = _wtoi(args[0].c_str()), minute = args.size() > 1 ? _wtoi(args[1].c_str()) : 0;
    if (hour < 0 || hour > 23 || minute < 0 || minute > 59)
    {
        ConsolePrint(Tone::Error, L"Use: time <hour 0-23> [minute 0-59]");
        return;
    }
    Once([hour, minute]
    {
        Native(kSetClock, hour, minute, 0, 0);
        ConsolePrint(Tone::Good, L"It is %02d:%02d.", hour, minute);
    });
}

void FreezeTimeCommand(const Args& args)
{
    bool on = false;
    if (!GameNow() || !OnOff(args, g_clockPaused.load(), on))
        return;
    g_clockPaused = on;
    Once([on]
    {
        Native(kPauseClock, on, 0);
        ConsolePrint(Tone::Good, on ? L"The clock is stopped." : L"The clock runs again.");
    });
}

void WeatherCommand(const Args& args)
{
    if (!GameNow())
        return;
    std::wstring word = args[0];
    uint32_t hash = Joaat(ToUtf8(word));
    for (const NamedWeather& weather : kWeathers)
        if (SameText(word, weather.name))
            hash = weather.hash;
    if (word.size() > 2 && word[0] == L'0' && (word[1] == L'x' || word[1] == L'X'))
        hash = static_cast<uint32_t>(wcstoul(word.c_str() + 2, nullptr, 16));
    Once([hash, word]
    {
        Native(kSetWeather, static_cast<int>(hash), true, true, false, 0.0f, 2, false);
        ConsolePrint(Tone::Good, L"Weather: %s.", word.c_str());
    });
}

void FreezeWeatherCommand(const Args& args)
{
    bool on = false;
    if (!GameNow() || !OnOff(args, g_weatherLocked.load(), on))
        return;
    g_weatherLocked = on;
    Once([on]
    {
        if (!on)
        {
            Native(kClearWeatherPersist);
            Native(kClearOverrideWeather);
        }
        Native(kWeatherLock, on);
        ConsolePrint(Tone::Good, on ? L"The weather stays as it is." : L"The weather changes again.");
    });
}

void GodCommand(const Args& args)
{
    bool on = false;
    if (!GameNow() || !OnOff(args, g_god.load(), on))
        return;
    g_god = on;
    ConsolePrint(Tone::Good, on ? L"God mode on." : L"God mode off.");
}

void HealCommand(const Args&)
{
    if (!GameNow())
        return;
    Once([]
    {
        Guid player = Player();
        Native(kSetHealth, player, Native<int>(kGetMaxHealth, player, uint64_t(0)), Guid{}, true, 1);
        ConsolePrint(Tone::Good, L"Healed.");
    });
}

void NoclipCommand(const Args& args)
{
    bool on = false;
    if (!GameNow() || !OnOff(args, g_noclip.load(), on))
        return;
    g_noclip = on;
    ConsolePrint(Tone::Good, on ? L"Noclip on: W A S D, Space up, Ctrl down, Shift faster, Alt slower." : L"Noclip off.");
}

void FixCommand(const Args&)
{
    if (!GameNow())
        return;
    Once([]
    {
        Guid vehicle = CurrentVehicle();
        if (!vehicle.Valid())
            return;
        Native(kSetVehicleFixed, vehicle);
        Native(kSetVehicleFixed2, vehicle, true);
        ConsolePrint(Tone::Good, L"Repaired.");
    });
}

void LightsCommand(const Args& args)
{
    if (!GameNow())
        return;
    int mode = SameText(args[0], L"on") ? 2 : SameText(args[0], L"off") ? 1 : SameText(args[0], L"game") ? 0 : -1;
    if (mode < 0)
    {
        ConsolePrint(Tone::Error, L"Use: lights <on|off|game>");
        return;
    }
    std::wstring word = args[0];
    Once([mode, word]
    {
        Guid vehicle = CurrentVehicle();
        if (!vehicle.Valid())
            return;
        Native(kSetVehicleLights, vehicle, mode);
        ConsolePrint(Tone::Good, L"Headlights: %s.", word.c_str());
    });
}

void ExtraCommand(const Args& args)
{
    bool on = false;
    if (!GameNow() || !OnOff(Args(args.begin() + 1, args.end()), false, on))
        return;
    int extra = _wtoi(args[0].c_str());
    Once([extra, on]
    {
        Guid vehicle = CurrentVehicle();
        if (!vehicle.Valid())
            return;
        Native(kSetVehicleExtra, vehicle, extra, !on);
        ConsolePrint(Tone::Good, L"Extra %d %s.", extra, on ? L"on" : L"off");
    });
}

// The vehicle you are in, or else the last one you were in: a door is seen best from outside.
void DoorCommand(const Args& args)
{
    if (!GameNow())
        return;
    std::wstring word = args[0];
    bool all = SameText(word, L"all"), shut = SameText(word, L"shut");
    if (!all && !shut && word.find_first_not_of(L"0123456789") != std::wstring::npos)
    {
        ConsolePrint(Tone::Error, L"Use: door <number|all|shut>");
        return;
    }
    if (!NativeHandler(kSetVehicleDoorOpen) || !NativeHandler(kSetVehicleDoorsShut) || !NativeHandler(kGetNumberOfVehicleDoors))
    {
        ConsolePrint(Tone::Error, L"This game build has no door functions where the console knows them.");
        return;
    }
    int door = all || shut ? -1 : _wtoi(word.c_str());
    Once([door, shut]
    {
        Guid vehicle = VehicleOf(Player());
        if (!vehicle.Valid())
            vehicle = Native<Guid>(kGetPlayersLastVehicle);
        if (!vehicle.Valid() || !Exists(vehicle))
        {
            ConsolePrint(Tone::Error, L"Get in a vehicle first (you can get out again).");
            return;
        }
        if (shut)
        {
            Native(kSetVehicleDoorsShut, vehicle, false);
            ConsolePrint(Tone::Good, L"Told the game to shut all doors.");
            return;
        }
        int count = Native<int>(kGetNumberOfVehicleDoors, vehicle);
        if (count <= 0 || count > 32 || door >= count)
        {
            ConsolePrint(Tone::Error, L"The game counts %d door(s) on it, numbered from 0.", count);
            return;
        }
        for (int i = door < 0 ? 0 : door; i < (door < 0 ? count : door + 1); i++)
            Native(kSetVehicleDoorOpen, vehicle, i, false, false);
        if (door < 0)
            ConsolePrint(Tone::Good, L"Told the game to open all %d doors.", count);
        else
            ConsolePrint(Tone::Good, L"Told the game to open door %d of 0 to %d.", door, count - 1);
    });
}

std::vector<std::wstring> WeatherNames()
{
    std::vector<std::wstring> names;
    for (const NamedWeather& weather : kWeathers)
        names.push_back(weather.name);
    return names;
}

void GameCommandsFrame()
{
    GodFrame();
    NoclipFrame();
    OutfitFrame();
    ParticleFrame();
    MarksFrame(Player(), GetTickCount64());
}
