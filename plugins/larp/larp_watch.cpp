// Watches one model's shard of the game's model directory for writes (see larp_watch.h). A hardware breakpoint (DR0,
// write, 4 bytes) on the shard's count is set on every thread of the process and re-set on new threads; a vectored
// handler records each hit (registers and the call stack unwound with the image's unwind data) into a fixed table, and
// the worker writes them to the mods log, so nothing heavy runs on the game's threads. After kMaxHits the breakpoint
// is cleared everywhere.
#include <windows.h>
#include <psapi.h>
#include <tlhelp32.h>

#include "../opensix_asi/mods_redirect.h"
#include "larp_watch.h"

#include <MinHook.h>


#include <cstdint>
#include <cstring>
#include <string>
#include <vector>

namespace
{
// 930.048.020: the table setup (as larp_redirects finds the image) and the model directory.
constexpr size_t kSetupRva = 0x0087AEC0;
constexpr uint8_t kSetupSig[] = { 0x56, 0x57, 0x48, 0x83, 0xEC, 0x28, 0x4D, 0x85, 0xC0, 0x74, 0x25, 0x89, 0x11, 0x4C, 0x89, 0xC2,
    0x4C, 0x89, 0xCE, 0x48, 0x89, 0xCF };
constexpr size_t kDirectoryRva = 0x076D5CD0;   // shards of 0x58 bytes; +4 the shard count
constexpr size_t kShardSize = 0x58;
constexpr int kMaxHits = 24;
constexpr int kFrames = 20;

struct Hit
{
    uint64_t rip, rcx, rdx, r8, r9, rbx, rsi, rdi, rax;
    uint32_t count;
    uint64_t frames[kFrames];
    int frameCount;
    DWORD thread;
};

uint64_t g_model;
uint8_t* g_image;
size_t g_imageSize;

// Optional (second line "build"): logs the key the vehicle build job looks up first (RVA 0x5506140, rcx -> u32 key;
// a missing record there crashed the build of a new model, 2026-12-10).
constexpr size_t kBuildRva = 0x05506140;
constexpr uint8_t kBuildSig[] = { 0x41, 0x57, 0x41, 0x56, 0x41, 0x55, 0x41, 0x54, 0x56, 0x57, 0x55, 0x53, 0xB8, 0x98, 0x1C, 0x00 };
using Build = void*(__fastcall*)(uint32_t* key, void* rdx, void* r8, void* r9);
Build g_build;
constexpr int kKeys = 256;
uint32_t g_keys[kKeys][4];
volatile LONG g_keyCount;
bool g_traceBuild;

void* __fastcall BuildDetour(uint32_t* key, void* rdx, void* r8, void* r9)
{
    LONG slot = InterlockedIncrement(&g_keyCount) - 1;
    uint32_t k[4] = {};
    __try
    {
        memcpy(k, key, 16);
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
    }
    // The job's first lookup (0x55061EA): a table of records by u32 key at +0x20 (offsets from a base); a key without a
    // record gives null, which the job then reads.
    bool found = false;
    __try
    {
        auto* table = *reinterpret_cast<uint8_t**>(g_image + 0xA922F28);
        auto* base = *reinterpret_cast<uint8_t**>(g_image + 0xAB83EC0);
        if (!k[0])
            found = false;
        else if (table)
        {
            uint32_t count = *reinterpret_cast<uint32_t*>(table + 0x14);
            auto* offsets = *reinterpret_cast<uint32_t**>(table + 0x18);
            for (uint32_t i = 0; i < count && !found; i++)
                found = offsets[i] && *reinterpret_cast<uint32_t*>(base + offsets[i] + 0x20) == k[0];
        }
        else
            found = true;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        found = true;
    }
    if (!found)
        ModsLogLine(L"Watch: build job %ld key %08X %08X %08X %08X has no record (rdx %p r8 %p r9 %p)", slot, k[0], k[1], k[2], k[3], rdx, r8, r9);
    else if (slot < 64)
        ModsLogLine(L"Watch: build job %ld key %08X %08X %08X %08X", slot, k[0], k[1], k[2], k[3]);
    return g_build(key, rdx, r8, r9);
}

uint8_t* g_watched;
// DR7 bits 16-19 for DR0: write, 4 bytes by default; "preset <key>" watches a record's model field: read/write, 8 bytes.
uint64_t g_watchBits = (1ull << 16) | (3ull << 18);
uint32_t g_presetKey;
Hit g_hits[kMaxHits];
volatile LONG g_hitCount;
volatile LONG g_done;

// Raised by WatchWrites on its own thread: the handler arms DR0 in the context it continues with.
constexpr DWORD kArmCode = 0xE0A70001;

LONG CALLBACK Handler(EXCEPTION_POINTERS* info)
{
    if (info->ExceptionRecord->ExceptionCode == kArmCode)
    {
        CONTEXT* c = info->ContextRecord;
        c->ContextFlags |= CONTEXT_DEBUG_REGISTERS;
        c->Dr0 = reinterpret_cast<DWORD64>(g_watched);
        c->Dr7 = (c->Dr7 & ~(0xFull << 16)) | 1 | g_watchBits;
        return EXCEPTION_CONTINUE_EXECUTION;
    }
    if (info->ExceptionRecord->ExceptionCode != EXCEPTION_SINGLE_STEP || !(info->ContextRecord->Dr6 & 1))
        return EXCEPTION_CONTINUE_SEARCH;
    CONTEXT* c = info->ContextRecord;
    c->Dr6 = 0;
    LONG slot = InterlockedIncrement(&g_hitCount) - 1;
    if (slot >= kMaxHits)
    {
        c->Dr7 &= ~1ull;
        return EXCEPTION_CONTINUE_EXECUTION;
    }
    Hit& h = g_hits[slot];
    h.rip = c->Rip; h.rcx = c->Rcx; h.rdx = c->Rdx; h.r8 = c->R8; h.r9 = c->R9;
    h.rbx = c->Rbx; h.rsi = c->Rsi; h.rdi = c->Rdi; h.rax = c->Rax;
    h.count = 0;   // reading the watched address here would fire the breakpoint again
    h.thread = GetCurrentThreadId();
    // Unwind a copy of the context through the image's unwind data.
    CONTEXT walk = *c;
    h.frameCount = 0;
    for (int i = 0; i < kFrames && walk.Rip; i++)
    {
        h.frames[h.frameCount++] = walk.Rip;
        DWORD64 base = 0;
        PRUNTIME_FUNCTION function = RtlLookupFunctionEntry(walk.Rip, &base, nullptr);
        if (!function)
        {
            walk.Rip = *reinterpret_cast<DWORD64*>(walk.Rsp);   // a leaf: the return address is at rsp
            walk.Rsp += 8;
            continue;
        }
        void* handlerData = nullptr;
        DWORD64 frame = 0;
        RtlVirtualUnwind(UNW_FLAG_NHANDLER, base, walk.Rip, function, &walk, &handlerData, &frame, nullptr);
    }
    return EXCEPTION_CONTINUE_EXECUTION;
}

uint8_t* FindImage()
{
    HMODULE modules[1024];
    DWORD needed = 0;
    if (!EnumProcessModules(GetCurrentProcess(), modules, sizeof(modules), &needed))
        return nullptr;
    for (size_t i = 0; i < needed / sizeof(HMODULE) && i < ARRAYSIZE(modules); i++)
    {
        auto* base = reinterpret_cast<uint8_t*>(modules[i]);
        MODULEINFO info{};
        if (!GetModuleInformation(GetCurrentProcess(), modules[i], &info, sizeof(info)) || info.SizeOfImage < kDirectoryRva + 0x1000)
            continue;
        bool match = false;
        __try
        {
            match = memcmp(base + kSetupRva, kSetupSig, sizeof(kSetupSig)) == 0;
        }
        __except (EXCEPTION_EXECUTE_HANDLER)
        {
        }
        if (match)
        {
            g_imageSize = info.SizeOfImage;
            return base;
        }
    }
    return nullptr;
}

// Sets (or, with arm false, clears) DR0 on every other thread not yet done; gives how many were changed.
size_t ArmThreads(std::vector<DWORD>& armed, bool arm)
{
    size_t changed = 0;
    HANDLE snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPTHREAD, 0);
    if (snapshot == INVALID_HANDLE_VALUE)
        return 0;
    THREADENTRY32 entry{ sizeof(entry) };
    DWORD self = GetCurrentThreadId(), process = GetCurrentProcessId();
    for (BOOL ok = Thread32First(snapshot, &entry); ok; ok = Thread32Next(snapshot, &entry))
    {
        if (entry.th32OwnerProcessID != process || entry.th32ThreadID == self)
            continue;
        bool known = false;
        for (DWORD id : armed)
            known |= id == entry.th32ThreadID;
        if (arm == known)
            continue;
        HANDLE thread = OpenThread(THREAD_GET_CONTEXT | THREAD_SET_CONTEXT | THREAD_SUSPEND_RESUME, FALSE, entry.th32ThreadID);
        if (!thread)
            continue;
        if (SuspendThread(thread) != static_cast<DWORD>(-1))
        {
            CONTEXT c{};
            c.ContextFlags = CONTEXT_DEBUG_REGISTERS;
            if (GetThreadContext(thread, &c))
            {
                if (arm)
                {
                    c.Dr0 = reinterpret_cast<DWORD64>(g_watched);
                    c.Dr7 = (c.Dr7 & ~(0xFull << 16)) | 1 | g_watchBits;   // L0
                }
                else
                {
                    c.Dr0 = 0;
                    c.Dr7 &= ~(1ull | (0xFull << 16));
                }
                if (SetThreadContext(thread, &c))
                    changed++;
            }
            ResumeThread(thread);
        }
        CloseHandle(thread);
        if (arm)
            armed.push_back(entry.th32ThreadID);
    }
    CloseHandle(snapshot);
    if (!arm)
        armed.clear();
    return changed;
}

