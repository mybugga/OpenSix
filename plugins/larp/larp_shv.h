#pragma once

#include <string>
#include <vector>

// ScriptHookVI scripts under larp (larp_shv.cpp), for the console.

// Whether scripts run, and each plugin that uses ScriptHookVI with its scripts.
std::vector<std::wstring> ShvStatus();
// Unloads the plugins that use ScriptHookVI and loads every plugin of the asi folder that isn't loaded (rebuilt ones,
// new ones). Done on a thread of its own; the outcome goes to the mods log.
void ShvReload();
// Unloads the plugins that use ScriptHookVI and stops running scripts, until ShvReload.
void ShvUnload();
