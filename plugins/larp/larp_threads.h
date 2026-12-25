#pragma once

#include <algorithm>
#include <cstdint>

// The game's table of script threads, and which of them the plugin's natives run as. Kept apart from the game so it can be
// tested on its own.

struct ThreadEntry
{
    uint32_t id;
    uint32_t pad;
    void* thread;
};

// The entry of the thread to run natives as: that of `id`, the one they ran as before, for as long as it is usable; else the
// first usable one, or null. What a native makes belongs to the thread it ran as, and a new thread can come anywhere in the
// table, also before that one.
template <class Usable>
const ThreadEntry* ThreadToRunAs(const ThreadEntry* entries, uint32_t count, uint32_t id, Usable usable)
{
    const ThreadEntry* end = entries + count;
    const ThreadEntry* before = std::find_if(entries, end, [&](const ThreadEntry& entry) { return id && entry.id == id; });
    if (before != end && usable(*before))
        return before;
    const ThreadEntry* first = std::find_if(entries, end, usable);
    return first == end ? nullptr : first;
}
