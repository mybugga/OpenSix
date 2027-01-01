// New archive entries at run time: addon models own their kit and parts instead of taking over another ped's. GTA VI
// keeps each mounted archive's decrypted table in memory and reaches it through the archive's packfile object
// (+0x30 the archive's 64-byte header, which holds the entry count; +0x48 column descriptors; +0x50 the index list, each
// entry's row in each column; +0x58 the column data), so an entry is added by giving the packfile a copy of those with
// one more entry at the end (no existing entry moves, so no handle the game holds changes). The game then registers the
// entry as it registers every entry of an archive it mounts (RVA 0x258E220: picks the store of the entry's kind, adds a
// slot under the entry's name, sets its handle and streaming info), after it has registered the archive's own.
//
// Manifest lines (mods\opensix\redirects\*.txt, written by OpenSix's Rpf9Addition):
//   add <archive id> <chunk row kind> <chunk items> <column id>=<row> ...
// A column not listed has no row for the entry. Verified on 930.048.020 (2026-12-10: a kit entry added this way loaded
// and the ped built from it).
#include <windows.h>

#include "../opensix_asi/mods_redirect.h"
#include "larp_addons.h"
#include "larp_keeper.h"
#include "larp_manifest.h"
#include "larp_redirects.h"

#include <psapi.h>
#include <MinHook.h>

#include <algorithm>
#include <atomic>
#include <cstdint>
#include <cstring>
#include <string>
#include <unordered_map>
#include <unordered_set>
#include <vector>

