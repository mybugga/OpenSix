#pragma once

#include <windows.h>

#include <string>
#include <utility>
#include <vector>

// The in-game console: a panel that drops over the top of the game on a key OpenSix sets (console.ini in
// <game>\mods\opensix\console), with a command line, history, Tab completion, binds, aliases and command files. Its
// commands are in larp_commands.

// Reads console.ini and, when it names a key, starts a worker that waits for the game and the ASI plugins, then puts
// the script, overlay and keyboard hooks in. With no key (or OPENSIX_NO_CONSOLE set) nothing is hooked at all. Safe to
// call from DllMain.
void StartConsole(const std::wstring& game, const std::wstring& logs);

// How a line is drawn. Group and Usage lines are two columns split at a tab: a group name in the accent colour and
// its commands, or a command's use and what it does.
enum class Tone
{
    Text,
    Echo,
    Good,
    Error,
    Log,
    Dim,
    Group,
    Usage,
};

bool ConsoleOpen();
// Whether the keyboard is the console's: it is open, or closed only just now and its last key may still be down.
bool ConsoleHasKeys();

// A line in the console. Safe from any thread.
void ConsolePrint(Tone tone, const wchar_t* format, ...);
void ConsoleClear();

// Runs a line as typed: commands split at ';', aliases expanded. Safe from any thread.
void ConsoleRun(const std::wstring& line);
// Runs the commands in a file of the console folder, one line each ('#' starts a comment). False when it can't be read.
bool ConsoleExec(const std::wstring& name);

// Puts a text on the clipboard.
void CopyText(const std::wstring& text);

std::wstring ConsoleFolder();
std::wstring ConsoleGameFolder();
std::wstring ConsoleLogsFolder();

// Whether commands that use the game can run now; `why` says what isn't ready.
bool GameReady(std::wstring& why);
// The same for a command, which prints why not.
inline bool GameNow()
{
    std::wstring why;
    if (GameReady(why))
        return true;
    ConsolePrint(Tone::Error, L"That needs the game, which isn't ready: %s.", why.c_str());
    return false;
}

// Binds (a key runs a command line while the console is closed) and aliases (a name runs a command line). An empty
// line removes one. Binds are saved to binds.cfg.
void SetBind(UINT vk, const std::wstring& line);
std::vector<std::pair<UINT, std::wstring>> ConsoleBinds();
void SetAlias(const std::wstring& name, const std::wstring& line);
std::vector<std::pair<std::wstring, std::wstring>> ConsoleAliases();
std::vector<std::wstring> ConsoleHistory();
// The loader's log lines since the console started, newest last.
std::vector<std::wstring> ConsoleLogLines();
