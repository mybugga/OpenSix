// New archive entries at run time: addon models own their kit and parts instead of taking over another ped's. GTA VI
// keeps each mounted archive's decrypted table in memory and reaches it through the archive's packfile object
// (+0x30 the archive's 64-byte header, which holds the entry count; +0x48 column descriptors; +0x50 the index list, each
// entry's row in each column; +0x58 the column data), so an entry is added by giving the packfile a copy of those with
// one more entry at the end (no existing entry moves, so no handle the game holds changes). The game then registers the
// entry as it registers every entry of an archive it mounts (RVA 0x258E220: picks the store of the entry's kind, adds a
// slot under the entry's name, sets its handle and streaming info), after it has registered the archive's own.
//
// Manifest lines (mods\opensix-redirects.txt, written by OpenSix's Rpf9Addition):
//   add <archive id> <chunk row kind> <chunk items> <column id>=<row> ...
// A column not listed has no row for the entry. Verified on 930.048.020 (2026-12-10: a kit entry added this way loaded
// and the ped built from it).
#include <windows.h>

#include "../opensix_asi/mods_redirect.h"
#include "larp_addons.h"

#include <psapi.h>

#include <cstdint>
#include <cstring>
#include <string>
#include <vector>

namespace
{
constexpr uint64_t kChunkColumn = 0xE0C12D7A5D4884C5;   // per entry: u32 offset to its chunk items from the row, u16 count, u8 8, u8 kind
constexpr uint64_t kTrailerFlag = 1;                     // descriptor flag: the column is kept in the trailer

// 930.048.020: the entry registration, the archive collections and the streaming engine.
constexpr size_t kRegisterRva = 0x0258E220;
constexpr uint8_t kRegisterSig[] = { 0x41, 0x57, 0x41, 0x56, 0x41, 0x55, 0x41, 0x54, 0x56, 0x57, 0x55, 0x53, 0x48, 0x83, 0xEC, 0x48,
    0x49, 0x89, 0xCE };
constexpr size_t kCollectionsRva = 0x098D4B30;   // pointer: +0x08 u32 count and +0x10 array (indexes < 1000), +0x18/+0x20 the rest
constexpr size_t kEngineRva = 0x0ABCC598;        // +0x00 handle per streaming index (archive << 16 | entry), +0x28 u32 indexes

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
};

std::vector<ArchiveAdditions>* g_archives;
uint8_t* g_image;