namespace
{
constexpr uint64_t kChunkColumn = 0xE0C12D7A5D4884C5;   // per entry: u32 offset to its chunk items from the row, u16 count, u8 8, u8 kind
constexpr uint64_t kDependenciesColumn = 0x97C27D974803FFEC;
constexpr uint64_t kFloatListColumn = 0xD07A10F04686160D;
constexpr uint64_t kNameColumn = 0x73BCB72DCE74F11F;      // the entry's path hash
constexpr uint64_t kResourceColumn = 0xBA180AFB232D1B4B;  // the resource record: 20 bytes, the last 4 the file's kind
constexpr uint64_t kTrailerFlag = 1;                     // descriptor flag: the column is kept in the trailer

// 930.048.020: the entry registration, the archive collections and the streaming engine.
constexpr size_t kRegisterRva = 0x0258E220;
constexpr uint8_t kRegisterSig[] = { 0x41, 0x57, 0x41, 0x56, 0x41, 0x55, 0x41, 0x54, 0x56, 0x57, 0x55, 0x53, 0x48, 0x83, 0xEC, 0x48,
    0x49, 0x89, 0xCE };
constexpr size_t kCollectionsRva = 0x098D4B30;   // pointer: +0x08 u32 count and +0x10 array (indexes < 1000), +0x18/+0x20 the rest
constexpr size_t kEngineRva = 0x0ABCC598;        // +0x00 handle per streaming index (archive << 16 | entry), +0x28 u32 indexes
constexpr size_t kFindJoaatRva = 0x56EC70, kFindMurmurRva = 0x56F130;
constexpr size_t kEntryJoaatRva = 0x5305EE0, kEntryMurmurRva = 0x5520AC0, kEntryKindRva = 0x5305ED0;
constexpr uint8_t kFindJoaatSig[] = { 0x41, 0x57, 0x41, 0x56, 0x41, 0x54, 0x56, 0x57, 0x55, 0x53, 0x48, 0x83, 0xEC, 0x30 };
constexpr uint8_t kFindMurmurSig[] = { 0x41, 0x57, 0x41, 0x56, 0x41, 0x55, 0x41, 0x54, 0x56, 0x57, 0x55, 0x53, 0x48, 0x83, 0xEC, 0x38 };
constexpr uint8_t kEntryJoaatSig[] = { 0x48, 0x83, 0xEC, 0x28, 0x48, 0x8B, 0x01, 0x41, 0x89, 0xD0, 0x48, 0xBA, 0xB5, 0x5F, 0xD3, 0x45, 0x62, 0x6B, 0x07, 0xB7 };
constexpr uint8_t kEntryMurmurSig[] = { 0x48, 0x83, 0xEC, 0x28, 0x48, 0x8B, 0x01, 0x41, 0x89, 0xD0, 0x48, 0xBA, 0x1F, 0xF1, 0x74, 0xCE, 0x2D, 0xB7, 0xBC, 0x73 };
constexpr uint8_t kEntryKindSig[] = { 0x48, 0x83, 0xC1, 0x28, 0xE9, 0x97, 0x8E, 0x26, 0xFB };

struct Addition
{
    uint8_t rowKind = 2;
    std::vector<uint8_t> items;
    std::vector<std::pair<uint64_t, std::vector<uint8_t>>> rows;
};

struct ArchiveAdditions
{
    uint64_t archive = 0;
    std::vector<Addition> entries;
    bool done = false;
    bool namedLookup = false;
};

std::vector<ArchiveAdditions>* g_archives;
uint8_t* g_image;

// Tables extended at setup (ExtendAtSetup): their new header, so the worker leaves them be, and the first new entry.
struct SetupExtension
{
    uint8_t* header;
    uint32_t first;
    bool atSetup;
    bool namedLookup;
};
std::vector<SetupExtension>* g_setupExtensions;
std::atomic<bool> g_atMount;
std::atomic<bool> g_lookupReady;
SRWLOCK g_setupLock = SRWLOCK_INIT;

using FindJoaat = uint16_t(__fastcall*)(uint8_t*, uint32_t, uint32_t);
using FindMurmur = uint16_t(__fastcall*)(uint8_t*, uint64_t, uint32_t);
using EntryJoaat = uint32_t(__fastcall*)(uint8_t*, uint32_t);
using EntryMurmur = uint64_t(__fastcall*)(uint8_t*, uint32_t);
using EntryKind = uint32_t(__fastcall*)(uint8_t*, uint32_t);
FindJoaat g_findJoaat;
FindMurmur g_findMurmur;
EntryJoaat g_entryJoaat;
EntryMurmur g_entryMurmur;
EntryKind g_entryKind;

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

std::vector<ArchiveAdditions> Load(const std::wstring& path)
{
    std::vector<ArchiveAdditions> list;
    bool namedLookup = false;
    for (const ManifestLine& manifestLine : ReadManifest(path))
    {
        const std::string& line = manifestLine.text;
        if (line.rfind("# pack ", 0) == 0)
            namedLookup = line == "# pack asset-addons";
        if (line.rfind("add ", 0) != 0)
            continue;
        std::vector<std::string> fields;
        for (size_t start = 0; start < line.size();)
        {
            size_t space = line.find_first_of(" \r", start);
            if (space != start)
                fields.push_back(line.substr(start, space == std::string::npos ? std::string::npos : space - start));
            start = space == std::string::npos ? line.size() : space + 1;
        }
        Addition a;
        std::vector<uint8_t> kind;
        bool ok = fields.size() >= 5 && Hex(fields[2], kind) && kind.size() == 1 &&
            (fields[3] == "-" ? kind[0] == 0 : Hex(fields[3], a.items) && !a.items.empty() && a.items.size() % 8 == 0);
        for (size_t i = 4; ok && i < fields.size(); i++)
        {
            size_t equals = fields[i].find('=');
            std::vector<uint8_t> row;
            ok = equals == 16 && Hex(fields[i].substr(equals + 1), row) && !row.empty();
            if (ok)
                a.rows.emplace_back(_strtoui64(fields[i].substr(0, 16).c_str(), nullptr, 16), std::move(row));
        }
        if (!ok)
        {
            ReportBadLine(L"Additions", path, manifestLine);
            continue;
        }
        a.rowKind = kind[0];
        uint64_t archive = _strtoui64(fields[1].c_str(), nullptr, 16);
        ArchiveAdditions* group = nullptr;
        for (auto& g : list)
            if (g.archive == archive)
                group = &g;
        if (!group)
        {
            list.push_back({});
            group = &list.back();
            group->archive = archive;
        }
        group->namedLookup |= namedLookup;
        group->entries.push_back(std::move(a));
    }
    return list;
}

uint8_t* FindImage()
{
    HMODULE modules[1024];
    DWORD needed = 0;
    if (!EnumProcessModules(GetCurrentProcess(), modules, sizeof(modules), &needed))
        return nullptr;
    size_t count = needed / sizeof(HMODULE);
    for (size_t i = 0; i < count && i < ARRAYSIZE(modules); i++)
    {
        auto* base = reinterpret_cast<uint8_t*>(modules[i]);
        MODULEINFO info{};
        if (!GetModuleInformation(GetCurrentProcess(), modules[i], &info, sizeof(info)) || info.SizeOfImage < kEngineRva + 0x40)
            continue;
        __try
        {
            if (memcmp(base + kRegisterRva, kRegisterSig, sizeof(kRegisterSig)) == 0)
                return base;
        }
        __except (EXCEPTION_EXECUTE_HANDLER)
        {
        }
    }
    return nullptr;
}

// The collection contains objects of several types. Their other members can resemble pointers, and the runner logs
// even exceptions we handle, so check each range before attempting to follow it.
bool ReadableObject(const uint8_t* address, size_t bytes)
{
    auto start = reinterpret_cast<uintptr_t>(address);
    if (start < 0x10000 || (start & 7) != 0)
        return false;
    MEMORY_BASIC_INFORMATION region{};
    if (!VirtualQuery(address, &region, sizeof(region)) || region.State != MEM_COMMIT
        || (region.Protect & (PAGE_GUARD | PAGE_NOACCESS)) || region.Protect == PAGE_EXECUTE)
        return false;
    return bytes <= region.RegionSize - (start - reinterpret_cast<uintptr_t>(region.BaseAddress));
}

struct Mounted
{
    uint8_t* packfile;
    uint16_t index;
};

// The packfile object of each wanted archive the game has mounted, from its list of archives (about 12,000 entries):
// read once for all archives. Looking each archive up in the whole list in turn (every object checked with
// VirtualQuery) took minutes a round with 33 archives, so archives late in the list (models/weapons.rpf) were never
// reached in the ten minutes the worker waits.
void FindPackfiles(const std::unordered_set<uint64_t>& wanted, std::unordered_map<uint64_t, Mounted>& found)
{
    found.clear();
    __try
    {
        auto* collections = *reinterpret_cast<uint8_t**>(g_image + kCollectionsRva);
        if (!collections)
            return;
        for (int part = 0; part < 2; part++)
        {
            uint32_t count = *reinterpret_cast<uint32_t*>(collections + 0x08 + part * 0x10);
            auto** array = *reinterpret_cast<uint8_t***>(collections + 0x10 + part * 0x10);
            if (!array || count > 0x10000)
                continue;
            for (uint32_t i = 0; i < count; i++)
            {
                uint8_t* object = array[i];
                if (!object || !ReadableObject(object, 0x60))
                    continue;
                uint8_t* packfile = *reinterpret_cast<uint8_t**>(object + 0x58);
                if (!ReadableObject(packfile, 0x38))
                    continue;
                uint8_t* header = *reinterpret_cast<uint8_t**>(packfile + 0x30);
                if (!ReadableObject(header, 0x18) || *reinterpret_cast<uint32_t*>(header) != 0x52504639)
                    continue;
                uint64_t archive = *reinterpret_cast<uint64_t*>(header + 0x10);
                if (wanted.count(archive) && !found.count(archive))
                    found[archive] = { packfile, static_cast<uint16_t>(part ? i + 1000 : i) };
            }
        }
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
    }
}

// The archives (by index) whose entries the game has registered (a streaming index holds a handle into them): one pass
// over the handles for all of them.
void RegisteredArchives(std::unordered_set<uint16_t>& registered)
{
    registered.clear();
    __try
    {
        auto* engine = g_image + kEngineRva;
        auto* handles = *reinterpret_cast<uint32_t**>(engine);
        uint32_t count = *reinterpret_cast<uint32_t*>(engine + 0x28);
        if (!handles || count == 0 || count > 0x4000000)
            return;
        for (uint32_t i = 0; i < count; i++)
            registered.insert(static_cast<uint16_t>(handles[i] >> 16));
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
    }
}

// The game's streaming handles (archive << 16 | entry, one per streaming index) and their count; null when unreadable.
const uint32_t* StreamingHandles(uint32_t& count)
{
    __try
    {
        auto* engine = g_image + kEngineRva;
        auto* handles = *reinterpret_cast<uint32_t**>(engine);
        count = *reinterpret_cast<uint32_t*>(engine + 0x28);
        if (!handles || count == 0 || count > 0x4000000)
            return nullptr;
        return handles;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return nullptr;
    }
}

// The entries of archive <index> the game has registered (as handles), in one pass over the handles: looking each
// added entry up in all of them in turn took minutes for an archive with thousands of additions.
void HandlesOf(uint16_t index, std::unordered_set<uint32_t>& handles)
{
    handles.clear();
    uint32_t count = 0;
    if (const uint32_t* all = StreamingHandles(count))
        for (uint32_t i = 0; i < count; i++)
            if (all[i] >> 16 == index)
                handles.insert(all[i]);
}

// The first new entry when the packfile's current table is one ExtendAtSetup made.
bool ExtendedAtSetup(uint8_t* packfile, uint32_t& first)
{
    bool found = false;
    AcquireSRWLockShared(&g_setupLock);
    __try
    {
        uint8_t* header = *reinterpret_cast<uint8_t**>(packfile + 0x30);
        if (g_setupExtensions)
            for (auto& x : *g_setupExtensions)
                if (x.header == header && x.atSetup)
                {
                    first = x.first;
                    found = true;
                }
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
    }
    ReleaseSRWLockShared(&g_setupLock);
    return found;
}

bool NamedTable(uint8_t* packfile, uint32_t& first, uint32_t& count, bool& sorted)
{
    auto* header = *reinterpret_cast<uint8_t**>(packfile + 0x30);
    bool found = false;
    AcquireSRWLockShared(&g_setupLock);
    if (g_setupExtensions)
        for (const auto& extension : *g_setupExtensions)
            if (extension.header == header && extension.namedLookup)
            {
                first = extension.first;
                found = true;
                break;
            }
    ReleaseSRWLockShared(&g_setupLock);
    if (!found)
        return false;
    count = *reinterpret_cast<uint32_t*>(header + 0x24);
    const auto* format = *reinterpret_cast<const uint8_t**>(packfile + 8);
    sorted = (format[9] & 1) != 0;
    return true;
}

// The original search can use its binary search on the stock entries, but an addon row has to stay
// at the end of the index list so existing resource handles keep their entry number.
template<typename CompareStock, typename MatchAddon>
uint16_t FindInNamedTable(uint8_t* packfile, uint32_t first, uint32_t count, bool sorted, uint32_t kind,
    CompareStock compareStock, MatchAddon matchAddon)
{
    using GetArchiveIndex = uint32_t(__fastcall*)(uint8_t*);
    auto** vtable = *reinterpret_cast<void***>(packfile);
    uint32_t prefix = reinterpret_cast<GetArchiveIndex>(vtable[0x3D0 / sizeof(void*)])(packfile) << 16;
    uint32_t start = 0, end = first;
    if (sorted)
        while (start < end)
        {
            uint32_t middle = start + (end - start) / 2;
            if (compareStock(prefix | middle) < 0)
                start = middle + 1;
            else
                end = middle;
        }
    for (uint32_t index = start; index < first; index++)
    {
        uint32_t handle = prefix | index;
        int comparison = compareStock(handle);
        if (sorted && comparison != 0)
            break;
        if (comparison == 0 && g_entryKind(packfile, handle) == kind)
            return static_cast<uint16_t>(index);
    }
    for (uint32_t index = first; index < count; index++)
    {
        uint32_t handle = prefix | index;
        if (matchAddon(handle) && g_entryKind(packfile, handle) == kind)
            return static_cast<uint16_t>(index);
    }
    return 0xFFFF;
}

uint16_t __fastcall FindJoaatDetour(uint8_t* packfile, uint32_t name, uint32_t kind)
{
    uint32_t first, count;
    bool sorted;
    if (!NamedTable(packfile, first, count, sorted))
        return g_findJoaat(packfile, name, kind);
    auto compare = [&](uint32_t handle)
    {
        uint32_t hash = g_entryJoaat(packfile, handle);
        return (hash > name) - (hash < name);
    };
    return FindInNamedTable(packfile, first, count, sorted, kind, compare,
        [&](uint32_t handle) { return compare(handle) == 0; });
}

uint16_t __fastcall FindMurmurDetour(uint8_t* packfile, uint64_t name, uint32_t kind)
{
    uint32_t first, count;
    bool sorted;
    if (!NamedTable(packfile, first, count, sorted))
        return g_findMurmur(packfile, name, kind);
    auto compare = [&](uint32_t handle)
    {
        // The game's sorted Murmur comparator puts entries with a joaat after the Murmur-only entries.
        if (sorted && g_entryJoaat(packfile, handle) != 0)
            return 1;
        uint64_t hash = g_entryMurmur(packfile, handle);
        return (hash > name) - (hash < name);
    };
    return FindInNamedTable(packfile, first, count, sorted, kind, compare,
        [&](uint32_t handle) { return g_entryMurmur(packfile, handle) == name; });
}

uint32_t ReadIndex(const uint8_t* list, uint32_t at, uint8_t width)
{
    if (width == 1)
        return list[at] == 0xFF ? 0xFFFFFFFF : list[at];
    if (width == 2)
    {
        uint16_t value;
        memcpy(&value, list + at * 2, 2);
        return value == 0xFFFF ? 0xFFFFFFFF : value;
    }
    uint32_t value;
    memcpy(&value, list + at * 4, 4);
    return value;
}

void WriteIndex(uint8_t* list, uint32_t at, uint8_t width, uint32_t value)
{
    if (width == 1)
        list[at] = static_cast<uint8_t>(value);
    else if (width == 2)
    {
        uint16_t v = static_cast<uint16_t>(value);
        memcpy(list + at * 2, &v, 2);
    }
    else
        memcpy(list + at * 4, &value, 4);
}

bool IsAuxiliaryList(uint64_t id)
{
    return id == kDependenciesColumn || id == kFloatListColumn;
}

uint32_t ReadU32(const uint8_t* address)
{
    uint32_t value;
    memcpy(&value, address, sizeof(value));
    return value;
}

bool ListSize(uint64_t id, const uint8_t* row, size_t& size)
{
    uint32_t packed = ReadU32(row + 4);
    if (id == kChunkColumn)
        size = (packed & 0xFFFF) * size_t(row[6]);
    else if (id == kFloatListColumn)
        size = size_t(packed) * sizeof(float);
    else
    {
        uint32_t count = packed & 0x1FFFFFFF;
        uint32_t indexWidth = packed >> 29;
        if (count && indexWidth != 1 && indexWidth != 2 && indexWidth != 4)
            return false;
        size = size_t(count) * indexWidth;
    }
    return true;
}

// Gives the packfile a copy of its table with the entries added at the end; returns the first new entry's number.
thread_local const wchar_t* g_extendWhy = L"";

bool Extend(uint8_t* packfile, const ArchiveAdditions& group, bool atSetup, uint32_t& first)
{
    g_extendWhy = L"named lookup hook unavailable";
    if (group.namedLookup && !g_lookupReady)
        return false;
    const auto& added = group.entries;
    g_extendWhy = L"header";
    uint8_t* header = *reinterpret_cast<uint8_t**>(packfile + 0x30);
    uint8_t* descriptors = *reinterpret_cast<uint8_t**>(packfile + 0x48);
    uint8_t* list = *reinterpret_cast<uint8_t**>(packfile + 0x50);
    uint8_t* data = *reinterpret_cast<uint8_t**>(packfile + 0x58);
    uint16_t columns = *reinterpret_cast<uint16_t*>(header + 0x20);
    uint16_t elsewhere = *reinterpret_cast<uint16_t*>(header + 0x22);
    uint32_t entries = *reinterpret_cast<uint32_t*>(header + 0x24);
    uint8_t width = header[0x2C];
    uint32_t inTable = columns - elsewhere;
    uint32_t total = entries + static_cast<uint32_t>(added.size());
    if (columns == 0 || columns > 16 || inTable == 0 || total >= 0xFFFF || (width != 1 && width != 2 && width != 4)
        || (width == 1 && total >= 0xFF) || (width == 2 && total >= 0xFFFF))
        return false;
    g_extendWhy = L"descriptors";

    struct Column
    {
        uint64_t id;
        uint32_t count, offset;
        uint16_t rowSize, flags;
        uint32_t newOffset, newCount;
        size_t listStart = SIZE_MAX, listEnd = 0, relocatedListStart = 0;
    };
    std::vector<Column> cols(columns);
    for (uint32_t c = 0; c < columns; c++)
    {
        uint8_t* d = descriptors + c * 24;
        memcpy(&cols[c].id, d, 8);
        memcpy(&cols[c].count, d + 8, 4);
        memcpy(&cols[c].offset, d + 12, 4);
        memcpy(&cols[c].rowSize, d + 16, 2);
        memcpy(&cols[c].flags, d + 18, 2);
        cols[c].newCount = cols[c].count;
    }
    // In-table columns come first; their order in the index list is the descriptors' order.
    std::vector<uint32_t> tableColumns;
    for (uint32_t c = 0; c < columns; c++)
        if (!(cols[c].flags & kTrailerFlag))
            tableColumns.push_back(c);
    if (tableColumns.size() != inTable)
        return false;
    g_extendWhy = L"row sizes";

    // Which rows each new entry gets.
    std::vector<std::vector<uint32_t>> newRows(added.size(), std::vector<uint32_t>(inTable, 0xFFFFFFFF));
    int chunkColumn = -1;
    for (uint32_t k = 0; k < inTable; k++)
    {
        Column& col = cols[tableColumns[k]];
        if ((col.id == kChunkColumn || IsAuxiliaryList(col.id)) && col.rowSize != 8)
            return false;
        if (col.id == kChunkColumn)
            chunkColumn = static_cast<int>(k);
        if (IsAuxiliaryList(col.id))
            continue;
        for (size_t e = 0; e < added.size(); e++)
        {
            bool has = col.id == kChunkColumn && !added[e].items.empty();
            for (auto& [id, row] : added[e].rows)
                if (id == col.id)
                {
                    if (row.size() != col.rowSize)
                        return false;
                    has = true;
                }
            if (has)
                newRows[e][k] = col.newCount++;
        }
    }
    g_extendWhy = L"no chunk column";
    if (chunkColumn < 0 && std::any_of(added.begin(), added.end(), [](const Addition& a) { return !a.items.empty(); }))
        return false;

    // An addon can inherit these lists from its stock template. The bytes in the manifest are row-relative
    // descriptors. Match the provided rows against the same stock entry, and reuse its relocated rows.
    g_extendWhy = L"invalid addon auxiliary row size";
    size_t unresolvedAuxiliary = 0;
    for (size_t e = 0; e < added.size(); e++)
    {
        struct AuxiliaryRow { uint32_t column; const uint8_t* bytes; uint32_t found = UINT32_MAX; };
        std::vector<AuxiliaryRow> auxiliary;
        for (uint32_t k = 0; k < inTable; k++)
        {
            const Column& col = cols[tableColumns[k]];
            if (!IsAuxiliaryList(col.id))
                continue;
            for (const auto& [id, row] : added[e].rows)
                if (id == col.id)
                {
                    if (row.size() != col.rowSize)
                        return false;
                    auxiliary.push_back({ k, row.data() });
                }
        }
        if (auxiliary.empty())
            continue;
        bool found = false, ambiguous = false;
        for (uint32_t stock = 0; stock < entries; stock++)
        {
            bool match = std::all_of(auxiliary.begin(), auxiliary.end(), [&](const AuxiliaryRow& aux)
            {
                const Column& col = cols[tableColumns[aux.column]];
                uint32_t index = ReadIndex(list, stock * inTable + aux.column, width);
                return index < col.count &&
                    memcmp(data + col.offset + size_t(index) * col.rowSize, aux.bytes, col.rowSize) == 0;
            });
            if (!match)
                continue;
            for (AuxiliaryRow& aux : auxiliary)
            {
                uint32_t index = ReadIndex(list, stock * inTable + aux.column, width);
                if (found && aux.found != index)
                    ambiguous = true;
                aux.found = index;
            }
            if (ambiguous)
                break;
            found = true;
        }
        if (!found || ambiguous)
        {
            unresolvedAuxiliary++;
            continue;
        }
        for (const AuxiliaryRow& aux : auxiliary)
            newRows[e][aux.column] = aux.found;
    }
    if (unresolvedAuxiliary)
        ModsLogLine(L"Additions: archive %016llX: %zu addon(s) have auxiliary lists with no unique stock template",
            group.archive, unresolvedAuxiliary);

    // Each of these columns points to variable-length lists outside its fixed-size records.
    // Preserve the lists, then rewrite each row's relative offset for the replacement table.
    g_extendWhy = L"invalid table list bounds";
    uint32_t payloadStart = ReadU32(header + 4);
    if (payloadStart < 0x40)
        return false;
    size_t tableCapacity = payloadStart - 0x40;
    for (uint32_t k = 0; k < inTable; k++)
    {
        Column& col = cols[tableColumns[k]];
        if (col.offset + size_t(col.count) * col.rowSize > tableCapacity)
            return false;
        if (col.id != kChunkColumn && !IsAuxiliaryList(col.id))
            continue;
        for (uint32_t r = 0; r < col.count; r++)
        {
            size_t rowOffset = col.offset + size_t(r) * col.rowSize;
            const uint8_t* row = data + rowOffset;
            size_t length;
            size_t start = rowOffset + ReadU32(row);
            if (!ListSize(col.id, row, length) || (length && (start > tableCapacity || length > tableCapacity - start)))
                return false;
            if (length)
            {
                col.listStart = std::min(col.listStart, start);
                col.listEnd = std::max(col.listEnd, start + length);
            }
        }
    }
    size_t addedItems = 0;
    for (auto& a : added)
        addedItems += a.items.size();

    // Redirected entries whose new chunk list is longer than their own get it here too, after the additions'. Their
    // record and chunk row are told from the table's start; in the copy they are the same rows of the same columns.
    const std::vector<LongChunkList> longLists = LongChunkLists(header);
    const uint8_t* table = header + 0x40;
    auto placeInCopy = [&](uint32_t tableOffset, size_t length, uint64_t onlyColumn, uint32_t& newOffset)
    {
        const uint8_t* address = table + tableOffset;
        if (address < data)
            return false;
        size_t offset = address - data;
        for (uint32_t c : tableColumns)
        {
            const Column& col = cols[c];
            if (offset < col.offset || offset >= col.offset + size_t(col.count) * col.rowSize || (onlyColumn && col.id != onlyColumn))
                continue;
            size_t inColumn = offset - col.offset;
            if (inColumn % col.rowSize || length > col.rowSize)
                return false;
            newOffset = static_cast<uint32_t>(col.newOffset + inColumn);
            return true;
        }
        return false;
    };
    for (const auto& entry : longLists)
        addedItems += entry.items.size();

    size_t at = 0;
    for (uint32_t k = 0; k < inTable; k++)
    {
        Column& col = cols[tableColumns[k]];
        col.newOffset = static_cast<uint32_t>(at);
        at = (at + size_t(col.newCount) * col.rowSize + 7) & ~size_t(7);
    }
    for (uint32_t k = 0; k < inTable; k++)
    {
        Column& col = cols[tableColumns[k]];
        if (col.listStart == SIZE_MAX)
            continue;
        at = (at + 15) & ~size_t(15);
        col.relocatedListStart = at + (col.listStart % 16);
        at = col.relocatedListStart + col.listEnd - col.listStart;
    }
    size_t addedItemsOffset = (at + 15) & ~size_t(15);
    if (addedItemsOffset + addedItems > UINT32_MAX)
        return false;
    size_t listLength = (size_t(total) * inTable * width + 15) & ~size_t(15);
    size_t size = 0x40 + ((columns * 24 + 15) & ~size_t(15)) + listLength + addedItemsOffset + addedItems + 16;
    g_extendWhy = L"table allocation";
    auto* block = static_cast<uint8_t*>(VirtualAlloc(nullptr, size, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE));
    if (!block)
        return false;
    uint8_t* newHeader = block;
    uint8_t* newDescriptors = block + 0x40;
    uint8_t* newList = newDescriptors + ((columns * 24 + 15) & ~size_t(15));
    uint8_t* newData = newList + listLength;

    memcpy(newHeader, header, 0x40);
    memcpy(newHeader + 0x24, &total, 4);
    memcpy(newDescriptors, descriptors, columns * 24);
    for (uint32_t k = 0; k < inTable; k++)
    {
        Column& col = cols[tableColumns[k]];
        uint8_t* d = newDescriptors + tableColumns[k] * 24;
        memcpy(d + 8, &col.newCount, 4);
        memcpy(d + 12, &col.newOffset, 4);
        memcpy(newData + col.newOffset, data + col.offset, size_t(col.count) * col.rowSize);
        if (col.id != kChunkColumn && !IsAuxiliaryList(col.id))
            continue;
        if (col.listStart != SIZE_MAX)
            memcpy(newData + col.relocatedListStart, data + col.listStart, col.listEnd - col.listStart);
        for (uint32_t r = 0; r < col.count; r++)
        {
            size_t oldOffset = col.offset + size_t(r) * col.rowSize;
            size_t newOffset = col.newOffset + size_t(r) * col.rowSize;
            uint8_t* row = newData + newOffset;
            size_t length;
            ListSize(col.id, row, length);
            uint32_t moved = length ? static_cast<uint32_t>(col.relocatedListStart +
                (oldOffset + ReadU32(row) - col.listStart) - newOffset) : 0;
            memcpy(row, &moved, sizeof(moved));
        }
    }
    for (uint32_t e = 0; e < entries; e++)
        for (uint32_t k = 0; k < inTable; k++)
            WriteIndex(newList, e * inTable + k, width, ReadIndex(list, e * inTable + k, width));
    uint8_t* nextItems = newData + addedItemsOffset;
    for (size_t e = 0; e < added.size(); e++)
    {
        const Addition& a = added[e];
        for (uint32_t k = 0; k < inTable; k++)
        {
            uint32_t r = newRows[e][k];
            WriteIndex(newList, (entries + static_cast<uint32_t>(e)) * inTable + k, width, width == 4 ? r : r == 0xFFFFFFFF ? 0xFFFFFFFF : r);
            Column& col = cols[tableColumns[k]];
            if (r == 0xFFFFFFFF || IsAuxiliaryList(col.id))
                continue;
            uint8_t* row = newData + col.newOffset + size_t(r) * col.rowSize;
            if (col.id == kChunkColumn)
            {
                memcpy(nextItems, a.items.data(), a.items.size());
                uint32_t offset = static_cast<uint32_t>(nextItems - row);
                uint16_t count = static_cast<uint16_t>(a.items.size() / 8);
                memcpy(row, &offset, 4);
                memcpy(row + 4, &count, 2);
                row[6] = 8;
                row[7] = a.rowKind;
                nextItems += a.items.size();
                continue;
            }
            for (auto& [id, bytes] : a.rows)
                if (id == col.id)
                    memcpy(row, bytes.data(), bytes.size());
        }
    }
    std::vector<uint32_t> placed;
    for (const auto& entry : longLists)
    {
        uint32_t recordOffset = 0, rowOffset = 0;
        if (!placeInCopy(entry.recordAt, entry.record.size(), 0, recordOffset) || !placeInCopy(entry.rowAt, 8, kChunkColumn, rowOffset))
        {
            ModsLogLine(L"Redirects: archive %016llX record +0x%X is not a row of its table; left as it is", group.archive, entry.recordAt);
            continue;
        }
        uint8_t* row = newData + rowOffset;
        uint32_t offset = static_cast<uint32_t>(nextItems - row);
        uint16_t count = static_cast<uint16_t>(entry.items.size() / 8);
        memcpy(nextItems, entry.items.data(), entry.items.size());
        memcpy(row, &offset, 4);
        memcpy(row + 4, &count, 2);
        memcpy(newData + recordOffset, entry.record.data(), entry.record.size());
        nextItems += entry.items.size();
        placed.push_back(entry.recordAt);
    }
    // Every existing entry keeps its rows. Publish new arrays before their entry count, and keep the matching lookup
    // bounds under the same lock so the detours never mistake appended indexes for part of the sorted prefix.
    AcquireSRWLockExclusive(&g_setupLock);
    if (*reinterpret_cast<uint8_t**>(packfile + 0x30) != header)
    {
        ReleaseSRWLockExclusive(&g_setupLock);
        VirtualFree(block, 0, MEM_RELEASE);
        g_extendWhy = L"table changed concurrently";
        return false;
    }
    try
    {
        if (!g_setupExtensions)
            g_setupExtensions = new std::vector<SetupExtension>();
        g_setupExtensions->push_back({ newHeader, entries, atSetup, group.namedLookup });
    }
    catch (const std::bad_alloc&)
    {
        ReleaseSRWLockExclusive(&g_setupLock);
        VirtualFree(block, 0, MEM_RELEASE);
        g_extendWhy = L"lookup bookkeeping allocation";
        return false;
    }
    *reinterpret_cast<uint8_t**>(packfile + 0x58) = newData;
    *reinterpret_cast<uint8_t**>(packfile + 0x50) = newList;
    *reinterpret_cast<uint8_t**>(packfile + 0x48) = newDescriptors;
    MemoryBarrier();
    *reinterpret_cast<uint8_t**>(packfile + 0x30) = newHeader;
    ReleaseSRWLockExclusive(&g_setupLock);
    first = entries;
    for (uint32_t recordAt : placed)
        LongChunkListPlaced(group.archive, recordAt);
    return true;
}

// A copy of the table with no new entries, for the archive's redirects whose chunk lists need room; true when none does.
bool ExtendForRedirects(uint8_t* packfile, uint64_t archive)
{
    if (LongChunkLists(*reinterpret_cast<uint8_t**>(packfile + 0x30)).empty())
        return true;
    ArchiveAdditions none;
    none.archive = archive;
    uint32_t first = 0;
    return Extend(packfile, none, true, first);
}

using Register = void(__fastcall*)(uint32_t* index, uint32_t handle);

// Extend and Register under SEH, apart from the worker, which holds objects that need unwinding.
bool ExtendGuarded(uint8_t* packfile, ArchiveAdditions& group, uint32_t& first)
{
    __try
    {
        return Extend(packfile, group, false, first);
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return false;
    }
}

uint32_t RegisterGuarded(Register registerEntry, uint32_t handle)
{
    uint32_t streaming = 0xFFFFFFFF;
    __try
    {
        registerEntry(&streaming, handle);
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        streaming = 0xFFFFFFFE;
    }
    return streaming;
}

DWORD WINAPI Worker(LPVOID)
{
    for (int i = 0; i < 600 && !g_image; i++)
    {
        g_image = FindImage();
        if (!g_image)
            Sleep(500);
    }
    if (!g_image)
    {
        ModsLogLine(L"Additions: the game image wasn't found or isn't the build they were made for; new entries are not added");
        return 0;
    }
    ModsLogLine(L"Additions: game image at %p", g_image);
    auto registerEntry = reinterpret_cast<Register>(g_image + kRegisterRva);
    // Archives mount and their entries are registered during the game's start-up (after the title screen); wait up to
    // 10 minutes for each.
    size_t left = g_archives->size();
    std::unordered_set<uint64_t> wanted;
    std::unordered_map<uint64_t, Mounted> mounted;
    std::unordered_set<uint16_t> registered;
    std::unordered_set<uint32_t> ofArchive;
    for (int tick = 0; tick < 1200 && left > 0; tick++)
    {
        wanted.clear();
        for (auto& group : *g_archives)
            if (!group.done)
                wanted.insert(group.archive);
        FindPackfiles(wanted, mounted);
        RegisteredArchives(registered);
        for (auto& group : *g_archives)
        {
            if (group.done)
                continue;
            auto found = mounted.find(group.archive);
            if (found == mounted.end())
                continue;
            uint8_t* packfile = found->second.packfile;
            uint16_t index = found->second.index;
            uint32_t first = 0;
            bool atSetup = ExtendedAtSetup(packfile, first);
            bool resources = std::any_of(group.entries.begin(), group.entries.end(),
                [](const Addition& entry) { return entry.rowKind == 2; });
            if (resources && !registered.count(index))
            {
                if (tick % 20 == 0)
                    ModsLogLine(L"Additions: archive %016llX mounted (index %u), its entries not registered yet", group.archive, index);
                continue;
            }
            if (resources)
            {
                Sleep(2000);   // let the game finish registering the archive's own entries
                atSetup = ExtendedAtSetup(packfile, first);
            }
            bool extended = false;
            if (atSetup)
                extended = true;
            else if (g_atMount)
                continue;   // a copy the mount hook hasn't extended (a temporary one): wait for the one it has
            else
                extended = ExtendGuarded(packfile, group, first);
            group.done = true;
            left--;
            if (!extended)
            {
                ModsLogLine(L"Additions: archive %016llX: its table could not be extended (%s)", group.archive, g_extendWhy);
                continue;
            }
            HandlesOf(index, ofArchive);
            for (size_t e = 0; e < group.entries.size(); e++)
            {
                // Files (raw or chunked) are resolved through the archive, outside the resource streaming stores.
                if (group.entries[e].rowKind != 2)
                    continue;
                uint32_t handle = (uint32_t(index) << 16) | (first + static_cast<uint32_t>(e));
                if (atSetup && ofArchive.count(handle))
                {
                    ModsLogLine(L"Additions: archive %016llX entry %u (handle %08X) registered by the game with the archive", group.archive,
                        first + static_cast<uint32_t>(e), handle);
                    continue;
                }
                ModsLogLine(L"Additions: archive %016llX entry %u (handle %08X) -> streaming index %X", group.archive,
                    first + static_cast<uint32_t>(e), handle, RegisterGuarded(registerEntry, handle));
            }
        }
        if (left > 0)
            Sleep(500);
    }
    if (left > 0)
        ModsLogLine(L"Additions: %zu archive(s) were never mounted; their new entries are missing", left);
    return 0;
}
} // namespace