void LogHit(int i)
{
    const Hit& h = g_hits[i];
    auto rva = [](uint64_t a) -> uint64_t {
        return a >= reinterpret_cast<uint64_t>(g_image) && a < reinterpret_cast<uint64_t>(g_image) + g_imageSize ? a - reinterpret_cast<uint64_t>(g_image) : a;
    };
    ModsLogLine(L"Watch: hit %d thread %u count %u at image+0x%llX; rax %llX rbx %llX rcx %llX rdx %llX rsi %llX rdi %llX r8 %llX r9 %llX",
        i, h.thread, h.count, rva(h.rip), h.rax, h.rbx, h.rcx, h.rdx, h.rsi, h.rdi, h.r8, h.r9);
    wchar_t line[1024];
    int at = 0;
    for (int f = 0; f < h.frameCount && at < 900; f++)
        at += swprintf_s(line + at, ARRAYSIZE(line) - at, L" %llX", rva(h.frames[f]));
    line[at] = 0;
    ModsLogLine(L"Watch: hit %d stack (image offsets):%s", i, line);
}

// The record of <key> in the game's record table (the vehicle build job's lookup): offsets from a base, key at +0x20.
uint8_t* FindRecord(uint32_t key)
{
    __try
    {
        auto* table = *reinterpret_cast<uint8_t**>(g_image + 0xA922F28);
        auto* base = *reinterpret_cast<uint8_t**>(g_image + 0xAB83EC0);
        if (!table || !base)
            return nullptr;
        uint32_t count = *reinterpret_cast<uint32_t*>(table + 0x14);
        auto* offsets = *reinterpret_cast<uint32_t**>(table + 0x18);
        for (uint32_t j = 0; j < count; j++)
            if (offsets[j] && *reinterpret_cast<uint32_t*>(base + offsets[j] + 0x20) == key)
                return base + offsets[j];
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
    }
    return nullptr;
}

