#pragma once

#include <string>
#include <vector>

// What the user sees when the GTA VI plugin can't do its job: every problem goes to the mods log, to
// <logs>\opensix-status.txt (which OpenSix reads), and once the start-up checks are done, into one message box.

// Remembers where the logs go. Call first, from DllMain.
void StatusInit(const std::wstring& logs);

// A value for the status file ("game_dir", "build", ...). Rewrites the file.
void StatusSet(const wchar_t* key, const std::wstring& value);

// A problem the user has to fix, in plain words. Logged, written to the status file, and shown in the message box
// when it is reported before the start-up checks end.
void StatusProblem(const wchar_t* format, ...);

// The values and problems so far, one "key: value" or "problem: ..." line each.
std::vector<std::wstring> StatusLines();

// A start-up check that will report back (StatusDone) before the message box may show.
void StatusExpect();
void StatusDone();

// Starts the worker that waits for the expected checks (at most two minutes), then shows the problems, if any.
// Safe to call from DllMain.
void StartStatusReport();
