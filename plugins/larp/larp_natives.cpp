// Natives of GTA VI under larp (see larp_natives.h). Game facts, checked on game_scarlett_master 930.048.020:
//   - A native's entry stub starts with "cmp dword [rcx+10h], 0; js <hash path>", and that path loads the native's
//     hash with "mov r64, imm64". The image's .pdata lists every function, so walking it finds every stub.
//   - The script that runs on a thread is in that thread's TLS block: [gs:58h][slot] + holder offset points at the
//     script's VM context (vtable, then its scrThread) while the script's code runs, and is null between scripts.
//     larp maps the game as a DLL, so the game's TLS slot isn't 0: larp rewrites each "mov r64, gs:[58h]" into a call
//     to a thunk that adds the slot.
//   - The script thread table (count, then {id, pad, thread} entries); a thread whose byte +0x344 is 7 is dead. A C++
//     script thread (the kind CREATE_PED creates things for) answers "mov al, 1; ret" at its vtable +0x58.
//   - Natives that resolve class ids (the last argument of CREATE_PED and friends) read them through the calling
//     frame's program: the context pushes a 0x38-byte frame {pc, program, stack, locals, locals} at [ctx+48h] + 0x38.
//     Our calls push one for the game's "native" script module, whose loaded image starts with its name hash at +0x10,
//     format 0x6F at +0x18 and the format hash 0x5936CAB2EADBCE67 at +0x1C, at a 64 KB boundary.
//   - Script objects are allocated by the game's "new" (class record, 0); a module keeps its class records (0x88 bytes
//     each, by type id) at [module+30h].
#include "larp_natives.h"

#include <windows.h>

#include <psapi.h>

#include <algorithm>
#include <atomic>
#include <cctype>
#include <unordered_map>
#include <vector>

#include "larp_image.h"
#include "larp_threads.h"

