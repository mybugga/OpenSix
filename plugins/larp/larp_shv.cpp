// ScriptHookVI for GTA VI under larp: plugins written for ScriptHookVI (*.asi files that import ScriptHookVI.dll, built
// with its SDK in third_party/scripthookvi) run on our script hooks. ScriptHookVI.dll beside this DLL only forwards its
// functions here (loader/scripthookvi_forwards.cpp); the ASI loader loads it before the plugins, so their imports find it.
//
// Each registered script runs on a fiber of its own. Once per game frame, from inside one of the game's scripts
// (larp_script's frame work), every script that is due runs until it calls scriptWait, as one of the game's C++ script
// threads (ScriptCaller), so natives that build things work from scripts as they do from the console. The game's thread
// is a fiber only while they run. Natives called anywhere else (another thread, a present callback) do nothing and
// return zero, as larp_natives does. A script that faults is stopped and a native that faults returns zero; both are
// logged in the ASI loader's log.
//
// Keyboard handlers get the key changes larp's raw input leaves no messages for: the keys are polled once per frame
// while a window of this process has the focus, and a press shorter than a frame is told too (larp_input keeps them).
// Present callbacks run on the render thread through the overlay's Present hook, put in when the first one registers.
// ScriptHookVI's menu bridge is larp_shv_ui.
//
// shviReloadPlugins (and the console's "shv reload") unloads the plugins that use ScriptHookVI and loads every plugin of
// the asi folder that isn't loaded, so a script author can rebuild a script and load it again without restarting.
// shviRequestUnload ("shv unload") unloads them and stops the runtime: no frame work, no key polling, ScriptHookVI.dll
// let go of; a reload starts it all again.
#include "larp_shv.h"

#include <windows.h>

#include <algorithm>
#include <atomic>
#include <cstdarg>
#include <cstring>
#include <string>
#include <vector>

#include "larp_asi.h"
#include "larp_console.h"
#include "larp_image.h"
#include "larp_input.h"
#include "larp_natives.h"
#include "larp_overlay.h"
#include "larp_script.h"
#include "larp_shv_ui.h"
#include "larp_shv_world.h"
#include "../opensix_asi/mods_redirect.h"
#include "scripthook_vi.h"

namespace
{
constexpr DWORD kTerminate = 0xFFFFFFFF;
constexpr int kMaxFaultsLogged = 32;
constexpr uint64_t kLastFrames = 10;
constexpr int kLastFramesMs = 1000;
// The game's natives run on a script's fiber, so it gets room for them.
constexpr SIZE_T kFiberStack = 4 << 20;

struct Script
{
    HMODULE module;
    ShviScriptMainFn main;
    void* fiber;
    ULONGLONG wakeAt;
    std::atomic<bool> done;
    std::atomic<bool> removed;
};

SRWLOCK g_lock = SRWLOCK_INIT;
std::vector<Script*>* g_scripts;
std::vector<ShviKeyboardHandler>* g_keyHandlers;
std::vector<ShviPresentCallback>* g_presentCallbacks;
std::atomic<bool> g_started;
std::atomic<bool> g_ready;
std::atomic<bool> g_ranBefore;
std::atomic<int> g_inPresent;
std::atomic<bool> g_presentHooked;
std::atomic<bool> g_reloading;
std::atomic<bool> g_unloading;
std::atomic<uint64_t> g_frames;
std::atomic<int> g_faults;
bool g_keyDown[256];
KeyListener g_handlerKeys;

thread_local Script* t_script;
thread_local void* t_mainFiber;
thread_local uint64_t t_hash;
thread_local int t_count;
thread_local uint64_t t_args[32];
alignas(16) thread_local uint64_t t_result[4];

class Lock
{
public:
    Lock() { AcquireSRWLockExclusive(&g_lock); }
    ~Lock() { ReleaseSRWLockExclusive(&g_lock); }
    Lock(const Lock&) = delete;
    Lock& operator=(const Lock&) = delete;
};

template <class T>
std::vector<T> Copy(std::vector<T>* list)
{
    Lock lock;
    return list ? *list : std::vector<T>();
}

template <class T>
void Add(std::vector<T>*& list, T item)
{
    Lock lock;
    if (!list)
        list = new std::vector<T>();
    for (T known : *list)
        if (known == item)
            return;
    list->push_back(item);
}

// Drops the callbacks whose code lies in `module`.
template <class T>
void RemoveOwnedBy(std::vector<T>* list, HMODULE module)
{
    Lock lock;
    if (!list)
        return;
    for (size_t i = 0; i < list->size();)
    {
        HMODULE owner = nullptr;
        GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
            reinterpret_cast<LPCWSTR>((*list)[i]), &owner);
        if (owner == module)
            list->erase(list->begin() + i);
        else
            i++;
    }
}

