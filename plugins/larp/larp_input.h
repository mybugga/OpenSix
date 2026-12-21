#pragma once

#include <windows.h>

#include <string>

// The console's keyboard, read by polling the keys' state while the game window has the focus. larp hands the game its
// keys through raw input with the classic key messages turned off, so there are none to read; polling needs no hook,
// so it leaves the game window, and every other mod's hooks on it, alone. The keys still reach the game: while the
// console is open it keeps them from acting by disabling the game's controls (larp_console).

// Starts the worker that watches the keys of `window`. False (with `problem`) when it could not start.
bool StartInput(HWND window, std::wstring& problem);

// Called on the input worker for every key pressed: its virtual key, the text it types under the game window's keyboard
// layout (empty while typing is off, and for keys that type nothing), and whether it is an auto-repeat.
void SetKeyHandler(void (*onKey)(UINT vk, const std::wstring& text, bool repeat));

// While on, keys repeat when held and say what they type.
void SetTyping(bool typing);
