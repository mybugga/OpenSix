#pragma once

#include "larp_entities.h"
#include "larp_scene_file.h"

// Playing clips on peds, vehicles and objects, as the game's scripts do (larp_animations.cpp), and what the console plays
// with several of them: scenes (larp_scene.cpp) and the player's own walk (larp_walk.cpp). On the script thread; starting
// one builds a script object, so it takes a ScriptCaller.

// Bits of PlaySettings: over and over, and staying in the last pose; beside what the ped does, whose legs walk on; ending
// when it is made to move.
constexpr uint64_t kPlayLoop = 1, kPlayKeepPose = 2, kTaskBesideMovement = 1, kTaskUntilMove = 2, kLimbsLegsWalkOn = 1 << 15;

// A clip and who plays it; the names as their hashes.
struct Playing
{
    Guid entity;
    int dictionary = 0;
    int clip = 0;
    bool beside = false;    // what a ped does otherwise, which goes on when the clip ends (kTaskBesideMovement)
};

// The number of a dictionary or clip by its name; 0 for an empty one.
int NameHash(const std::wstring& name);
// Asks for a dictionary. True once it is there and clips can be started; ask every frame until then.
bool DictionaryReady(int dictionary);
bool DictionaryExists(int dictionary);
// Starts a clip. With `from`, the entity is put there and the clip's own way carries it on from there, wherever the clip
// itself has it begin; the game raises or lowers a ped by what it is bigger or smaller than the standard body. Without, it
// plays where the entity is. `phase`, 0 to 1, is where in the clip it starts. False when the game's settings object
// couldn't be made.
bool StartClip(const Playing& playing, const PlaySettings& settings, const ScenePlace* from, float phase = 0);
// Whether the clip plays. It does from some frames after the start on; one that isn't in the dictionary never does.
bool IsPlaying(const Playing& playing);
// How far it is, 0 to 1; 0 too while it doesn't play.
float ClipPhase(const Playing& playing);
// Ends the clip if it plays; with `alone`, whatever else a ped is told to do goes on.
void StopClip(const Playing& playing, bool alone = false);

// The scene of an animation of OpenSix's builder, by the name it has there or its dictionary's. None, and the console says
// why, when there is none here, another version wrote it or it is damaged. On any thread.
std::optional<Scene> SceneNamed(const std::wstring& name);
// Ends the scene that `animscene` plays, if any. False when there is none.
bool EndScene();
// Ends the walk that `animwalk` gave the player, if any. False when there is none.
bool EndWalk();
