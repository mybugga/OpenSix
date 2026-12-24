#pragma once

#include <windows.h>

#include <vector>

#include "nod_renderer.h"

// ScriptHookVI's menu bridge (NodHostBridge in nod_renderer.h): what ScriptHookVI's own menu, and any script written
// against the bridge, draws and reads its input through, drawn with the console's overlay (larp_overlay).

// The bridge ScriptHookVI's shviGetHostBridge hands out.
const NodHostBridge* ShvUiBridge();

// Drops the UI callbacks whose code lies in `module`, and waits until the render thread is out of every callback, so
// the module can be unloaded.
void ShvUiRemoveOwnedBy(HMODULE module);
// The modules whose UI callbacks are registered.
std::vector<HMODULE> ShvUiOwners();
// Takes the menu's hold of the mouse wheel away, as when it closes.
void ShvUiClose();
