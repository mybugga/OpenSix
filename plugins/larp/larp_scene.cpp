// The console's `animscene`: plays an animation of OpenSix's builder with everything in it. A clip has only its own ped or
// object; the scene file beside the clips (larp_scene_file.h) tells who and what there is and how it stands together. The
// player is the first ped. What the scene is made with and isn't there (the other peds, vehicles, props) is spawned, and
// goes again when it is over. All clips start in the same frame, each where its ped or object is to be then, so they stay
// together. Where the player walks about while a clip plays, that can't be: what they hold is attached to them then. Particle
// effects start and stop by the frame the clips are in, and so the scene's cameras are moved and cut to; the player has their
// own again when it is over. Weapons have no clips: they are attached to who holds them, moved where nobody does, and shoot by
// the frame too.
#include "larp_animations.h"

#include <windows.h>

#include <algorithm>
#include <cmath>
#include <memory>
#include <utility>

#include "larp_camera.h"
#include "larp_console.h"
#include "larp_console_text.h"
#include "larp_game_commands.h"
#include "larp_guns.h"
#include "larp_particles.h"
#include "larp_script.h"
#include "larp_shv_world.h"

namespace
{
constexpr uint64_t kSetPedIntoVehicle = 0x61E3F9C208A4F29Dull, kBlockEvents = 0x9268240B607556B2ull, kFreezePosition = 0x294E68AB82610485ull,
    kSetCollision = 0xF6BAC47309907DF6ull, kSetEntityCoordsNoOffset = 0x53E25C7ADC65CCAEull, kSetEntityRotation = 0x0121BBE16337CEB2ull,
    kActivatePhysics = 0x0F1DF8CF8EFCEE52ull, kAttachEntity = 0x54F86920946442C7ull, kDetachEntity = 0x4071352C9B321629ull,
    kGetBoneIndex = 0x3893EDB145357016ull, kIsLoadingScreenActive = 0x6F9A64F38E2B40A7ull, kSetEngineOn = 0x3465D18749B305EBull,
    kIsEngineRunning = 0xD33613CFE552CF8Aull, kIsHeliModel = 0x6241EB3F464A92E9ull, kSetBladesFullSpeed = 0xEF04CB3267A60B06ull,
    kSetForwardSpeed = 0x60ED09180606D50Bull, kGetPedInSeat = 0x8F49AC9944BF22DDull, kIsPedInVehicle = 0xD86446245C11B5F8ull,
    kWarpOutOfVehicle = 0x44C88ED01F49E127ull, kIsDeadOrDying = 0x7736AFC7CCE82124ull, kIsBeingArrested = 0x9C3A7C8B37E7C516ull,
    kGameTimer = 0x582C0998B0981713ull, kFrameTime = 0xEB31C3C7A18DFDD6ull, kGetEntityVelocity = 0x27306B56B7FA2D4Eull;

// Settings with one of these play where the ped is, whatever point they are given: it walks about, or stays where it is.
constexpr uint64_t kTaskStaysInPlace = 0x100001;
constexpr int kZThenXThenY = 2;

constexpr unsigned kLongestMs = 24 * 60 * 60 * 1000, kSettleMs = 500, kLoadMs = 12000, kEffectsMs = 3000, kWakeMs = 2000, kStartMs = 1000, kAllStartedMs = 400;
constexpr float kLookFor = 50.0f, kInFront = 4.0f, kBeside = 3.0f, kRise = 1.0f, kPlayerHeight = 1.0f, kRightBelow = 1.5f, kWakeSpeed = 0.01f,
    kWallWithin = 3.0f, kSteep = 0.85f;

enum class Stage
{
    Gather,
    Build,
    Settle,
    Wake,
    Play,
};

// One ped, vehicle or prop of the scene.
struct Actor
{
    std::wstring name;
    Kind kind;
    Playing playing;                 // no clip (0): it is only there
    uint64_t model = 0;              // of its entity
    bool acts = false;               // its clip was started
    bool brought = false;            // by the scene, which deletes it again
    bool solid = true;
    bool frozen = false;             // by the scene
    bool started = false;            // its engine, by the scene
    bool woken = false;              // it was told to play before the others
    bool attached = false;
    const SceneHold* hold = nullptr; // what it is attached by, of a thing
    bool flashes = false;            // of a weapon: the effect of its shots is loaded
    size_t shots = 0;                // it has fired this time the clips play
};

// One of the scene's effects.
struct Effect
{
    bool there = false;              // it can be started: its dictionary is loaded
    bool started = false;            // this time the clips play
    int loop = 0;                    // the handle of one that runs until it is stopped
};

struct Show
{
    std::wstring name;
    std::wstring partner;            // the second ped's model instead of its own
    Scene scene;
    Stage stage = Stage::Gather;
    ULONGLONG since = 0;             // of that stage
    Place around;
    float above = 0;                 // how much higher that is than the player, for a scene that isn't around a thing
    std::vector<Actor> actors;       // the scene's things, then its peds
    std::vector<Effect> effects;     // as the scene has them
    int clock = 0;                   // the game's, when the clips were started
    int frame = 0;                   // of the clips
    int camera = -1;                 // of the scene's, that it is seen through; the player's own
    int building = 0;
    uint32_t ownWeapon = 0;          // that the player had in the hand
    bool failed = false;
    bool loading = false;            // a loading screen came
    bool plays = false;              // it was seen to
    bool allSeen = false;            // whether all of it does was looked at