template <class T>
void Remove(std::vector<T>* list, T item)
{
    Lock lock;
    if (!list)
        return;
    for (size_t i = 0; i < list->size(); i++)
        if ((*list)[i] == item)
        {
            list->erase(list->begin() + i);
            return;
        }
}

bool LogFault()
{
    return g_faults++ < kMaxFaultsLogged;
}

DWORD RunGuarded(ShviScriptMainFn main)
{
    __try
    {
        main();
        return 0;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return GetExceptionCode();
    }
}

void WINAPI ScriptFiber(void* parameter)
{
    auto* script = static_cast<Script*>(parameter);
    if (DWORD fault = RunGuarded(script->main); fault && LogFault())
        AsiLog(L"ScriptHookVI: a script of %s faulted (exception 0x%08lX) and was stopped", ModuleName(script->module).c_str(), fault);
    script->done = true;
    for (;;)
        SwitchToFiber(t_mainFiber);
}

void Resume(Script* script, void* mainFiber)
{
    if (script->removed || script->done)
        return;
    if (!script->fiber && !(script->fiber = CreateFiberEx(0, kFiberStack, FIBER_FLAG_FLOAT_SWITCH, &ScriptFiber, script)))
    {
        AsiLog(L"ScriptHookVI: no fiber for a script of %s (error %lu)", ModuleName(script->module).c_str(), GetLastError());
        script->done = true;
        return;
    }
    t_mainFiber = mainFiber;
    t_script = script;
    SwitchToFiber(script->fiber);
    t_script = nullptr;
}

// Scripts that ended or were unregistered are dropped here, never while one runs; the rest that are due are returned.
std::vector<Script*> DueScripts()
{
    std::vector<Script*> due;
    std::vector<Script*> finished;
    ULONGLONG now = GetTickCount64();
    {
        Lock lock;
        if (!g_scripts)
            return due;
        for (size_t i = 0; i < g_scripts->size();)
        {
            Script* script = (*g_scripts)[i];
            if (script->done || script->removed)
            {
                finished.push_back(script);
                g_scripts->erase(g_scripts->begin() + i);
                continue;
            }
            if (now >= script->wakeAt)
                due.push_back(script);
            i++;
        }
    }
    for (Script* script : finished)
    {
        if (script->fiber)
            DeleteFiber(script->fiber);
        delete script;
    }
    return due;
}

// WM_KEYDOWN reports VK_SHIFT, VK_CONTROL and VK_MENU rather than their left and right keys, and no mouse buttons. A
// key that was only down between two frames is told as down in this one and as up in the next.
void PollKeys()
{
    std::vector<ShviKeyboardHandler> handlers = Copy(g_keyHandlers);
    if (handlers.empty())
        return;
    bool focused = GameFocused() && !ConsoleHasKeys();
    bool alt = focused && KeyDown(VK_MENU);
    for (int vk = VK_BACK; vk < 256; vk++)
    {
        if (vk >= VK_LSHIFT && vk <= VK_RMENU)
            continue;
        KeyLook key = g_handlerKeys.Look(vk);
        bool down = focused && key.down, pressed = focused && key.pressed;
        auto tell = [&](bool nowDown)
        {
            UINT scan = MapVirtualKeyW(vk, MAPVK_VK_TO_VSC_EX);
            for (ShviKeyboardHandler handler : handlers)
                handler(vk, 1, static_cast<shvi_byte_t>(scan & 0xFF), (scan & 0xFF00) != 0, alt, g_keyDown[vk], !nowDown);
            g_keyDown[vk] = nowDown;
        };
        if (pressed && g_keyDown[vk])
            tell(false);
        if ((pressed || down) && !g_keyDown[vk])
            tell(true);
        else if (!down && g_keyDown[vk])
            tell(false);
    }
}

void RunScripts()
{
    g_frames++;
    PollKeys();
    std::vector<Script*> due = DueScripts();
    if (due.empty())
        return;
    bool converted = !IsThreadAFiber();
    void* mainFiber = converted ? ConvertThreadToFiber(nullptr) : GetCurrentFiber();
    if (!mainFiber)
        return;
    {
        ScriptCaller caller;
        for (Script* script : due)
            Resume(script, mainFiber);
    }
    if (converted)
        ConvertFiberToThread();
}

