#pragma once

#include <string>

// Reads the run-time redirects of archive entries from <manifest> (mods\opensix-redirects.txt, written by OpenSix) and
// starts a worker that patches each archive's table in memory once the game has mounted it. Safe to call from DllMain.
void StartArchiveRedirects(const std::wstring& manifest);
