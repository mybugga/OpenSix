// Names the entity behind two known crashes in the game's log (see larp_crash.h). A vectored handler looks at read
// faults only, and only at those of the two places; it takes the entity from the registers the setup function had, by
// unwinding to it, and copies what it needs with every read guarded. The line is written by a thread of our own: the
// faulting thread may hold anything, so it only waits a moment for it.
#include "larp_crash.h"

#include <windows.h>

#include <cstring>

#include "../opensix_asi/mods_redirect.h"
#include "larp_names.h"

namespace
{
// 930.048.020: the function that sets an entity up from its model keeps the entity in rdi. Inside it, one crash reads a
// component of a vehicle's model, the other an object's material tables (itself, or the memcpy it returns to).
constexpr size_t kSetup = 0x0082C970, kSetupEnd = 0x0082D15D;
constexpr size_t kComponentRead = 0x0090079C, kTableRead = 0x013F512F, kTableCopied = 0x013F518C;
constexpr uint8_t kSetupCode[] = { 0x55, 0x41, 0x57, 0x41, 0x56, 0x41, 0x55, 0x41, 0x54, 0x56, 0x57, 0x53, 0xB8, 0x38, 0x10, 0x00 };
constexpr uint8_t kComponentCode[] = { 0x8B, 0x48, 0x4C };
constexpr uint8_t kTableCode[] = { 0x41, 0x8B, 0x54, 0x04, 0x34 };
// As GET_ENTITY_MODEL goes: entity +20 -> +5C the model's index -> its record in the model table -> +60 the name's hash.
constexpr size_t kModelTable = 0x076D5C98, kModelStride = 0x076D5CA0;
constexpr size_t kEntityKind = 0x30, kEntityPlace = 0x20, kPlaceModel = 0x5C, kModelHash = 0x60;
constexpr uint32_t kModelIndexMask = 0x3FFFFF;
constexpr int kFrames = 12;
constexpr DWORD kWaitForNote = 2000;

struct Note
{
    size_t place;
    uint64_t address, entity, model;
    uint8_t kind;
};

uint8_t* g_image;
size_t g_size;
Note g_note;
volatile LONG g_noted;
HANDLE g_ready, g_written;

template<typename T>
bool Read(uint64_t address, T& value)
{
    __try
    {
        std::memcpy(&value, reinterpret_cast<const void*>(address), sizeof(value));
        return true;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return false;
    }
}

size_t Rva(uint64_t address)
{
    uint64_t image = reinterpret_cast<uint64_t>(g_image);
    return address >= image && address < image + g_size ? static_cast<size_t>(address - image) : 0;
}

// The crash's place in the image, or 0 when it is another fault.
size_t KnownPlace(const CONTEXT& context)
{
    size_t at = Rva(context.Rip);
    if (at == kComponentRead || at == kTableRead)
        return at;
    uint64_t caller = 0;
    return !at && Read(context.Rsp, caller) && Rva(caller) == kTableCopied ? kTableCopied : 0;
}

// Unwinds a copy of the context to the setup function and gives the entity it works on, or 0.
uint64_t SetupEntity(CONTEXT walk)
{
    __try
    {
        for (int i = 0; i < kFrames && walk.Rip; i++)
        {
            size_t at = Rva(walk.Rip);
            if (at >= kSetup && at < kSetupEnd)
                return walk.Rdi;
            DWORD64 base = 0, frame = 0;
            void* handlerData = nullptr;
            if (PRUNTIME_FUNCTION function = RtlLookupFunctionEntry(walk.Rip, &base, nullptr))
                RtlVirtualUnwind(UNW_FLAG_NHANDLER, base, walk.Rip, function, &walk, &handlerData, &frame, nullptr);
            else
            {
                walk.Rip = *reinterpret_cast<DWORD64*>(walk.Rsp);   // a leaf: the return address is at rsp
                walk.Rsp += 8;
            }
        }
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
    }
    return 0;
}

uint64_t ModelOf(uint64_t entity)
{
    uint64_t place = 0, table = 0, record = 0, hash = 0;
    uint32_t index = 0, stride = 0;
    uint64_t image = reinterpret_cast<uint64_t>(g_image);
    if (!Read(entity + kEntityPlace, place) || !Read(place + kPlaceModel, index) || !Read(image + kModelTable, table) ||
        !Read(image + kModelStride, stride) || !Read(table + static_cast<uint64_t>(index & kModelIndexMask) * stride, record) ||
        !Read(record + kModelHash, hash))
        return 0;
    return hash;
}

LONG CALLBACK Handler(EXCEPTION_POINTERS* info)
{
    const EXCEPTION_RECORD& fault = *info->ExceptionRecord;
    if (fault.ExceptionCode != EXCEPTION_ACCESS_VIOLATION || fault.NumberParameters < 2 || fault.ExceptionInformation[0] != 0 || g_noted)
        return EXCEPTION_CONTINUE_SEARCH;
    size_t place = KnownPlace(*info->ContextRecord);
    if (!place || InterlockedExchange(&g_noted, 1) != 0)
        return EXCEPTION_CONTINUE_SEARCH;
    g_note.place = place;
    g_note.address = fault.ExceptionInformation[1];
    g_note.entity = SetupEntity(*info->ContextRecord);
    if (g_note.entity)
    {
        Read(g_note.entity + kEntityKind, g_note.kind);
        g_note.model = ModelOf(g_note.entity);
    }
    SetEvent(g_ready);
    WaitForSingleObject(g_written, kWaitForNote);
    return EXCEPTION_CONTINUE_SEARCH;
}

DWORD WINAPI Writer(LPVOID)
{
    WaitForSingleObject(g_ready, INFINITE);
    const wchar_t* kind = g_note.kind == 2 ? L"vehicle" : g_note.kind == 3 ? L"ped" : g_note.kind == 4 ? L"object" : L"entity of unknown kind";
    ModsLogLine(L"Crash: image+0x%zX read 0x%llX while setting up %s %llX, model %016llX", g_note.place, g_note.address, kind, g_note.entity, g_note.model);
    // The hash is in the log by now, should the name lists be what fails.
    if (const Name* name = g_note.model ? FindModel(g_note.model) : nullptr)
        ModsLogLine(L"Crash: that model is %s, %s", name->name.c_str(), name->source.empty() ? L"the game's own" : name->source.c_str());
    else
        ModsLogLine(L"Crash: that model's name isn't known");
    SetEvent(g_written);
    return 0;
}

bool HasCode(size_t rva, const uint8_t* code, size_t length)
{
    return rva + length <= g_size && std::memcmp(g_image + rva, code, length) == 0;
}
} // namespace

bool StartCrashNotes(uint8_t* image, size_t size)
{
    g_image = image;
    g_size = size;
    if (size < kModelStride + sizeof(uint32_t) || !HasCode(kSetup, kSetupCode, sizeof(kSetupCode)) ||
        !HasCode(kComponentRead, kComponentCode, sizeof(kComponentCode)) || !HasCode(kTableRead, kTableCode, sizeof(kTableCode)))
        return false;
    g_ready = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    g_written = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    HANDLE thread = g_ready && g_written ? CreateThread(nullptr, 0, Writer, nullptr, 0, nullptr) : nullptr;
    if (!thread)
        return false;
    CloseHandle(thread);
    return AddVectoredExceptionHandler(1, Handler) != nullptr;
}