// The scripts run once the game shows its window and the game's natives are found, after the ASI plugins have loaded.
DWORD WINAPI ScriptWorker(LPVOID)
{
    WaitForAsiPlugins();
    if (!g_ranBefore)
    {
        while (!GameWindowShown())
            Sleep(100);
        Sleep(3000);
    }
    std::wstring problem;
    if (!StartGameScripts(problem))
    {
        AsiLog(L"ScriptHookVI: scripts will not run: %s", problem.c_str());
        return 0;
    }
    std::wstring world = FindWorld();
    AsiLog(L"ScriptHookVI: running scripts (%zu natives; %s)", NativeCount(), world.c_str());
    std::memset(g_keyDown, 0, sizeof(g_keyDown));
    g_ready = true;
    g_ranBefore = true;
    AddFrameWork(&RunScripts);
    return 0;
}

void StartScripts()
{
    if (g_started.exchange(true))
        return;
    if (HANDLE thread = CreateThread(nullptr, 0, &ScriptWorker, nullptr, 0, nullptr))
        CloseHandle(thread);
    else
        AsiLog(L"ScriptHookVI: unable to start (error %lu): scripts will not run", GetLastError());
}

void AddScript(HMODULE module, ShviScriptMainFn main)
{
    if (!main)
        return;
    auto* script = new Script{module, main};
    {
        Lock lock;
        if (!g_scripts)
            g_scripts = new std::vector<Script*>();
        g_scripts->push_back(script);
    }
    AsiLog(L"ScriptHookVI: %s registered a script", ModuleName(module).c_str());
    StartScripts();
}

bool InvokeGuarded(NativeCall& call, uint64_t hash)
{
    __try
    {
        return call.Invoke(hash);
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return false;
    }
}

DWORD PresentGuarded(ShviPresentCallback callback, IDXGISwapChain* swapChain)
{
    __try
    {
        callback(swapChain);
        return 0;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return GetExceptionCode();
    }
}

void OnPresent(IDXGISwapChain* swapChain)
{
    g_inPresent++;
    for (ShviPresentCallback callback : Copy(g_presentCallbacks))
        if (DWORD fault = PresentGuarded(callback, swapChain))
        {
            Remove(g_presentCallbacks, callback);
            if (LogFault())
                AsiLog(L"ScriptHookVI: a present callback faulted (exception 0x%08lX) and was removed", fault);
        }
    g_inPresent--;
}

DWORD WINAPI PresentWorker(LPVOID)
{
    std::wstring problem;
    if (StartOverlay(problem))
        SetPresentListener(&OnPresent);
    else
        AsiLog(L"ScriptHookVI: present callbacks will not run: %s", problem.c_str());
    return 0;
}

HMODULE Owner(const void* code)
{
    HMODULE owner = nullptr;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, static_cast<LPCWSTR>(code), &owner);
    return owner;
}

// The plugins that use ScriptHookVI: they registered scripts, keyboard handlers, or present or menu callbacks.
std::vector<HMODULE> ScriptPlugins()
{
    std::vector<HMODULE> modules;
    HMODULE self = Owner(reinterpret_cast<const void*>(&Owner));
    auto add = [&](HMODULE module)
    {
        if (module && module != self && std::find(modules.begin(), modules.end(), module) == modules.end())
            modules.push_back(module);
    };
    {
        Lock lock;
        for (Script* script : g_scripts ? *g_scripts : std::vector<Script*>())
            if (!script->removed && !script->done)
                add(script->module);
        for (ShviKeyboardHandler handler : g_keyHandlers ? *g_keyHandlers : std::vector<ShviKeyboardHandler>())
            add(Owner(reinterpret_cast<const void*>(handler)));
        for (ShviPresentCallback callback : g_presentCallbacks ? *g_presentCallbacks : std::vector<ShviPresentCallback>())
            add(Owner(reinterpret_cast<const void*>(callback)));
    }
    for (HMODULE module : ShvUiOwners())
        add(module);
    return modules;
}

// What a reload or an unload did: in the ASI log, and in the mods log, which the console shows as it comes.
void Note(const wchar_t* format, ...)
{
    wchar_t line[512];
    va_list args;
    va_start(args, format);
    _vsnwprintf_s(line, _TRUNCATE, format, args);
    va_end(args);
    AsiLog(L"%s", line);
    ModsLogLine(L"%s", line);
}

// Until scripts ran so many frames more: at most `most` milliseconds, and not at all while the game runs none.
void WaitFrames(uint64_t count, int most)
{
    uint64_t frame = g_frames;
    for (int waited = 0; g_ready && g_frames < frame + count && waited < most; waited += 10)
        Sleep(10);
}

