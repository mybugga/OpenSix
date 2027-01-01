// Run-time redirects of GTA VI archive entries (see OpenSix.Core Rpf9Redirect). The game checks an archive's signed
// table only when it mounts the archive; afterwards it reads each entry's record and chunk list from its decrypted copy
// of the table, which it keeps in its own allocation right after a copy of the archive's 64-byte header. A worker waits
// for each archive named in the manifests (<game>\mods\opensix\redirects\*.txt) to be mounted (its header, recognised by the archive id
// at +0x10, at the start of a read-write allocation) and patches the copy: the entry's record (where its data is and how
// big) and its chunk-list row, pointed at new chunk items (the row holds their offset from the row itself, so the items
// go in memory allocated after the table, within 4 GB). A file stored as it is (sound banks) has no chunk list: its line
// gives "-" for the row and the items, and only its record is patched.
//
// Archives the world streams in (the prop archives of levels.rpf) get their table copy long after start-up, and patching
// a copy the game is already reading races its loads: a record and chunk items from two different entries made larp
// inflate past a buffer (2026-12-10, crash at larp.exe+0xa992af 40 ms after a live patch). So the redirects are applied
// from a hook on the function that sets up a table copy's columns (RVA 0x87AEC0, called with the header as its third
// argument by the packfile constructor 0xFC2540 right before it registers the archive): every copy is patched before
// anything reads it. The memory search below stays as the fallback when the hook can't be installed (another build).
#include <windows.h>
#include <psapi.h>

#include <MinHook.h>

#include "../opensix_asi/mods_redirect.h"
#include "larp_addons.h"
#include "larp_keeper.h"
#include "larp_manifest.h"
#include "larp_redirects.h"
#include "larp_stores.h"

#include <intrin.h>

#include <cstdint>
#include <cstring>
#include <string>
#include <vector>

