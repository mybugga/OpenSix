#pragma once

#include <string>

// Research aid, off unless <path> (mods\opensix\dev\watch.txt) exists: its first line is a 64-bit model hash (hex). Watches
// that model's shard of the game's model directory (image+0x76D5CD0, the table IS_MODEL_IN_CDIMAGE reads) for writes
// with a hardware breakpoint on every thread, and logs who writes there (registers and the unwound call stack) to the
// mods log: what registers a model, found from inside the process (a debugger stalls larp, which traps constantly to
// emulate Xbox instructions).
void StartModelWatch(const std::wstring& path);

// Research aid: watches writes to the 4 bytes at <address> from now on (the calling thread at once, through an exception
// the handler answers by setting its debug registers; every other thread from a worker), logging each writer with its
// call stack to the mods log as <label>. Only the first call does anything.
void WatchWrites(void* address, const wchar_t* label);
