#pragma once

#include <string>

// ASI plugins for GTA VI: starts a worker that waits for larp to map the game image (a module named "larp-image-..."),
// then loads every *.asi in <folder>, so a plugin finds the game's code in memory when it attaches. First it loads
// <scriptHook> (our ScriptHookVI.dll, see larp_shv.h) when it is there, so plugins written for ScriptHookVI find the
// DLL they import. Logs to <log>. Safe to call from DllMain: the plugins load on the worker, outside the loader lock.
void StartAsiLoader(const std::wstring& folder, const std::wstring& log, const std::wstring& scriptHook);

// Loads <scriptHook> if it isn't loaded, then every *.asi of the folder that isn't loaded (new plugins, and ones that
// were unloaded); how many plugins loaded. Not from DllMain.
int LoadNewAsiPlugins();
// Lets go of <scriptHook> (loaded again by LoadNewAsiPlugins).
void ReleaseScriptHook();

// A line in the ASI loader's log (any thread).
void AsiLog(const wchar_t* format, ...);

// Waits until the ASI plugins have loaded (at once when there is no asi folder), so hooks put in afterwards sit on top
// of theirs.
void WaitForAsiPlugins();
