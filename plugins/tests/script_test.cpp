// Tests when the plugin's work gets its turn (larp/larp_script.cpp) in a made-up game: scripts that call the two player
// natives, directly and through other mods' hooks on top of the plugin's (other_mod.dll), and those mods calling them from
// their own code.
#include "../larp/larp_script.h"

#include <windows.h>

#include <cstdio>
#include <string>

#include "../larp/larp_natives.h"

namespace
{
using Handler = void (*)(void* context);

int g_failures;
int g_turns;
bool g_inScript = true;
volatile int g_asked;
int g_updates;
int g_context;

void Check(const char* name, bool condition)
{
    std::printf("%s %s\n", condition ? "ok  " : "FAIL", name);
    if (!condition)
        g_failures++;
}

__declspec(noinline) void GetPlayerPed(void*)
{
    g_asked = g_asked + 1;
}

__declspec(noinline) void PlayerPedId(void*)
{
    g_asked = g_asked + 100;
}

// How the game's scripts reach their natives; a mod may put itself there.
Handler g_natives[] = {GetPlayerPed, PlayerPedId};

__declspec(noinline) void UpdateScripts(void*)
{
    g_updates++;
}

void (*volatile g_update)(void*) = UpdateScripts;

__declspec(noinline) void Script(int native, int times)
{
    for (int i = 0; i < times; i++)
        g_natives[native](&g_context);
}

// The turns our work gets in one frame in which a script asks for the player.
int Frame(int native, int times = 1)
{
    int before = g_turns;
    Script(native, times);
    g_update(nullptr);
    return g_turns - before;
}

struct Mod
{
    explicit Mod(const wchar_t* file) : module(LoadLibraryW(file)) {}
    template <class F>
    F Find(const char* name) const { return module ? reinterpret_cast<F>(GetProcAddress(module, name)) : nullptr; }

    HMODULE module;
    void (*hookOnTop)(Handler*) = Find<void (*)(Handler*)>("HookOnTop");
    void (*askItself)(bool) = Find<void (*)(bool)>("AskItself");
    void (*askFromOwnThread)(void*) = Find<void (*)(void*)>("AskFromOwnThread");
};
} // namespace

// What the plugin's natives are here.
bool NativesInit(std::wstring&) { return true; }
uint8_t* GameBase() { return reinterpret_cast<uint8_t*>(GetModuleHandleW(nullptr)); }
size_t GameSize()
{
    uint8_t* base = GameBase();
    return reinterpret_cast<IMAGE_NT_HEADERS*>(base + reinterpret_cast<IMAGE_DOS_HEADER*>(base)->e_lfanew)->OptionalHeader.SizeOfImage;
}
uint8_t* ScanImage(const char*) { return reinterpret_cast<uint8_t*>(&UpdateScripts); }
void* NativeHandler(uint64_t hash) { return reinterpret_cast<void*>(hash == 0x2DFE46C8D8A0DAA1ull ? &GetPlayerPed : &PlayerPedId); }
bool InGameScript() { return g_inScript; }
ScriptCaller::ScriptCaller() {}
ScriptCaller::~ScriptCaller() {}

int wmain(int, wchar_t** arguments)
{
    std::wstring folder = arguments[0];
    SetCurrentDirectoryW(folder.substr(0, folder.find_last_of(L"\\/") + 1).c_str());
    std::wstring problem;
    Check("scripts: the hooks go in", StartGameScripts(problem) && problem.empty());
    AddFrameWork([] { g_turns++; });
    g_update(nullptr);

    Check("scripts: a turn when a script asks for the player", Frame(0) == 1 && Frame(1) == 1);
    Check("scripts: one turn a frame", Frame(0, 5) == 1 && Frame(1, 5) == 1);
    g_inScript = false;
    Check("scripts: no turn outside a script", Frame(0) == 0);
    g_inScript = true;

    Mod first(L"other_mod.dll");
    CopyFileW(L"other_mod.dll", L"other_mod_2.dll", FALSE);
    Mod second(L"other_mod_2.dll");
    Check("scripts: the other mods are there", first.hookOnTop && second.hookOnTop && first.module != second.module);
    if (g_failures)
        return 1;

    first.hookOnTop(&g_natives[0]);
    int asked = g_asked;
    Check("scripts: a turn through another mod's hook", Frame(0) == 1 && Frame(0, 5) == 1 && g_asked == asked + 6);
    first.askItself(true);
    Check("scripts: no turn when the mod asks by itself", Frame(0) == 0);
    Check("scripts: the turn comes with the game's own call", (Script(0, 3), Frame(1)) == 1);
    first.askItself(false);
    int turns = g_turns;
    first.askFromOwnThread(&g_context);
    Check("scripts: no turn on the mod's own thread", g_turns == turns);
    second.hookOnTop(&g_natives[0]);
    Check("scripts: a turn through two mods' hooks", Frame(0) == 1);
    first.askItself(true);
    Check("scripts: no turn when one of the two asks by itself", Frame(0) == 0);
    std::printf(g_failures ? "%d failed\n" : "all passed\n", g_failures);
    return g_failures ? 1 : 0;
}
