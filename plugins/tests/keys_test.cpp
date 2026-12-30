// Tests how presses are kept for everybody who follows the keys (larp/larp_input.cpp), on a made-up keyboard. Prints
// "ok"/"FAIL" lines for run.ps1 and exits non-zero on a failure.
#include <windows.h>

#include <cstdio>

namespace
{
constexpr int kKey = 'E';
bool g_down, g_sinceLast, g_focused = true, g_console;
ULONGLONG g_now = 5000;

// As Windows' own: the low bit is told once, to whoever asks first.
SHORT MadeUpKeyState(int vk)
{
    if (vk != kKey)
        return 0;
    SHORT state = static_cast<SHORT>((g_down ? 0x8000 : 0) | (g_sinceLast ? 1 : 0));
    g_sinceLast = false;
    return state;
}

HWND MadeUpFront()
{
    return reinterpret_cast<HWND>(1);
}

DWORD MadeUpOwner(HWND, DWORD* process)
{
    *process = g_focused ? GetCurrentProcessId() : 0;
    return 1;
}

ULONGLONG MadeUpTime()
{
    return g_now;
}
} // namespace

#define GetAsyncKeyState MadeUpKeyState
#define GetForegroundWindow MadeUpFront
#define GetWindowThreadProcessId MadeUpOwner
#define GetTickCount64 MadeUpTime
#include "../larp/larp_input.cpp"

bool ConsoleHasKeys()
{
    return g_console;
}

namespace
{
int g_failures;

void Check(const char* name, bool condition)
{
    std::printf("%s %s\n", condition ? "ok  " : "FAIL", name);
    if (!condition)
        g_failures++;
}

void Press()
{
    g_down = g_sinceLast = true;
}

// Pressed and let go again between two looks; the worker is the first to look.
void Tap()
{
    Press();
    g_down = false;
    KeyDown(kKey);
}
} // namespace

int main()
{
    KeyListener script, menu;
    Tap();
    KeyLook first = script.Look(kKey), second = script.Look(kKey);
    Check("a press shorter than a frame is told", first.pressed && !first.down);
    Check("it is told once", !second.pressed);
    Check("another listener is told of it too", menu.Look(kKey).pressed);

    Press();
    KeyLook held = script.Look(kKey);
    g_sinceLast = true;
    KeyDown(kKey);
    KeyLook repeated = script.Look(kKey), still = script.Look(kKey);
    Check("a held key is one press", held.down && held.pressed && repeated.down && !repeated.pressed && still.down && !still.pressed);
    Check("its repeats are told apart", !held.repeated && repeated.repeated && !still.repeated);
    g_down = false;
    g_sinceLast = true;
    KeyLook released = script.Look(kKey);
    Check("letting go is no press", !released.down && !released.pressed && !released.repeated);

    g_focused = false;
    Tap();
    g_focused = true;
    Check("a press in another window isn't told", !script.Look(kKey).pressed);
    g_console = true;
    Tap();
    Check("a press in the console isn't told", !script.Look(kKey).pressed);
    Press();
    KeyDown(kKey);
    g_sinceLast = true;
    KeyLook typing = script.Look(kKey);
    Check("nor are the repeats of a key held there", typing.down && !typing.pressed && !typing.repeated);
    g_down = false;
    KeyDown(kKey);
    g_console = false;

    Tap();
    menu.Forget();
    Check("a forgotten press isn't told", !menu.Look(kKey).pressed && script.Look(kKey).pressed);
    Tap();
    g_now += 2000;
    Check("an old press isn't told", !script.Look(kKey).pressed);
    Check("a number that is no key is up", !KeyDown(-1) && !KeyDown(256) && !script.Look(300).down);
    return g_failures ? 1 : 0;
}
