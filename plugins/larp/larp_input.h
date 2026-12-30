#pragma once

#include <windows.h>

#include <cstdint>
#include <string>

// The console's keyboard, read by polling the keys' state while the game window has the focus. larp hands the game its
// keys through raw input with the classic key messages turned off, so there are none to read; polling needs no hook,
// so it leaves the game window, and every other mod's hooks on it, alone. The keys still reach the game: while the
// console is open it keeps them from acting by disabling the game's controls (larp_console).

// Every look at the keys goes through here. Windows tells of a press shorter than the time between two looks only once,
// to whoever looks first, and our own worker looks every few milliseconds. So each look's find is kept, and nobody
// misses a press because somebody else looked before.

// Whether `vk` is down now.
bool KeyDown(int vk);

// Whether a window of this process has the focus.
bool GameFocused();

// What a listener finds a key doing: down now, pressed since the listener's last look (however short that was), and
// repeated by Windows since then while it is held.
struct KeyLook
{
    bool down;
    bool pressed;
    bool repeated;
};

// Somebody who follows the keys. Only presses and repeats meant for the game are told, none made in another window or
// taken by the console, and each listener is told of each of them once.
class KeyListener
{
public:
    KeyLook Look(int vk);
    // What was pressed until now isn't for this listener.
    void Forget();

private:
    uint32_t m_presses[256] = {};
    uint32_t m_repeats[256] = {};
};

// From now on we answer when `module` asks GetAsyncKeyState, so it hears of short presses, and no longer uses up what
// Windows tells only once. Nothing changes for one that doesn't import it.
void AnswerForKeys(HMODULE module);

// Starts the worker that watches the keys of `window`. False (with `problem`) when it could not start.
bool StartInput(HWND window, std::wstring& problem);

// Called on the input worker for every key pressed: its virtual key, the text it types under the game window's keyboard
// layout (empty while typing is off, and for keys that type nothing), and whether it is an auto-repeat.
void SetKeyHandler(void (*onKey)(UINT vk, const std::wstring& text, bool repeat));

// While on, keys repeat when held and say what they type.
void SetTyping(bool typing);