DWORD WINAPI Worker(LPVOID)
{
    for (int i = 0; i < 1200 && !g_image; i++)
    {
        g_image = FindImage();
        if (!g_image)
            Sleep(50);
    }
    if (!g_image)
    {
        ModsLogLine(L"Watch: the game image wasn't found; nothing watched");
        return 0;
    }
    uint32_t shards = 0;
    for (int i = 0; i < 1200 && !shards; i++)
    {
        shards = *reinterpret_cast<volatile uint32_t*>(g_image + kDirectoryRva + 4);
        if (!shards)
            Sleep(50);
    }
    if (!shards)
    {
        ModsLogLine(L"Watch: the model directory isn't set up; nothing watched");
        return 0;
    }
    g_watched = g_image + kDirectoryRva + (g_model % shards) * kShardSize + 0xC;
    if (g_presetKey)
    {
        // The record of that key in the game's record table (the vehicle build job's lookup): offsets from a base, key at
        // +0x20; a preset's model field (PSO +0x18) is at +0x30.
        uint8_t* record = nullptr;
        for (int i = 0; i < 20 * 60 * 4 && !(record = FindRecord(g_presetKey)); i++)
            Sleep(250);
        if (!record)
        {
            ModsLogLine(L"Watch: preset %08X never appeared", g_presetKey);
            return 0;
        }
        // The table's record wraps the parsed preset (+0x10), whose model hash is at +0x18 (as in the file).
        g_watched = *reinterpret_cast<uint8_t**>(record + 0x10) + 0x18;
        g_watchBits = (3ull << 16) | (2ull << 18);   // read/write, 8 bytes
        ModsLogLine(L"Watch: preset %08X record at %p, model field %016llX", g_presetKey, record, *reinterpret_cast<uint64_t*>(g_watched));
    }
    PVOID handler = AddVectoredExceptionHandler(1, Handler);
    ModsLogLine(L"Watch: model %016llX, shard %llu of %u, count at image+0x%llX (%p)", g_model, g_model % shards, shards,
        static_cast<unsigned long long>(g_watched - g_image), g_watched);
    std::vector<DWORD> armed;
    int logged = 0;
    for (int tick = 0; tick < 4 * 60 * 20; tick++)   // 20 minutes
    {
        size_t newly = ArmThreads(armed, true);
        if (tick == 0)
            ModsLogLine(L"Watch: armed %zu threads", newly);
        LONG hits = g_hitCount;
        while (logged < hits && logged < kMaxHits)
            LogHit(logged++);
        Sleep(250);
    }
    ModsLogLine(L"Watch: done (%d hits logged), breakpoint cleared on %zu threads", logged, ArmThreads(armed, false));
    Sleep(1000);
    RemoveVectoredExceptionHandler(handler);
    return 0;
}

