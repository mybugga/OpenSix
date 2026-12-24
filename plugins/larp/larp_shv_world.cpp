// ScriptHookVI's world calls (see larp_shv_world.h). Game facts, as ScriptHookVI 1.0 has them:
//   - The entity pools: a table of pool headers by entity type, each {elements, stride:4, capacity:4, live:4, ...,
//     slots at +28h, tag mask:4 at +30h}; a slot whose word has every tag bit set holds a live entity. The pools'
//     lock, its lock and unlock functions and the function that makes an entity's handle are taken from the code of
//     GET_PLAYER_PED and of native 011502588BA7C4E6 (a seat lookup), which both take the lock first.
//   - The control lock: the function that disables every control for a time, called on the main and the empty control
//     set with the default flags | 46h; [set + 381Ch] = 0 clears it.
//   - The render camera: GET_FINAL_RENDERED_CAM_ROT and _FOV call the functions that give its matrix and field of view;
//     GET_SCREEN_COORD_FROM_WORLD_COORD reads the viewports ({index}, then an array of view and projection matrices).
//   - The entity mask colours: a manager pointer and the function that sets a channel's colour (layer + 2).
#include "larp_shv_world.h"

#include <windows.h>

#include <cmath>
#include <cstring>

#include "larp_natives.h"

