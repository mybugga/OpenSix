// Tests the holder of script objects (larp/larp_objects.cpp) on a made-up game: the two handle functions as the game has
// them (and as larp rewrites them), three handle tables, and an object that is moved while it is held.
#include "../larp/larp_objects.h"

#include <windows.h>

#include <cstdio>
#include <cstring>
#include <initializer_list>
#include <string>

#include "../larp/larp_natives.h"

namespace
{
int g_failures;

void Check(const char* name, bool condition)
{
    std::printf("%s %s\n", condition ? "ok  " : "FAIL", name);
    if (!condition)
        g_failures++;
}

constexpr size_t kTables = 0x800, kNumberAt = 0x58, kHold = 0x100, kRelease = 0x200, kThunks = 0x300;

uint8_t* g_image;
uint8_t g_thread[0x100];
uint64_t g_places[3][4];
bool g_known = true;
int g_held;
int g_released = -1;
void* g_releasedIn;

int HoldWork(void* table, uint64_t object)
{
    uint64_t* places = nullptr;
    std::memcpy(&places, static_cast<uint8_t*>(table) + 8, 8);
    places[2] = object;
    g_held++;
    return 2;
}

void ReleaseWork(void* table, int handle)
{
    g_released = handle;
    g_releasedIn = table;
}

void Operand(size_t at, size_t target)
{
    auto relative = static_cast<int32_t>(target - (at + 4));
    std::memcpy(g_image + at, &relative, 4);
}

// The shared end of both functions: the table's address from the thread's number, then on to `thunk`.
void PutEnd(size_t at, size_t thunk)
{
    constexpr uint8_t code[] = {0x48, 0x8D, 0x0D, 0, 0, 0, 0, 0x48, 0x8B, 0x00, 0x48, 0x63, 0x80, kNumberAt, 0, 0, 0,
        0x48, 0x8D, 0x04, 0x40, 0x48, 0xC1, 0xE0, 0x04, 0x48, 0x01, 0xC1, 0xE9};
    std::memcpy(g_image + at, code, sizeof(code));
    Operand(at + 3, kTables);
    Operand(at + sizeof(code), thunk);
}

void PutThunk(size_t at, void* target)
{
    constexpr uint8_t code[] = {0x48, 0xB8, 0, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0xE0};
    std::memcpy(g_image + at, code, sizeof(code));
    std::memcpy(g_image + at + 2, &target, 8);
}

void MakeImage()
{
    g_image = static_cast<uint8_t*>(VirtualAlloc(nullptr, 0x1000, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE));
    constexpr uint8_t hold[] = {0x48, 0x89, 0xCA}, release[] = {0x00, 0x89, 0xCA};
    std::memcpy(g_image + kHold, hold, sizeof(hold));
    PutEnd(kHold + sizeof(hold), kThunks);
    std::memcpy(g_image + kRelease, release, sizeof(release));
    PutEnd(kRelease + sizeof(release), kThunks + 0x20);
    PutThunk(kThunks, reinterpret_cast<void*>(&HoldWork));
    PutThunk(kThunks + 0x20, reinterpret_cast<void*>(&ReleaseWork));
    for (int i = 0; i < 3; i++)
    {
        uint64_t* places = g_places[i];
        std::memcpy(g_image + kTables + i * 0x30 + 8, &places, 8);
    }
}

void SetNumber(int32_t number) { std::memcpy(g_thread + kNumberAt, &number, 4); }
}

uint8_t* GameThreadData() { return g_thread; }

uint8_t* RipTarget(const uint8_t* at, int instructionEnd)
{
    int32_t relative = 0;
    std::memcpy(&relative, at, 4);
    return const_cast<uint8_t*>(at + instructionEnd + relative);
}

uint8_t* ScanImage(const char* pattern)
{
    std::string text = pattern;
    for (size_t at = 0; g_known && at + 0x40 < 0x1000; at++)
    {
        size_t byte = 0, i = 0;
        for (; i < text.size(); i += text[i] == '?' ? 2 : 3, byte++)
            if (text[i] != '?' && g_image[at + byte] != std::stoi(text.substr(i, 2), nullptr, 16))
                break;
        if (i >= text.size())
            return g_image + at;
    }
    return nullptr;
}

int main()
{
    MakeImage();
    std::wstring problem;
    g_known = false;
    Check("another build is told", !ObjectsInit(problem) && !problem.empty());
    {
        HeldObject object;
        object.Hold(0x1111);
        Check("without the handles the place is kept as it was", object.Place() == 0x1111 && g_held == 0 && object.State() == L"not held by a handle");
    }
    g_known = true;
    problem.clear();
    Check("the handle functions are found", ObjectsInit(problem) && problem.empty());

    SetNumber(1);
    {
        HeldObject nothing;
        nothing.Hold(0);
        Check("nothing is held for a refused order", nothing.Place() == 0 && g_held == 0);
        HeldObject object;
        object.Hold(0x2222);
        Check("the object is held in the thread's own table", object.Place() == 0x2222 && g_held == 1 && g_places[1][2] == 0x2222 && object.State() == L"held by handle 2, still at 2222");
        g_places[1][2] = 0x3333;
        Check("an object that was moved is found again", object.Place() == 0x3333 && object.State() == L"held by handle 2, moved from 2222 to 3333");
        SetNumber(2);
    }
    Check("it is given back once, to the table it came from", g_released == 2 && g_releasedIn == g_image + kTables + 0x30);
    SetNumber(7);
    HeldObject odd;
    odd.Hold(0x4444);
    Check("a table that doesn't exist isn't used", odd.Place() == 0x4444 && g_held == 1);
    return g_failures ? 1 : 0;
}
