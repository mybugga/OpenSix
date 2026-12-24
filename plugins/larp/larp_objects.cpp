// See larp_objects.h. Read in game_scarlett_master 930.048.020: +0x5171EC0 gives a handle for an object, +0x5171EF0 gives
// one back. Both take the table of the thread's script memory ([its number in the thread's data] * 0x30 from the first)
// and go on to the function that does the work. A table keeps its objects' places at [+8]; +0x40468C0 tells the tidying
// up about each table when it is made.
#include "larp_objects.h"

#include <cstring>
#include <cwchar>

#include "larp_natives.h"

namespace
{
constexpr const char* kHoldCode = "48 89 CA 48 8D 0D ? ? ? ? 48 8B 00 48 63 80 ? ? ? ? 48 8D 04 40 48 C1 E0 04 48 01 C1 E9";
constexpr const char* kReleaseCode = "00 89 CA 48 8D 0D ? ? ? ? 48 8B 00 48 63 80 ? ? ? ? 48 8D 04 40 48 C1 E0 04 48 01 C1 E9";
constexpr size_t kTableOperand = 6, kNumberOperand = 16, kWorkOperand = 32;
constexpr size_t kTableSize = 0x30, kPlaces = 0x08;
constexpr int kTables = 3;

using HoldWork = int (*)(void* table, uint64_t object);
using ReleaseWork = void (*)(void* table, int handle);

uint8_t* g_tables;
uint32_t g_numberAt;
HoldWork g_hold;
ReleaseWork g_release;
}

bool ObjectsInit(std::wstring& problem)
{
    const uint8_t* hold = ScanImage(kHoldCode);
    const uint8_t* release = ScanImage(kReleaseCode);
    if (!hold || !release || RipTarget(hold + kTableOperand, 4) != RipTarget(release + kTableOperand, 4))
    {
        problem = L"the game's script object handles were not found";
        return false;
    }
    std::memcpy(&g_numberAt, hold + kNumberOperand, sizeof(g_numberAt));
    g_tables = RipTarget(hold + kTableOperand, 4);
    g_release = reinterpret_cast<ReleaseWork>(RipTarget(release + kWorkOperand, 4));
    g_hold = reinterpret_cast<HoldWork>(RipTarget(hold + kWorkOperand, 4));
    return true;
}

HeldObject::~HeldObject()
{
    if (m_handle >= 0)
        g_release(m_table, m_handle);
}

void HeldObject::Hold(uint64_t object)
{
    m_object = object;
    const uint8_t* thread = GameThreadData();
    if (!g_hold || !object || !thread)
        return;
    int32_t number = 0;
    std::memcpy(&number, thread + g_numberAt, sizeof(number));
    if (number < 0 || number >= kTables)
        return;
    m_table = g_tables + number * kTableSize;
    m_handle = g_hold(m_table, object);
}

uint64_t HeldObject::Place() const
{
    if (m_handle < 0)
        return m_object;
    const uint64_t* places = nullptr;
    std::memcpy(&places, static_cast<const uint8_t*>(m_table) + kPlaces, sizeof(places));
    return places[m_handle];
}

std::wstring HeldObject::State() const
{
    if (m_handle < 0)
        return L"not held by a handle";
    wchar_t text[96];
    uint64_t place = Place();
    if (place == m_object)
        swprintf_s(text, L"held by handle %d, still at %llX", m_handle, place);
    else
        swprintf_s(text, L"held by handle %d, moved from %llX to %llX", m_handle, m_object, place);
    return text;
}
