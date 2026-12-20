#pragma once

#include <string>
#include <vector>

// Reads the run-time redirects of archive entries from the manifest files OpenSix writes (mods\opensix\redirects\*.txt,
// in load order: a later line for the same entry replaces an earlier one) and starts a worker that patches each archive's
// table in memory once the game has mounted it. Safe to call from DllMain.
void StartArchiveRedirects(const std::vector<std::wstring>& manifests, bool hasAdditions);
