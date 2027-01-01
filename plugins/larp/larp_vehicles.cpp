// Addon vehicles (see larp_vehicles.h). The game makes a vehicle's model info from its model-info record in
// lights_and_vehicleinfo (930.048.020: RVA 0x32E4A80, rcx = the parsed record: a 0x480-byte object, vtable, then the
// record's members, +0x08 the model name as a char*; it hashes the name, returns early when that model exists, else takes
// a model info from the vehicle pool and registers it, 0x3D5CF0 -> the model directory). Without a record of its own a
// new model never becomes a model (IS_MODEL_IN_CDIMAGE false), whatever archives hold it. So when the game makes a
// donor's model info, it is called again with a copy of the donor's record named after the new model (found by
// watching the model directory's writes from inside the process, 2026-12-10).
#include <windows.h>
#include <psapi.h>

#include <MinHook.h>

#include "../opensix_asi/mods_redirect.h"
#include "larp_keeper.h"
#include "larp_manifest.h"
#include "larp_vehicles.h"
#include "larp_watch.h"

#include <cstdint>
#include <cstring>
#include <string>
#include <vector>

namespace
{
constexpr size_t kCreatorRva = 0x032E4A80;
constexpr uint8_t kCreatorSig[] = { 0x41, 0x56, 0x56, 0x57, 0x53, 0x48, 0x81, 0xEC, 0x68, 0x03, 0x00, 0x00, 0x48, 0x89, 0xCE };
constexpr size_t kRecordSize = 0x480;
constexpr size_t kPresetRva = 0x01698880;
constexpr uint8_t kPresetSig[] = { 0x41, 0x57, 0x41, 0x56, 0x56, 0x57, 0x53, 0x48, 0x83, 0xEC, 0x40, 0x4C, 0x8B, 0x71, 0x10 };
constexpr size_t kWrapperSize = 0x80;
constexpr size_t kPresetSize = 0xF0;

// A model's hash: the first 64 bits of MurmurHash3_x64_128 (seed 0) of its name in lower case.
uint64_t Rotl(uint64_t x, int r) { return (x << r) | (x >> (64 - r)); }
uint64_t Fmix(uint64_t k)
{
    k ^= k >> 33; k *= 0xFF51AFD7ED558CCDull; k ^= k >> 33; k *= 0xC4CEB9FE1A85EC53ull; k ^= k >> 33;
    return k;
}
uint64_t ModelHash(const std::string& name)
{
    std::string s = name;
    for (char& c : s)
        if (c >= 'A' && c <= 'Z')
            c = static_cast<char>(c | 0x20);
    const uint64_t c1 = 0x87C37B91114253D5ull, c2 = 0x4CF5AD432745937Full;
    const auto* data = reinterpret_cast<const uint8_t*>(s.data());
    size_t length = s.size(), blocks = length / 16;
    uint64_t h1 = 0, h2 = 0;
    for (size_t i = 0; i < blocks; i++)
    {
        uint64_t k1, k2;
        memcpy(&k1, data + i * 16, 8);
        memcpy(&k2, data + i * 16 + 8, 8);
        k1 *= c1; k1 = Rotl(k1, 31); k1 *= c2; h1 ^= k1;
        h1 = Rotl(h1, 27) + h2; h1 = h1 * 5 + 0x52DCE729;
        k2 *= c2; k2 = Rotl(k2, 33); k2 *= c1; h2 ^= k2;
        h2 = Rotl(h2, 31) + h1; h2 = h2 * 5 + 0x38495AB5;
    }
    const uint8_t* tail = data + blocks * 16;
    size_t rest = length & 15;
    uint64_t t1 = 0, t2 = 0;
    for (size_t i = rest; i > 8; i--)
        t2 = (t2 << 8) | tail[i - 1];
    for (size_t i = rest < 8 ? rest : 8; i > 0; i--)
        t1 = (t1 << 8) | tail[i - 1];
    if (rest > 8) { t2 *= c2; t2 = Rotl(t2, 33); t2 *= c1; h2 ^= t2; }
    if (rest > 0) { t1 *= c1; t1 = Rotl(t1, 31); t1 *= c2; h1 ^= t1; }
    h1 ^= length; h2 ^= length;
    h1 += h2; h2 += h1;
    h1 = Fmix(h1); h2 = Fmix(h2);
    return h1 + h2;
}

struct AddonVehicle
{
    std::string name, donor;
    uint64_t nameHash = 0, donorHash = 0;
    bool made = false;
    int presets = 0;
    uint32_t donorPreset = 0;   // the name of the donor's first preset
    bool specLinked = false;
    uint8_t* archetype = nullptr;   // its model info and its donor's (found at its first spawn)
    uint8_t* donorArchetype = nullptr;
    LONG spawnLogged = 0;
    LONG donorLogged = 0;
    LONG linkLogged = 0;
    LONG createsLogged = 0;
    std::vector<std::pair<uint32_t, uint32_t>> dependencies;   // donor's metadata file joaat -> the addon's own
};

// The game's model records (RVA table at image+0xA922F30: +0x14 count, +0x18 u32 offsets from the base at
// image+0xAB83EC0; record +0x20 the 64-bit model hash, +0x30 its presets, +0x40 its specs {u32 capacity, u32 count, T**}).
// Spawning a model goes through its spec (a vehicleinfo spec record, which lists the presets); making a model info
// makes its record but leaves the spec list empty, so the new model's record is given the donor's spec.
constexpr size_t kModelTableRva = 0x0A922F30;
constexpr size_t kRecordBaseRva = 0x0AB83EC0;
constexpr size_t kAllocRva = 0x04D9C140;   // the game's allocator (alignment, size)
uint8_t* g_image;

// The vehicle build job (RVA 0x5506140, rcx -> its preset name first): for a model without a preset of its own the name
// is 0, and the job reads the missing preset (crash at +0x55064BC). Addon vehicles are the only such models, so the job
// is given the donor's preset name.
constexpr size_t kBuildRva = 0x05506140;
constexpr uint8_t kBuildSig[] = { 0x41, 0x57, 0x41, 0x56, 0x41, 0x55, 0x41, 0x54, 0x56, 0x57, 0x55, 0x53, 0xB8, 0x98, 0x1C, 0x00 };
using Build = void*(__fastcall*)(uint32_t* job, void* rdx, void* r8, void* r9);
Build g_build;

std::vector<AddonVehicle>* g_vehicles;
// Returns the model info (the caller, 0x5457E60, then sets its byte +0x1A).
using Creator = uint8_t*(__fastcall*)(uint8_t* record);
Creator g_creator;
using RegisterPreset = uint8_t(__fastcall*)(uint8_t* wrapper);
RegisterPreset g_registerPreset;

uint64_t PresetModel(uint8_t* wrapper)
{
    __try
    {
        return *reinterpret_cast<uint64_t*>(*reinterpret_cast<uint8_t**>(wrapper + 0x10) + 0x18);
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return 0;
    }
}

uint8_t RegisterCopy(uint8_t* wrapper, uint64_t model)
{
    // Copies of the wrapper and the preset, kept for the game's life.
    auto* block = static_cast<uint8_t*>(VirtualAlloc(nullptr, kWrapperSize + kPresetSize + 16, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE));
    if (!block)
        return 0;
    uint8_t* copyWrapper = block;
    uint8_t* copyPreset = block + kWrapperSize;
    uint8_t result = 0;
    __try
    {
        memcpy(copyWrapper, wrapper, kWrapperSize);
        memcpy(copyPreset, *reinterpret_cast<uint8_t**>(wrapper + 0x10), kPresetSize);
        *reinterpret_cast<uint64_t*>(copyPreset + 0x18) = model;
        *reinterpret_cast<uint8_t**>(copyWrapper + 0x10) = copyPreset;
        result = g_registerPreset(copyWrapper);
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        result = 0xFF;
    }
    return result;
}

uint8_t __fastcall RegisterPresetDetour(uint8_t* wrapper)
{
    uint8_t result = g_registerPreset(wrapper);
    uint64_t model = PresetModel(wrapper);
    if (!model)
        return result;
    for (auto& v : *g_vehicles)
        if (model == v.donorHash)
        {
            if (!v.donorPreset)
                __try
                {
                    v.donorPreset = *reinterpret_cast<uint32_t*>(*reinterpret_cast<uint8_t**>(wrapper + 0x10) + 8);
                }
                __except (EXCEPTION_EXECUTE_HANDLER)
                {
                }
            uint8_t copied = RegisterCopy(wrapper, v.nameHash);
            v.presets++;
            if (copied == 0xFF || v.presets == 1)
                ModsLogLine(copied == 0xFF ? L"Vehicles: registering a preset of %S for %S failed" : L"Vehicles: %S gets %S's presets",
                    v.name.c_str(), v.donor.c_str());
        }
    return result;
}

uint8_t* FindArchetype(uint64_t hash);

// The metadata files a model streams with (found 2026-12-13): the model-info record's +0x40, an array {u32 count, u32
// capacity, u32* joaats of vehicle_metadata entry names}. When one has loaded, its items are matched to their models by
// name, and the variation item becomes the model info's loaded data (+0x140); without it the game draws the body's collision
// as a placeholder. An addon's record is a copy of its donor's, so it streams the donor's files (items naming the donor):
// OpenSix's installer adds copies named after the addon and lists the swaps; the copy gets an array of its own with them.
int SwapDependencies(uint8_t* copy, const AddonVehicle& v, uint32_t& count)
{
    count = 0;
    if (v.dependencies.empty())
        return 0;
    int swapped = 0;
    __try
    {
        count = *reinterpret_cast<uint32_t*>(copy + 0x40);
        auto* items = *reinterpret_cast<uint32_t**>(copy + 0x48);
        if (!items || count == 0 || count > 64)
            return -1;
        auto* own = static_cast<uint32_t*>(VirtualAlloc(nullptr, count * sizeof(uint32_t) + 16, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE));
        if (!own)
            return -1;
        for (uint32_t i = 0; i < count; i++)
        {
            own[i] = items[i];
            for (auto& d : v.dependencies)
                if (own[i] == d.first)
                {
                    own[i] = d.second;
                    swapped++;
                }
        }
        *reinterpret_cast<uint32_t**>(copy + 0x48) = own;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return -1;
    }
    return swapped;
}

uint8_t* __fastcall CreatorDetour(uint8_t* record)
{
    uint8_t* result = g_creator(record);
    const char* name = nullptr;
    __try
    {
        name = *reinterpret_cast<const char**>(record + 8);
        if (name && !name[0])
            name = nullptr;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        name = nullptr;
    }
    if (!name)
        return result;
    for (auto& v : *g_vehicles)
    {
        if (_stricmp(name, v.donor.c_str()) != 0)
            continue;
        // Research (2026-12-13): every vehicle's model info has its geometry archetype link (+0x78) by the end of loading,
        // the addon's never does. Whether the creator sets it, or who does later: logged, and watched when not set yet.
        // (The creator returns another object; the model info is the pooled one with the model's hash at +0x60.)
        uint8_t* pooled = FindArchetype(v.donorHash);
        uint32_t link = 0x3FFFFF, asset = 0;
        __try
        {
            if (pooled)
            {
                link = *reinterpret_cast<uint32_t*>(pooled + 0x78);
                asset = *reinterpret_cast<uint32_t*>(pooled + 0x58);
            }
        }
        __except (EXCEPTION_EXECUTE_HANDLER)
        {
        }
        ModsLogLine(L"Vehicles: %S's model info made (creator returned %p, pooled %p): +58 %08X +78 %08X", v.donor.c_str(), result, pooled, asset, link);
        // The copy and its name live as long as the game: the model info keeps pointing at its record.
        auto* copy = static_cast<uint8_t*>(VirtualAlloc(nullptr, kRecordSize + 64, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE));
        if (!copy)
            continue;
        memcpy(copy, record, kRecordSize);
        char* newName = reinterpret_cast<char*>(copy + kRecordSize);
        strncpy_s(newName, 64, v.name.c_str(), _TRUNCATE);
        *reinterpret_cast<char**>(copy + 8) = newName;
        uint32_t dependencyCount = 0;
        int swapped = SwapDependencies(copy, v, dependencyCount);
        if (swapped < 0)
            ModsLogLine(L"Vehicles: %S's metadata files couldn't be read; it streams %S's", v.name.c_str(), v.donor.c_str());
        else if (!v.dependencies.empty())
            ModsLogLine(L"Vehicles: %S streams %d of its %u metadata files as its own (from %S's)", v.name.c_str(), swapped,
                dependencyCount, v.donor.c_str());
        uint8_t* info = nullptr;
        __try
        {
            info = g_creator(copy);
            if (info)
                info[0x1A] = 1;   // as the caller marks every model info it makes
        }
        __except (EXCEPTION_EXECUTE_HANDLER)
        {
            info = nullptr;
        }
        bool ok = info != nullptr;
        v.made = ok;
        ModsLogLine(ok ? L"Vehicles: %S made from %S's model info" : L"Vehicles: making %S from %S's model info failed",
            v.name.c_str(), v.donor.c_str());
        if (uint8_t* own = ok ? FindArchetype(v.nameHash) : nullptr)
            ModsLogLine(L"Vehicles: %S's model info (pooled %p): +58 %08X +78 %08X", v.name.c_str(), own,
                *reinterpret_cast<uint32_t*>(own + 0x58), *reinterpret_cast<uint32_t*>(own + 0x78));
    }
    return result;
}

// The shared preset table the game resolves a preset key in ([image+0xA922F28]: +0x14 count, +0x18 u32 offsets from the
// base at image+0xAB83EC0; record +0x20 the key, +0x10 the parsed preset, whose +0x18 is its model).
constexpr size_t kPresetTableRva = 0x0A922F28;
uint8_t* FindPresetRecord(uint32_t key)
{
    __try
    {
        auto* table = *reinterpret_cast<uint8_t**>(g_image + kPresetTableRva);
        auto* base = *reinterpret_cast<uint8_t**>(g_image + kRecordBaseRva);
        if (!table || !base)
            return nullptr;
        uint32_t count = *reinterpret_cast<uint32_t*>(table + 0x14);
        auto* offsets = *reinterpret_cast<uint32_t**>(table + 0x18);
        for (uint32_t i = 0; i < count; i++)
            if (offsets[i] && *reinterpret_cast<uint32_t*>(base + offsets[i] + 0x20) == key)
                return base + offsets[i];
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
    }
    return nullptr;
}

uint64_t PresetRecordModel(uint8_t* record)
{
    __try
    {
        return record ? *reinterpret_cast<uint64_t*>(*reinterpret_cast<uint8_t**>(record + 0x10) + 0x18) : 0;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return 0;
    }
}

// Model infos (archetypes) by index: [image+0x76D5C98] + index * [image+0x76D5CA0], in use when the index's bit of the
// bitmap at [image+0x76D5CC0] is set; +0x60 the model hash.
constexpr size_t kArchetypePoolRva = 0x076D5C98;
constexpr size_t kArchetypeStrideRva = 0x076D5CA0;
constexpr size_t kArchetypeBitmapRva = 0x076D5CC0;
constexpr uint32_t kArchetypeIndices = 0x40000;

uint8_t* FindArchetype(uint64_t hash)
{
    __try
    {
        auto* pool = *reinterpret_cast<uint8_t**>(g_image + kArchetypePoolRva);
        uint32_t stride = *reinterpret_cast<uint32_t*>(g_image + kArchetypeStrideRva);
        auto* bitmap = *reinterpret_cast<uint8_t**>(g_image + kArchetypeBitmapRva);
        if (!pool || !stride || !bitmap)
            return nullptr;
        for (uint32_t i = 0; i < kArchetypeIndices; i++)
        {
            if (!(bitmap[i >> 3] & (1u << (i & 7))))
                continue;
            auto* archetype = *reinterpret_cast<uint8_t**>(pool + static_cast<size_t>(i) * stride);
            if (archetype && *reinterpret_cast<uint64_t*>(archetype + 0x60) == hash)
                return archetype;
        }
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
    }
    return nullptr;
}

// The look (found 2026-12-11). The creator leaves a new model info with defaults only: no link to its geometry archetype
// (+0x78 = 0x3FFFFF), placeholder sizes (+0xC0..+0xD7) and no loaded model (+0x140, an object the game sets once the
// donor's assets have loaded). Such a vehicle is built but drawn as a coarse stand-in. So when an addon is spawned its
// model info gets these from its donor's, once the donor is loaded (else the addon keeps the stand-in look).
// The addon then draws the donor's loaded model, which the game frees when the donor is unloaded, so each addon spawn
// also requests the donor (below).
constexpr size_t kGeometryFields[] = { 0x78, 0xC0, 0xC8, 0xD0, 0x140 };

bool SyncGeometry(uint8_t* addon, uint8_t* donor)
{
    __try
    {
        if (!*reinterpret_cast<uint64_t*>(donor + 0x140))
            return false;
        for (size_t offset : kGeometryFields)
            *reinterpret_cast<uint64_t*>(addon + offset) = *reinterpret_cast<uint64_t*>(donor + offset);
        return true;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return false;
    }
}

// An addon with an asset of its own (OpenSix's vehicle port adds <name>, <name>_hi and <name>_mid entries): the creator
// gives its model info that asset's handle at +0x58 (the donor's differs), and the game loads its model from there. Such an
// addon keeps its own look: nothing is copied from the donor.
bool HasOwnAsset(uint8_t* addon, uint8_t* donor)
{
    __try
    {
        uint32_t own = *reinterpret_cast<uint32_t*>(addon + 0x58);
        return (own & 0x3FFFFF) != 0x3FFFFF && (!donor || own != *reinterpret_cast<uint32_t*>(donor + 0x58));
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return false;
    }
}

bool ModelLoaded(uint8_t* info)
{
    __try
    {
        return *reinterpret_cast<uint64_t*>(info + 0x140) != 0;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return false;
    }
}

// Keeping the donor loaded: the addon draws the donor's loaded model (+0x140), which the game frees when nothing uses
// the donor any more. 0x19477F0(model) is REQUEST_MODEL's body (its handler 0x4461060 takes the natives' lock at
// image+0xAAD44E0 and calls it); it registers the request with the running script (0xA54D90 -> 0x548F2D0), as the native
// does. A spawn's preset check also runs inside VI_CREATE_VEHICLE_ASYNC (same lock, on the spawning script's thread)
// when it is called from the create's submit (0x792150, which calls the descriptor check and gets it back at +0x79217F):
// there the donor is requested, so it stays loaded as long as the spawning script holds its requests.
constexpr size_t kRequestModelRva = 0x019477F0;
constexpr uint8_t kRequestModelSig[] = { 0x31, 0xD2, 0xE9 };
constexpr size_t kSubmitReturnRva = 0x0079217F;
using RequestModel = void(__fastcall*)(uint64_t model);
RequestModel g_requestModel;

bool InSubmit()
{
    void* frames[8] = {};
    USHORT n = RtlCaptureStackBackTrace(1, ARRAYSIZE(frames), frames, nullptr);
    for (USHORT i = 0; i < n; i++)
        if (frames[i] == g_image + kSubmitReturnRva)
            return true;
    return false;
}

bool RequestDonor(uint64_t model)
{
    if (!g_requestModel)
        return false;
    __try
    {
        g_requestModel(model);
        return true;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return false;
    }
}

// The spawn (found 2026-12-11): before an async vehicle create is queued, the game checks that the descriptor's preset
// belongs to the model being made: 0x3815820(flag, preset key, config key, model) finds the preset by key in the shared
// table and accepts it only when the preset's model is that model. An addon's presets are copies of its donor's under the
// same keys, so the key always finds the donor's preset, the check fails, the submit returns -1 and the task fails
// silently (no vehicle, no error). An addon is meant to use its donor's presets, so a donor's preset is accepted for it.
constexpr size_t kPresetCheckRva = 0x03815820;
constexpr uint8_t kPresetCheckSig[] = { 0x56, 0x57, 0x53, 0x48, 0x83, 0xEC, 0x30, 0x85, 0xD2, 0x74, 0x67 };
using PresetCheck = uint8_t(__fastcall*)(uint32_t flag, uint32_t presetKey, uint32_t configKey, uint64_t model);
PresetCheck g_presetCheck;

// Research switch (mods\opensix\dev\vehicles-ownlook.txt present): an addon with an asset of its own is left to load its own
// model instead of borrowing its donor's at the spawn (whose check runs before anything has streamed), and its model
// info's loaded model (+0x140), asset (+0x58) and ray-tracing BVH (+0x78, BvhFragmentStore) are logged as they change.
bool g_ownLook;

DWORD WINAPI LookWatch(LPVOID parameter)
{
    auto* v = static_cast<AddonVehicle*>(parameter);
    uint64_t last[3] = { ~0ull, ~0ull, ~0ull };
    for (int i = 0; i < 240; i++)
    {
        uint64_t now[3] = {};
        __try
        {
            now[0] = *reinterpret_cast<uint64_t*>(v->archetype + 0x140);
            now[1] = *reinterpret_cast<uint32_t*>(v->archetype + 0x58);
            now[2] = *reinterpret_cast<uint32_t*>(v->archetype + 0x78);
        }
        __except (EXCEPTION_EXECUTE_HANDLER)
        {
        }
        if (memcmp(now, last, sizeof(now)) != 0)
        {
            ModsLogLine(L"Vehicles: %S after %.1f s: +140 %p +58 %08X +78 %08X", v->name.c_str(), i * 0.5, (void*)now[0], (uint32_t)now[1], (uint32_t)now[2]);
            memcpy(last, now, sizeof(now));
        }
        Sleep(500);
    }
    return 0;
}

// The game loads some addons nobody has spawned (flatbed3, seadoo, r6: 2026-12-21). An addon's first creates go to the log
// with the code that asked for them, so one the game places itself can be told from one of the console's or a script's.
constexpr LONG kCreatesLogged = 8;
constexpr size_t kImageCode = 0x05F41000;   // where the game's code ends (930.048.020); other callers show as "-"

__declspec(noinline) void LogCreate(uint64_t model, uint32_t presetKey)
{
    for (auto& v : *g_vehicles)
    {
        if (model != v.nameHash)
            continue;
        if (v.createsLogged >= kCreatesLogged || InterlockedIncrement(&v.createsLogged) > kCreatesLogged)
            return;
        void* frames[12] = {};
        USHORT n = RtlCaptureStackBackTrace(2, ARRAYSIZE(frames), frames, nullptr);
        std::wstring callers;
        for (USHORT i = 0; i < n; i++)
        {
            wchar_t text[24];
            size_t rva = static_cast<uint8_t*>(frames[i]) - g_image;
            swprintf_s(text, rva < kImageCode ? L" %zX" : L" -", rva);
            callers += text;
        }
        ModsLogLine(L"Vehicles: %S is being created (preset %08X), asked for by%s", v.name.c_str(), presetKey, callers.c_str());
        return;
    }
}

uint8_t __fastcall PresetCheckDetour(uint32_t flag, uint32_t presetKey, uint32_t configKey, uint64_t model)
{
    LogCreate(model, presetKey);
    uint8_t result = g_presetCheck(flag, presetKey, configKey, model);
    // Research (2026-12-13, with the research switch): the first stock vehicle spawned while its model isn't loaded gets a
    // write watch on its model info's loaded model (+0x140), to find what loads a vehicle's model (an addon's never loads).
    if (g_ownLook && result && InSubmit())
    {
        bool addon = false;
        for (auto& v : *g_vehicles)
            addon |= model == v.nameHash;
        if (!addon)
            if (uint8_t* info = FindArchetype(model))
                __try
                {
                    if (*reinterpret_cast<uint64_t*>(info + 0x140) == 0)
                    {
                        ModsLogLine(L"Vehicles: watching %016llX's model info %p +140 (not loaded at its spawn)", model, info);
                        WatchWrites(info + 0x140, L"spawned stock model info +140");
                    }
                }
                __except (EXCEPTION_EXECUTE_HANDLER)
                {
                }
    }
    if (result || !presetKey)
        return result;
    for (auto& v : *g_vehicles)
    {
        if (model != v.nameHash || PresetRecordModel(FindPresetRecord(presetKey)) != v.donorHash)
            continue;
        if (!v.archetype)
            v.archetype = FindArchetype(v.nameHash);
        if (!v.donorArchetype)
            v.donorArchetype = FindArchetype(v.donorHash);
        // What the game gave the addon's model info before anything is copied into it: its asset handle (+0x58), its
        // geometry archetype link (+0x78, 0x3FFFFF = none) and its loaded model (+0x140), beside the donor's.
        if (InterlockedExchange(&v.linkLogged, 1) == 0)
        {
            auto field = [](uint8_t* info, size_t offset) -> uint64_t
            {
                __try { return info ? *reinterpret_cast<uint64_t*>(info + offset) : 0; }
                __except (EXCEPTION_EXECUTE_HANDLER) { return 0; }
            };
            ModsLogLine(L"Vehicles: %S model info +58 %08X +78 %08X +140 %p; %S's +58 %08X +78 %08X +140 %p",
                v.name.c_str(), (uint32_t)field(v.archetype, 0x58), (uint32_t)field(v.archetype, 0x78), (void*)field(v.archetype, 0x140),
                v.donor.c_str(), (uint32_t)field(v.donorArchetype, 0x58), (uint32_t)field(v.donorArchetype, 0x78), (void*)field(v.donorArchetype, 0x140));
        }
        if (g_ownLook && v.archetype && HasOwnAsset(v.archetype, v.donorArchetype))
        {
            if (InterlockedExchange(&v.spawnLogged, 1) == 0)
            {
                // Research (2026-12-13): the addon's own model never loads (+0x140 stays null) and its only difference
                // from the donor is +0x78, its ray-tracing BVH (BvhFragmentStore; none for an addon). Test: the donor's BVH.
                __try
                {
                    if (v.donorArchetype && (*reinterpret_cast<uint32_t*>(v.archetype + 0x78) & 0x3FFFFF) == 0x3FFFFF)
                        *reinterpret_cast<uint32_t*>(v.archetype + 0x78) = *reinterpret_cast<uint32_t*>(v.donorArchetype + 0x78);
                }
                __except (EXCEPTION_EXECUTE_HANDLER)
                {
                }
                ModsLogLine(L"Vehicles: spawning %S with %S's presets, left to load its own model with %S's BVH (research switch)",
                    v.name.c_str(), v.donor.c_str(), v.donor.c_str());
                if (HANDLE thread = CreateThread(nullptr, 0, LookWatch, &v, 0, nullptr))
                    CloseHandle(thread);
            }
            return 1;
        }
        // An addon whose own model has loaded keeps it. Otherwise (the game doesn't link an addon's own asset to geometry
        // yet: +0x78 stays empty) it borrows the donor's loaded model, which OpenSix's vehicle port redirects to the
        // addon's body.
        if (v.archetype && HasOwnAsset(v.archetype, v.donorArchetype) && ModelLoaded(v.archetype)
            && (!v.donorArchetype || *reinterpret_cast<uint64_t*>(v.archetype + 0x140) != *reinterpret_cast<uint64_t*>(v.donorArchetype + 0x140)))
        {
            if (InterlockedExchange(&v.spawnLogged, 1) == 0)
                ModsLogLine(L"Vehicles: spawning %S with its own model and %S's presets", v.name.c_str(), v.donor.c_str());
            return 1;
        }
        bool looks = v.archetype && v.donorArchetype && SyncGeometry(v.archetype, v.donorArchetype);
        if (InSubmit() && RequestDonor(v.donorHash) && InterlockedExchange(&v.donorLogged, 1) == 0)
            ModsLogLine(L"Vehicles: keeping %S loaded for %S", v.donor.c_str(), v.name.c_str());
        if (InterlockedExchange(&v.spawnLogged, 1) == 0)
            ModsLogLine(looks ? L"Vehicles: spawning %S with %S's presets and look"
                              : L"Vehicles: spawning %S with %S's presets (%S isn't loaded: stand-in look)",
                v.name.c_str(), v.donor.c_str(), v.donor.c_str());
        return 1;
    }
    return result;
}

bool SigMatches(const uint8_t* target, const uint8_t* sig, size_t size)
{
    __try
    {
        return memcmp(target, sig, size) == 0;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return false;
    }
}

void* __fastcall BuildDetour(uint32_t* job, void* rdx, void* r8, void* r9)
{
    bool empty = false;
    __try
    {
        empty = job && job[0] == 0;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
    }
    if (empty)
        for (auto& v : *g_vehicles)
            if (v.made && v.donorPreset)
            {
                job[0] = v.donorPreset;
                static volatile LONG logged = 0;
                if (InterlockedExchange(&logged, 1) == 0)
                    ModsLogLine(L"Vehicles: building an addon vehicle with %S's preset %08X", v.donor.c_str(), v.donorPreset);
                break;
            }
    return g_build(job, rdx, r8, r9);
}

uint8_t* FindModelRecord(uint64_t hash)
{
    __try
    {
        auto* table = *reinterpret_cast<uint8_t**>(g_image + kModelTableRva);
        auto* base = *reinterpret_cast<uint8_t**>(g_image + kRecordBaseRva);
        if (!table || !base)
            return nullptr;
        uint32_t count = *reinterpret_cast<uint32_t*>(table + 0x14);
        auto* offsets = *reinterpret_cast<uint32_t**>(table + 0x18);
        for (uint32_t i = 0; i < count; i++)
            if (offsets[i] && *reinterpret_cast<uint64_t*>(base + offsets[i] + 0x20) == hash)
                return base + offsets[i];
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
    }
    return nullptr;
}

// Gives the new model's record the donor's specs; true once done.
bool LinkSpecs(AddonVehicle& v)
{
    uint8_t* donor = FindModelRecord(v.donorHash);
    uint8_t* added = FindModelRecord(v.nameHash);
    if (!donor || !added)
        return false;
    using Alloc = void*(__fastcall*)(uint64_t alignment, uint64_t size);
    __try
    {
        uint32_t count = *reinterpret_cast<uint32_t*>(donor + 0x44);
        if (count == 0)
            return false;
        if (*reinterpret_cast<uint32_t*>(added + 0x44) != 0)
            return true;
        auto** list = static_cast<void**>(reinterpret_cast<Alloc>(g_image + kAllocRva)(8, count * 8ull));
        if (!list)
            return false;
        memcpy(list, *reinterpret_cast<void***>(donor + 0x48), count * 8ull);
        *reinterpret_cast<void***>(added + 0x48) = list;
        *reinterpret_cast<uint32_t*>(added + 0x40) = count;
        MemoryBarrier();
        *reinterpret_cast<uint32_t*>(added + 0x44) = count;
        return true;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return false;
    }
}

uint8_t* FindCreator()
{
    HMODULE modules[1024];
    DWORD needed = 0;
    if (!EnumProcessModules(GetCurrentProcess(), modules, sizeof(modules), &needed))
        return nullptr;
    for (size_t i = 0; i < needed / sizeof(HMODULE) && i < ARRAYSIZE(modules); i++)
    {
        auto* base = reinterpret_cast<uint8_t*>(modules[i]);
        MODULEINFO info{};
        if (!GetModuleInformation(GetCurrentProcess(), modules[i], &info, sizeof(info)) || info.SizeOfImage < kCreatorRva + 0x40)
            continue;
        bool match = false;
        __try
        {
            match = memcmp(base + kCreatorRva, kCreatorSig, sizeof(kCreatorSig)) == 0;
        }
        __except (EXCEPTION_EXECUTE_HANDLER)
        {
        }
        if (match)
            return base + kCreatorRva;
    }
    return nullptr;
}

DWORD WINAPI Worker(LPVOID)
{
    uint8_t* creator = nullptr;
    for (int i = 0; i < 1200 && !creator; i++)
    {
        creator = FindCreator();
        if (!creator)
            Sleep(50);
    }
    g_image = creator ? creator - kCreatorRva : nullptr;
    MH_STATUS status = creator ? MH_Initialize() : MH_ERROR_NOT_EXECUTABLE;
    if (!creator || (status != MH_OK && status != MH_ERROR_ALREADY_INITIALIZED)
        || MH_CreateHook(creator, reinterpret_cast<LPVOID>(&CreatorDetour), reinterpret_cast<LPVOID*>(&g_creator)) != MH_OK
        || larp_keeper::enable(creator) != MH_OK)
    {
        ModsLogLine(L"Vehicles: the vehicle model maker wasn't found (another build?); addon vehicles are missing");
        return 0;
    }
    for (auto& v : *g_vehicles)
        ModsLogLine(L"Vehicles: %S (%016llX) from %S (%016llX)", v.name.c_str(), v.nameHash, v.donor.c_str(), v.donorHash);
    uint8_t* preset = creator - kCreatorRva + kPresetRva;
    bool presets = false;
    __try
    {
        presets = memcmp(preset, kPresetSig, sizeof(kPresetSig)) == 0;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
    }
    uint8_t* build = creator - kCreatorRva + kBuildRva;
    bool builds = false;
    __try
    {
        builds = memcmp(build, kBuildSig, sizeof(kBuildSig)) == 0;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
    }
    if (!builds || MH_CreateHook(build, reinterpret_cast<LPVOID>(&BuildDetour), reinterpret_cast<LPVOID*>(&g_build)) != MH_OK
        || larp_keeper::enable(build) != MH_OK)
        ModsLogLine(L"Vehicles: the vehicle build job wasn't found; addon vehicles can't be built");
    uint8_t* requestModel = creator - kCreatorRva + kRequestModelRva;
    if (SigMatches(requestModel, kRequestModelSig, sizeof(kRequestModelSig)))
        g_requestModel = reinterpret_cast<RequestModel>(requestModel);
    else
        ModsLogLine(L"Vehicles: the model request wasn't found; donors aren't kept loaded");
    uint8_t* presetCheck = creator - kCreatorRva + kPresetCheckRva;
    if (!SigMatches(presetCheck, kPresetCheckSig, sizeof(kPresetCheckSig))
        || MH_CreateHook(presetCheck, reinterpret_cast<LPVOID>(&PresetCheckDetour), reinterpret_cast<LPVOID*>(&g_presetCheck)) != MH_OK
        || larp_keeper::enable(presetCheck) != MH_OK)
        ModsLogLine(L"Vehicles: the spawn's preset check wasn't found; addon vehicles can't be spawned");
    if (presets && MH_CreateHook(preset, reinterpret_cast<LPVOID>(&RegisterPresetDetour), reinterpret_cast<LPVOID*>(&g_registerPreset)) == MH_OK
        && larp_keeper::enable(preset) == MH_OK)
        ModsLogLine(L"Vehicles: %zu addon vehicle(s), made with their donors' model infos and presets", g_vehicles->size());
    else
        ModsLogLine(L"Vehicles: the preset registration wasn't found; addon vehicles can't be built");
    // The specs: once the world has loaded the model records (up to 20 minutes).
    for (int tick = 0; tick < 20 * 60 * 2; tick++)
    {
        bool all = true;
        for (auto& v : *g_vehicles)
        {
            if (v.specLinked || !v.made)
            {
                all &= v.specLinked;
                continue;
            }
            v.specLinked = LinkSpecs(v);
            if (v.specLinked)
                ModsLogLine(L"Vehicles: %S gets %S's spec", v.name.c_str(), v.donor.c_str());
            all &= v.specLinked;
        }
        if (all)
            break;
        Sleep(500);
    }
    return 0;
}

std::vector<AddonVehicle> Load(const std::wstring& path)
{
    std::vector<AddonVehicle> list;
    for (const ManifestLine& manifestLine : ReadManifest(path))
    {
        const std::string& line = manifestLine.text;
        if (line.empty() || line[0] == '#')
            continue;
        // <name> <donor> [<donor file joaat>=<own file joaat>]... (hex): the metadata files its model streams, swapped.
        std::vector<std::string> words;
        for (size_t w = 0; w < line.size();)
        {
            size_t s = line.find_first_not_of(" \r\t", w);
            if (s == std::string::npos)
                break;
            size_t e = line.find_first_of(" \r\t", s);
            words.push_back(line.substr(s, e == std::string::npos ? std::string::npos : e - s));
            w = e == std::string::npos ? line.size() : e;
        }
        if (words.size() < 2 || words[0].size() >= 60)
        {
            ReportBadLine(L"Vehicles", path, manifestLine);
            continue;
        }
        AddonVehicle v;
        v.name = words[0];
        v.donor = words[1];
        for (size_t w = 2; w < words.size(); w++)
        {
            size_t equals = words[w].find('=');
            if (equals != std::string::npos)
                v.dependencies.push_back({ static_cast<uint32_t>(strtoul(words[w].substr(0, equals).c_str(), nullptr, 16)),
                    static_cast<uint32_t>(strtoul(words[w].substr(equals + 1).c_str(), nullptr, 16)) });
        }
        v.nameHash = ModelHash(v.name);
        v.donorHash = ModelHash(v.donor);
        list.push_back(std::move(v));
    }
    return list;
}
} // namespace

void StartAddonVehicles(const std::wstring& path, const std::wstring& ownLookSwitch)
{
    auto list = Load(path);
    if (list.empty())
        return;
    g_vehicles = new std::vector<AddonVehicle>(std::move(list));
    g_ownLook = GetFileAttributesW(ownLookSwitch.c_str()) != INVALID_FILE_ATTRIBUTES;
    if (g_ownLook)
        ModsLogLine(L"Vehicles: research switch on: addons with an asset of their own load their own model");
    if (HANDLE thread = CreateThread(nullptr, 0, Worker, nullptr, 0, nullptr))
        CloseHandle(thread);
}