void ExtendAtSetup(uint8_t* packfile)
{
    uint64_t archive = 0;
    __try
    {
        uint8_t* header = *reinterpret_cast<uint8_t**>(packfile + 0x30);
        if (!header || *reinterpret_cast<uint32_t*>(header) != 0x52504639)
            return;
        archive = *reinterpret_cast<uint64_t*>(header + 0x10);
        bool ours = false;
        AcquireSRWLockShared(&g_setupLock);
        if (g_setupExtensions)
            for (auto& x : *g_setupExtensions)
                ours |= x.header == header;
        ReleaseSRWLockShared(&g_setupLock);
        if (ours)
            return;   // extended already (the mount call after the constructor's setup)
        if (*reinterpret_cast<uint8_t**>(packfile + 0x48) == header)
        {
            for (size_t i = 0; g_archives && i < g_archives->size(); i++)
                if ((*g_archives)[i].archive == archive)
                    ModsLogLine(L"Additions: archive %016llX mounted, its columns not complete yet (+48 = header %p)", archive, header);
            return;
        }
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return;
    }
    for (size_t i = 0; g_archives && i < g_archives->size(); i++)
    {
        ArchiveAdditions& group = (*g_archives)[i];
        if (group.archive != archive)
            continue;
        uint32_t first = 0;
        bool extended = false;
        __try
        {
            extended = Extend(packfile, group, true, first);
        }
        __except (EXCEPTION_EXECUTE_HANDLER)
        {
        }
        if (!extended)
        {
            uint8_t* h = *reinterpret_cast<uint8_t**>(packfile + 0x30);
            ModsLogLine(L"Additions: archive %016llX: its table could not be extended at setup (%s; columns %u, elsewhere %u, entries %u, width %u; +48 %p +50 %p +58 %p, header %p)",
                archive, g_extendWhy, *reinterpret_cast<uint16_t*>(h + 0x20), *reinterpret_cast<uint16_t*>(h + 0x22), *reinterpret_cast<uint32_t*>(h + 0x24), h[0x2C],
                *reinterpret_cast<uint8_t**>(packfile + 0x48), *reinterpret_cast<uint8_t**>(packfile + 0x50), *reinterpret_cast<uint8_t**>(packfile + 0x58), h);
            return;
        }
        ModsLogLine(L"Additions: archive %016llX: %zu entries added at setup (from entry %u)", archive, group.entries.size(), first);
        return;
    }
    __try
    {
        if (!ExtendForRedirects(packfile, archive))
            ModsLogLine(L"Redirects: archive %016llX: its table could not be copied with room for its chunk lists (%s)", archive, g_extendWhy);
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
    }
}

