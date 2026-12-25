// The entity pools (see larp_pools.h). A pool's header: {elements, stride:4, capacity:4, live:4, ..., a word for each
// element at +28h, tag mask:4 at +30h}; an element whose word has every tag bit set is a live entity.
#include "larp_pools.h"

#include <windows.h>

#include <cstring>

#include "larp_natives.h"

namespace
{
// What the handle function is asked for: the handle an entity has, or one in any case.
constexpr int kOnlyItsHandle = 0, kAnyHandle = 2;
// The part of the slots that stays free: a quarter after a list, a twentieth after a single handle.
constexpr uint32_t kAfterList = 4, kAfterOne = 20;
// An entity's place in the world, with the number of its model, and a model's name in what is known of it.
constexpr size_t kEntityPlace = 0x20, kPlaceModel = 0x5C, kModelName = 0x60;
constexpr uint32_t kNoModel = 0x3FFFFF;     // in the low bits of the number

struct Pool
{
    uint64_t elements;
    const uint32_t* words;
    uint32_t stride;
    uint32_t capacity;
    uint32_t live;
    uint32_t tags;
};

template <class T>
T At(const uint8_t* header, size_t offset)
{
    T value;
    std::memcpy(&value, header + offset, sizeof(value));
    return value;
}

bool ReadPool(const EntityPools& pools, uint32_t type, Pool& pool)
{
    auto header = At<uint64_t>(pools.table, 8ull * type);
    if (!PlausiblePointer(header, 8))
        return false;
    auto* at = reinterpret_cast<const uint8_t*>(header);
    auto words = At<uint64_t>(at, 0x28);
    pool = {At<uint64_t>(at, 0), reinterpret_cast<const uint32_t*>(words), At<uint32_t>(at, 0x08), At<uint32_t>(at, 0x0C), At<uint32_t>(at, 0x10), At<uint32_t>(at, 0x30)};
    return PlausiblePointer(pool.elements, 4) && PlausiblePointer(words, 4) && pool.stride >= 0x80 && pool.stride <= 0x20000 &&
        pool.capacity && pool.capacity <= 0x40000 && pool.live <= pool.capacity && pool.tags;
}

bool Lives(const Pool& pool, uint32_t index)
{
    return (pool.words[index] & pool.tags) == pool.tags;
}

uintptr_t EntityAt(const Pool& pool, uint32_t index)
{
    return static_cast<uintptr_t>(pool.elements + uint64_t(index) * pool.stride);
}

// How many entities may still be given a handle when one in `part` slots is to stay free.
uint32_t SlotsToSpare(const EntityPools& pools, uint32_t part)
{
    const uint8_t* header = *pools.slots;
    if (!header)
        return 0;
    auto capacity = At<uint32_t>(header, 0x0C), used = At<uint32_t>(header, 0x10);
    uint32_t usable = capacity - capacity / part;
    return used < usable ? usable - used : 0;
}

uint64_t ModelOf(const EntityPools& pools, uintptr_t entity)
{
    auto place = At<uint64_t>(reinterpret_cast<const uint8_t*>(entity), kEntityPlace);
    uint32_t number = place ? At<uint32_t>(reinterpret_cast<const uint8_t*>(place), kPlaceModel) : kNoModel;
    uintptr_t model = (number & kNoModel) != kNoModel ? pools.model(number) : 0;
    return model ? At<uint64_t>(reinterpret_cast<const uint8_t*>(model), kModelName) : 0;
}

// Calls `each(index, entity)` for the live entities of a pool while it is locked, until it says to stop.
template <class Each>
void ForEach(const EntityPools& pools, const Pool& pool, const Each& each)
{
    pools.enter(pools.lock);
    __try
    {
        uint32_t seen = 0;
        for (uint32_t i = 0; i < pool.capacity && seen < pool.live; i++)
            if (Lives(pool, i))
            {
                seen++;
                if (!each(i, EntityAt(pool, i)))
                    break;
            }
    }
    __finally
    {
        pools.leave(pools.lock);
    }
}

int32_t HandlesOf(const EntityPools& pools, const Pool& pool, ShviGuid* out, int32_t count)
{
    int32_t listed = 0;
    uint32_t spare = SlotsToSpare(pools, kAfterList);
    ForEach(pools, pool, [&](uint32_t, uintptr_t entity)
    {
        alignas(16) ShviGuid handle = {};
        pools.handle(entity, &handle, kOnlyItsHandle);
        if (!handle.lo && !handle.hi && spare)
        {
            pools.handle(entity, &handle, kAnyHandle);
            spare--;
        }
        if (handle.lo || handle.hi)
            out[listed++] = handle;
        return listed < count;
    });
    return listed;
}

int32_t NearbyOf(const EntityPools& pools, const Pool& pool, uint32_t type, const Around& around, Nearby* out, int32_t count)
{
    int32_t listed = 0;
    ForEach(pools, pool, [&](uint32_t index, uintptr_t entity)
    {
        alignas(16) float at[4] = {};
        pools.place(at, entity, 0);
        float x = at[0] - around.x, y = at[1] - around.y, z = at[2] - around.z;
        if (x * x + y * y + z * z > around.metres * around.metres)
            return true;
        alignas(16) ShviGuid handle = {};
        pools.handle(entity, &handle, kOnlyItsHandle);
        out[listed++] = {type, index, pool.words[index], ModelOf(pools, entity), at[0], at[1], at[2], handle};
        return listed < count;
    });
    return listed;
}

ShviGuid GiveHandle(const EntityPools& pools, const Pool& pool, const Nearby& entity)
{
    alignas(16) ShviGuid handle = {};
    pools.enter(pools.lock);
    __try
    {
        if (entity.index < pool.capacity && pool.words[entity.index] == entity.word && SlotsToSpare(pools, kAfterOne))
            pools.handle(EntityAt(pool, entity.index), &handle, kAnyHandle);
    }
    __finally
    {
        pools.leave(pools.lock);
    }
    return handle;
}
} // namespace

int32_t ListEntities(const EntityPools& pools, uint32_t type, ShviGuid* out, int32_t count)
{
    __try
    {
        Pool pool;
        return ReadPool(pools, type, pool) ? HandlesOf(pools, pool, out, count) : 0;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return 0;
    }
}

int32_t ListNearby(const EntityPools& pools, uint32_t type, const Around& around, Nearby* out, int32_t count)
{
    __try
    {
        Pool pool;
        return ReadPool(pools, type, pool) ? NearbyOf(pools, pool, type, around, out, count) : 0;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return 0;
    }
}

ShviGuid HandleOf(const EntityPools& pools, const Nearby& entity)
{
    __try
    {
        Pool pool;
        return entity.handle.lo || entity.handle.hi ? entity.handle : ReadPool(pools, entity.type, pool) ? GiveHandle(pools, pool, entity) : ShviGuid{};
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return {};
    }
}

int32_t CountEntities(const EntityPools& pools, uint32_t type)
{
    __try
    {
        Pool pool;
        return ReadPool(pools, type, pool) ? static_cast<int32_t>(pool.live) : 0;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return 0;
    }
}
