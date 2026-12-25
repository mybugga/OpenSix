#pragma once

#include <windows.h>

#include <cstdint>
#include <string>
#include <string_view>
#include <vector>

// The console's text handling, kept apart from the game so it can be tested on its own (tests/console_test.cpp).

// A typed line split into commands at each ';' outside double quotes, each trimmed; empty ones dropped.
std::vector<std::wstring> SplitCommands(std::wstring_view line);
// A text's lines, without their line ends.
std::vector<std::wstring> SplitLines(std::wstring_view text);
// A command split into words at spaces; "double quotes" keep spaces in a word and are removed.
std::vector<std::wstring> SplitWords(std::wstring_view command);
// A word quoted when it needs to be (spaces, ';' or quotes inside), to write it back as SplitWords reads it.
std::wstring QuoteWord(const std::wstring& word);

// Key names as console.ini and bind write them (the same table as OpenSix's Gta6Console): F1-F24, A-Z, 0-9,
// NUMPAD0-NUMPAD9, TILDE, INSERT, DELETE, HOME, END, PAGEUP, PAGEDOWN, UP, DOWN, LEFT, RIGHT, PAUSE, SCROLLLOCK,
// MULTIPLY, ADD, SUBTRACT, DIVIDE, DECIMAL. Any case. 0 for a name that isn't one.
UINT KeyFromName(std::wstring_view name);
// The name of a virtual key in that table, or empty.
std::wstring KeyName(UINT vk);

// What console.ini sets: "key = F8" opens the console with F8, "key = off" (or no key line, or no file) leaves it out.
// Lines starting with ';' or '#' are comments.
UINT ConsoleKeyFromSettings(std::string_view utf8);

// The candidates that start with `typed`, any case, sorted and without duplicates.
std::vector<std::wstring> Matches(std::wstring_view typed, const std::vector<std::wstring>& candidates);
// The longest start all of `words` share, any case (spelled as the first).
std::wstring CommonStart(const std::vector<std::wstring>& words);

// Reads a word that is a number and nothing else.
bool ParseFloat(const std::wstring& word, float& value);
// The same for a whole number, decimal or hex after 0x.
bool ParseBits(const std::wstring& word, uint64_t& value);

std::wstring Lower(std::wstring_view text);
bool SameText(std::wstring_view a, std::wstring_view b);
std::wstring FromUtf8(std::string_view text);
std::string ToUtf8(std::wstring_view text);
