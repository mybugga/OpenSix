#pragma once

#include <cstdint>
#include <map>
#include <optional>
#include <set>
#include <string>
#include <utility>
#include <vector>

#include "../larp/larp_console.h"
#include "../larp/larp_entities.h"
#include "../larp/larp_game_commands.h"
#include "../larp/larp_threads.h"

// A made-up game for the tests of the console's animation commands: peds, vehicles and objects that are built, placed,
// seated, attached and deleted, clips that play until the test ends them, particle effects, cameras, the script threads that
// all of it runs as, and the console that is printed to. A native called outside a job fails the test, as it would crash the
// game.

struct Thing
{
    Kind kind = Kind::Object;
    std::string model;
    Vec3 at;
    Vec3 turn;                      // z is its heading
    bool frozen = false;
    bool solid = true;
    bool blocked = false;           // it minds nothing that happens around it
    bool awake = false;             // its physics were started
    bool engine = false;            // it runs
    bool blades = false;            // at full speed at once
    float ahead = 0;                // how fast it was sent ahead
    Vec3 goes;                      // how fast it is
    uint64_t in = 0;                // the vehicle it sits in, and the seat's number
    int seat = 0;
    int attachments = 0;            // how often it was attached
    uint64_t on = 0;                // what it is attached to, by which bone, and how
    int bone = 0;
    Vec3 offset, angles;
    int flags = 0;
    uint32_t dictionary = 0;        // what it plays
    uint32_t clip = 0;
    bool beside = false;            // its own movement
    bool visible = true;
    int weaponFlags = 0;            // of a ped: 1 and 2 for the two that the scripts change before they take its weapon
    int drawsIn = 0;                // the frames until a ped has drawn the weapon it was given, and that weapon's object
    std::string draws;
    uint64_t gun = 0;
    float speed = 1;                // of its clip
    int awakeFrom = 0;              // the frame from which on it plays what it is told to
    bool known = true;              // it has a handle; else the scripts have to ask for one before they can use it
};

// What the game's play call was given.
struct Played
{
    Guid entity;
    uint32_t dictionary, clip, mask, physics;
    float phase, speed, weight, blendIn, blendOut, unknown48;
    int32_t duration, order;
    uint64_t play, task, limbs;
    Vec3 at, turn;
    int frame;
};

// A particle effect that was started.
struct Started
{
    uint32_t effect;
    int loop;                       // its handle; 0 for one that ends by itself
    uint64_t on;                    // the entity it is on, and that one's bone
    int bone;
    Vec3 at, turn;
    float scale;
};

// A bullet that a script fired.
struct Bullet
{
    Vec3 from, to;
    int damage;
    uint32_t weapon;
    uint64_t by;
};

// A camera of the scripts'.
struct Camera
{
    Vec3 at, turn;
    float degrees;
    uint32_t script;                // the thread it was made by
    bool on = false;
    int jumps = 1;                  // how often it came somewhere at once: when it was made, and when it was said so later
};

// The side of something, without end: a place on it and the way out of it.
struct Side
{
    Vec3 at, out;
};

struct MadeUpGame
{
    bool ready = true;              // for commands
    bool scriptsRun = true;
    bool loadingScreen = false;
    bool ground = true;             // whether there is any below the player
    float groundHeight = 3.9f;
    std::optional<Side> wall;       // what the player can look at
    bool makesCameras = true;
    bool handles = true;            // it has some to give
    int framesToLoad = 0;           // until dictionaries are there
    int framesToWake = 5;           // until a vehicle that was built plays clips
    float phase = 0;                // of every clip that plays, but for those that are made to creep
    float speed = 0;                // of the player
    uint64_t doing = 0;             // the native that says the player does this, such as jump
    bool aims = false;
    bool dead = false;
    bool arrested = false;
    uint64_t you = 7;               // the player
    int clock = 5000;               // the game's own, in milliseconds
    float step = 0;                 // the seconds by which everything moves on after the scripts
    int frame = 0;
    // The table of script threads that can build things. Natives run as `script`, which is chosen among them every frame.
    std::vector<ThreadEntry> threads{{1, 0, &frame}};
    uint32_t script = 0;
    uint64_t aimed = 0;
    std::map<uint64_t, Thing> things;
    std::map<std::string, Kind> models;
    std::map<std::string, std::vector<std::string>> clips;  // by dictionary
    std::map<std::string, std::map<std::string, bool>> effects;     // by dictionary; whether each loops
    std::map<std::wstring, std::wstring> files;             // of mods\opensix\scenes
    std::map<uint32_t, std::string> weapons;                // by the hash they are given by; the model of each
    uint32_t inHand = 0x5595784F;                           // the player's weapon; the bare hand

    // What came of it.
    std::vector<Played> calls;
    std::vector<uint64_t> cleared;  // peds' tasks
    std::vector<uint64_t> secondCleared;    // those beside their movement
    std::vector<uint64_t> stopped;  // clips alone
    std::vector<uint64_t> warpedOut;        // peds out of vehicles
    std::vector<Vec3> teleports;
    std::vector<Started> started;   // effects
    std::set<int> looping;          // those that still run, by their handles
    std::vector<Bullet> bullets;
    std::map<int, Camera> cameras;  // those there are, by their handles
    std::vector<uint64_t> leftOut;  // of every look along a way, whom it goes through
    std::map<int, std::optional<Side>> looks;   // what was met by those that weren't asked for yet, by their handles
    std::set<uint32_t> showing;     // the threads that have the world seen through the scripts' camera that is on
    std::vector<std::pair<Tone, std::wstring>> lines;
    std::wstring copied;
};

extern MadeUpGame g_game;

constexpr uint64_t kYou = 7;
constexpr float kQuarter = 1.5707964f;

// Prints a check's outcome and counts the failed ones.
void Check(const char* name, bool condition);
int Failures();

// Runs the game for some frames, or until there is no work left.
void Frames(int count);
// Runs it until `done`, for five seconds at most.
bool Until(const std::function<bool()>& done);
// Every clip has come to its end.
void EndClips();
// Ends the script thread that natives run as. The game takes away its cameras and what it had shown through them.
void EndScript();
int BoneNumber(const char* bone);

// Whether the console printed a line with this text.
bool Printed(const wchar_t* text, Tone tone);
// Whether it printed this and nothing else.
bool Said(const wchar_t* text, Tone tone);

bool Near(float a, float b);
bool Near(const Vec3& a, const Vec3& b);

void TestScenes();
void TestWalk();