void SetAdditionsAtMount()
{
    g_atMount = true;
}

void InstallNamedArchiveLookup(uint8_t* image)
{
    if (!g_archives || std::none_of(g_archives->begin(), g_archives->end(),
        [](const ArchiveAdditions& group) { return group.namedLookup; }))
        return;

    bool matches = memcmp(image + kFindJoaatRva, kFindJoaatSig, sizeof(kFindJoaatSig)) == 0
        && memcmp(image + kFindMurmurRva, kFindMurmurSig, sizeof(kFindMurmurSig)) == 0
        && memcmp(image + kEntryJoaatRva, kEntryJoaatSig, sizeof(kEntryJoaatSig)) == 0
        && memcmp(image + kEntryMurmurRva, kEntryMurmurSig, sizeof(kEntryMurmurSig)) == 0
        && memcmp(image + kEntryKindRva, kEntryKindSig, sizeof(kEntryKindSig)) == 0;
    if (!matches)
    {
        ModsLogLine(L"Additions: named archive lookup does not match this game build");
        return;
    }

    g_entryJoaat = reinterpret_cast<EntryJoaat>(image + kEntryJoaatRva);
    g_entryMurmur = reinterpret_cast<EntryMurmur>(image + kEntryMurmurRva);
    g_entryKind = reinterpret_cast<EntryKind>(image + kEntryKindRva);
    auto* joaat = image + kFindJoaatRva;
    auto* murmur = image + kFindMurmurRva;
    if (MH_CreateHook(joaat, reinterpret_cast<LPVOID>(&FindJoaatDetour), reinterpret_cast<LPVOID*>(&g_findJoaat)) != MH_OK)
    {
        ModsLogLine(L"Additions: could not create the joaat lookup hook");
        return;
    }
    if (MH_CreateHook(murmur, reinterpret_cast<LPVOID>(&FindMurmurDetour), reinterpret_cast<LPVOID*>(&g_findMurmur)) != MH_OK)
    {
        MH_RemoveHook(joaat);
        ModsLogLine(L"Additions: could not create the Murmur lookup hook");
        return;
    }
    if (larp_keeper::enable(joaat) != MH_OK || larp_keeper::enable(murmur) != MH_OK)
    {
        larp_keeper::forget(joaat);
        MH_RemoveHook(joaat);
        MH_RemoveHook(murmur);
        ModsLogLine(L"Additions: could not enable the named archive lookup hooks");
        return;
    }
    g_lookupReady = true;
    ModsLogLine(L"Additions: joaat and Murmur lookup preserve stock and addon names");
}

