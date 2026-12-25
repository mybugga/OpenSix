#include "larp_script.h"

#include <windows.h>

#include <intrin.h>

#include <algorithm>
#include <atomic>
#include <utility>
#include <vector>

#include "MinHook.h"
#include "larp_natives.h"

namespace
{
constexpr uint64_t kGetPlayerPed = 0x2DFE46C8D8A0DAA1ull;
constexpr uint64_t kPlayerPedId = 0x6471F11FF69D8A77ull;

using Handler = void (*)(void* context);
using UpdateAll = void (*)(void* threads);

struct Job
{
    std::function<bool()> step;
    std::function<void()> expired;
    ULONGLONG deadline;
};

Handler g_getPlayerPed;
Handler g_playerPedId;
UpdateAll g_updateAll;
bool g_countsFrames;

std::atomic<uint64_t> g_frame;
uint64_t g_tickedFrame = ~0ull;
ULONGLONG g_tickedAt;
std::atomic<ULONGLONG> g_ranAt;
std::atomic<bool> g_ticking;
thread_local int t_ours;

std::atomic<void (*)()> g_frameWork[4];
SRWLOCK g_startLock = SRWLOCK_INIT;
bool g_started;
bool g_startedOk;
std::wstring g_startProblem;
CRITICAL_SECTION g_jobsLock;
std::vector<Job>* g_posted;
std::vector<Job>* g_running;

// The jobs run as one of the game's C++ script threads (ScriptCaller), which is only set up while there are some.
void RunJobs()
{
    EnterCriticalSection(&g_jobsLock);
    for (Job& job : *g_posted)
        g_running->push_back(std::move(job));
    g_posted->clear();
    LeaveCriticalSection(&g_jobsLock);
    if (g_running->empty())
        return;
    ScriptCaller caller;
    ULONGLONG now = GetTickCount64();
    std::vector<Job> left;
    for (Job& job : *g_running)
    {
        if (job.step())
            continue;
        if (now < job.deadline)
            left.push_back(std::move(job));
        else if (job.expired)
            job.expired();
    }
    g_running->swap(left);
}

bool InGameImage(const void* address)
{
    auto at = static_cast<const uint8_t*>(address);
    return at >= GameBase() && at < GameBase() + GameSize();
}

// Whether a native was called by the game's own script code, directly or through other mods' hooks of the same native: each
// of those mods then has one function on the way. Another mod calling it from its own code (with a script context it
// borrowed for that call) has none of a running script's state: things built from there (vehicle and ped tasks) came from
// no script heap, and the game crashed allocating them.
bool CalledByGame(void* returnAddress)
{
    if (InGameImage(returnAddress))
        return true;
    void* callers[8];
    void** end = callers + RtlCaptureStackBackTrace(0, 8, callers, nullptr);
    void** at = std::find(callers, end, returnAddress);
    for (void* before = nullptr; at != end && !InGameImage(*at); ++at)
    {
        void* module = nullptr;
        RtlPcToFileHeader(*at, &module);
        if (!module || module == std::exchange(before, module))
            return false;
    }
    return at != end;
}

// Once per game frame (once per 15 ms when the update hook couldn't go in), on whichever script thread comes first.
void Tick(void* returnAddress)
{
    if (t_ours || !InGameScript())
        return;
    uint64_t frame = g_frame.load();
    ULONGLONG now = GetTickCount64();
    if ((g_countsFrames ? frame == g_tickedFrame : now - g_tickedAt < 15) || !CalledByGame(returnAddress))
        return;
    if (g_ticking.exchange(true))
        return;
    g_tickedFrame = frame;
    g_tickedAt = now;
    g_ranAt = now;
    t_ours++;
    for (auto& slot : g_frameWork)
        if (auto work = slot.load())
            work();
    RunJobs();
    t_ours--;
    g_ticking = false;
}

void HookedGetPlayerPed(void* context)
{
    g_getPlayerPed(context);
    Tick(_ReturnAddress());
}

void HookedPlayerPedId(void* context)
{
    g_playerPedId(context);
    Tick(_ReturnAddress());
}

void HookedUpdateAll(void* threads)
{
    g_updateAll(threads);
    g_frame++;
}

bool Hook(void* target, void* detour, void** original)
{
    return target && MH_CreateHook(target, detour, original) == MH_OK && MH_EnableHook(target) == MH_OK;
}

bool StartScriptHooks(std::wstring& problem)
{
    InitializeCriticalSection(&g_jobsLock);
    g_posted = new std::vector<Job>();
    g_running = new std::vector<Job>();
    MH_STATUS status = MH_Initialize();
    if (status != MH_OK && status != MH_ERROR_ALREADY_INITIALIZED)
    {
        problem = L"the hook engine did not start";
        return false;
    }
    g_countsFrames = Hook(ScanImage("41 57 41 56 56 57 55 53 48 83 EC 28 48 8D B1 10 07 00 00"),
        reinterpret_cast<void*>(&HookedUpdateAll), reinterpret_cast<void**>(&g_updateAll));
    bool getPlayerPed = Hook(NativeHandler(kGetPlayerPed), reinterpret_cast<void*>(&HookedGetPlayerPed), reinterpret_cast<void**>(&g_getPlayerPed));
    bool playerPedId = Hook(NativeHandler(kPlayerPedId), reinterpret_cast<void*>(&HookedPlayerPedId), reinterpret_cast<void**>(&g_playerPedId));
    if (!getPlayerPed && !playerPedId)
        problem = L"the game's player natives could not be hooked";
    return getPlayerPed || playerPedId;
}
} // namespace

bool StartGameScripts(std::wstring& problem)
{
    AcquireSRWLockExclusive(&g_startLock);
    if (!g_started)
    {
        g_startedOk = NativesInit(g_startProblem) && StartScriptHooks(g_startProblem);
        g_started = true;
    }
    bool ok = g_startedOk;
    problem = g_startProblem;
    ReleaseSRWLockExclusive(&g_startLock);
    return ok;
}

void PostJob(std::function<bool()> step, unsigned timeoutMs, std::function<void()> expired)
{
    if (!g_posted)
        return;
    EnterCriticalSection(&g_jobsLock);
    g_posted->push_back({std::move(step), std::move(expired), GetTickCount64() + timeoutMs});
    LeaveCriticalSection(&g_jobsLock);
}

void AddFrameWork(void (*work)())
{
    for (auto& slot : g_frameWork)
    {
        void (*empty)() = nullptr;
        if (slot.compare_exchange_strong(empty, work))
            return;
    }
}

void RemoveFrameWork(void (*work)())
{
    for (auto& slot : g_frameWork)
    {
        void (*expected)() = work;
        slot.compare_exchange_strong(expected, nullptr);
    }
}

bool ScriptsRunning()
{
    return GetTickCount64() - g_ranAt.load() < 1000;
}
