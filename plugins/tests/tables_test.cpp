// Tests the archive table copies the larp plugin gives the game (larp/larp_addons.cpp, larp/larp_redirects.cpp) on a
// made-up decrypted table, and the room it makes in the game's stores (larp/larp_stores.cpp) and how it keeps its changes to
// the game's code (larp/larp_keeper.cpp) on a made-up image: prints
// "ok"/"FAIL" lines for run.ps1 and exits non-zero on a failure.
#include <windows.h>

#include <cstdarg>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <string>
#include <vector>

#include <MinHook.h>

#include "../larp/larp_addons.h"
#include "../larp/larp_keeper.h"
#include "../larp/larp_natives.h"
#include "../larp/larp_redirects.h"
#include "../larp/larp_status.h"
#include "../larp/larp_stores.h"

void ModsLogLine(const wchar_t* format, ...)
{
    va_list args;
    va_start(args, format);
    std::vwprintf(format, args);
    va_end(args);
    std::wprintf(L"\n");
}

void StatusProblem(const wchar_t*, ...) {}

namespace
{
int g_failures;

void Check(const char* name, bool condition)
{
    std::printf("%s %s\n", condition ? "ok  " : "FAIL", name);
    if (!condition)
        g_failures++;
}

constexpr uint64_t kNameColumn = 0x73BCB72DCE74F11F, kFileColumn = 0x33F70DFAF2C50989, kChunkColumn = 0xE0C12D7A5D4884C5;
constexpr uint32_t kEntries = 3, kColumns = 3;

template<typename T>
void Put(uint8_t* at, T value)
{
    memcpy(at, &value, sizeof(value));
}

template<typename T>
T Get(const uint8_t* at)
{
    T value;
    memcpy(&value, at, sizeof(value));
    return value;
}

// A table of three files with two chunks each, and the packfile object that reaches it.
struct Archive
{
    alignas(16) uint8_t memory[0x400]{};
    alignas(16) uint8_t packfile[0x80]{};
    static constexpr uint32_t list = 0x40 + kColumns * 24 + 8, data = list + 16;
    static constexpr uint32_t names = 0, files = names + kEntries * 8, chunks = files + kEntries * 24, items = chunks + kEntries * 8;

    explicit Archive(uint64_t id)
    {
        Put<uint32_t>(memory, 0x52504639);
        Put<uint32_t>(memory + 4, 0x40 + 0x300);
        Put<uint64_t>(memory + 0x10, id);
        Put<uint16_t>(memory + 0x20, kColumns);
        Put<uint32_t>(memory + 0x24, kEntries);
        memory[0x2C] = 1;
        Column(0, kNameColumn, names, 8);
        Column(1, kFileColumn, files, 24);
        Column(2, kChunkColumn, chunks, 8);
        for (uint32_t e = 0; e < kEntries; e++)
        {
            for (uint32_t c = 0; c < kColumns; c++)
                memory[list + e * kColumns + c] = static_cast<uint8_t>(e);
            Put<uint64_t>(memory + data + names + e * 8, 100 + e);
            memset(memory + data + files + e * 24, 0x10 + e, 24);
            uint8_t* row = memory + data + chunks + e * 8;
            Put<uint32_t>(row, items + e * 16 - (chunks + e * 8));
            Put<uint16_t>(row + 4, 2);
            row[6] = 8;
            row[7] = 3;
            memset(memory + data + items + e * 16, 0xA0 + e, 16);
        }
        Put<uint8_t*>(packfile + 0x30, memory);
        Put<uint8_t*>(packfile + 0x48, memory + 0x40);
        Put<uint8_t*>(packfile + 0x50, memory + list);
        Put<uint8_t*>(packfile + 0x58, memory + data);
    }

    void Column(uint32_t c, uint64_t id, uint32_t offset, uint16_t rowSize)
    {
        uint8_t* d = memory + 0x40 + c * 24;
        Put(d, id);
        Put<uint32_t>(d + 8, kEntries);
        Put(d + 12, offset);
        Put(d + 16, rowSize);
    }