namespace
{
using LockFunction = void (*)(void* lock);
using HandleFunction = uint64_t (*)(uintptr_t entity, void* out, int mode);
using DisableAllFunction = int64_t (*)(uintptr_t controls, int32_t ms, uint32_t flags);
using CameraMatrixFunction = void (*)(float* out);
using CameraFovFunction = float (*)();
using MaskColorFunction = void (*)(void* manager, uint32_t channel, const float* rgba, float intensity, float weight);

constexpr uint64_t kGetPlayerPed = 0x2DFE46C8D8A0DAA1ull;
constexpr uint64_t kSeatLookup = 0x011502588BA7C4E6ull;
constexpr uint64_t kGetFinalRenderedCamRot = 0x7A22D9359FD97A42ull;
constexpr uint64_t kGetFinalRenderedCamFov = 0xE1AF7095FB508868ull;
constexpr uint64_t kGetScreenCoordFromWorldCoord = 0x3374F13934AF2850ull;

struct Pools
{
    uint8_t* table;
    uint8_t* lock;
    LockFunction enter;
    LockFunction leave;
    HandleFunction handle;
} g_pools;

struct Controls
{
    uint8_t* main;
    uint8_t* empty;
    const uint32_t* defaultFlags;
    DisableAllFunction disableAll;
} g_controls;

struct Camera
{
    CameraMatrixFunction matrix;
    CameraFovFunction fov;
    const uint8_t* viewportIndex;
    const uint8_t* viewports;
    uint32_t stride;
} g_camera;

struct Mask
{
    void* const* manager;
    MaskColorFunction setColor;
} g_mask;

bool InGameData(const void* address)
{
    auto at = static_cast<const uint8_t*>(address);
    return at >= GameBase() && at < GameBase() + GameSize() && !InGameCode(at);
}

// The target of the `nth` call in the first `length` bytes of `function` that lands in the game's code, or null.
uint8_t* NthCall(const uint8_t* function, size_t length, int nth)
{
    if (!function || !InGameCode(function))
        return nullptr;
    for (size_t i = 0; i + 5 <= length; i++)
        if (function[i] == 0xE8)
        {
            uint8_t* target = RipTarget(function + i + 1, 4);
            if (InGameCode(target) && --nth == 0)
                return target;
        }
    return nullptr;
}

uint8_t* FindPoolTable()
{
    if (uint8_t* at = ScanImage("B8 11 05 00 00 48 8D 0D ? ? ? ? C4 E2 78 F7 C7 48 8B 04"); at && InGameData(RipTarget(at + 8, 4)))
        return RipTarget(at + 8, 4);
    if (uint8_t* at = ScanImage("0F B6 48 30 48 8D 15 ? ? ? ? 4C 8B 04 CA"); at && InGameData(RipTarget(at + 7, 4)))
        return RipTarget(at + 7, 4);
    return nullptr;
}

// GET_PLAYER_PED's first bytes are our hook's jump (larp_script), so its code is matched from after the prologue.
void FindPools()
{
    auto* ped = static_cast<uint8_t*>(NativeHandler(kGetPlayerPed));
    auto* seat = static_cast<uint8_t*>(NativeHandler(kSeatLookup));
    uint8_t* table = FindPoolTable();
    if (!table || !ped || !seat || !MatchesAt(ped + 7, "83 79 10 00 48 89 CE 78 ? 48 8D 3D ? ? ? ? 48 89 F9 E8 ? ? ? ?") ||
        !MatchesAt(seat, "56 57 53 48 83 EC 40 83 79 10 00 48 89 CE 78 ? 48 8D 3D ? ? ? ? 48 89 F9 E8 ? ? ? ? 48 8B 06 48 8D 5C 24 30 "
            "48 8D 54 24 20 48 89 D9 C5 F8 10 00 44 8B 40 10 C5 F8 29 02 E8 ? ? ? ? C5 F8 10 03 48 8B 46 08 48 89 F9 C5 F8 11 00 "
            "48 83 C4 40 5B 5F 5E E9 ? ? ? ?"))
        return;
    uint8_t* lock = RipTarget(ped + 19, 4);
    uint8_t* enter = RipTarget(seat + 27, 4);
    uint8_t* leave = RipTarget(seat + 87, 4);
    uint8_t* seatWorker = RipTarget(seat + 60, 4);
    if (!InGameData(lock) || RipTarget(seat + 19, 4) != lock || RipTarget(ped + 27, 4) != enter || !InGameCode(enter) ||
        !InGameCode(leave) || !InGameCode(seatWorker) || !MatchesAt(enter, "41 57 41 56 56 57 55 53 48 83 EC 28 8B 69 1C") ||
        !MatchesAt(leave, "48 8B 01 FF 49 10 75 ?") ||
        !MatchesAt(seatWorker, "56 57 48 83 EC 38 48 89 CE 48 8B 02 48 8B 4A 08 48 89 44 24 28 48 89 4C 24 30 48 85 C0 74 ? 48 8D 4C 24 28 "
            "44 89 C7 E8 ? ? ? ? 48 85 C0 C5 F8 57 C0 0F 94 C1 83 FF FF C5 F8 11 06 0F 9C C2 08 CA 75 ? 8B 88 9C 00 00 00 E8 ? ? ? ? "
            "48 85 C0 74 ? FF C7 48 83 C0 40 48 89 C1 89 FA E8 ? ? ? ? 48 85 C0 74 ? 48 89 C1 48 89 F2 41 B8 02 00 00 00 48 83 C4 38 "
            "5F 5E E9 ? ? ? ?"))
        return;
    uint8_t* handle = RipTarget(seatWorker + 124, 4);
    if (!InGameCode(handle) || !MatchesAt(handle, "41 56 56 57 53 48 83 EC 38 C5 F8 57 C0 48 89 D6 48 89 CF C5 F8 29 44 24 20 41 83 F8 02 "
            "74 ? 41 83 F8 01 75 ?"))
        return;
    g_pools = {table, lock, reinterpret_cast<LockFunction>(enter), reinterpret_cast<LockFunction>(leave),
        reinterpret_cast<HandleFunction>(handle)};
}

void FindControls()
{
    uint8_t* at = ScanImage("8B 35 ? ? ? ? 48 8D 0D ? ? ? ? BA F4 01 00 00 83 CE 46 41 89 F0 E8 ? ? ? ? 48 8D 0D ? ? ? ?");
    if (!at || !InGameData(RipTarget(at + 9, 4)) || !InGameCode(RipTarget(at + 25, 4)))
        return;
    uint8_t* flags = RipTarget(at + 2, 4);
    uint8_t* empty = RipTarget(at + 32, 4);
    g_controls = {RipTarget(at + 9, 4), InGameData(empty) ? empty : nullptr,
        InGameData(flags) ? reinterpret_cast<const uint32_t*>(flags) : nullptr, reinterpret_cast<DisableAllFunction>(RipTarget(at + 25, 4))};
}

void FindCamera()
{
    uint8_t* rotation = NthCall(static_cast<uint8_t*>(NativeHandler(kGetFinalRenderedCamRot)), 80, 2);
    uint8_t* matrix = NthCall(rotation, 48, 1);
    uint8_t* fov = NthCall(static_cast<uint8_t*>(NativeHandler(kGetFinalRenderedCamFov)), 64, 2);
    if (matrix && fov)
    {
        g_camera.matrix = reinterpret_cast<CameraMatrixFunction>(matrix);
        g_camera.fov = reinterpret_cast<CameraFovFunction>(fov);
    }
    uint8_t* project = NthCall(static_cast<uint8_t*>(NativeHandler(kGetScreenCoordFromWorldCoord)), 96, 2);
    if (!project)
        return;
    uint8_t* viewports = nullptr;
    for (size_t i = 0; i + 5 <= 40 && !viewports; i++)
        if ((project[i] == 0xE8 || project[i] == 0xE9) && InGameCode(RipTarget(project + i + 1, 4)))
            viewports = RipTarget(project + i + 1, 4);
    if (!viewports)
        return;
    const uint8_t* index = nullptr;
    const uint8_t* array = nullptr;
    uint32_t stride = 0;
    for (size_t i = 0; i + 14 <= 220; i++)
    {
        const uint8_t* code = viewports + i;
        if (!index && code[0] == 0x48 && code[1] == 0x8D && code[2] == 0x05 && InGameData(RipTarget(code + 3, 4)))
            index = RipTarget(code + 3, 4);
        uint32_t size = 0;
        std::memcpy(&size, code + 10, 4);
        if (!array && code[0] == 0x48 && code[1] == 0x8D && code[2] == 0x0D && code[7] == 0x48 && code[8] == 0x69 && code[9] == 0xC0 &&
            InGameData(RipTarget(code + 3, 4)) && size >= 0x200 && size <= 0x2000)
        {
            array = RipTarget(code + 3, 4);
            stride = size;
        }
    }
    if (index && array)
    {
        g_camera.viewportIndex = index;
        g_camera.viewports = array;
        g_camera.stride = stride;
    }
}

void FindMask()
{
    uint8_t* at = ScanImage("48 8B 35 ? ? ? ? 4C 8D 44 24 60 BF 00 00 80 3F BA 02 00 00 00 89 7C 24 20 48 89 F1 C5 F8 28 DE C4 C1 78 29 00 E8 ? ? ? ?");
    if (!at || !InGameData(RipTarget(at + 3, 4)) || !MatchesAt(RipTarget(at + 39, 4), "56 57 48 83 EC 28 83 FA 09 77"))
        return;
    g_mask = {reinterpret_cast<void* const*>(RipTarget(at + 3, 4)), reinterpret_cast<MaskColorFunction>(RipTarget(at + 39, 4))};
}

void FindAll()
{
    __try
    {
        FindPools();
        FindControls();
        FindCamera();
        FindMask();
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
    }
}

bool PlausiblePointer(uint64_t value, uint64_t alignment)
{
    return value >= 0x10000 && value < 0x7FFFFFFFFFFF && (value & (alignment - 1)) == 0;
}

struct PoolView
{
    uint64_t elements;
    const uint32_t* slots;
    uint32_t stride;
    uint32_t capacity;
    uint32_t live;
    uint32_t tags;
};

bool ReadPool(uint32_t type, PoolView& pool)
{
    uint64_t header = *reinterpret_cast<const uint64_t*>(g_pools.table + 8ull * type);
    if (!PlausiblePointer(header, 8))
        return false;
    auto* at = reinterpret_cast<const uint8_t*>(header);
    uint64_t slots = 0;
    std::memcpy(&pool.elements, at, 8);
    std::memcpy(&pool.stride, at + 0x08, 4);
    std::memcpy(&pool.capacity, at + 0x0C, 4);
    std::memcpy(&pool.live, at + 0x10, 4);
    std::memcpy(&slots, at + 0x28, 8);
    std::memcpy(&pool.tags, at + 0x30, 4);
    pool.slots = reinterpret_cast<const uint32_t*>(slots);
    return PlausiblePointer(pool.elements, 4) && PlausiblePointer(slots, 4) && pool.stride >= 0x80 && pool.stride <= 0x20000 &&
        pool.capacity && pool.capacity <= 0x40000 && pool.live <= pool.capacity && pool.tags;
}

int32_t CollectLocked(const PoolView& pool, ShviGuid* out, int32_t count)
{
    int32_t written = 0;
    g_pools.enter(g_pools.lock);
    __try
    {
        uint32_t seen = 0;
        for (uint32_t i = 0; i < pool.capacity && written < count && seen < pool.live; i++)
        {
            if ((pool.slots[i] & pool.tags) != pool.tags)
                continue;
            seen++;
            alignas(16) ShviGuid handle = {};
            g_pools.handle(static_cast<uintptr_t>(pool.elements + uint64_t(i) * pool.stride), &handle, 2);
            if (handle.lo || handle.hi)
                out[written++] = handle;
        }
    }
    __finally
    {
        g_pools.leave(g_pools.lock);
    }
    return written;
}

int32_t CollectGuarded(uint32_t type, ShviGuid* out, int32_t count)
{
    __try
    {
        PoolView pool;
        return ReadPool(type, pool) && pool.live ? CollectLocked(pool, out, count) : 0;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return 0;
    }
}

int32_t LiveGuarded(uint32_t type)
{
    __try
    {
        PoolView pool;
        return ReadPool(type, pool) ? static_cast<int32_t>(pool.live) : 0;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return 0;
    }
}

void DisableGuarded(uint32_t ms)
{
    __try
    {
        uint32_t flags = g_controls.defaultFlags ? *g_controls.defaultFlags | 0x46 : 0xFFFFFFFF;
        g_controls.disableAll(reinterpret_cast<uintptr_t>(g_controls.main), static_cast<int32_t>(ms), flags);
        if (g_controls.empty)
            g_controls.disableAll(reinterpret_cast<uintptr_t>(g_controls.empty), static_cast<int32_t>(ms), flags);
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
    }
}

void ClearGuarded()
{
    __try
    {
        *reinterpret_cast<uint32_t*>(g_controls.main + 0x381C) = 0;
        if (g_controls.empty)
            *reinterpret_cast<uint32_t*>(g_controls.empty + 0x381C) = 0;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
    }
}

bool ViewProjectionGuarded(float out[16])
{
    __try
    {
        int32_t index = *reinterpret_cast<const int32_t*>(g_camera.viewportIndex + 0x5C);
        if (index < 0 || index > 3)
            index = *reinterpret_cast<const int32_t*>(g_camera.viewportIndex + 0x58);
        if (index < 0 || index > 3)
            return false;
        auto* viewport = reinterpret_cast<const float*>(g_camera.viewports + size_t(index) * g_camera.stride);
        const float* view = viewport + 0x40 / 4;
        const float* projection = viewport + 0x80 / 4;
        float product[16];
        for (int row = 0; row < 4; row++)
            for (int column = 0; column < 4; column++)
            {
                float value = 0;
                for (int k = 0; k < 4; k++)
                    value += view[row * 4 + k] * projection[k * 4 + column];
                if (!std::isfinite(value))
                    return false;
                product[row * 4 + column] = value;
            }
        std::memcpy(out, product, sizeof(product));
        return true;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return false;
    }
}

bool CameraFrameGuarded(float out[16], float* fov)
{
    __try
    {
        alignas(16) float matrix[16] = {};
        g_camera.matrix(matrix);
        float degrees = g_camera.fov();
        if (!std::isfinite(degrees) || degrees < 2 || degrees > 160)
            return false;
        for (float value : matrix)
            if (!std::isfinite(value))
                return false;
        std::memcpy(out, matrix, sizeof(matrix));
        if (fov)
            *fov = degrees;
        return true;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return false;
    }
}

bool MaskColorGuarded(uint32_t channel, const float* rgba, float intensity, float weight)
{
    __try
    {
        void* manager = *g_mask.manager;
        if (!PlausiblePointer(reinterpret_cast<uint64_t>(manager), 1))
            return false;
        g_mask.setColor(manager, channel, rgba, intensity, weight);
        return true;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return false;
    }
}

uint32_t LockDepthGuarded()
{
    __try
    {
        return *reinterpret_cast<const volatile uint32_t*>(g_pools.lock + 0x10);
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return 0;
    }
}

void RestoreLockGuarded(uint32_t depth)
{
    __try
    {
        for (int i = 0; i < 64 && *reinterpret_cast<const volatile uint32_t*>(g_pools.lock + 0x10) > depth; i++)
            g_pools.leave(g_pools.lock);
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
    }
}
} // namespace

