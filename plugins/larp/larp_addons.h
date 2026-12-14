#pragma once

#include <cstdint>
#include <string>

// Reads the new archive entries from <manifest> (the "add" lines of mods\opensix-redirects.txt, written by OpenSix) and
// starts a worker that adds them to each archive's table in memory and registers them with the game once it has
// mounted and registered the archive. Safe to call from DllMain.
void StartArchiveAdditions(const std::wstring& manifest);

// Called from the table-setup hook (larp_redirects) for an archive the game's packfile constructor is setting up, before
// it registers the archive: gives the packfile its table with the archive's new entries added, so the game registers
// them with the archive's own, on every mount (the worker adds them only once, after registration, which a re-mount of
// the archive undoes).
void ExtendAtSetup(uint8_t* packfile);

// Tells the worker that ExtendAtSetup runs on every mount (the mount hook is installed), so it never extends a table
// itself and only registers the entries the game didn't.
void SetAdditionsAtMount();