namespace
{
using Handler = void (*)(void* context);

uint8_t* g_base;
size_t g_size;
const uint8_t* g_textStart;
const uint8_t* g_textEnd;
std::unordered_map<uint64_t, Handler>* g_handlers;

uint32_t g_tlsHolder;
uint32_t g_tlsSlot;
const uint32_t* g_threadCount;
void* const* g_threadTable;
uint32_t g_runsAs;      // the C++ script thread that natives ran as last. Script thread only.
using NewObject = void* (*)(const void* classRecord, int flags);
NewObject g_newObject;

std::atomic<void*> g_nativeModule;
std::atomic<ULONGLONG> g_nativeModuleScannedAt;

constexpr uint32_t kNativeModuleName = Joaat("native");
constexpr uint64_t kModuleFormatHash = 0x5936CAB2EADBCE67ull;
constexpr size_t kContextProgram = 0x20, kContextFrameTop = 0x48, kContextFrameCurrent = 0x50, kContextFrameLimit = 0x58,
    kContextDepth = 0x60, kContextLocals = 0x70, kContextStack = 0x90, kFrameSize = 0x38, kProgramCode = 0xE8;

struct ScriptContext
{
    void* vtable;
    void* thread;
};

template <class T>
T& At(void* base, size_t offset)
{
    return *reinterpret_cast<T*>(static_cast<uint8_t*>(base) + offset);
}

bool ParsePattern(const char* pattern, std::vector<int>& bytes)
{
    for (const char* p = pattern; *p;)
    {
        if (*p == ' ')
            p++;
        else if (*p == '?')
        {
            bytes.push_back(-1);
            p++;
        }
        else if (isxdigit(static_cast<unsigned char>(p[0])) && isxdigit(static_cast<unsigned char>(p[1])))
        {
            char hex[3] = {p[0], p[1], 0};
            bytes.push_back(static_cast<int>(strtoul(hex, nullptr, 16)));
            p += 2;
        }
        else
            return false;
    }
    return !bytes.empty();
}

const uint8_t* FindBytes(const uint8_t* start, const uint8_t* end, const std::vector<int>& bytes)
{
    for (const uint8_t* at = start; at + bytes.size() <= end; at++)
    {
        size_t i = 0;
        while (i < bytes.size() && (bytes[i] < 0 || at[i] == bytes[i]))
            i++;
        if (i == bytes.size())
            return at;
    }
    return nullptr;
}

const uint8_t* FindBytesGuarded(const uint8_t* start, const uint8_t* end, const std::vector<int>& bytes)
{
    __try
    {
        return FindBytes(start, end, bytes);
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return nullptr;
    }
}

bool FindText()
{
    auto* dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(g_base);
    if (dos->e_magic != IMAGE_DOS_SIGNATURE)
        return false;
    auto* nt = reinterpret_cast<const IMAGE_NT_HEADERS64*>(g_base + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE)
        return false;
    const IMAGE_SECTION_HEADER* section = IMAGE_FIRST_SECTION(nt);
    for (WORD i = 0; i < nt->FileHeader.NumberOfSections; i++)
        if (section[i].Characteristics & IMAGE_SCN_MEM_EXECUTE)
        {
            DWORD size = section[i].Misc.VirtualSize ? section[i].Misc.VirtualSize : section[i].SizeOfRawData;
            g_textStart = g_base + section[i].VirtualAddress;
            g_textEnd = g_textStart + size;
            return size > 0;
        }
    return false;
}

// The hash a native's entry stub loads, or 0 when `function` isn't one.
uint64_t StubHash(const uint8_t* function, uint32_t length)
{
    uint32_t scan = std::min<uint32_t>(length, 64);
    if (function < g_textStart || function + scan > g_textEnd)
        return 0;
    for (uint32_t i = 0; i + 10 < scan; i++)
    {
        if (function[i] != 0x83 || function[i + 1] != 0x79 || function[i + 2] != 0x10 || function[i + 3] != 0x00)
            continue;
        const uint8_t* branch = nullptr;
        for (uint32_t k = i + 4; k + 2 <= std::min(scan, i + 16) && !branch; k++)
        {
            if (function[k] == 0x78)
                branch = function + k + 2 + static_cast<int8_t>(function[k + 1]);
            else if (k + 6 <= scan && function[k] == 0x0F && function[k + 1] == 0x88)
            {
                int32_t relative = 0;
                std::memcpy(&relative, function + k + 2, sizeof(relative));
                branch = function + k + 6 + relative;
            }
        }
        if (!branch || branch < g_textStart || branch + 26 > g_textEnd)
            return 0;
        for (int m = 0; m < 16; m++)
            if (branch[m] == 0x48 && branch[m + 1] >= 0xB8 && branch[m + 1] <= 0xBF)
            {
                uint64_t hash = 0;
                std::memcpy(&hash, branch + m + 2, sizeof(hash));
                return hash;
            }
        return 0;
    }
    return 0;
}

size_t FindHandlers()
{
    auto* dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(g_base);
    auto* nt = reinterpret_cast<const IMAGE_NT_HEADERS64*>(g_base + dos->e_lfanew);
    const IMAGE_DATA_DIRECTORY& exceptions = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_EXCEPTION];
    if (!exceptions.VirtualAddress || exceptions.Size < sizeof(RUNTIME_FUNCTION))
        return 0;
    auto* functions = reinterpret_cast<const RUNTIME_FUNCTION*>(g_base + exceptions.VirtualAddress);
    size_t count = exceptions.Size / sizeof(RUNTIME_FUNCTION);
    g_handlers->reserve(8192);
    for (size_t i = 0; i < count; i++)
    {
        const RUNTIME_FUNCTION& function = functions[i];
        if (function.EndAddress <= function.BeginAddress)
            continue;
        const uint8_t* start = g_base + function.BeginAddress;
        if (uint64_t hash = StubHash(start, function.EndAddress - function.BeginAddress))
            g_handlers->emplace(hash, reinterpret_cast<Handler>(const_cast<uint8_t*>(start)));
    }
    return g_handlers->size();
}