const wchar_t* g_label = L"";
volatile LONG g_writeWatch;

DWORD WINAPI WriteWatchWorker(LPVOID)
{
    std::vector<DWORD> armed;
    armed.push_back(0);   // never matches a thread id; the list only tracks armed threads
    int logged = 0;
    for (int tick = 0; tick < 4 * 60 * 10; tick++)   // 10 minutes
    {
        size_t newly = ArmThreads(armed, true);
        if (tick == 0)
            ModsLogLine(L"Watch: %s at %p, armed %zu more threads", g_label, g_watched, newly);
        LONG hits = g_hitCount;
        while (logged < hits && logged < kMaxHits)
        {
            ModsLogLine(L"Watch: %s write %d:", g_label, logged);
            LogHit(logged++);
        }
        Sleep(250);
    }
    ModsLogLine(L"Watch: %s done (%d hits logged), cleared on %zu threads", g_label, logged, ArmThreads(armed, false));
    return 0;
}

std::string FirstLine(const std::wstring& path)
{
    HANDLE file = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, 0, nullptr);
    if (file == INVALID_HANDLE_VALUE)
        return {};
    char buffer[128] = {};
    DWORD read = 0;
    ReadFile(file, buffer, sizeof(buffer) - 1, &read, nullptr);
    CloseHandle(file);
    std::string text(buffer, read);
    if (text.find("build") != std::string::npos)
        g_traceBuild = true;
    size_t preset = text.find("preset ");
    if (preset != std::string::npos)
        g_presetKey = static_cast<uint32_t>(strtoul(text.c_str() + preset + 7, nullptr, 16));
    size_t end = text.find_first_of("\r\n");
    return end == std::string::npos ? text : text.substr(0, end);
}
} // namespace

void WatchWrites(void* address, const wchar_t* label)
{
    if (InterlockedExchange(&g_writeWatch, 1) != 0 || g_watched)
        return;
    if (!g_image)
        g_image = FindImage();
    g_watched = static_cast<uint8_t*>(address);
    g_label = label;
    g_watchBits = (1ull << 16) | (3ull << 18);   // write, 4 bytes
    AddVectoredExceptionHandler(1, Handler);
    RaiseException(kArmCode, 0, 0, nullptr);   // this thread: armed by the handler
    if (HANDLE thread = CreateThread(nullptr, 0, WriteWatchWorker, nullptr, 0, nullptr))
        CloseHandle(thread);
}

void StartModelWatch(const std::wstring& path)
{
    std::string line = FirstLine(path);
    if (line.empty())
        return;
    g_model = _strtoui64(line.c_str(), nullptr, 16);
    if (!g_model)
        return;
    if (HANDLE thread = CreateThread(nullptr, 0, Worker, nullptr, 0, nullptr))
        CloseHandle(thread);
}
