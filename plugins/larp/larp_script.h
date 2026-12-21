#pragma once

#include <functional>
#include <string>

// Our work on the game's script thread: once per game frame, from inside one of the game's scripts (right after it
// calls GET_PLAYER_PED or PLAYER_PED_ID, natives the scripts call many times a frame), so every native runs as that
// script, as one of the game's C++ script threads (ScriptCaller). Only calls made by the game's own code count: another
// mod calling those natives from its own thread is passed through and nothing of ours runs in it. The script update
// hook only counts frames; every hook calls the game's code first and passes its result back untouched, so mods that
// hook the same functions keep working.

// Puts the hooks in. Call after NativesInit; false (with `problem`) when one could not go in.
bool StartScriptHooks(std::wstring& problem);

// Work done over several frames: `step` runs once per game frame until it returns true. When `timeoutMs` pass first,
// it is dropped and `expired` runs instead. Both run on the script thread.
void PostJob(std::function<bool()> step, unsigned timeoutMs = 10000, std::function<void()> expired = {});

// Runs once per game frame on the script thread, before the jobs (work the game honours only for the frame it is
// asked on, such as disabling controls).
void SetFrameWork(void (*work)());

// Whether a game script ran our work within the last second.
bool ScriptsRunning();