// "mov rax, gs:[58h]; mov rax, [rax]; mov rdx, [rax + holder]" in the game's TLS getter, or larp's rewrite of it into
// "call thunk; nop4" where the thunk is "mov rax, gs:[58h]; lea rax, [rax + slot * 8]; ret".
bool FindTls()
{
    if (uint8_t* plain = ScanImage("65 48 8B 04 25 58 00 00 00 48 8B 00 48 8B 90 ? ? ? ? 31 C0 48 85 D2 75 03 89 01 C3"))
    {
        std::memcpy(&g_tlsHolder, plain + 15, 4);
        return g_tlsHolder != 0;
    }
    uint8_t* patched = ScanImage("E8 ? ? ? ? 0F 1F 40 00 48 8B 00 48 8B 90 ? ? ? ? 31 C0 48 85 D2 75 03 89 01 C3");
    if (!patched)
        return false;
    std::memcpy(&g_tlsHolder, patched + 15, 4);
    const uint8_t* thunk = RipTarget(patched + 1, 4);
    constexpr uint8_t kThunk[] = {0x65, 0x48, 0x8B, 0x04, 0x25, 0x58, 0, 0, 0, 0x48, 0x8D, 0x80};
    if (std::memcmp(thunk, kThunk, sizeof(kThunk)) != 0)
        return false;
    uint32_t displacement = 0;
    std::memcpy(&displacement, thunk + sizeof(kThunk), 4);
    g_tlsSlot = displacement / 8;
    return g_tlsHolder != 0;
}

bool FindThreadTable()
{
    uint8_t* count = ScanImage("44 8B 05 ? ? ? ? 45 85 C0 0F 84 ? ? ? ? 89 F0 41 FF C8 C1 E8 10 31 F0 69 C0 6B CA EB 85");
    if (!count)
        return false;
    g_threadCount = reinterpret_cast<const uint32_t*>(RipTarget(count + 3, 4));
    std::vector<int> bytes;
    ParsePattern("48 8B 15 ? ? ? ? 44 21 C0 49 89 C1 49 C1 E1 04", bytes);
    const uint8_t* table = FindBytesGuarded(count, count + 0x80, bytes);
    if (table)
        g_threadTable = reinterpret_cast<void* const*>(RipTarget(table + 3, 4));
    return table != nullptr;
}

ScriptContext** ContextSlot()
{
    uint8_t* data = GameThreadData();
    return data ? reinterpret_cast<ScriptContext**>(data + g_tlsHolder) : nullptr;
}

bool InImage(const void* address)
{
    auto at = static_cast<const uint8_t*>(address);
    return at >= g_base && at < g_base + g_size;
}

// Whether a script thread is one natives can build things as.
bool IsCppThread(const ThreadEntry& entry)
{
    if (!entry.id || !entry.thread || At<uint8_t>(entry.thread, 0x344) == 7)
        return false;
    auto* vtable = *static_cast<const uint8_t* const* const*>(entry.thread);
    if (!InImage(vtable) || !InImage(vtable[0x58 / 8]))
        return false;
    const uint8_t* canCreate = vtable[0x58 / 8];
    return canCreate[0] == 0xB0 && canCreate[1] == 0x01 && canCreate[2] == 0xC3;
}

void* FindCppThread()
{
    if (!g_threadCount || !g_threadTable)
        return nullptr;
    __try
    {
        uint32_t count = *g_threadCount;
        auto* entries = static_cast<const ThreadEntry*>(*g_threadTable);
        if (!entries || count == 0 || count > 4096)
            return nullptr;
        const ThreadEntry* found = ThreadToRunAs(entries, count, g_runsAs, IsCppThread);
        g_runsAs = found ? found->id : 0;
        return found ? found->thread : nullptr;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
    }
    return nullptr;
}

