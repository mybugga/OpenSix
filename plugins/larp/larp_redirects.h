#pragma once

#include <cstdint>
#include <string>
#include <vector>

// Reads the run-time redirects of archive entries from the manifest files OpenSix writes (mods\opensix\redirects\*.txt,
// in load order: a later line for the same entry replaces an earlier one) and starts a worker that patches each archive's
// table in memory once the game has mounted it. Safe to call from DllMain.
void StartArchiveRedirects(const std::vector<std::wstring>& manifests, bool hasAdditions);

// A redirect whose chunk items are more than the entry's own list holds in this copy of its archive's table (a class
// registry grown past 256 KB by addon vehicles): the table's replacement (larp_addons) gives them room.
struct LongChunkList
{
    uint32_t recordAt, rowAt;   // from the table's start
    uint8_t kind;
    std::vector<uint8_t> record, items;
};

// Those of the archive whose table <header> starts, that aren't in it yet.
std::vector<LongChunkList> LongChunkLists(const uint8_t* header);

// Marks one placed in the table's replacement.
void LongChunkListPlaced(uint64_t archive, uint32_t recordAt);