    Actor& Ped(size_t index) { return actors[scene.things.size() + index]; }
};

// The scene that is on, if any. Script thread only.
std::shared_ptr<Show> g_show;

float HeadingOf(const Turn& turn)
{
    return 2 * std::atan2(turn.z, turn.w);
}

ScenePlace PlaceIn(const Show& show, const ScenePlace& place)
{
    return InWorld(show.around.at, show.around.heading, place);
}

void SetEntity(Actor& actor, const Guid& entity)
{
    actor.playing.entity = entity;
    actor.model = entity.Valid() ? ModelOf(entity) : 0;
}

// Whether an actor is still there. Something else can have the handle of one that is gone, as after a save was loaded.
bool IsThere(const Actor& actor)
{
    return Exists(actor.playing.entity) && ModelOf(actor.playing.entity) == actor.model;
}

// Whether the player is dying, dead or being arrested: what the game does with them then isn't to be ended or changed.
bool IsPlayerDown()
{
    return Native<bool>(kIsDeadOrDying, Player(), true) || Native<bool>(kIsBeingArrested, Player(), true);
}

void SetSolid(Actor& actor, bool solid)
{
    Native(kSetCollision, actor.playing.entity, solid, true, false);
    actor.solid = solid;
}

void SetFrozen(Actor& actor, bool frozen)
{
    Native(kFreezePosition, actor.playing.entity, frozen);
    actor.frozen = frozen;
}

// A thing that is to be moved: it stops nobody, and isn't held where it was brought.
void Loosen(Actor& actor)
{
    SetSolid(actor, false);
    if (actor.frozen)
        SetFrozen(actor, false);
}

// Starts a vehicle's engine as if it had been on already, a helicopter's rotors at full speed.
void StartEngine(Actor& actor)
{
    const Guid& vehicle = actor.playing.entity;
    if (!Native<bool>(kIsEngineRunning, vehicle))
    {
        Native(kSetEngineOn, vehicle, true, true, false);
        actor.started = true;
    }
    if (Native<bool>(kIsHeliModel, ModelOf(vehicle)))
        Native(kSetBladesFullSpeed, vehicle);
}

// The number of a bone by its name's hash; -1, which is the whole of the entity, for 0 and for a bone it doesn't have.
int BoneIndex(const Guid& entity, uint32_t bone)
{
    return bone ? Native<int>(kGetBoneIndex, entity, static_cast<int>(bone)) : -1;
}

// Fixes an actor to a bone of another entity.
void Attach(Actor& actor, const Guid& to, uint32_t bone, const ScenePlace& place)
{
    bool ped = actor.kind == Kind::Ped;
    // What a ped holds falls when it dies or tumbles; a ped itself is turned as the seat is, not only by its heading.
    Native(kAttachEntity, actor.playing.entity, to, BoneIndex(to, bone), place.at, Angles(place.turn), !ped, !ped, false, ped, kZThenXThenY);
    actor.attached = true;
}

void Detach(Actor& actor)
{
    Native(kDetachEntity, actor.playing.entity, true, true);
    actor.attached = false;
}

void Stop(Effect& effect)
{
    if (int loop = std::exchange(effect.loop, 0))
        StopEffect(loop);
    effect.started = false;
}

// Stops what goes on without the scene: its effects, and the look through its cameras.
void LeaveNothingOn(Show& show)
{
    for (Effect& effect : show.effects)
        Stop(effect);
    GiveCameraBack();
}

void End(Show& show)
{
    if (g_show.get() == &show)
        g_show = nullptr;
    LeaveNothingOn(show);
    const Guid player = Player(), riding = VehicleOf(player);
    const bool down = IsPlayerDown();
    for (size_t i = 0; i < show.actors.size(); i++)
    {
        Actor& actor = show.actors[i];
        const Guid& entity = actor.playing.entity;
        if (!IsThere(actor))
            continue;
        if (actor.brought && !(entity == riding) && !(entity == player))
        {
            Delete(entity, actor.kind);
            continue;
        }
        StopClip(actor.playing, down && entity == player);
        if (actor.attached)
            Detach(actor);
        if (!actor.solid)
            SetSolid(actor, true);
        if (actor.frozen)
        {
            // (It would hang in the air until something touches it.)
            SetFrozen(actor, false);
            Native(kActivatePhysics, entity);
        }
        // The player drives or flies on: as fast as the scene had it go, or as they drove when it didn't move their car.
        const SceneThing* thing = i < show.scene.things.size() ? &show.scene.things[i] : nullptr;
        if (thing && thing->engine && entity == riding)
        {
            if (thing->moves)
                Native(kSetForwardSpeed, entity, *thing->engine, false);
        }
        else if (actor.started)
            Native(kSetEngineOn, entity, false, true, false);
    }
    // What somebody who dies or is arrested has in the hand is the game's to say, as it is a loaded save's.
    if (uint32_t own = std::exchange(show.ownWeapon, 0); own && !down && !show.loading)
        DrawWeapon(player, own);
}

// Puts a scene that is made before a wall to the one the player looks at: as far from it and as squarely as its first ped
// stands there, wherever along it the player is.
void PutBeforeWall(const Show& show, Place& place)
{
    const std::vector<SceneNeed>& needs = show.scene.needs;
    auto wall = std::find_if(needs.begin(), needs.end(), [](const SceneNeed& need) { return need.side.has_value(); });
    if (wall == needs.end())
        return;
    const ScenePlace& side = *wall->side;
    Vec3 from{place.at.x, place.at.y, place.at.z + side.at.z};
    std::optional<Met> met = FirstOnWay(from, InWorld(from, place.heading, {{0, std::hypot(side.at.x, side.at.y) + kWallWithin, 0}}).at);
    // How upright it is, and the way out of it, level.
    float upright = met ? std::hypot(met->side.x, met->side.y) : 0;
    if (upright < kSteep)
    {
        ConsolePrint(Tone::Text, L"Nothing before you could be the %s of %s, so it plays where you stand. Go up to one and face it.", wall->name.c_str(), show.name.c_str());
        return;
    }
    float x = met->side.x / upright, y = met->side.y / upright;
    place.heading = std::atan2(x, -y) - HeadingOf(side.turn);
    Vec3 there = InWorld(place.at, place.heading, side).at;
    float off = (met->at.x - there.x) * x + (met->at.y - there.y) * y;
    place.at.x += x * off;
    place.at.y += y * off;
}

// What the scene is put around: the thing that is there already; else a place on the ground before the player. A scene
// without one is put on the ground the player stands on, whatever their size, or in the air where they are.
Place AroundOf(const Show& show)
{
    Place place = PlaceOf(Player());
    int around = show.scene.around;
    if (around < 0)
    {
        if (!(show.scene.plays.task & kTaskStaysInPlace))
            PutBeforeWall(show, place);
        std::optional<float> ground = GroundAt(place.at);
        if (ground && place.at.z - *ground < kRightBelow)
            place.at.z = *ground - show.scene.middle.at.z;
        return place;
    }
    if (const Guid& there = show.actors[around].playing.entity; there.Valid())
        return PlaceOf(there);
    place.at = InWorld(place.at, place.heading, {{0, kInFront, 0}}).at;
    // (Looked for from higher up, where the ground rises.)
    place.at.z = GroundAt({place.at.x, place.at.y, place.at.z + kRise}).value_or(place.at.z - kPlayerHeight) - show.scene.middle.at.z;
    return place;
}

// Has the game build one of the actors at its place in the scene; `ready` runs with it.
void Bring(const std::shared_ptr<Show>& show, Actor& actor, const std::wstring& model, const ScenePlace& place, std::function<void(const Guid&)> ready)
{
    show->building++;
    actor.brought = true;
    ScenePlace to = PlaceIn(*show, place);
    // (The actors stay where they are in memory: none comes after the first is brought.)
    auto built = [=, &actor](const Guid& entity, Kind kind)
    {
        show->building--;
        SetEntity(actor, entity);
        if (g_show == show)
            ready(entity);
        else
            Delete(entity, kind);
    };
    size_t index = static_cast<size_t>(&actor - show->actors.data());
    if (uint32_t weapon = index < show->scene.things.size() ? show->scene.things[index].weapon.hash : 0)
    {
        BringWeapon(weapon, show->scene.peds[0].model, {to.at, HeadingOf(to.turn)}, built, [=]
        {
            show->building--;
            if (g_show == show)
                ConsolePrint(Tone::Error, L"The game gave no %s: %s plays without it.", model.c_str(), show->name.c_str());
        });
        return;
    }
    Spawn(actor.kind, model, [to](Kind, uint64_t) { return Place{to.at, HeadingOf(to.turn)}; }, built, [show]
    {
        show->building--;
        show->failed = true;
    }, false);
}

// The ped of the scene whose seat in a vehicle somebody else has; null when all are free. (The player changes seats.)
const ScenePed* Displaced(const Show& show, size_t thing, const Guid& vehicle)
{
    const std::vector<ScenePed>& peds = show.scene.peds;
    auto displaced = std::find_if(peds.begin(), peds.end(), [&](const ScenePed& ped)
    {
        if (ped.on != static_cast<int>(thing) || !ped.number)
            return false;
        Guid there = Native<Guid>(kGetPedInSeat, vehicle, *ped.number);
        return there.Valid() && !(there == Player() && peds[0].on == ped.on);
    });
    return displaced == peds.end() ? nullptr : &*displaced;
}

// The thing of the scene that is there already: the vehicle the player sits in, or the nearest one of the world that isn't
// another thing of the scene and has the seats it needs.
Guid FindThing(const Show& show, size_t index)
{
    const SceneThing& thing = show.scene.things[index];
    uint64_t model = ParseModel(thing.model);
    if (show.scene.peds[0].on == static_cast<int>(index))
        if (Guid riding = VehicleOf(Player()); riding.Valid() && ModelOf(riding) == model)
            return riding;
    if (!thing.world)
        return {};
    bool inUse = false;
    for (const NearEntity& other : EntitiesNear(kLookFor))
    {
        if (other.entity.model != model)
            continue;
        Guid there = HandleOf(other);
        auto same = [&](const Actor& actor) { return actor.playing.entity == there; };
        if (!there.Valid() || std::any_of(show.actors.begin(), show.actors.end(), same))
            continue;
        if (!Displaced(show, index, there))
            return there;
        if (!std::exchange(inUse, true))
            ConsolePrint(Tone::Text, L"Somebody sits in the %s there: it isn't taken.", thing.model.c_str());
    }
    ConsolePrint(Tone::Text, L"There is no %s%s within %.0f m of you: one is brought.", inUse ? L"other " : L"", thing.model.c_str(), kLookFor);
    return {};
}

void Gather(const std::shared_ptr<Show>& show)
{
    const Scene& scene = show->scene;
    int dictionary = NameHash(scene.dictionary);
    for (const SceneThing& thing : scene.things)
        show->actors.push_back({thing.name, thing.vehicle ? Kind::Vehicle : Kind::Object, {{}, dictionary, NameHash(thing.clip)}});
    for (const ScenePed& ped : scene.peds)
        show->actors.push_back({ped.name, Kind::Ped, {{}, dictionary, NameHash(ped.clip), (scene.plays.task & kTaskBesideMovement) != 0}});
    SetEntity(show->Ped(0), Player());
    // What the player sits in first: no other thing of the scene is that one then.
    const int sitsIn = scene.peds[0].on;
    if (sitsIn >= 0)
        SetEntity(show->actors[sitsIn], FindThing(*show, sitsIn));
    for (int i = 0; i < static_cast<int>(scene.things.size()); i++)
        if (i != sitsIn)
            SetEntity(show->actors[i], FindThing(*show, i));
    if (std::any_of(scene.things.begin(), scene.things.end(), [](const SceneThing& thing) { return thing.weapon.hash != 0; }))
        show->ownWeapon = PutWeaponAway(Player());
    show->around = AroundOf(*show);
    if (scene.around < 0)
        show->above = show->around.at.z - PlaceOf(Player()).at.z;

    for (size_t i = 0; i < scene.things.size(); i++)
        if (Actor& actor = show->actors[i]; !actor.playing.entity.Valid())
            Bring(show, actor, scene.things[i].model, scene.things[i].place, [place = PlaceIn(*show, scene.things[i].place), high = scene.things[i].high, &actor](const Guid& entity)
            {
                // A prop would fall before it is carried, or roll away. A vehicle comes to stand on its wheels.
                if (actor.kind == Kind::Object || high)
                    SetFrozen(actor, true);
                Native(kSetEntityCoordsNoOffset, entity, place.at, true, false, false, 0.0f);
                Native(kSetEntityRotation, entity, Angles(place.turn), kZThenXThenY, true);
            });
    for (size_t i = 1; i < scene.peds.size(); i++)
    {
        const ScenePed& ped = scene.peds[i];
        ScenePlace place = ped.place;
        // One that is to sit is built beside what it sits in.
        if (ped.on >= 0)
        {
            place = scene.things[ped.on].place;
            place.at.x += kBeside;
        }
        Actor& actor = show->Ped(i);
        Bring(show, actor, i == 1 && !show->partner.empty() ? show->partner : ped.model, place, [climbs = ped.climbs, &actor](const Guid& entity)
        {
            Native(kBlockEvents, entity, true);
            // One that begins in the air would fall until then.
            if (climbs)
                SetFrozen(actor, true);
        });
    }
}

void TakeSeats(Show& show)
{
    for (size_t i = 0; i < show.scene.peds.size(); i++)
    {
        const ScenePed& ped = show.scene.peds[i];
        if (ped.on < 0)
            continue;
        Actor& actor = show.Ped(i);
        const Guid &entity = actor.playing.entity, &thing = show.actors[ped.on].playing.entity;
        if (!IsThere(actor) || !IsThere(show.actors[ped.on]) || (ped.number && Native<Guid>(kGetPedInSeat, thing, *ped.number) == entity))
            continue;
        // Out of another seat first, as the game's scripts do it.
        if (Guid in = VehicleOf(entity); in.Valid() && Native<bool>(kIsPedInVehicle, entity, in, false, false, 0))
            Native(kWarpOutOfVehicle, entity);
        if (ped.number)
            Native(kSetPedIntoVehicle, entity, thing, *ped.number);
        else
            Attach(actor, thing, ped.seat, {});
    }
}

// Whether a thing goes with who has it, attached to them instead of on the way its clip has: with peds who walk about, and
// weapons always.
bool Attends(const Show& show, size_t thing)
{
    return show.scene.things[thing].weapon.hash || (show.scene.plays.task & kTaskStaysInPlace && !show.scene.things[thing].holds.empty());
}

// A vehicle that was only just built begins to play some half a second after it is told to. Those the scene brought are told
// before the others, to play so slowly that nothing is seen of it.
void WakeVehicles(Show& show)
{
    PlaySettings slowly;
    slowly.speed = kWakeSpeed;
    for (Actor& actor : show.actors)
        if (actor.brought && actor.kind == Kind::Vehicle && actor.playing.clip && IsThere(actor))
            actor.woken = StartClip(actor.playing, slowly, nullptr);
}

// Whether they have all begun.
bool AreAwake(const Show& show)
{
    return std::all_of(show.actors.begin(), show.actors.end(), [](const Actor& actor) { return !actor.woken || !IsThere(actor) || ClipPhase(actor.playing) > 0; });
}

// Starts the clip of an actor that has one; from a place in the scene, or where the actor is.
bool Start(const Show& show, Actor& actor, const PlaySettings& settings, const ScenePlace* place)
{
    if (!actor.playing.clip || !IsThere(actor))
        return true;
    ScenePlace from = place ? PlaceIn(show, *place) : ScenePlace{};
    actor.acts = StartClip(actor.playing, settings, place ? &from : nullptr);
    return actor.acts;
}

bool StartClips(Show& show)
{
    const Scene& scene = show.scene;
    bool started = true;
    PlaySettings things;
    things.play = scene.plays.play & (kPlayLoop | kPlayKeepPose);
    things.speed = scene.plays.speed;
    things.blendIn = scene.plays.blendIn;
    things.blendOut = scene.plays.blendOut;
    for (size_t i = 0; i < scene.things.size(); i++)
    {
        const SceneThing& thing = scene.things[i];
        if (Attends(show, i))
            continue;
        if (thing.moves && IsThere(show.actors[i]))
            Loosen(show.actors[i]);
        started &= Start(show, show.actors[i], things, thing.moves ? &thing.place : nullptr);
    }
    for (size_t i = 0; i < scene.peds.size(); i++)
    {
        Actor& actor = show.Ped(i);
        if (actor.frozen && IsThere(actor))
            SetFrozen(actor, false);
        started &= Start(show, actor, scene.plays, scene.peds[i].on < 0 && !(scene.plays.task & kTaskStaysInPlace) ? &scene.peds[i].place : nullptr);
    }
    show.clock = Native<int>(kGameTimer);
    return started;
}

// Asks for the effects' dictionaries. True once all are there.
bool EffectsLoaded(Show& show)
{
    bool all = true;
    show.effects.resize(show.scene.effects.size());
    for (size_t i = 0; i < show.effects.size(); i++)
    {
        show.effects[i].there = EffectsReady(NameHash(show.scene.effects[i].dictionary));
        all = all && show.effects[i].there;
    }
    for (size_t i = 0; i < show.scene.things.size(); i++)
        if (const SceneWeapon& weapon = show.scene.things[i].weapon; !weapon.shots.empty())
        {
            show.actors[i].flashes = EffectsReady(NameHash(weapon.dictionary));
            all = all && show.actors[i].flashes;
        }
    return all;
}

// The first ped whose clip was started, or the first such thing; null when none was, as in a scene where all that moves is
// carried.
const Actor* Lead(Show& show)
{
    auto acts = [](const Actor& actor) { return actor.acts; };
    auto things = show.actors.begin(), peds = things + show.scene.things.size(), end = show.actors.end();
    if (auto ped = std::find_if(peds, end, acts); ped != end)
        return &*ped;
    auto thing = std::find_if(things, peds, acts);
    return thing == peds ? nullptr : &*thing;
}

// The frame of the scene that is seen next, or between two: by its lead's clip, or by the game's clock when it has no lead.
// None while it doesn't play. The game moves everything on after the scripts, so what is seen is a step further than the clip
// is now.
std::optional<float> Moment(Show& show)
{
    const Scene& scene = show.scene;
    const float last = static_cast<float>(scene.frames - 1), perSecond = scene.framesPerSecond * scene.plays.speed;
    const Actor* lead = Lead(show);
    if (lead && !IsPlaying(lead->playing))
        return std::nullopt;
    float frame = lead ? ClipPhase(lead->playing) * last + Native<float>(kFrameTime) * perSecond : (Native<int>(kGameTimer) - show.clock) / 1000.0f * perSecond;
    if (frame <= last)
        return frame;
    if (scene.plays.play & kPlayLoop && last > 0)
        return std::fmod(frame, last);
    return lead || scene.plays.play & (kPlayLoop | kPlayKeepPose) ? std::optional(last) : std::nullopt;
}

// The ped or thing of a name; null when the scene has none.
Actor* Named(Show& show, const std::wstring& name)
{
    auto found = std::find_if(show.actors.begin(), show.actors.end(), [&](const Actor& actor) { return SameText(actor.name, name); });
    return found == show.actors.end() ? nullptr : &*found;
}

// What the scene goes with, and with it the cameras and the effects at its places. The rule: it goes with what it is around.
// That is a vehicle or thing, which may be driven meanwhile, or the player when they walk about meanwhile; the cameras don't
// turn with them then, as they go where a camera looks. Only what the scene itself moves or has somebody carry leaves it:
// the scene stays where it began then (null).
const Actor* GoesWith(Show& show)
{
    int around = show.scene.around;
    if (around < 0)
        return show.scene.plays.task & kTaskStaysInPlace && IsThere(show.Ped(0)) ? &show.Ped(0) : nullptr;
    return !show.scene.things[around].moves && IsThere(show.actors[around]) ? &show.actors[around] : nullptr;
}

// Puts a weapon that nobody holds where the scene has it at a moment, frames counted.
void MoveWeapon(const Show& show, Actor& actor, const SceneThing& thing, float moment)
{
    ScenePlace place = PlaceIn(show, PlaceAt(thing, moment));
    if (actor.solid)
        SetSolid(actor, false);
    if (!actor.frozen)
        SetFrozen(actor, true);
    Native(kSetEntityCoordsNoOffset, actor.playing.entity, place.at, true, false, false, 0.0f);
    Native(kSetEntityRotation, actor.playing.entity, Angles(place.turn), kZThenXThenY, true);
}

// Attaches things to who carries them in this frame of the scene. Weapons that nobody holds go their way; else what nobody
// carries any more falls, as where peds walk about, who have left it.
void CarryThings(Show& show, int frame, float moment)
{
    for (size_t i = 0; i < show.scene.things.size(); i++)
    {
        const SceneThing& thing = show.scene.things[i];
        Actor& actor = show.actors[i];
        if (!Attends(show, i) || !IsThere(actor))
            continue;
        auto found = std::find_if(thing.holds.begin(), thing.holds.end(), [&](const SceneHold& hold) { return hold.from <= frame && frame <= hold.to; });
        const SceneHold* hold = found == thing.holds.end() ? nullptr : &*found;
        bool goes = !hold && thing.moves && !thing.way.empty() && !(show.scene.plays.task & kTaskStaysInPlace);
        if (hold != std::exchange(actor.hold, hold))
        {
            if (actor.attached)
                Detach(actor);
            const Actor* by = hold ? Named(show, hold->by) : nullptr;
            if (by && IsThere(*by))
            {
                Loosen(actor);
                Attach(actor, by->playing.entity, hold->bone, hold->place);
            }
            else if (!goes)
            {
                SetSolid(actor, true);
                Native(kActivatePhysics, actor.playing.entity);
            }
        }
        if (goes)
            MoveWeapon(show, actor, thing, moment);
    }
}

// Where an effect plays that is on an actor, or on none (null).
EffectPlace WhereIs(Show& show, const SceneEffect& effect, const Actor* on)
{
    if (on)
        return {effect.place.at, Angles(effect.place.turn), effect.scale, on->playing.entity, BoneIndex(on->playing.entity, effect.bone)};
    const Actor* with = GoesWith(show);
    int around = show.scene.around;
    ScenePlace place = !with ? PlaceIn(show, effect.place) : around < 0 ? effect.place : FromThing(show.scene.things[around].place, effect.place);
    if (with)
        place.at.z += show.above;
    return {place.at, Angles(place.turn), effect.scale, with ? with->playing.entity : Guid{}};
}

// Starts and stops the effects by the frame the clips are in; `again` when they have begun anew. One that ends by itself is
// started once each time they play.
void PlayEffects(Show& show, int frame, bool again)
{
    for (size_t i = 0; i < show.effects.size(); i++)
    {
        const SceneEffect& effect = show.scene.effects[i];
        Effect& state = show.effects[i];
        bool loops = effect.to.has_value(), on = effect.from <= frame && (!loops || frame <= *effect.to);
        if (!on || (again && !loops))
            Stop(state);
        if (!on || state.started || !state.there)
            continue;
        state.started = true;
        const Actor* carrier = Named(show, effect.on);
        if (carrier && !IsThere(*carrier))
            continue;
        state.loop = StartEffect(NameHash(effect.dictionary), NameHash(effect.effect), WhereIs(show, effect, carrier), loops);
        if (loops && !state.loop)
        {
            state.there = false;
            ConsolePrint(Tone::Error, L"The game didn't start the effect %s (%s / %s).", effect.name.c_str(), effect.dictionary.c_str(), effect.effect.c_str());
        }
    }
}

// Fires the scene's weapons by the frame the clips are in; `again` when they have begun anew.
void PlayShots(Show& show, int frame, bool again)
{
    for (size_t i = 0; i < show.scene.things.size(); i++)
    {
        const SceneWeapon& weapon = show.scene.things[i].weapon;
        Actor& actor = show.actors[i];
        if (again)
            actor.shots = 0;
        for (; actor.shots < weapon.shots.size() && weapon.shots[actor.shots].frame <= frame; actor.shots++)
        {
            if (!IsThere(actor))
                continue;
            const Guid& gun = actor.playing.entity;
            if (actor.flashes)
                StartEffect(NameHash(weapon.dictionary), NameHash(weapon.flash), {weapon.muzzle, {}, 1.0f, gun}, false);
            const Actor* by = actor.hold ? Named(show, actor.hold->by) : nullptr;
            if (const std::optional<int>& damage = weapon.shots[actor.shots].damage)
                FireBullet(gun, weapon.hash, weapon.muzzle, *damage, by && by->kind == Kind::Ped && IsThere(*by) ? by->playing.entity : Player());
        }
    }
}

// Shows the scene through the camera that is on in this frame of it; `again` when the clips have begun anew.
void Film(Show& show, float frame, bool again)
{
    const Scene& scene = show.scene;
    int camera = CameraAt(scene, frame), before = std::exchange(show.camera, camera);
    if (camera < 0)
    {
        GiveCameraBack();
        return;
    }
    Place from = show.around;
    if (const Actor* with = GoesWith(show))
    {
        // Where it is when this is seen (see Moment).
        Place now = PlaceOf(with->playing.entity);
        Vec3 goes = Native<Vec3>(kGetEntityVelocity, with->playing.entity, 0);
        float step = Native<float>(kFrameTime);
        from = {{now.at.x + goes.x * step, now.at.y + goes.y * step, now.at.z + goes.z * step + show.above}, with->kind == Kind::Ped ? from.heading : now.heading};
    }
    SceneView view = ViewAt(scene.cameras[camera], frame);
    ScenePlace place = InWorld(from.at, from.heading, view.place);
    if (LookThrough({place.at, Angles(place.turn), view.degrees}, again || camera != before))
        return;
    ConsolePrint(Tone::Error, L"The game makes no camera now: %s is seen through your own.", show.name.c_str());
    show.scene.cuts.clear();
}

void Enter(Show& show, Stage stage)
{
    show.stage = stage;
    show.since = GetTickCount64();
}

// One frame of a scene. True when it is over.
bool Step(const std::shared_ptr<Show>& show)
{
    const Scene& scene = show->scene;
    if (show->stage == Stage::Gather)
    {
        EndScene();
        if (!DictionaryExists(NameHash(scene.dictionary)))
        {
            ConsolePrint(Tone::Error, L"The game doesn't have %s yet: it takes in new animations when it starts.", show->name.c_str());
            return true;
        }
        if (VehicleOf(Player()).Valid() && scene.peds[0].on < 0 && !scene.peds[0].clip.empty() && !(scene.plays.task & kTaskStaysInPlace))
        {
            ConsolePrint(Tone::Error, L"Get out of the vehicle first: you stand in this scene.");
            return true;
        }
        EndWalk();
        g_show = show;
        Gather(show);
        Enter(*show, Stage::Build);
        return false;
    }
    // It was ended, or another one came.
    if (g_show != show)
        return true;
    // What a loaded save leaves of it goes once the game is back.
    if (Native<bool>(kIsLoadingScreenActive))
    {
        LeaveNothingOn(*show);
        show->loading = true;
        return false;
    }
    if (show->loading)
    {
        End(*show);
        return true;
    }
    if (IsPlayerDown())
    {
        ConsolePrint(Tone::Text, L"%s is over: you died or are arrested.", show->name.c_str());
        End(*show);
        return true;
    }
    auto fail = [&](const wchar_t* why)
    {
        ConsolePrint(Tone::Error, L"%s didn't play: %s.", show->name.c_str(), why);
        End(*show);
        return true;
    };
    ULONGLONG passed = GetTickCount64() - show->since;
    switch (show->stage)
    {
    case Stage::Build:
        if (show->failed)
            return fail(L"something it needs couldn't be brought");
        if (show->building)
            return false;
        for (size_t i = 0; i < scene.things.size(); i++)
            if (const ScenePed* ped = IsThere(show->actors[i]) ? Displaced(*show, i, show->actors[i].playing.entity) : nullptr)
                return fail((L"somebody else has the seat of " + ped->name).c_str());
        TakeSeats(*show);
        for (size_t i = 0; i < scene.things.size(); i++)
            if (scene.things[i].engine && IsThere(show->actors[i]))
                StartEngine(show->actors[i]);
        Enter(*show, Stage::Settle);
        return false;
    case Stage::Settle:
    {
        bool effects = EffectsLoaded(*show);
        if (!DictionaryReady(show->Ped(0).playing.dictionary))
            return passed > kLoadMs && fail(L"its clips didn't load");
        if (passed < kSettleMs || (!effects && passed < kEffectsMs))
            return false;
        for (size_t i = 0; i < show->effects.size(); i++)
            if (!show->effects[i].there)
                ConsolePrint(Tone::Error, L"%s doesn't play: the game has no effects %s yet (it takes in new ones when it starts).", scene.effects[i].name.c_str(),
                    scene.effects[i].dictionary.c_str());
        for (size_t i = 0; i < scene.things.size(); i++)
            if (const SceneWeapon& weapon = scene.things[i].weapon; !weapon.shots.empty() && !show->actors[i].flashes)
                ConsolePrint(Tone::Error, L"%s shoots without a flash: the game has no effects %s.", scene.things[i].name.c_str(), weapon.dictionary.c_str());
        WakeVehicles(*show);
        Enter(*show, Stage::Wake);
        return false;
    }
    case Stage::Wake:
        if (!AreAwake(*show) && passed < kWakeMs)
            return false;
        if (!StartClips(*show))
            return fail(L"the game's animation request couldn't be made");
        CarryThings(*show, 0, 0);
        Enter(*show, Stage::Play);
        return false;
    default:
        break;
    }
    const std::optional<float> moment = Moment(*show);
    if (!moment)
    {
        if (!show->plays)
            return passed > kStartMs && fail(L"the game didn't start its clips");
        End(*show);
        return true;
    }
    if (!show->plays)
        ConsolePrint(Tone::Good, L"Playing %s. animscene stop ends it.", show->name.c_str());
    show->plays = true;
    int frame = static_cast<int>(std::lround(*moment));
    bool again = frame < std::exchange(show->frame, frame);
    CarryThings(*show, frame, *moment);
    PlayEffects(*show, frame, again);
    PlayShots(*show, frame, again);
    Film(*show, *moment, again);
    if (!show->allSeen && passed > kAllStartedMs)
    {
        show->allSeen = true;
        for (const Actor& actor : show->actors)
            if (actor.acts && !IsPlaying(actor.playing))
                ConsolePrint(Tone::Error, L"The game didn't start the clip of %s.", actor.name.c_str());
    }
    return false;
}
} // namespace

