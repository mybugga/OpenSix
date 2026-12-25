// Tests the lists of the game's entities (larp/larp_pools.cpp) on made-up pools: fifty entities in a row, a metre apart, and
// a small number of slots for their handles. Every fifth has no model, the others have two in turn.
#include "../larp/larp_pools.h"

#include <windows.h>

#include <cstdio>
#include <cstring>
#include <set>
#include <vector>

namespace
{
constexpr int kEntities = 50, kEmpty = 7;       // one place in the pool is empty
constexpr uint32_t kTag = 0x01000000, kObjects = 4;

struct alignas(16) Entity
{
    uint64_t handle;
    float x;
    uint8_t unused[0x20 - 0xC];
    const uint8_t* place;
    uint8_t rest[0x100 - 0x28];
};

struct Header
{
    uint64_t elements;
    uint32_t stride, capacity, live, unused;
    uint64_t pages, next, words;
    uint32_t tags;
};

int g_failures;
Entity g_entities[kEntities];
uint32_t g_words[kEntities];
Header g_pool, g_slots;
uint64_t g_table[32];
const uint8_t* g_slotsAt = reinterpret_cast<const uint8_t*>(&g_slots);
int g_locked, g_asked;
bool g_faults;
// A place in the world for each model, with its number, and what is known of the models.
uint8_t g_places[3][0x80], g_models[2][0x80];

void Check(const char* name, bool condition)
{
    std::printf("%s %s\n", condition ? "ok  " : "FAIL", name);
    if (!condition)
        g_failures++;
}

uintptr_t Model(uint32_t number)
{
    if (g_faults || number > 1)
        RaiseException(EXCEPTION_BREAKPOINT, 0, 0, nullptr);
    return reinterpret_cast<uintptr_t>(g_models[number]);
}

// As the game does it: a handle takes a slot, and without one left the game stops.
uint64_t Handle(uintptr_t at, void* out, int mode)
{
    auto& entity = *reinterpret_cast<Entity*>(at);
    g_asked++;
    if (g_faults || (!entity.handle && mode == 2 && g_slots.live == g_slots.capacity))
        RaiseException(EXCEPTION_BREAKPOINT, 0, 0, nullptr);
    if (!entity.handle && mode == 2)
        entity.handle = 1000 + ++g_slots.live;
    ShviGuid handle = {entity.handle, entity.handle ? 5ull : 0};
    std::memcpy(out, &handle, sizeof(handle));
    return entity.handle;
}

const EntityPools g_pools = {reinterpret_cast<const uint8_t*>(g_table), nullptr, [](void*) { g_locked++; }, [](void*) { g_locked--; }, Handle,
    [](float* out, uintptr_t entity, int) { out[0] = reinterpret_cast<Entity*>(entity)->x; out[1] = out[2] = 0; }, Model, &g_slotsAt};

// A fresh game: `slots` for handles, `used` of them by things that aren't in the pool, and the first `known` entities have one.
void Begin(uint32_t slots, uint32_t used, int known)
{
    std::memset(g_entities, 0, sizeof(g_entities));
    for (uint32_t i = 0; i < 3; i++)
    {
        uint32_t number = i < 2 ? i : 0x3FFFFF;
        std::memcpy(g_places[i] + 0x5C, &number, sizeof(number));
        uint64_t name = 500 + i;
        if (i < 2)
            std::memcpy(g_models[i] + 0x60, &name, sizeof(name));
    }
    for (int i = 0; i < kEntities; i++)
    {
        g_entities[i].x = static_cast<float>(i);
        g_entities[i].place = i % 5 ? g_places[i % 2] : i % 10 ? g_places[2] : nullptr;
        g_entities[i].handle = i < known ? 1 + i : 0;
        g_words[i] = i == kEmpty ? 5 : kTag | 5;
    }
    g_pool = {reinterpret_cast<uint64_t>(g_entities), sizeof(Entity), kEntities, kEntities - 1, 0, 0, 0, reinterpret_cast<uint64_t>(g_words), kTag};
    g_slots = {0, 32, slots, used, 0, 0, 0, 0, kTag};
    g_table[kObjects] = reinterpret_cast<uint64_t>(&g_pool);
    g_locked = g_asked = 0;
    g_faults = false;
}

std::set<uint64_t> List(int32_t count = 100)
{
    ShviGuid found[100] = {};
    std::set<uint64_t> handles;
    int32_t listed = ListEntities(g_pools, kObjects, found, count);
    for (int32_t i = 0; i < listed; i++)
        handles.insert(found[i].lo);
    return static_cast<int32_t>(handles.size()) == listed ? handles : std::set<uint64_t>{};
}

std::vector<Nearby> Near(const Around& around, int32_t count = 100)
{
    std::vector<Nearby> found(count);
    found.resize(ListNearby(g_pools, kObjects, around, found.data(), count));
    return found;
}
} // namespace