bool IsModuleHeader(const uint8_t* at)
{
    __try
    {
        uint32_t name = 0, format = 0;
        uint64_t formatHash = 0;
        std::memcpy(&name, at + 0x10, 4);
        std::memcpy(&format, at + 0x18, 4);
        std::memcpy(&formatHash, at + 0x1C, 8);
        return name == kNativeModuleName && format == 0x6F && formatHash == kModuleFormatHash;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return false;
    }
}

// The loaded "native" script module. Modules sit at 64 KB boundaries in the title's memory, not always at the start
// of a region VirtualQuery reports, so every boundary of every readable region is checked: found once and
// remembered, looked for again at most every two seconds while it isn't there.
void* NativeModule()
{
    void* known = g_nativeModule.load();
    if (known && IsModuleHeader(static_cast<const uint8_t*>(known)))
        return known;
    ULONGLONG now = GetTickCount64();
    ULONGLONG last = g_nativeModuleScannedAt.load();
    if ((last && now - last < 2000) || !g_nativeModuleScannedAt.compare_exchange_strong(last, now))
        return nullptr;
    MEMORY_BASIC_INFORMATION region = {};
    for (auto* at = reinterpret_cast<uint8_t*>(0x10000); VirtualQuery(at, &region, sizeof(region)) == sizeof(region);
         at = static_cast<uint8_t*>(region.BaseAddress) + region.RegionSize)
    {
        if (region.State != MEM_COMMIT || region.RegionSize < 0x200 || (region.Protect & (PAGE_NOACCESS | PAGE_GUARD)) ||
            !(region.Protect & (PAGE_READONLY | PAGE_READWRITE | PAGE_WRITECOPY)))
            continue;
        auto start = reinterpret_cast<uintptr_t>(region.BaseAddress);
        uintptr_t end = start + region.RegionSize;
        for (uintptr_t p = start; p + 0x24 <= end; p = (p + 0x10000) & ~uintptr_t(0xFFFF))
            if (IsModuleHeader(reinterpret_cast<const uint8_t*>(p)))
            {
                g_nativeModule = reinterpret_cast<void*>(p);
                return reinterpret_cast<void*>(p);
            }
    }
    return nullptr;
}
} // namespace

bool NativesInit(std::wstring& problem)
{
    // larp maps the title's DLLs the same way; the game is the biggest.
    FindModule([](HMODULE module, const std::wstring& name)
    {
        MODULEINFO info = {};
        if (IsLarpImageName(name) && GetModuleInformation(GetCurrentProcess(), module, &info, sizeof(info)) && info.SizeOfImage > g_size)
        {
            g_base = reinterpret_cast<uint8_t*>(module);
            g_size = info.SizeOfImage;
        }
        return false;
    });
    if (!g_base)
    {
        problem = L"the game image is not loaded";
        return false;
    }
    if (!FindText())
    {
        problem = L"the game image has no code section";
        return false;
    }
    g_handlers = new std::unordered_map<uint64_t, Handler>();
    size_t natives = FindHandlers();
    if (natives < 1000)
    {
        problem = L"the game's natives were not found (" + std::to_wstring(natives) + L")";
        return false;
    }
    if (!FindTls())
        problem = L"the game's script TLS was not found";
    else if (!FindThreadTable())
        problem = L"the game's script thread table was not found";
    else if (!(g_newObject = reinterpret_cast<NewObject>(ScanImage("56 57 53 48 83 EC 30 48 89 CB 8B 0D ? ? ? ? 89 D7 48 85 C9 0F 84"))))
        problem = L"the game's script object allocator was not found";
    return problem.empty();
}

uint8_t* GameBase()
{
    return g_base;
}

size_t GameSize()
{
    return g_size;
}

uint8_t* GameThreadData()
{
    auto** tls = reinterpret_cast<uint8_t**>(__readgsqword(0x58));
    return g_tlsHolder && tls ? tls[g_tlsSlot] : nullptr;
}

uint8_t* ScanImage(const char* pattern)
{
    std::vector<int> bytes;
    if (!g_textStart || !ParsePattern(pattern, bytes))
        return nullptr;
    return const_cast<uint8_t*>(FindBytesGuarded(g_textStart, g_textEnd, bytes));
}