namespace
{
struct Redirect
{
    uint64_t archive = 0;
    uint32_t recordAt = 0, rowAt = 0;
    std::vector<uint8_t> record, items;
    uint8_t kind = 0;
    bool recordOnly = false;            // no chunk list: a file stored as it is
    bool done = false;                  // patched at least once
    bool waiting = false;               // its chunk items had no room by a table (logged once)
    std::vector<uint8_t*> copies;       // the table copies patched (the game may decrypt a table more than once)
};

std::vector<Redirect>* g_redirects;
SRWLOCK g_lock = SRWLOCK_INIT;   // the hook runs on the game's threads, the search on the worker

// 930.048.020: sets up a table copy's columns (rcx columns, edx mode, r8 the header the table follows, r9).
constexpr size_t kSetupRva = 0x0087AEC0;
constexpr uint8_t kSetupSig[] = { 0x56, 0x57, 0x48, 0x83, 0xEC, 0x28, 0x4D, 0x85, 0xC0, 0x74, 0x25, 0x89, 0x11, 0x4C, 0x89, 0xC2,
    0x4C, 0x89, 0xCE, 0x48, 0x89, 0xCF };
using Setup = void(__fastcall*)(void* columns, uint32_t mode, uint8_t* header, void* extra);
Setup g_setup;
// 930.048.020: marks an archive mounted once its table is set up (rcx the archive's descriptor, rdx the packfile object
// the archive list gives: +0x30 the header, +0x48/+0x50/+0x58 the columns the setup at +0x28 computed). Called by the
// packfile constructor 0xFC2540 and the re-mount 0xFA87E0, before the game registers the archive's entries.
constexpr size_t kMountedRva = 0x028CE230;
constexpr uint8_t kMountedSig[] = { 0x56, 0x57, 0x48, 0x83, 0xEC, 0x28, 0x48, 0x8B, 0x02, 0x48, 0x89, 0xCE, 0x48, 0x89, 0xD7, 0x48,
    0x89, 0xD1, 0x66, 0xBA, 0x03, 0x00 };
using Mounted = void(__fastcall*)(void* archive, uint8_t* object);
Mounted g_mounted;
// The table setup's calls that give a packfile a table (rcx = packfile + 0x28): the constructor (call at 0xFC267B) and the
// re-setup with a reloaded table (call at 0xFA87F9, which skips the mount call for an archive already mounted: the
// reloaded copies in larp's arena are the ones the game reads).
constexpr size_t kSetupReturnRvas[] = { 0x00FC2680, 0x00FA87FE };
uint8_t* g_setupReturns[ARRAYSIZE(kSetupReturnRvas)];

bool Hex(const std::string& text, std::vector<uint8_t>& out)
{
    if (text.size() % 2)
        return false;
    out.clear();
    for (size_t i = 0; i < text.size(); i += 2)
    {
        char pair[3] = { text[i], text[i + 1], 0 };
        char* end = nullptr;
        out.push_back(static_cast<uint8_t>(strtoul(pair, &end, 16)));
        if (end != pair + 2)
            return false;
    }
    return true;
}

std::vector<Redirect> Load(const std::wstring& path)
{
    std::vector<Redirect> list;
    for (const ManifestLine& manifestLine : ReadManifest(path))
    {
        const std::string& line = manifestLine.text;
        if (line.rfind("redirect ", 0) != 0)
            continue;
        std::vector<std::string> fields;
        for (size_t start = 0; start < line.size();)
        {
            size_t space = line.find_first_of(" \r", start);
            if (space != start)
                fields.push_back(line.substr(start, space == std::string::npos ? std::string::npos : space - start));
            start = space == std::string::npos ? line.size() : space + 1;
        }
        Redirect r;
        std::vector<uint8_t> kind;
        if (fields.size() == 7)
            r.recordOnly = fields[3] == "-" && fields[6] == "-";
        if (fields.size() != 7 || !Hex(fields[4], r.record) || r.record.size() < 20 || !Hex(fields[5], kind) || kind.size() != 1
            || (!r.recordOnly && (!Hex(fields[6], r.items) || r.items.empty() || r.items.size() % 8)))
        {
            ReportBadLine(L"Redirects", path, manifestLine);
            continue;
        }
        r.archive = _strtoui64(fields[1].c_str(), nullptr, 16);
        r.recordAt = strtoul(fields[2].c_str(), nullptr, 16);
        r.rowAt = r.recordOnly ? 0 : strtoul(fields[3].c_str(), nullptr, 16);
        r.kind = kind[0];
        list.push_back(std::move(r));
    }
    return list;
}

// Memory for chunk items after `row`, close enough that the row's 32-bit offset reaches it.
uint8_t* AllocateAfter(uint8_t* row, size_t size)
{
    SYSTEM_INFO info;
    GetSystemInfo(&info);
    uintptr_t granularity = info.dwAllocationGranularity;
    uintptr_t at = (reinterpret_cast<uintptr_t>(row) + granularity) & ~(granularity - 1);
    uintptr_t limit = reinterpret_cast<uintptr_t>(row) + 0xFFFF0000ull;
    while (at + size < limit)
    {
        MEMORY_BASIC_INFORMATION region;
        if (!VirtualQuery(reinterpret_cast<void*>(at), &region, sizeof(region)))
            break;
        if (region.State == MEM_FREE && region.RegionSize >= size)
            if (void* memory = VirtualAlloc(reinterpret_cast<void*>(at), size, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE))
                return static_cast<uint8_t*>(memory);
        uintptr_t next = reinterpret_cast<uintptr_t>(region.BaseAddress) + region.RegionSize;
        at = (next + granularity - 1) & ~(granularity - 1);
    }
    return nullptr;
}

bool Apply(Redirect& r, uint8_t* header)
{
    uint8_t* table = header + 0x40;
    uint32_t payload = *reinterpret_cast<uint32_t*>(header + 4);
    if (r.recordAt + r.record.size() > payload - 0x40 || r.rowAt + 8 > payload - 0x40)
        return false;
    uint8_t* row = table + r.rowAt;
    if (memcmp(table + r.recordAt, r.record.data(), r.record.size()) == 0)
        return false;   // this copy is patched already
    if (r.recordOnly)
    {
        // Without a row to check, a decrypted copy is told by the record's flag bytes (above its 40-bit offset), which
        // the new record keeps.
        if (memcmp(table + r.recordAt + 5, r.record.data() + 5, 3) != 0)
            return false;
        memcpy(table + r.recordAt, r.record.data(), r.record.size());
        ModsLogLine(L"Redirects: archive %016llX record +0x%X redirected (stored as it is)", r.archive, r.recordAt);
        return true;
    }
    // A decrypted table's chunk-list row holds 8-byte items of the entry's kind (an encrypted copy, a read buffer, does not).
    if (row[6] != 8 || row[7] != r.kind)
        return false;
    // The new chunk items go over the entry's own when they fit (a resource whose sections are each at most 64 KB or a
    // multiple of it is two streams, and most entries have two items); otherwise into memory allocated after the table.
    // Where the game's memory arena covers the 4 GB after it there is none: the archive's table is then replaced with a
    // copy that has room for them (larp_addons, LongChunkLists).
    uint32_t oldOffset;
    uint16_t oldCount;
    memcpy(&oldOffset, row, 4);
    memcpy(&oldCount, row + 4, 2);
    uint8_t* items = r.items.size() / 8 <= oldCount ? row + oldOffset : AllocateAfter(row, r.items.size());
    if (!items)
    {
        if (!r.waiting)
            ModsLogLine(L"Redirects: archive %016llX record +0x%X: %zu chunk items don't fit the entry's %u; waiting for a table with room",
                r.archive, r.recordAt, r.items.size() / 8, oldCount);
        r.waiting = true;
        return false;
    }
    memcpy(items, r.items.data(), r.items.size());
    memcpy(table + r.recordAt, r.record.data(), r.record.size());
    uint32_t offset = static_cast<uint32_t>(items - row);
    uint16_t count = static_cast<uint16_t>(r.items.size() / 8);
    uint8_t newRow[8];
    memcpy(newRow, &offset, 4);
    memcpy(newRow + 4, &count, 2);
    newRow[6] = 8;
    newRow[7] = r.kind;
    memcpy(row, newRow, 8);
    ModsLogLine(L"Redirects: archive %016llX record +0x%X -> %u chunk(s) at %p", r.archive, r.recordAt, count, items);
    return true;
}

// Applies the redirects of the archive whose table copy <header> starts.
void ApplyAllUnlocked(uint8_t* header)
{
    uint64_t id = *reinterpret_cast<uint64_t*>(header + 0x10);
    for (auto& r : *g_redirects)
        if (r.archive == id && Apply(r, header))
        {
            r.done = true;
            r.copies.push_back(header);
        }
}

// The same under the lock (the hook runs on the game's threads, the search on the worker); a fault while reading a
// candidate that isn't a table after all leaves the lock released.
void ApplyAll(uint8_t* header)
{
    AcquireSRWLockExclusive(&g_lock);
    __try
    {
        ApplyAllUnlocked(header);
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
    }
    ReleaseSRWLockExclusive(&g_lock);
}

size_t Left()
{
    AcquireSRWLockShared(&g_lock);
    size_t left = 0;
    for (auto& r : *g_redirects)
        left += !r.done;
    ReleaseSRWLockShared(&g_lock);
    return left;
}

void __fastcall SetupDetour(void* columns, uint32_t mode, uint8_t* header, void* extra)
{
    g_setup(columns, mode, header, extra);
    bool table = false;
    __try
    {
        table = header && *reinterpret_cast<uint32_t*>(header) == 0x52504639;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
    }
    if (!table)
        return;
    ApplyAll(header);
    void* caller = _ReturnAddress();
    for (auto* r : g_setupReturns)
        if (r && caller == r)
            ExtendAtSetup(static_cast<uint8_t*>(columns) - 0x28);
}

// New entries (larp_addons) go into the table once its columns are complete, before the entries are registered.
void __fastcall MountedDetour(void* archive, uint8_t* object)
{
    g_mounted(archive, object);
    if (object)
        ExtendAtSetup(object);
}

// Hooks the table setup once the game image is loaded (larp maps it after the plugin starts).
bool InstallHook()
{
    for (int attempt = 0; attempt < 1200; attempt++)
    {
        HMODULE modules[1024];
        DWORD needed = 0;
        if (EnumProcessModules(GetCurrentProcess(), modules, sizeof(modules), &needed))
            for (size_t i = 0; i < needed / sizeof(HMODULE) && i < ARRAYSIZE(modules); i++)
            {
                auto* base = reinterpret_cast<uint8_t*>(modules[i]);
                MODULEINFO info{};
                if (!GetModuleInformation(GetCurrentProcess(), modules[i], &info, sizeof(info)) || info.SizeOfImage < kSetupRva + 0x40)
                    continue;
                bool match = false;
                __try
                {
                    match = memcmp(base + kSetupRva, kSetupSig, sizeof(kSetupSig)) == 0;
                }
                __except (EXCEPTION_EXECUTE_HANDLER)
                {
                }
                if (!match)
                    continue;
                MH_STATUS status = MH_Initialize();
                if (status != MH_OK && status != MH_ERROR_ALREADY_INITIALIZED)
                    return false;
                larp_stores::make_room(base);
                InstallNamedArchiveLookup(base);
                if (MH_CreateHook(base + kSetupRva, reinterpret_cast<LPVOID>(&SetupDetour), reinterpret_cast<LPVOID*>(&g_setup)) != MH_OK
                    || larp_keeper::enable(base + kSetupRva) != MH_OK)
                    return false;
                ModsLogLine(L"Redirects: table setup hooked at %p (every table copy is patched as the game makes it)", base + kSetupRva);
                for (size_t c = 0; c < ARRAYSIZE(kSetupReturnRvas); c++)
                {
                    int32_t rel = 0;
                    memcpy(&rel, base + kSetupReturnRvas[c] - 4, 4);
                    if (base[kSetupReturnRvas[c] - 5] == 0xE8 && base + kSetupReturnRvas[c] + rel == base + kSetupRva)
                        g_setupReturns[c] = base + kSetupReturnRvas[c];
                    else
                        ModsLogLine(L"Redirects: table setup call %zu isn't where expected", c);
                }
                bool mounted = false;
                __try
                {
                    mounted = memcmp(base + kMountedRva, kMountedSig, sizeof(kMountedSig)) == 0;
                }
                __except (EXCEPTION_EXECUTE_HANDLER)
                {
                }
                if (mounted && MH_CreateHook(base + kMountedRva, reinterpret_cast<LPVOID>(&MountedDetour), reinterpret_cast<LPVOID*>(&g_mounted)) == MH_OK
                    && larp_keeper::enable(base + kMountedRva) == MH_OK)
                {
                    SetAdditionsAtMount();
                    ModsLogLine(L"Redirects: archive mount hooked at %p (new entries are added on every mount)", base + kMountedRva);
                }
                else
                    ModsLogLine(L"Redirects: the archive mount could not be hooked; new entries are added once, late");
                return true;
            }
        Sleep(50);
    }
    return false;
}

// Every 64 KB boundary of the private read-write memory that starts an RPF9 table copy of an archive with redirects;
// gives how many redirects are not applied anywhere yet.
size_t Scan()
{
    uint8_t* at = nullptr;
    MEMORY_BASIC_INFORMATION region;
    while (VirtualQuery(at, &region, sizeof(region)))
    {
        // larp commits the title's memory piecewise inside big reserved arenas; the copies of mounted archives start on
        // 64 KB boundaries in them (seen at 0x1C22000000, 0x1C23580000, 0x1C29640000).
        if (region.State == MEM_COMMIT && region.Type == MEM_PRIVATE && region.Protect == PAGE_READWRITE)
        {
            auto start = (reinterpret_cast<uintptr_t>(region.BaseAddress) + 0xFFFF) & ~uintptr_t(0xFFFF);
            auto end = reinterpret_cast<uintptr_t>(region.BaseAddress) + region.RegionSize;
            for (uintptr_t candidate = start; candidate + 0x40 <= end; candidate += 0x10000)
            {
                auto* base = reinterpret_cast<uint8_t*>(candidate);
                bool table = false;
                __try
                {
                    table = *reinterpret_cast<uint32_t*>(base) == 0x52504639;
                }
                __except (EXCEPTION_EXECUTE_HANDLER)
                {
                }
                if (table)
                    ApplyAll(base);
            }
        }
        at = static_cast<uint8_t*>(region.BaseAddress) + region.RegionSize;
    }
    return Left();
}

// The slow search, for archives whose table copy does not start on a 64 KB boundary (packs.rpf's own, a big table in a
// general allocation at 0x1017FC590): every 16 bytes of the private read-write memory, a copy kept only when the whole
// table lies in the region.
size_t FineScan()
{
    uint8_t* at = nullptr;
    MEMORY_BASIC_INFORMATION region;
    while (VirtualQuery(at, &region, sizeof(region)))
    {
        if (region.State == MEM_COMMIT && region.Type == MEM_PRIVATE && region.Protect == PAGE_READWRITE)
        {
            auto* start = static_cast<uint8_t*>(region.BaseAddress);
            size_t size = region.RegionSize;
            __try
            {
                for (size_t offset = 0; offset + 0x40 <= size; offset += 16)
                {
                    if (*reinterpret_cast<uint32_t*>(start + offset) != 0x52504639)
                        continue;
                    uint32_t payload = *reinterpret_cast<uint32_t*>(start + offset + 4);
                    if (offset + payload > size)
                        continue;
                    ApplyAll(start + offset);
                }
            }
            __except (EXCEPTION_EXECUTE_HANDLER)
            {
            }
        }
        at = static_cast<uint8_t*>(region.BaseAddress) + region.RegionSize;
    }
    return Left();
}

DWORD WINAPI Worker(LPVOID)
{
    if (InstallHook())
    {
        // Copies made before the hook went in (none were seen: the image is hooked within 50 ms of being mapped).
        if (!g_redirects->empty())
        {
            Scan();
            FineScan();
        }
        return 0;
    }
    if (g_redirects->empty())
    {
        ModsLogLine(L"Additions: the table setup could not be hooked; new entries are added once, late");
        return 0;
    }
    ModsLogLine(L"Redirects: the table setup could not be hooked (another build?); searching memory for 3 minutes instead");
    // Archives mount during the game's start-up and a table may be decrypted more than once (a copy patched early can be
    // a temporary one the game throws away), so every copy found is patched, for 3 minutes: the fast search each 0.5 s,
    // the slow one (tables off 64 KB boundaries, packs.rpf's own) each 2 s for the first minute, then each 10 s.
    bool all = false;
    for (int i = 0; i < 360; i++)
    {
        size_t left = Scan();
        if (i < 120 ? i % 4 == 0 : i % 20 == 0)
            left = FineScan();
        if (left == 0 && !all)
        {
            all = true;
            ModsLogLine(L"Redirects: every entry redirected (watching for more copies)");
        }
        Sleep(500);
    }
    AcquireSRWLockShared(&g_lock);
    size_t copies = 0;
    for (auto& r : *g_redirects)
        copies += r.copies.size();
    ReleaseSRWLockShared(&g_lock);
    ModsLogLine(all ? L"Redirects: done, %zu table copies patched" : L"Redirects: done, %zu table copies patched; some archives were never found",
        copies);
    return 0;
}
} // namespace

