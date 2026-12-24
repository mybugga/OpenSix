// Tests the note the larp plugin writes for two known crashes (larp/larp_crash.cpp) on a made-up image that has only the
// code and tables it looks at: prints "ok"/"FAIL" lines for run.ps1 and exits non-zero on a failure. "copy" as an
// argument tests the crash in memcpy instead; one process notes one crash.
#include <windows.h>

#include <cstdarg>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <string>

#include "../larp/larp_crash.h"
#include "../larp/larp_names.h"

namespace
{
constexpr size_t kImageSize = 0x07700000, kSetup = 0x0082C970, kComponentRead = 0x0090079C, kTableRead = 0x013F512F;
constexpr size_t kTableCopied = 0x013F518C, kModelTable = 0x076D5C98, kModelStride = 0x076D5CA0;
constexpr uint64_t kModel = 0x0123456789ABCDEF;
constexpr uint32_t kIndex = 5, kStride = 16;

int g_failures;
std::wstring g_log;
const Name g_name{ NameKind::Vehicle, L"testcar", L"", L"addon vehicle" };

void Check(const char* name, bool condition)
{
    std::printf("%s %s\n", condition ? "ok  " : "FAIL", name);
    if (!condition)
        g_failures++;
}

void Code(uint8_t* image, size_t rva, std::initializer_list<uint8_t> bytes)
{
    VirtualAlloc(image + rva, 0x100, MEM_COMMIT, PAGE_EXECUTE_READWRITE);
    std::memcpy(image + rva, bytes.begin(), bytes.size());
}

template<typename T>
void Put(uint8_t* at, T value)
{
    std::memcpy(at, &value, sizeof(value));
}

// Whether calling <entry> ends in the read fault it should, seen after the note is written.
bool Faults(void (*entry)(void*, void*), void* entity, void* freed)
{
    __try
    {
        entry(entity, freed);
        return false;
    }
    __except (GetExceptionCode() == EXCEPTION_ACCESS_VIOLATION ? EXCEPTION_EXECUTE_HANDLER : EXCEPTION_CONTINUE_SEARCH)
    {
        return true;
    }
}
} // namespace

void ModsLogLine(const wchar_t* format, ...)
{
    wchar_t line[512];
    va_list args;
    va_start(args, format);
    vswprintf_s(line, format, args);
    va_end(args);
    g_log += line;
    g_log += L"\n";
}

const Name* FindModel(uint64_t modelHash)
{
    return modelHash == kModel ? &g_name : nullptr;
}

int main(int argc, char** argv)
{
    bool copy = argc > 1 && std::strcmp(argv[1], "copy") == 0;
    auto* image = static_cast<uint8_t*>(VirtualAlloc(nullptr, kImageSize, MEM_RESERVE, PAGE_EXECUTE_READWRITE));
    auto* freed = static_cast<uint8_t*>(VirtualAlloc(nullptr, 0x1000, MEM_RESERVE, PAGE_READWRITE));
    Code(image, kSetup, { 0x55, 0x41, 0x57, 0x41, 0x56, 0x41, 0x55, 0x41, 0x54, 0x56, 0x57, 0x53, 0xB8, 0x38, 0x10, 0x00 });
    Code(image, kTableRead, { 0x41, 0x8B, 0x54, 0x04, 0x34 });
    VirtualAlloc(image + kModelTable, 0x10, MEM_COMMIT, PAGE_READWRITE);
    Code(image, kComponentRead, { 0xC3 });
    Check("another build is left alone", !StartCrashNotes(image, kImageSize));
    Code(image, kComponentRead, { 0x8B, 0x48, 0x4C, 0xC3 });   // mov ecx,[rax+4C]; ret

    alignas(16) uint8_t entity[0x100]{}, place[0x100]{}, record[0x100]{};
    void* records[(kIndex + 1) * 2]{};
    records[kIndex * kStride / sizeof(void*)] = record;
    entity[0x30] = copy ? 4 : 2;
    Put(entity + 0x20, static_cast<void*>(place));
    Put(place + 0x5C, 0xFFC00000 | kIndex);   // only the low 22 bits are the index
    Put(record + 0x60, kModel);
    Put(image + kModelTable, static_cast<void*>(records));
    Put(image + kModelStride, kStride);

    // As in the game: the setup function has the entity in rdi and calls what faults. Here rcx is the entity, rdx freed memory.
    // push rdi; mov rdi,rcx; mov rax,rdx; call <fault>; pop rdi; ret
    size_t entry = kSetup + 0x40, back = entry + 12, fault = copy ? kTableCopied - 6 : kComponentRead;
    Code(image, entry, { 0x57, 0x48, 0x89, 0xCF, 0x48, 0x89, 0xD0, 0xE8 });
    Put(image + back - 4, static_cast<uint32_t>(fault - back));
    Code(image, back, { 0x5F, 0xC3 });
    // The copy: a call from the table code to code outside the image that reads the freed memory.
    auto* outside = static_cast<uint8_t*>(VirtualAlloc(nullptr, 0x1000, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE));
    Put<uint32_t>(outside, 0xC3028B48);   // mov rax,[rdx]; ret
    if (copy)
    {
        // call [rip+20], which returns to kTableCopied
        Code(image, fault, { 0xFF, 0x15, 0x20, 0x00, 0x00, 0x00, 0xC3 });
        Put(image + kTableCopied + 0x20, static_cast<void*>(outside));
    }

    Check("starts on the build it knows", StartCrashNotes(image, kImageSize));
    Check("another fault is not noted", Faults(reinterpret_cast<void (*)(void*, void*)>(outside), entity, freed) && g_log.empty());
    Check("the crash still happens", Faults(reinterpret_cast<void (*)(void*, void*)>(image + entry), entity, freed));
    std::printf("%ls", g_log.c_str());
    Check("the note has the kind and the model", g_log.find(copy ? L"object" : L"vehicle") != std::wstring::npos && g_log.find(L"0123456789ABCDEF") != std::wstring::npos);
    Check("the note has the name", g_log.find(L"testcar, addon vehicle") != std::wstring::npos);
    return g_failures;
}
