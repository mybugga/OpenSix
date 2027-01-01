// The console commands that use the game (larp_game_commands.h). Natives and their arguments as GTA VI's own scripts
// call them (game_scarlett_master 930.048.020).
#include "larp_game_commands.h"

#include <windows.h>

#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstring>
#include <functional>
#include <memory>
#include <optional>

#include "larp_animations.h"
#include "larp_console.h"
#include "larp_console_text.h"
#include "larp_entities.h"
#include "larp_input.h"
#include "larp_marks.h"
#include "larp_names.h"
#include "larp_overlay.h"
#include "larp_script.h"

namespace
{
constexpr uint64_t kGetEntityCoords = 0x6C660BB25792A0F9ull, kGetEntityHeading = 0x91D0AAF83DCF226Aull,
    kGetForwardVector = 0xA44F6468DBED263Full, kSetEntityCoords = 0xF9F5FD94F97BC258ull, kSetEntityHeading = 0xBA3B9AE430D463F9ull,
    kSetEntityRotation = 0x0121BBE16337CEB2ull, kSetEntityVelocity = 0x91692E90E3664484ull, kSetCollision = 0xF6BAC47309907DF6ull,
    kFreezePosition = 0x294E68AB82610485ull, kSetVisible = 0x37B27ED0E86B4B03ull, kActivatePhysics = 0x0F1DF8CF8EFCEE52ull,
    kSetEntityCoordsNoOffset = 0x53E25C7ADC65CCAEull;
constexpr uint64_t kGetPlayersLastVehicle = 0xF4F4E615D069188Dull;
constexpr uint64_t kChangePlayerPed = 0x0AB768C90340657Cull, kSetPedIntoVehicle = 0x61E3F9C208A4F29Dull,
    kSetPedGravity = 0x495269F5600BB849ull, kSetPedCanRagdoll = 0xA95AB1D54ED7C88Full, kInFreeFall = 0xF0E3EDFF82317425ull,
    kSkyDive = 0x1AC94F5F9FE8C930ull;
constexpr uint64_t kSetInvincible = 0x3BD903475A3C78C9ull, kSetProofs = 0x9076F4470511F663ull, kSetHealth = 0x742054EA53D89812ull,
    kGetMaxHealth = 0x92E8F3C3EA28A89Full;
constexpr uint64_t kSetVehicleFixed = 0x562E51A9867EED7Dull, kSetVehicleFixed2 = 0xE645C63385285F13ull,
    kSetVehicleLights = 0x6AD351829D60F5F1ull, kSetVehicleExtra = 0xADABD80B915ED8C2ull,
    kSetVehicleDoorOpen = 0x5B98DBEDAAF31C6Dull, kSetVehicleDoorsShut = 0xA4EE0DA55B00329Bull, kGetNumberOfVehicleDoors = 0x187C68171888220Cull;
constexpr uint64_t kCamRotation = 0x7A22D9359FD97A42ull, kGameTimer = 0x582C0998B0981713ull, kDisableControl = 0xF863094301664992ull;
constexpr uint64_t kStartTeleport = 0xA12259A42077DD3Aull, kUpdateTeleport = 0x8D34043E3C6231B9ull,
    kTeleportActive = 0x787C014AF7A11514ull, kStopTeleport = 0xB99FE417F7A7479Eull, kIsWaypointActive = 0x3954A11BDFD4E440ull,
    kWaypointCoords = 0x3C0878C4D64CF2F8ull;
constexpr uint64_t kSetClock = 0x04D21127C5AD3A60ull, kPauseClock = 0x6D40C881B2E5A6F3ull, kSetWeather = 0x01F6A4A5A6E8B0E5ull,
    kClearWeatherPersist = 0xECE1B51627A201A3ull, kClearOverrideWeather = 0x9001C33C7F5C670Eull, kWeatherLock = 0x247EEB5028B53208ull;
constexpr int kAllProofs = 0xBF;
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

// Script thread only.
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

// Stands a new object on the ground at `at` (at the player's feet's height where no ground is found), turned as the
// player, and holds it there: the steps Nenyoo takes, whose props stop the player (those left as the native built them
// didn't).
void PlaceObject(const Guid& object, Vec3 at)
{
    Guid player = Player();
    Vec3 above = at;
    above.z += 3.0f;
    at.z = GroundAt(above).value_or(at.z + BottomOf(ModelOf(player))) - BottomOf(ModelOf(object));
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

// Spawns `name` in front of the player; an object stands there on the ground.
void SpawnInFront(std::optional<Kind> wanted, const std::wstring& name, std::function<void(const Guid&, Kind)> then, bool keepLate = true)
{
    auto at = std::make_shared<Vec3>();
    Spawn(wanted, name, [at](Kind kind, uint64_t model)
    {
        Guid player = Player();
        Place place = PlaceOf(player);
        Vec3 forward = Native<Vec3>(kGetForwardVector, player);
        float distance = kind == Kind::Vehicle ? 5.0f : 2.0f;
        place.at.x += forward.x * distance;
        place.at.y += forward.y * distance;
        if (kind == Kind::Vehicle)
            place.at.z += VehicleLift(model);
        *at = place.at;
        return place;
    }, [at, then](const Guid& entity, Kind kind)
    {
        if (kind == Kind::Object)
            PlaceObject(entity, *at);
        then(entity, kind);
    }, [] {}, keepLate);
}

// `empty`: the player isn't put into a vehicle.
void SpawnCommand(std::optional<Kind> wanted, const Args& args, bool empty = false)
{
    if (!GameNow())
        return;
    std::wstring name = args[0];
    SpawnInFront(wanted, name, [name, empty](const Guid& entity, Kind kind)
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
            // The others of a scene and its cameras would stay here.
            EndScene();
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

} // namespace

void ModelCommand(const Args& args)
{
    if (!GameNow())
        return;
    std::wstring name = args[0];
    uint64_t model = ParseModel(name);
    Once([name, model]
    {
        const Name* known = FindModel(model);
        std::wstring source = known && !known->source.empty() ? L", " + known->source : L"";
        if (!InGame(model))
            ConsolePrint(Tone::Error, L"%s (0x%016llX) isn't in the game%s.", name.c_str(), model,
                known && !known->source.empty() ? L" though OpenSix lists it: is the mod loader up to date and the game restarted?" : L"");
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
    SpawnInFront(Kind::Object, name, [name, loose](const Guid& entity, Kind)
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
            if (Guid vehicle = VehicleOf(Player()); vehicle.Valid())
            {
                state->target = {vehicle, Kind::Vehicle};
                state->name = L"vehicle you were in";
            }
            else if (!SpawnedList().empty())
            {
                state->target = SpawnedList().back();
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
            std::erase_if(SpawnedList(), [&](const Spawned& spawned) { return spawned.entity == state->target.entity; });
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
            for (const Spawned& spawned : SpawnedList())
                if (!(spawned.entity == g_standIn))
                {
                    state->asked.push_back({spawned, ModelOf(spawned.entity)});
                    Delete(spawned.entity, spawned.kind);
                }
            SpawnedList().clear();
            DropLateSpawns();
            state->since = GetTickCount64();
        }
        if (GetTickCount64() - state->since < 1000)
            return false;
        // What the game kept goes back on the list, to be deleted another time (not a new entity with a gone one's handle).
        int kept = 0;
        std::vector<Spawned>& list = SpawnedList();
        for (const auto& [spawned, model] : state->asked)
            if (Exists(spawned.entity) && ModelOf(spawned.entity) == model &&
                std::none_of(list.begin(), list.end(), [&](const Spawned& other) { return other.entity == spawned.entity; }))
            {
                list.push_back(spawned);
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
    SpawnInFront(Kind::Ped, name, [name](const Guid& ped, Kind)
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
        Guid aimed = AimedAt(), entity = aimed.Valid() ? aimed : VehicleOf(Player());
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

// The numbers of the bonnet and the boot, on a car of two doors too. The game counts four doors on such a car (two sides,
// bonnet and boot), so its count is no last number.
constexpr int kBonnet = 4, kBoot = 5;

// The vehicle you are in, or else the last one you were in: a door is seen best from outside.
void DoorCommand(const Args& args)
{
    if (!GameNow())
        return;
    std::wstring word = args[0];
    bool all = SameText(word, L"all"), shut = SameText(word, L"shut"), bonnet = SameText(word, L"bonnet"), boot = SameText(word, L"boot");
    if (!all && !shut && !bonnet && !boot && word.find_first_not_of(L"0123456789") != std::wstring::npos)
    {
        ConsolePrint(Tone::Error, L"Use: door <number|bonnet|boot|all|shut>");
        return;
    }
    if (!NativeHandler(kSetVehicleDoorOpen) || !NativeHandler(kSetVehicleDoorsShut) || !NativeHandler(kGetNumberOfVehicleDoors))
    {
        ConsolePrint(Tone::Error, L"This game build has no door functions where the console knows them.");
        return;
    }
    int door = all || shut ? -1 : bonnet ? kBonnet : boot ? kBoot : _wtoi(word.c_str());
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
        int numbers = count > kBoot + 1 ? count : kBoot + 1;
        if (count <= 0 || count > 32)
        {
            ConsolePrint(Tone::Error, L"The game counts no doors on it.");
            return;
        }
        if (door >= numbers)
        {
            ConsolePrint(Tone::Error, L"Its doors are numbered 0 to %d (%d the bonnet, %d the boot).", numbers - 1, kBonnet, kBoot);
            return;
        }
        for (int i = door < 0 ? 0 : door; i < (door < 0 ? numbers : door + 1); i++)
            Native(kSetVehicleDoorOpen, vehicle, i, false, false);
        if (door < 0)
            ConsolePrint(Tone::Good, L"Told the game to open all %d doors.", count);
        else
            ConsolePrint(Tone::Good, L"Told the game to open %ls.", door == kBonnet ? L"the bonnet" : door == kBoot ? L"the boot" : (L"door " + std::to_wstring(door)).c_str());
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