const std::vector<uint8_t>* RowOf(const Addition& addition, uint64_t id)
{
    for (const auto& [column, row] : addition.rows)
        if (column == id)
            return &row;
    return nullptr;
}

uint32_t AddedFiles(uint32_t kind)
{
    uint32_t files = 0;
    if (g_archives)
        for (const auto& archive : *g_archives)
            for (const auto& addition : archive.entries)
                if (const auto* record = RowOf(addition, kResourceColumn); record && record->size() == 20)
                    files += ReadU32(record->data() + 16) == kind;
    return files;
}

bool StartArchiveAdditions(const std::vector<std::wstring>& manifests)
{
    std::vector<ArchiveAdditions> list;
    for (const auto& manifest : manifests)
        for (auto& group : Load(manifest))
        {
            ArchiveAdditions* into = nullptr;
            for (auto& g : list)
                if (g.archive == group.archive)
                    into = &g;
            if (!into)
            {
                list.push_back(std::move(group));
                continue;
            }
            into->namedLookup |= group.namedLookup;
            for (auto& addition : group.entries)
            {
                // Two additions of the same name in an archive are the same entry.
                const auto* name = RowOf(addition, kNameColumn);
                for (size_t i = 0; name && i < into->entries.size(); i++)
                    if (const auto* other = RowOf(into->entries[i], kNameColumn); other && *other == *name)
                    {
                        into->entries.erase(into->entries.begin() + i);
                        break;
                    }
                into->entries.push_back(std::move(addition));
            }
        }
    if (list.empty())
        return false;
    size_t entries = 0;
    for (auto& g : list)
        entries += g.entries.size();
    g_archives = new std::vector<ArchiveAdditions>(std::move(list));
    ModsLogLine(L"Additions: %zu new entries in %zu archive(s), added once the game registers them", entries, g_archives->size());
    if (HANDLE thread = CreateThread(nullptr, 0, Worker, nullptr, 0, nullptr))
        CloseHandle(thread);
    return true;
}
