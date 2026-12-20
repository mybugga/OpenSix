#pragma once

#include <string>
#include <vector>

// The text manifests OpenSix writes into the mods folder (opensix\redirects\*.txt, opensix\vehicles.txt), read the same
// way by every part of the plugin, with lines that can't be used reported by file and line number.

struct ManifestLine
{
    int number;        // from 1
    std::string text;  // without leading blanks and the line break
};

// The file's lines; none when it is missing. A UTF-16 file (Notepad's "Unicode") is reported as a problem and read as
// empty. A UTF-8 byte order mark is skipped.
std::vector<ManifestLine> ReadManifest(const std::wstring& path);

// A line the plugin had to skip: logged with its file, number and text. The first one of each file also becomes a
// problem the user is shown (larp_status).
void ReportBadLine(const wchar_t* what, const std::wstring& path, const ManifestLine& line);
