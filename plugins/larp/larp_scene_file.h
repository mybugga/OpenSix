#pragma once

#include <cstdint>
#include <optional>
#include <string>
#include <vector>

#include "larp_natives.h"

// What OpenSix's Scene Builder tells of an animation besides its clips: how it is played, how its peds and objects stand
// together, the particle effects in it, and what it is seen through. A file per clip dictionary in mods\opensix\scenes; the format is told where it is written
// (src/OpenSix.Core/Formats/Gta6/Gta6SceneFile.cs). Kept apart from the game so it can be tested on its own.

// How a clip is played: these settings of the game's play call as they are given to it (larp_animations.h).
struct PlaySettings
{
    uint64_t play = 0;
    uint64_t task = 0;
    uint64_t limbs = 0;
    uint32_t physics = 0;
    uint32_t mask = 0;     // the body mask's name hash
    float speed = 1.0f;
    float blendIn = 0.125f;
    float blendOut = 0.125f;
};

struct alignas(16) Turn
{
    float x = 0;
    float y = 0;
    float z = 0;
    float w = 1;
};

// Metres to the right, ahead and up of what it belongs to, and how it is turned.
struct ScenePlace
{
    Vec3 at;
    Turn turn;
};

// Where a thing is in a frame.
struct SceneStep
{
    int frame = 0;
    ScenePlace place;
};

// What carries a thing in these frames, and how it is on that one's bone (0: on the whole of it).
struct SceneHold
{
    int from = 0;
    int to = 0;
    std::wstring by;
    uint32_t bone = 0;
    ScenePlace place;
};

// A shot of a weapon: only its flash, or a real bullet that does this damage.
struct SceneShot
{
    int frame = 0;
    std::optional<int> damage;
};

// What a thing is that the game gives as a weapon.
struct SceneWeapon
{
    uint32_t hash = 0;              // that it is given by; 0 for a thing that is none
    std::wstring dictionary;        // of the effect at its muzzle; empty for one that doesn't shoot
    std::wstring flash;
    Vec3 muzzle;                    // from its own place
    std::vector<SceneShot> shots;   // by their frames
};

// Places are those of the start, from what the scene is around. A clip there isn't is empty.
struct SceneThing
{
    std::wstring name;
    std::wstring clip;
    std::wstring model;
    bool vehicle = false;
    bool world = false;     // the nearest one that is there
    bool high = false;      // it starts in the air
    bool moves = false;     // itself, not only its parts
    std::optional<float> engine;    // it runs, and the vehicle is this fast at the end, in metres per second
    ScenePlace place;
    std::vector<SceneHold> holds;
    std::vector<SceneStep> way;     // where it is while nothing carries it, by its frames
    SceneWeapon weapon;
};

struct ScenePed
{
    std::wstring name;
    std::wstring clip;
    std::wstring model;
    ScenePlace place;
    bool climbs = false;    // its clip takes it up and down, and may begin in the air
    int on = -1;            // the thing it sits in
    uint32_t seat = 0;      // that seat's bone
    std::optional<int> number;
};

// A particle effect: at a place of the scene, or on one of its peds or things, with which it goes.
struct SceneEffect
{
    std::wstring name;
    std::wstring dictionary;
    std::wstring effect;
    int from = 0;
    std::optional<int> to;  // the frame it is stopped at; none for one that ends by itself
    float scale = 1.0f;
    std::wstring on;
    uint32_t bone = 0;      // 0: the whole of it
    ScenePlace place;
};

// What a camera sees in a frame.
struct SceneView
{
    int frame = 0;
    ScenePlace place;       // without a turn it looks ahead
    float degrees = 0;      // from the lower edge of the picture to the upper one
};

struct SceneCamera
{
    std::wstring name;
    std::vector<SceneView> views;   // by their frames
};

// What the scene is seen through from a frame on.
struct SceneCut
{
    int frame = 0;
    int camera = -1;        // the player's own
};

// Something of the world that has to be there. What the first ped looks at has a side: the point they look at, turned as one
// who faces it squarely.
struct SceneNeed
{
    std::wstring name;
    std::optional<ScenePlace> side;
};

struct Scene
{
    std::wstring dictionary;
    float framesPerSecond = 30.0f;
    int frames = 1;
    PlaySettings plays;
    float walks = 0;        // the speed at which the first ped's clip goes ahead, metres per second; 0 on the spot
    int around = -1;        // the thing it is around; else the first ped, who is the player
    ScenePlace middle;      // the point on the ground that the clips' own ways are counted from
    std::vector<SceneThing> things;
    std::vector<ScenePed> peds;
    std::vector<SceneEffect> effects;
    std::vector<SceneCamera> cameras;
    std::vector<SceneCut> cuts;     // by their frames
    std::vector<SceneNeed> needs;
};

// The scene a file's text tells; none when it isn't one or a line of it is wrong, which `problem` names then. That stays
// empty for a file another version wrote.
std::optional<Scene> ReadScene(const std::wstring& text, std::wstring* problem = nullptr);

// The camera that is on at a frame, or between two; -1 for the player's own.
int CameraAt(const Scene& scene, float frame);
// What a camera sees at a frame or between two.
SceneView ViewAt(const SceneCamera& camera, float frame);
// Where a thing is that has a way, at a frame of it or between two.
ScenePlace PlaceAt(const SceneThing& thing, float frame);

// Where a place of the scene is in the world, for one that is around `at`, turned by `heading` (radians).
ScenePlace InWorld(const Vec3& at, float heading, const ScenePlace& place);
// A place of the scene as one of its things, which is at `thing` there, has it: from itself, by its own turn.
ScenePlace FromThing(const ScenePlace& thing, const ScenePlace& place);
// A turn as the game's rotations in order 2 have it: about its own right, ahead and up, in radians, up first.
Vec3 Angles(const Turn& turn);
