#pragma once

#include <windows.h>

#include <functional>
#include <string>

// The modules of larp's process. larp maps the game, and the title's own DLLs, as modules whose names start with
// "larp-image-".

// A module's file name, without its folder; empty when it can't be read.
std::wstring ModuleName(HMODULE module);

// The first loaded module `match` accepts (given the module and its file name), or null.
HMODULE FindModule(const std::function<bool(HMODULE module, const std::wstring& name)>& match);

// Whether a module's file name is that of an image larp mapped ("larp-image-...").
bool IsLarpImageName(const std::wstring& name);
