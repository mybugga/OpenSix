#pragma once

#include <string>
#include <utility>
#include <vector>

// The console's commands (one table in larp_commands.cpp; the ones that use the game are in larp_game_commands.cpp).

// Runs one command: its words, the first its name. False when there is no command by that name.
bool RunCommand(const std::vector<std::wstring>& words);
std::vector<std::wstring> CommandNames();
// What Tab offers for the word being typed, after `before` (the command's name and the words already typed).
std::vector<std::wstring> CompletionsFor(const std::vector<std::wstring>& before);

// What shows under the command line as it is typed.
struct Hints
{
    // While the command's name is typed: the commands it can be, each with its use and what it does.
    std::vector<std::pair<std::wstring, std::wstring>> commands;
    // Once it is known: its use, the part of it the word at the caret fills, and what it does.
    std::wstring usage;
    size_t argumentFrom = 0;
    size_t argumentLength = 0;
    std::wstring help;
    // What the word at the caret can be (the first few, `total` in all), and which of them are installed addons.
    std::vector<std::pair<std::wstring, bool>> choices;
    size_t total = 0;
    // A word nothing matches.
    std::wstring note;
    // The rest of the first match, after what is typed (shown faint after the caret).
    std::wstring rest;
};

// The hints for a line being typed: `before` the words before the caret, `typed` the word at it.
Hints HintsFor(const std::vector<std::wstring>& before, const std::wstring& typed);