std::vector<LongChunkList> LongChunkLists(const uint8_t* header)
{
    std::vector<LongChunkList> list;
    if (!g_redirects)
        return list;
    const uint8_t* table = header + 0x40;
    uint32_t payload;
    uint64_t id;
    memcpy(&payload, header + 4, 4);
    memcpy(&id, header + 0x10, 8);
    AcquireSRWLockShared(&g_lock);
    for (const auto& r : *g_redirects)
    {
        if (r.archive != id || r.recordOnly || r.recordAt + r.record.size() > payload - 0x40 || r.rowAt + 8 > payload - 0x40)
            continue;
        const uint8_t* row = table + r.rowAt;
        uint16_t count;
        memcpy(&count, row + 4, 2);
        if (row[6] == 8 && row[7] == r.kind && r.items.size() / 8 > count)
            list.push_back({ r.recordAt, r.rowAt, r.kind, r.record, r.items });
    }
    ReleaseSRWLockShared(&g_lock);
    return list;
}

void LongChunkListPlaced(uint64_t archive, uint32_t recordAt)
{
    AcquireSRWLockExclusive(&g_lock);
    for (auto& r : *g_redirects)
        if (r.archive == archive && r.recordAt == recordAt)
            r.done = true;
    ReleaseSRWLockExclusive(&g_lock);
    ModsLogLine(L"Redirects: archive %016llX record +0x%X redirected in the table's copy", archive, recordAt);
}

void StartArchiveRedirects(const std::vector<std::wstring>& manifests, bool hasAdditions)
{
    std::vector<Redirect> list;
    for (const auto& manifest : manifests)
        for (auto& redirect : Load(manifest))
        {
            for (size_t i = 0; i < list.size(); i++)
                if (list[i].archive == redirect.archive && list[i].recordAt == redirect.recordAt)
                {
                    list.erase(list.begin() + i);
                    break;
                }
            list.push_back(std::move(redirect));
        }
    if (list.empty() && !hasAdditions)
        return;
    g_redirects = new std::vector<Redirect>(std::move(list));
    ModsLogLine(L"Redirects: %zu entries to redirect once their archives mount", g_redirects->size());
    if (HANDLE thread = CreateThread(nullptr, 0, Worker, nullptr, 0, nullptr))
        CloseHandle(thread);
}
