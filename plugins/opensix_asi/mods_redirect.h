#pragma once

#include <windows.h>

#include <string>

// Hooks the Windows file functions so that plain reads and attribute queries of <root>\<path> use
// <root>\mods\<path> when that file exists. With archivesOnly, only paths containing ".rpf" are redirected (GTA V's
// loose files never are). The log is written to logPath. Returns false when the hooks could not be enabled.
bool StartModsRedirect(const std::wstring& root, const std::wstring& logPath, const wchar_t* title, bool archivesOnly);

// Opens the log ahead of StartModsRedirect, so what happens before the redirect starts is logged too.
void OpenModsLog(const std::wstring& logPath);

// Appends a line to the log StartModsRedirect opened. Safe from any thread; a no-op when the log was not opened.
void ModsLogLine(const wchar_t* format, ...);
// Also hands every line written to the log (without its time stamp) to `sink`, on the thread that logs it.
void SetModsLogSink(void (*sink)(const wchar_t* line));

// Tells of every read-only open and attribute query of a file of the game folder, by its path there, whether or not the
// mods copy answered it: `opened` gets the new handle, `described` may change what the caller is told.
void SetModsFileSinks(void (*opened)(HANDLE handle, const wchar_t* relative),
    void (*described)(const wchar_t* relative, WIN32_FILE_ATTRIBUTE_DATA* data));

// Enables a per-read tracer: each time the process opens a path containing nameFragment and reads from it,
// logs the file handle, offset, size and the first few bytes of the read to tracePath. Call after
// StartModsRedirect so the CreateFile* hooks are already installed. Returns false when hooks are missing.
bool StartReadTrace(const std::wstring& nameFragment, const std::wstring& tracePath);
