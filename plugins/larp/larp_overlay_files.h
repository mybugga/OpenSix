#pragma once

#include <string>
#include <vector>

// Changed data the game reads straight from the files it lies in (mod packages, mods\opensix\pieces): the plugin makes a
// game archive look as if that data stood in it, between the archive's own data and its trailer. Manifest lines:
//   archive <archive> <size> <mark>                       the version of the archive the data is for (Rpf9Overlay.MarkOf)
//   source <file> <size>                                  a file the owner's data lies in, and the size it must have
//   data <archive> <place> <length> <file> <offset>       bytes of it that stand at <place> in the archive
// Files are relative to mods\opensix, archives to the game folder; no spaces; numbers are hex. A data line's file can be "-",
// the archive itself: a part of it shown a second time, near data that a resource's record couldn't reach from its old place.
//
// Loose files of the game (texture databases) that mods change are put together from parts, in order, by
// mods\opensix\textures.txt:
//   file <file> <size> <mark>                             one of the game's, and the version it must be (Gta6LooseFile.MarkOf)
//   part <piece> <offset> <length>                        bytes of a file in mods\opensix\textures, or ("-") of the game's
//
// Call after StartModsRedirect and before the process opens any archive. Gives the manifests that can be used: one whose
// data is missing, changed or for another version of the archive is reported and left out whole, so no entry points at
// nothing.
std::vector<std::wstring> StartOverlayFiles(const std::wstring& game, const std::vector<std::wstring>& manifests);