// Tables extended at setup (ExtendAtSetup): their new header, so the worker leaves them be, and the first new entry.
struct SetupExtension
{
    uint8_t* header;
    uint32_t first;
};
std::vector<SetupExtension>* g_setupExtensions;
volatile bool g_atMount;
SRWLOCK g_setupLock = SRWLOCK_INIT;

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
    HANDLE file = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, 0, nullptr);
    if (file == INVALID_HANDLE_VALUE)
        return list;
    LARGE_INTEGER size{};
    GetFileSizeEx(file, &size);
    std::string text(static_cast<size_t>(size.QuadPart), '\0');
    DWORD read = 0;
    ReadFile(file, text.data(), static_cast<DWORD>(text.size()), &read, nullptr);
    CloseHandle(file);
    text.resize(read);
    for (size_t at = 0; at < text.size();)
    {
        size_t end = text.find('\n', at);
        std::string line = text.substr(at, end == std::string::npos ? std::string::npos : end - at);
        at = end == std::string::npos ? text.size() : end + 1;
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
        bool ok = fields.size() >= 5 && Hex(fields[2], kind) && kind.size() == 1 && Hex(fields[3], a.items) && !a.items.empty()
            && a.items.size() % 8 == 0;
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
            ModsLogLine(L"Additions: skipped a malformed line");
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

// The packfile of one of the game's archive objects when it is the archive <archive> (a guarded read: not every
// collection object is a packfile).
uint8_t* PackfileOf(uint8_t* object, uint64_t archive)
{
    __try
    {
        uint8_t* packfile = *reinterpret_cast<uint8_t**>(object + 0x58);
        if (!packfile)
            return nullptr;
        uint8_t* header = *reinterpret_cast<uint8_t**>(packfile + 0x30);
        if (!header || *reinterpret_cast<uint32_t*>(header) != 0x52504639 || *reinterpret_cast<uint64_t*>(header + 0x10) != archive)
            return nullptr;
        return packfile;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return nullptr;
    }
}

// The packfile object of a mounted archive, from the game's list of archives (null until it is mounted).
uint8_t* FindPackfile(uint64_t archive, uint16_t& index)
{
    __try
    {
        auto* collections = *reinterpret_cast<uint8_t**>(g_image + kCollectionsRva);
        if (!collections)
            return nullptr;
        for (int part = 0; part < 2; part++)
        {
            uint32_t count = *reinterpret_cast<uint32_t*>(collections + 0x08 + part * 0x10);
            auto** array = *reinterpret_cast<uint8_t***>(collections + 0x10 + part * 0x10);
            if (!array || count > 0x10000)
                continue;
            for (uint32_t i = 0; i < count; i++)
                if (uint8_t* object = array[i])
                    if (uint8_t* packfile = PackfileOf(object, archive))
                    {
                        index = static_cast<uint16_t>(part ? i + 1000 : i);
                        return packfile;
                    }
        }
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
    }
    return nullptr;
}

// Whether the game has registered entries of archive <index> (any streaming index holds a handle into it).
bool Registered(uint16_t index)
{
    __try
    {
        auto* engine = g_image + kEngineRva;
        auto* handles = *reinterpret_cast<uint32_t**>(engine);
        uint32_t count = *reinterpret_cast<uint32_t*>(engine + 0x28);
        if (!handles || count == 0 || count > 0x4000000)
            return false;
        for (uint32_t i = 0; i < count; i++)
            if (handles[i] >> 16 == index)
                return true;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
    }
    return false;
}

// Whether the game has registered the entry <handle> (archive << 16 | entry).
bool HandleRegistered(uint32_t handle)
{
    __try
    {
        auto* engine = g_image + kEngineRva;
        auto* handles = *reinterpret_cast<uint32_t**>(engine);
        uint32_t count = *reinterpret_cast<uint32_t*>(engine + 0x28);
        if (!handles || count == 0 || count > 0x4000000)
            return false;
        for (uint32_t i = 0; i < count; i++)
            if (handles[i] == handle)
                return true;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
    }
    return false;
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
                if (x.header == header)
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

// Gives the packfile a copy of its table with the entries added at the end; returns the first new entry's number.
const wchar_t* g_extendWhy = L"";

bool Extend(uint8_t* packfile, const std::vector<Addition>& added, uint32_t& first)
{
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
    if (columns == 0 || columns > 16 || inTable == 0 || (width != 1 && width != 2 && width != 4)
        || (width == 1 && total >= 0xFF) || (width == 2 && total >= 0xFFFF))
        return false;
    g_extendWhy = L"descriptors";

    struct Column { uint64_t id; uint32_t count, offset; uint16_t rowSize, flags; uint32_t newOffset, newCount; };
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
        if (col.id == kChunkColumn)
            chunkColumn = static_cast<int>(k);
        for (size_t e = 0; e < added.size(); e++)
        {
            bool has = col.id == kChunkColumn;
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
    if (chunkColumn < 0)
        return false;
    g_extendWhy = L"copy";

    // The chunk items the existing rows point at (each row holds their offset from itself), copied after the columns.
    Column& chunks = cols[tableColumns[chunkColumn]];
    uintptr_t lo = UINTPTR_MAX, hi = 0;
    for (uint32_t r = 0; r < chunks.count; r++)
    {
        uint8_t* row = data + chunks.offset + r * 8;
        uint32_t offset;
        uint16_t count;
        memcpy(&offset, row, 4);
        memcpy(&count, row + 4, 2);
        uintptr_t start = reinterpret_cast<uintptr_t>(row) + offset;
        if (start < lo)
            lo = start;
        if (start + count * size_t(row[6]) > hi)
            hi = start + count * size_t(row[6]);
    }
    if (lo == UINTPTR_MAX)
        lo = hi = 0;
    size_t itemsLength = hi - lo, addedItems = 0;
    for (auto& a : added)
        addedItems += a.items.size();

    size_t at = 0;
    for (uint32_t k = 0; k < inTable; k++)
    {
        Column& col = cols[tableColumns[k]];
        col.newOffset = static_cast<uint32_t>(at);
        at = (at + size_t(col.newCount) * col.rowSize + 7) & ~size_t(7);
    }
    size_t dataLength = at;
    size_t listLength = (size_t(total) * inTable * width + 15) & ~size_t(15);
    size_t size = 0x40 + ((columns * 24 + 15) & ~size_t(15)) + listLength + dataLength + 16 + itemsLength + addedItems + 16;
    auto* block = static_cast<uint8_t*>(VirtualAlloc(nullptr, size, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE));
    if (!block)
        return false;
    uint8_t* newHeader = block;
    uint8_t* newDescriptors = block + 0x40;
    uint8_t* newList = newDescriptors + ((columns * 24 + 15) & ~size_t(15));
    uint8_t* newData = newList + listLength;
    uint8_t* newItems = reinterpret_cast<uint8_t*>((reinterpret_cast<uintptr_t>(newData + dataLength) + 15) & ~uintptr_t(15));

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
    }
    for (uint32_t e = 0; e < entries; e++)
        for (uint32_t k = 0; k < inTable; k++)
            WriteIndex(newList, e * inTable + k, width, ReadIndex(list, e * inTable + k, width));
    memcpy(newItems, reinterpret_cast<void*>(lo), itemsLength);
    for (uint32_t r = 0; r < chunks.count; r++)
    {
        uint8_t* oldRow = data + chunks.offset + r * 8;
        uint8_t* row = newData + chunks.newOffset + r * 8;
        uint32_t offset;
        memcpy(&offset, oldRow, 4);
        uint32_t moved = static_cast<uint32_t>(newItems + (reinterpret_cast<uintptr_t>(oldRow) + offset - lo) - row);
        memcpy(row, &moved, 4);
        memcpy(row + 4, oldRow + 4, 4);
    }
    uint8_t* nextItems = newItems + itemsLength;
    for (size_t e = 0; e < added.size(); e++)
    {
        const Addition& a = added[e];
        for (uint32_t k = 0; k < inTable; k++)
        {
            uint32_t r = newRows[e][k];
            WriteIndex(newList, (entries + static_cast<uint32_t>(e)) * inTable + k, width, width == 4 ? r : r == 0xFFFFFFFF ? 0xFFFFFFFF : r);
            if (r == 0xFFFFFFFF)
                continue;
            Column& col = cols[tableColumns[k]];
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
    // Every existing entry keeps its rows, so a reader that sees the old count with the new arrays reads what it read
    // before; the header (the count) goes last.
    *reinterpret_cast<uint8_t**>(packfile + 0x58) = newData;
    *reinterpret_cast<uint8_t**>(packfile + 0x50) = newList;
    *reinterpret_cast<uint8_t**>(packfile + 0x48) = newDescriptors;
    MemoryBarrier();
    *reinterpret_cast<uint8_t**>(packfile + 0x30) = newHeader;
    first = entries;
    return true;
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
    using Register = void(__fastcall*)(uint32_t* index, uint32_t handle);
    auto registerEntry = reinterpret_cast<Register>(g_image + kRegisterRva);
    // Archives mount and their entries are registered during the game's start-up (after the title screen); wait up to
    // 10 minutes for each.
    size_t left = g_archives->size();
    for (int tick = 0; tick < 1200 && left > 0; tick++)
    {
        for (auto& group : *g_archives)
        {
            if (group.done)
                continue;
            uint16_t index = 0;
            uint8_t* packfile = FindPackfile(group.archive, index);
            if (!packfile)
                continue;
            if (!Registered(index))
            {
                if (tick % 20 == 0)
                    ModsLogLine(L"Additions: archive %016llX mounted (index %u), its entries not registered yet", group.archive, index);
                continue;
            }
            Sleep(2000);   // let the game finish registering the archive's own entries
            uint32_t first = 0;
            bool extended = false, atSetup = ExtendedAtSetup(packfile, first);
            if (atSetup)
                extended = true;
            else if (g_atMount)
                continue;   // a copy the mount hook hasn't extended (a temporary one): wait for the one it has
            else
                __try
                {
                    extended = Extend(packfile, group.entries, first);
                }
                __except (EXCEPTION_EXECUTE_HANDLER)
                {
                }
            group.done = true;
            left--;
            if (!extended)
            {
                ModsLogLine(L"Additions: archive %016llX: its table could not be extended (%s)", group.archive, g_extendWhy);
                continue;
            }
            for (size_t e = 0; e < group.entries.size(); e++)
            {
                uint32_t streaming = 0xFFFFFFFF;
                uint32_t handle = (uint32_t(index) << 16) | (first + static_cast<uint32_t>(e));
                if (atSetup && HandleRegistered(handle))
                {
                    ModsLogLine(L"Additions: archive %016llX entry %u (handle %08X) registered by the game with the archive", group.archive,
                        first + static_cast<uint32_t>(e), handle);
                    continue;
                }
                __try
                {
                    registerEntry(&streaming, handle);
                }
                __except (EXCEPTION_EXECUTE_HANDLER)
                {
                    streaming = 0xFFFFFFFE;
                }
                ModsLogLine(L"Additions: archive %016llX entry %u (handle %08X) -> streaming index %X", group.archive,
                    first + static_cast<uint32_t>(e), handle, streaming);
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
    if (!g_archives)
        return;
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
            for (auto& group : *g_archives)
                if (group.archive == archive)
                    ModsLogLine(L"Additions: archive %016llX mounted, its columns not complete yet (+48 = header %p)", archive, header);
            return;
        }
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return;
    }
    for (auto& group : *g_archives)
    {
        if (group.archive != archive)
            continue;
        uint32_t first = 0;
        bool extended = false;
        __try
        {
            extended = Extend(packfile, group.entries, first);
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
        AcquireSRWLockExclusive(&g_setupLock);
        if (!g_setupExtensions)
            g_setupExtensions = new std::vector<SetupExtension>();
        g_setupExtensions->push_back({ *reinterpret_cast<uint8_t**>(packfile + 0x30), first });
        ReleaseSRWLockExclusive(&g_setupLock);
        ModsLogLine(L"Additions: archive %016llX: %zu entries added at setup (from entry %u)", archive, group.entries.size(), first);
        return;
    }
}

void SetAdditionsAtMount()
{
    g_atMount = true;
}

void StartArchiveAdditions(const std::wstring& manifest)
{
    auto list = Load(manifest);
    if (list.empty())
        return;
    size_t entries = 0;
    for (auto& g : list)
        entries += g.entries.size();
    g_archives = new std::vector<ArchiveAdditions>(std::move(list));
    ModsLogLine(L"Additions: %zu new entries in %zu archive(s), added once the game registers them", entries, g_archives->size());
    if (HANDLE thread = CreateThread(nullptr, 0, Worker, nullptr, 0, nullptr))
        CloseHandle(thread);
}
