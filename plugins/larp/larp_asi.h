#pragma once

#include <string>

// ASI plugins for GTA VI: starts a worker that waits for larp to map the game image (a module named "larp-image-..."),
// then loads every *.asi in <folder>, so a plugin finds the game's code in memory when it attaches. Logs to <log>.
// Safe to call from DllMain: the plugins load on the worker, outside the loader lock.
void StartAsiLoader(const std::wstring& folder, const std::wstring& log);

// Waits until the ASI plugins have loaded (at once when there is no asi folder), so hooks put in afterwards sit on top
// of theirs.
void WaitForAsiPlugins();