    uint32_t Count() const { return Get<uint32_t>(Get<uint8_t*>(packfile + 0x30) + 0x24); }
    // Entry <e>'s row in column <c>, as the game finds it.
    const uint8_t* Row(uint32_t e, uint32_t c) const
    {
        const uint8_t* d = Get<uint8_t*>(packfile + 0x48) + c * 24;
        return Get<uint8_t*>(packfile + 0x58) + Get<uint32_t>(d + 12) + Get<uint8_t*>(packfile + 0x50)[e * kColumns + c] * Get<uint16_t>(d + 16);
    }
    bool Holds(uint32_t e, uint8_t record, uint8_t item, uint16_t count) const
    {
        const uint8_t* row = Row(e, 2);
        const uint8_t* own = row + Get<uint32_t>(row);
        bool same = Get<uint16_t>(row + 4) == count && row[6] == 8 && row[7] == 3 && Row(e, 1)[0] == record && Row(e, 1)[23] == record;
        for (uint32_t i = 0; i < count * 8u; i++)
            same &= own[i] == item;
        return same;
    }
};

std::string Repeat(const char* byte, int count)
{
    std::string text;
    while (count-- > 0)
        text += byte;
    return text;
}

// Entry 1 redirected to <chunks> chunks.
std::string Redirect(const char* archive, int chunks)
{
    char head[80];
    std::snprintf(head, sizeof(head), "redirect %s %X %X ", archive, Archive::data - 0x40 + Archive::files + 24, Archive::data - 0x40 + Archive::chunks + 8);
    return head + Repeat("77", 24) + " 03 " + Repeat("BB", chunks * 8) + "\n";
}

// A new file of a kind, named by a byte, in an archive of its own.
std::string Resource(const char* name, const char* kind)
{
    return "add 0000000000000005 02 " + Repeat("CC", 8) + " 73BCB72DCE74F11F=" + Repeat(name, 8) + " BA180AFB232D1B4B=" + Repeat("11", 16) + kind + "\n";
}

// The game's configuration keeps the pools' sizes in lists, by the joaat of their names.
struct PoolSize
{
    uint32_t name, size;
    const PoolSize* next;
};

// The game's lookup of a pool's size where it lies in its image, with nothing else of the image there.
uint8_t* MadeUpImage()
{
    auto* image = static_cast<uint8_t*>(VirtualAlloc(nullptr, larp_stores::k_size_of_rva + 0x1000, MEM_RESERVE, PAGE_NOACCESS));
    uint8_t* code = image + larp_stores::k_size_of_rva;
    VirtualAlloc(code, sizeof(larp_stores::k_size_of_code), MEM_COMMIT, PAGE_EXECUTE_READWRITE);
    memcpy(code, larp_stores::k_size_of_code, sizeof(larp_stores::k_size_of_code));
    return image;
}

void TestStores()
{
    const PoolSize clips{ Joaat("ClipStore"), 85000, nullptr }, particles{ Joaat("PtFxAssetStore"), 240, &clips };
    const PoolSize* sizes[] = { &particles };
    uint8_t* image = MadeUpImage();
    auto sizeOf = reinterpret_cast<decltype(&larp_stores::size_of)>(image + larp_stores::k_size_of_rva);
    auto size = [&](const char* name) { return sizeOf(sizes, 1, Joaat(name), 7); };
    MH_Initialize();

    image[larp_stores::k_size_of_rva + 49] = 0xCC;
    larp_stores::make_room(image);
    image[larp_stores::k_size_of_rva + 49] = 0xC3;
    Check("stores: another build keeps the game's own sizes", size("PtFxAssetStore") == 240 && size("ClipStore") == 85000);
    larp_stores::make_room(image);
    Check("stores: a place more for each added file", size("PtFxAssetStore") == 242 && size("PtFxAssetStore") == 242);
    Check("stores: also where the configuration has no size", size("DwdStore") == 8);
    Check("stores: the others keep theirs", size("ClipStore") == 85000 && size("CPedPool") == 7);
}

int Hooked() { return 2; }

// Writes old bytes back over a page of code the way Tequila does, its protection included.
void WriteBack(uint8_t* page, const std::vector<uint8_t>& old)
{
    DWORD protection = 0;
    VirtualProtect(page, old.size(), PAGE_EXECUTE_READWRITE, &protection);
    memcpy(page, old.data(), old.size());
    VirtualProtect(page, old.size(), PAGE_EXECUTE_READ, &protection);
}

template<typename Condition>
bool Within(DWORD ms, Condition condition)
{
    for (ULONGLONG end = GetTickCount64() + ms; GetTickCount64() < end; Sleep(1))
        if (condition())
            return true;
    return condition();
}

void TestKeeper()
{
    // Three functions that return 1, and a breakpoint.
    auto* page = static_cast<uint8_t*>(VirtualAlloc(nullptr, 0x1000, MEM_RESERVE | MEM_COMMIT, PAGE_EXECUTE_READWRITE));
    memset(page, 0xCC, 0x1000);
    const uint8_t one[] = { 0xB8, 1, 0, 0, 0, 0xC3 };
    uint8_t *kept = page, *others = page + 0x40, *removed = page + 0x80, *trap = page + 0xC3;
    for (uint8_t* at : { kept, others, removed })
        memcpy(at, one, sizeof(one));
    const std::vector<uint8_t> old(page, page + 0x1000);
    auto call = [](uint8_t* at) { return reinterpret_cast<int (*)()>(at)(); };

    void* original = nullptr;
    for (uint8_t* at : { kept, others, removed })
    {
        MH_CreateHook(at, reinterpret_cast<LPVOID>(&Hooked), &original);
        larp_keeper::enable(at);
    }
    *trap = 0x90;
    const uint8_t breakpoint = 0xCC;
    larp_keeper::keep(trap, &breakpoint, 1);
    Check("keeper: the hooks are on", call(kept) == 2 && call(others) == 2 && call(removed) == 2);

    bool again = true;
    for (int round = 0; round < 3; round++)
    {
        WriteBack(page, old);
        again &= Within(2000, [&] { return *kept == 0xE9 && *trap == 0x90; }) && call(kept) == 2;
    }
    Check("keeper: what was written over is made again, each time", again);
    Check("keeper: nothing beside it changes", page[0xC2] == 0xCC && page[0xC4] == 0xCC && memcmp(page + 0x100, old.data() + 0x100, 0xF00) == 0);

    larp_keeper::forget(removed);
    MH_RemoveHook(removed);
    others[1] = 3;   // somebody else's bytes, neither ours nor the old ones
    others[0] = 0xB8;
    memcpy(others + 2, one + 2, 4);
    Sleep(100);
    Check("keeper: a removed hook stays removed", call(removed) == 1);
    Check("keeper: somebody else's change stays", call(others) == 3);
}
} // namespace

