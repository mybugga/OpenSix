#pragma once

#include <cstdint>
#include <string>
#include <vector>

// Reads the new archive entries from the manifest files OpenSix writes (the "add" lines of mods\opensix\redirects\*.txt,
// in load order: a later entry of the same name in the same archive replaces an earlier one) and starts a worker that adds
// them to each archive's table in memory and registers them with the game once it has mounted and registered the archive.
// Safe to call from DllMain.
bool StartArchiveAdditions(const std::vector<std::wstring>& manifests);

// How many files of a kind (the last number of a resource record) the manifests add.
uint32_t AddedFiles(uint32_t kind);

// Called from the table-setup hook (larp_redirects) for an archive the game's packfile constructor is setting up, before
// it registers the archive: gives the packfile its table with the archive's new entries added, so the game registers
// them with the archive's own, on every mount (the worker adds them only once, after registration, which a re-mount of
// the archive undoes).
void ExtendAtSetup(uint8_t* packfile);

// Tells the worker that ExtendAtSetup runs on every mount (the mount hook is installed), so it never extends a table
// itself and only registers the entries the game didn't.
void SetAdditionsAtMount();

// Called before the archive mount hooks for the supported executable.
void InstallNamedArchiveLookup(uint8_t* image);