bool EndScene()
{
    std::shared_ptr<Show> show = g_show;
    if (show)
        End(*show);
    return show != nullptr;
}

void SceneCommand(const Args& args)
{
    if (!GameNow())
        return;
    if (SameText(args[0], L"stop"))
    {
        PostJob([]
        {
            ConsolePrint(Tone::Good, EndScene() ? L"Stopped." : L"No scene is on.");
            return true;
        });
        return;
    }
    auto show = std::make_shared<Show>();
    show->name = args[0];
    if (args.size() == 3 && SameText(args[1], L"with"))
        show->partner = args[2];
    else if (args.size() > 1)
    {
        ConsolePrint(Tone::Error, L"Use: animscene <name> [with <ped>], or animscene stop");
        return;
    }
    std::optional<Scene> scene = SceneNamed(show->name);
    if (!scene)
        return;
    show->scene = *scene;
    for (const SceneNeed& need : scene->needs)
        if (!need.side || scene->plays.task & kTaskStaysInPlace)
            ConsolePrint(Tone::Text, L"%s is made for something of the world that has to be there: %s.", show->name.c_str(), need.name.c_str());
    // The game's lists of what is around, for what the scene wants of the world.
    FindWorld();
    PostJob([show] { return Step(show); }, kLongestMs);
}