std::wstring FindWorld()
{
    FindAll();
    auto state = [](bool found) { return found ? L"found" : L"not found"; };
    return std::wstring(L"entity pools ") + state(g_pools.table) + L", control lock " + state(g_controls.disableAll) + L", camera " +
        state(g_camera.matrix || g_camera.viewports) + L", entity mask " + state(g_mask.setColor);
}

int32_t WorldEntities(uint32_t type, ShviGuid* out, int32_t count)
{
    return g_pools.table && out && count > 0 && type < 32 ? CollectGuarded(type, out, count) : 0;
}

int32_t WorldLiveCount(uint32_t type)
{
    return g_pools.table && type < 32 ? LiveGuarded(type) : 0;
}

bool WorldPoolsFound()
{
    return g_pools.table != nullptr;
}

uint32_t PoolLockDepth()
{
    return g_pools.lock ? LockDepthGuarded() : 0;
}

void RestorePoolLock(uint32_t depth)
{
    if (g_pools.lock)
        RestoreLockGuarded(depth);
}

void DisableAllControls(uint32_t ms)
{
    if (g_controls.disableAll)
        DisableGuarded(ms);
}

void ClearControlLocks()
{
    if (g_controls.main)
        ClearGuarded();
}

bool RenderViewProjection(float out[16])
{
    return out && g_camera.viewports && ViewProjectionGuarded(out);
}

bool RenderCameraFrame(float out[16], float* fov)
{
    return out && g_camera.matrix && CameraFrameGuarded(out, fov);
}

bool SetEntityMaskColor(int32_t layer, float r, float g, float b, float a, float intensity, float weight)
{
    if (!g_mask.setColor || layer < 0 || layer > 5)
        return false;
    alignas(16) float rgba[4] = {r, g, b, a};
    return MaskColorGuarded(static_cast<uint32_t>(2 + layer), rgba, intensity, weight);
}