int main()
{
    wchar_t folder[MAX_PATH], path[MAX_PATH];
    GetTempPathW(MAX_PATH, folder);
    GetTempFileNameW(folder, L"o6t", 0, path);
    FILE* file = _wfopen(path, L"wb");
    std::string text = Redirect("0000000000000001", 5) + Redirect("0000000000000002", 5) + Redirect("0000000000000003", 2)
        + "add 0000000000000001 03 " + Repeat("CC", 24) + " 73BCB72DCE74F11F=" + Repeat("01", 8) + " 33F70DFAF2C50989=" + Repeat("55", 24) + "\n"
        + Resource("02", "48000000") + Resource("03", "48000000") + Resource("04", "04000000");
    fwrite(text.data(), 1, text.size(), file);
    fclose(file);
    // Read twice: what the second file adds takes the place of the first's.
    StartArchiveAdditions({ path, path });
    StartArchiveRedirects({ path }, true);
    SetAdditionsAtMount();

    Archive both(1);
    ExtendAtSetup(both.packfile);
    Check("tables: a longer chunk list goes in the copy with the new entries", both.Count() == 4 && both.Holds(1, 0x77, 0xBB, 5));
    Check("tables: the other entries keep their rows", both.Holds(0, 0x10, 0xA0, 2) && both.Holds(2, 0x12, 0xA2, 2) && Get<uint64_t>(both.Row(2, 0)) == 102);
    Check("tables: the new entry has its own", both.Holds(3, 0x55, 0xCC, 3));
    const uint8_t* header = Get<uint8_t*>(both.packfile + 0x30);
    ExtendAtSetup(both.packfile);
    Check("tables: a copy is made once", Get<uint8_t*>(both.packfile + 0x30) == header);

    Archive alone(2);
    ExtendAtSetup(alone.packfile);
    Check("tables: a longer chunk list without new entries", alone.Count() == 3 && alone.Holds(1, 0x77, 0xBB, 5) && alone.Holds(0, 0x10, 0xA0, 2) && alone.Holds(2, 0x12, 0xA2, 2));

    Archive fits(3), other(4);
    ExtendAtSetup(fits.packfile);
    ExtendAtSetup(other.packfile);
    Check("tables: no copy when the chunks fit or nothing is redirected",
        Get<uint8_t*>(fits.packfile + 0x30) == fits.memory && Get<uint8_t*>(other.packfile + 0x30) == other.memory);
    TestStores();
    TestKeeper();
    DeleteFileW(path);
    std::fflush(stdout);
    // The plugin's workers are still waiting for a game.
    TerminateProcess(GetCurrentProcess(), g_failures ? 1 : 0);
}