uint8_t* RipTarget(const uint8_t* at, int instructionEnd)
{
    int32_t relative = 0;
    std::memcpy(&relative, at, 4);
    return const_cast<uint8_t*>(at + instructionEnd + relative);
}

bool InGameCode(const void* address)
{
    auto at = static_cast<const uint8_t*>(address);
    return at >= g_textStart && at < g_textEnd;
}

bool MatchesAt(const void* at, const char* pattern)
{
    std::vector<int> bytes;
    auto* start = static_cast<const uint8_t*>(at);
    return at && ParsePattern(pattern, bytes) && FindBytesGuarded(start, start + bytes.size(), bytes) == start;
}

size_t NativeCount()
{
    return g_handlers ? g_handlers->size() : 0;
}

void* NativeHandler(uint64_t hash)
{
    if (!g_handlers)
        return nullptr;
    auto found = g_handlers->find(hash);
    return found == g_handlers->end() ? nullptr : reinterpret_cast<void*>(found->second);
}

bool InGameScript()
{
    ScriptContext** slot = ContextSlot();
    return slot && *slot;
}

ScriptCaller::ScriptCaller()
{
    ScriptContext** slot = ContextSlot();
    if (!slot || !*slot)
        return;
    m_context = *slot;
    if (void* program = NativeModule())
    {
        uintptr_t locals = At<uintptr_t>(m_context, kContextLocals);
        m_savedTop = At<uintptr_t>(m_context, kContextFrameTop);
        m_savedCurrent = At<uintptr_t>(m_context, kContextFrameCurrent);
        uintptr_t frame = m_savedTop + kFrameSize;
        if (locals && m_savedTop && frame + kFrameSize <= At<uintptr_t>(m_context, kContextFrameLimit))
        {
            auto* f = reinterpret_cast<uintptr_t*>(frame);
            std::memcpy(m_savedFrame, f, kFrameSize);
            f[0] = At<uintptr_t>(program, kProgramCode);
            f[1] = reinterpret_cast<uintptr_t>(program);
            f[2] = At<uintptr_t>(m_context, kContextStack);
            f[3] = locals;
            f[4] = locals;
            At<uintptr_t>(m_context, kContextFrameTop) = frame;
            At<uintptr_t>(m_context, kContextFrameCurrent) = frame;
            At<int32_t>(m_context, kContextDepth)++;
            m_framed = true;
        }
    }
    if (void* cpp = FindCppThread())
    {
        auto* context = static_cast<ScriptContext*>(m_context);
        m_savedThread = context->thread;
        context->thread = cpp;
        m_rethreaded = true;
    }
}

ScriptCaller::~ScriptCaller()
{
    if (m_rethreaded)
        static_cast<ScriptContext*>(m_context)->thread = m_savedThread;
    if (!m_framed)
        return;
    At<int32_t>(m_context, kContextDepth)--;
    At<uintptr_t>(m_context, kContextFrameTop) = m_savedTop;
    At<uintptr_t>(m_context, kContextFrameCurrent) = m_savedCurrent;
    std::memcpy(reinterpret_cast<void*>(m_savedTop + kFrameSize), m_savedFrame, kFrameSize);
}

bool CanBuildThings()
{
    return NativeModule() && FindCppThread();
}

void* NewScriptObject(int typeIndex)
{
    auto* module = static_cast<const uint8_t*>(NativeModule());
    if (!module || !g_newObject || !InGameScript())
        return nullptr;
    auto* classes = *reinterpret_cast<const uint8_t* const*>(module + 0x30);
    return classes ? g_newObject(classes + typeIndex * 0x88, 0) : nullptr;
}

bool NativeCall::Invoke(uint64_t hash)
{
    if (!g_handlers || !InGameScript())
        return false;
    auto found = g_handlers->find(hash);
    if (found == g_handlers->end())
        return false;
    found->second(this);
    return true;
}