int main()
{
    Begin(1000, 100, 0);
    Check("entities: all that live are listed", CountEntities(g_pools, kObjects) == 49 && List().size() == 49 && !g_entities[kEmpty].handle && g_slots.live == 149);
    Check("entities: the next list gives nothing new", List().size() == 49 && g_slots.live == 149 && !g_locked);
    Begin(1000, 100, 0);
    Check("entities: no more than asked for", List(10).size() == 10 && g_slots.live == 110);

    Begin(40, 10, 5);
    Check("entities: a quarter of the slots stays free", List().size() == 25 && g_slots.live == 30);
    Check("entities: then only those that have one are listed", List().size() == 25 && g_slots.live == 30);
    g_entities[45].handle = 77;
    Check("entities: wherever they are", List().contains(77));
    Begin(40, 40, 3);
    Check("entities: with no slot left none is taken", List().size() == 3 && g_slots.live == 40 && !g_locked);

    Begin(40, 0, 20);
    Around middle = {20, 0, 0, 3};
    std::vector<Nearby> found = Near(middle);
    Check("entities: those around a place, without giving any a handle", found.size() == 7 && found[0].x == 17 && found[6].x == 23 && !g_slots.live && !g_locked);
    Check("entities: with the handles that they have", found[2].handle.lo == 20 && !found[3].handle.lo);
    Check("entities: and their models", found[0].model == 501 && found[1].model == 500 && !found[3].model && !Near({25, 0, 0, 0})[0].model);
    Check("entities: around, not beside", Near({20, 9, 0, 3}).empty());
    Check("entities: no more around than asked for", Near(middle, 4).size() == 4);
    Check("entities: only the one that is meant is given a handle", HandleOf(g_pools, found[4]).lo == 1001 && g_slots.live == 1 && g_entities[21].handle == 1001 && !g_entities[22].handle);
    Check("entities: one that has a handle keeps it", HandleOf(g_pools, found[2]).lo == 20 && g_slots.live == 1);
    g_words[22]++;
    Check("entities: one that has gone since is given none", !HandleOf(g_pools, found[5]).lo && g_slots.live == 1 && !g_locked);
    g_slots.live = 37;
    Check("entities: a single one is given a handle where a list isn't", List().size() == 20 && HandleOf(g_pools, found[6]).lo == 1038);
    Check("entities: but the last are the game's", !HandleOf(g_pools, found[3]).lo && g_slots.live == 38 && !g_locked);

    Begin(1000, 0, 0);
    g_faults = true;
    Check("entities: a fault in the game's code ends the list and the lock", List().empty() && g_asked == 1 && !g_locked);
    Check("entities: and so around a place", Near(middle).empty() && !HandleOf(g_pools, found[3]).lo && !g_locked);
    Begin(1000, 0, 0);
    g_pool.stride = 0;
    Check("entities: a pool that isn't one is left alone", List().empty() && !CountEntities(g_pools, kObjects) && !g_asked);
    Begin(1000, 0, 0);
    g_slotsAt = nullptr;
    Check("entities: before the game has slots nothing is given", List().empty() && !g_locked);
    std::printf(g_failures ? "%d failed\n" : "all passed\n", g_failures);
    return g_failures ? 1 : 0;
}