// The scripts run on for a few frames in which shviIsShuttingDown says 1, to put away what they left in the world. Once
// nothing of a plugin can run any more (its scripts dropped two frames on, the render thread out of its callbacks), the
// plugins are unloaded; then either every plugin of the asi folder that isn't loaded is loaded, or the runtime stops.
DWORD WINAPI ReloadWorker(LPVOID parameter)
{
    bool loadAgain = parameter != nullptr;
    std::vector<HMODULE> modules = ScriptPlugins();
    WaitFrames(kLastFrames, kLastFramesMs);
    {
        Lock lock;
        for (Script* script : g_scripts ? *g_scripts : std::vector<Script*>())
            script->removed = true;
    }
    for (HMODULE module : modules)
    {
        RemoveOwnedBy(g_keyHandlers, module);
        RemoveOwnedBy(g_presentCallbacks, module);
        ShvUiRemoveOwnedBy(module);
    }
    WaitFrames(2, 5000);
    for (int waited = 0; g_inPresent > 0 && waited < 1000; waited++)
        Sleep(1);
    for (HMODULE module : modules)
    {
        wchar_t path[MAX_PATH] = {};
        GetModuleFileNameW(module, path, ARRAYSIZE(path));
        FreeLibrary(module);
        AsiLog(GetModuleHandleW(path) ? L"ScriptHookVI: \"%s\" is still loaded (something else holds it)" : L"ScriptHookVI: unloaded \"%s\"",
            path);
    }
    g_unloading = false;
    if (loadAgain)
    {
        int loaded = LoadNewAsiPlugins();
        Note(L"ScriptHookVI: reloaded, %zu plugins unloaded and %d loaded", modules.size(), loaded);
    }
    else
    {
        RemoveFrameWork(&RunScripts);
        ShvUiClose();
        g_ready = false;
        g_started = false;
        ReleaseScriptHook();
        Note(L"ScriptHookVI: stopped, %zu plugins unloaded (\"shv reload\" starts it again)", modules.size());
    }
    g_reloading = false;
    return 0;
}

void StartReload(bool loadAgain)
{
    if (g_reloading.exchange(true))
        return;
    g_unloading = true;
    if (HANDLE thread = CreateThread(nullptr, 0, &ReloadWorker, reinterpret_cast<LPVOID>(static_cast<uintptr_t>(loadAgain)), 0, nullptr))
        CloseHandle(thread);
    else
        g_unloading = g_reloading = false;
}
} // namespace

std::vector<std::wstring> ShvStatus()
{
    std::vector<std::wstring> lines;
    std::vector<HMODULE> plugins = ScriptPlugins();
    if (g_ready)
        lines.push_back(L"ScriptHookVI: running scripts, " + std::to_wstring(NativeCount()) + L" natives");
    else if (g_started)
        lines.push_back(L"ScriptHookVI: starting (waiting for the game)");
    else
        lines.push_back(g_ranBefore ? L"ScriptHookVI: stopped (\"shv reload\" starts it again)" : L"ScriptHookVI: no plugin uses it");
    std::vector<HMODULE> uiOwners = ShvUiOwners();
    for (HMODULE module : plugins)
    {
        int scripts = 0;
        {
            Lock lock;
            for (Script* script : g_scripts ? *g_scripts : std::vector<Script*>())
                scripts += script->module == module && !script->removed && !script->done;
        }
        bool menu = std::find(uiOwners.begin(), uiOwners.end(), module) != uiOwners.end();
        lines.push_back(L"  " + ModuleName(module) + L": " + std::to_wstring(scripts) + (scripts == 1 ? L" script" : L" scripts") +
            (menu ? L", draws a menu" : L""));
    }
    return lines;
}

void ShvReload()
{
    StartReload(true);
}

void ShvUnload()
{
    StartReload(false);
}

extern "C"
{
SHVI_API void scriptRegister(shvi_module_t module, ShviScriptMainFn scriptMain)
{
    AddScript(static_cast<HMODULE>(module), scriptMain);
}

SHVI_API void scriptRegisterAdditionalThread(shvi_module_t module, ShviScriptMainFn scriptMain)
{
    AddScript(static_cast<HMODULE>(module), scriptMain);
}

SHVI_API void scriptUnregister(shvi_module_t module)
{
    Lock lock;
    if (g_scripts)
        for (Script* script : *g_scripts)
            if (script->module == module)
                script->removed = true;
}

SHVI_API void scriptWait(shvi_dword_t timeMs)
{
    Script* script = t_script;
    if (!script)
        return;
    if (timeMs == kTerminate)
        script->done = true;
    else
        script->wakeAt = GetTickCount64() + timeMs;
    SwitchToFiber(t_mainFiber);
}

SHVI_API void nativeInit(uint64_t hash)
{
    t_hash = hash;
    t_count = 0;
}

SHVI_API void nativePush64(uint64_t val)
{
    if (t_count < 32)
        t_args[t_count++] = val;
}

SHVI_API uint64_t* nativeCall(void)
{
    struct Slots
    {
        uint64_t value[4];
    };
    NativeCall call;
    for (int i = 0; i < t_count; i++)
        call.Push(t_args[i]);
    std::memset(t_result, 0, sizeof(t_result));
    uint32_t depth = PoolLockDepth();
    if (InvokeGuarded(call, t_hash))
        std::memcpy(t_result, call.Result<Slots>().value, sizeof(t_result));
    else if (InGameScript() && NativeHandler(t_hash))
    {
        RestorePoolLock(depth);
        if (LogFault())
            AsiLog(L"ScriptHookVI: native %016llX faulted", static_cast<unsigned long long>(t_hash));
    }
    return t_result;
}

SHVI_API void keyboardHandlerRegister(ShviKeyboardHandler handler)
{
    if (handler)
        Add(g_keyHandlers, handler);
}

SHVI_API void keyboardHandlerUnregister(ShviKeyboardHandler handler)
{
    Remove(g_keyHandlers, handler);
}

SHVI_API void presentCallbackRegister(ShviPresentCallback cb)
{
    if (!cb)
        return;
    Add(g_presentCallbacks, cb);
    if (g_presentHooked.exchange(true))
        return;
    if (HANDLE thread = CreateThread(nullptr, 0, &PresentWorker, nullptr, 0, nullptr))
        CloseHandle(thread);
}

SHVI_API void presentCallbackUnregister(ShviPresentCallback cb)
{
    Remove(g_presentCallbacks, cb);
}

SHVI_API const struct NodHostBridge* shviGetHostBridge(void)
{
    return ShvUiBridge();
}

SHVI_API int32_t worldGetAllVehicles(ShviGuid* arr, int32_t arrSize)
{
    return WorldEntities(2, arr, arrSize);
}

SHVI_API int32_t worldGetAllPeds(ShviGuid* arr, int32_t arrSize)
{
    return WorldEntities(3, arr, arrSize);
}

SHVI_API int32_t worldGetAllObjects(ShviGuid* arr, int32_t arrSize)
{
    return WorldEntities(4, arr, arrSize);
}

SHVI_API int32_t shviGetPoolLiveCount(uint32_t entityType)
{
    return WorldLiveCount(entityType);
}

SHVI_API shvi_bool_t shviIsWorldPoolReady(void)
{
    return g_ready && WorldPoolsFound();
}

SHVI_API uint32_t shviGetApiVersion(void)
{
    return SHVI_API_VERSION;
}

SHVI_API uint32_t shviGetNativeCount(void)
{
    return g_ready ? static_cast<uint32_t>(NativeCount()) : 0;
}

SHVI_API shvi_bool_t shviIsNativeAvailable(uint64_t hash)
{
    return g_ready && NativeHandler(hash);
}

SHVI_API uint64_t shviGetTickCount(void)
{
    return g_frames;
}

SHVI_API uint32_t shviGetFrameTag(void)
{
    return static_cast<uint32_t>(g_frames);
}

SHVI_API shvi_bool_t shviIsReady(void)
{
    return g_ready;
}

SHVI_API shvi_bool_t shviIsShuttingDown(void)
{
    return g_unloading;
}

SHVI_API void shviReloadPlugins(void)
{
    ShvReload();
}

SHVI_API void shviRequestUnload(void)
{
    ShvUnload();
}

SHVI_API void shviDisableAllControls(uint32_t durationMs)
{
    DisableAllControls(durationMs);
}

SHVI_API void shviClearAllControlLocks(void)
{
    ClearControlLocks();
}

SHVI_API shvi_bool_t shviGetRenderViewProj(float outMat4x4[16])
{
    return RenderViewProjection(outMat4x4);
}

SHVI_API shvi_bool_t shviGetRenderCamFrame(float outMat4x4[16], float* outFovDeg)
{
    return RenderCameraFrame(outMat4x4, outFovDeg);
}

SHVI_API shvi_bool_t shviSetEntityMaskLayerColor(int32_t layer, float r, float g, float b, float a, float intensity, float weight)
{
    return SetEntityMaskColor(layer, r, g, b, a, intensity, weight);
}

SHVI_API void shviLog(const char* text)
{
    if (text)
        AsiLog(L"ScriptHookVI script: %hs", text);
}
}
