<p align="center">
  <img src="src/OpenSix.App/Assets/Logo.png" alt="OpenSix" width="420">
</p>

<p align="center">
  <b>An open-source, OpenIV-style modding toolkit and mod loader for Rockstar's RAGE-engine games.</b><br>
  Browse, view, extract and edit the archives of GTA VI, GTA V, GTA IV, Red Dead Redemption 2 and Max Payne 3.
</p>

<p align="center">
  <a href="https://github.com/mybugga/OpenSix/actions/workflows/build.yml"><img src="https://github.com/mybugga/OpenSix/actions/workflows/build.yml/badge.svg" alt="Build"></a>
  <a href="https://github.com/mybugga/OpenSix/releases/latest"><img src="https://img.shields.io/github/v/release/mybugga/OpenSix?include_prereleases&label=download" alt="Download"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-GPL--3.0-blue" alt="GPL-3.0 licence"></a>
  <img src="https://img.shields.io/badge/platform-Windows%20x64-0078D6" alt="Windows x64">
  <img src="https://img.shields.io/badge/.NET-10-512BD4" alt=".NET 10">
</p>

![OpenSix browsing a GTA VI vehicle archive](docs/images/browser-gta6.png)

**Using OpenSix?** Start with the [user guide](docs/user-guide/README.md): getting started, the "mods" folder and
the GTA VI mod loader, troubleshooting, and the command line.

## What it is

OpenSix is a desktop app for Windows that opens the archives Rockstar's RAGE-engine games ship with (RPF, IMG) and the
files inside them: models, textures, animations, audio, text tables and metadata. It works the way OpenIV does: a
folder tree and file list over the game folder, read-only by default, an **Edit mode** for changing archives in place,
a **mods folder** so the original game files stay untouched, an **ASI manager** and an **`.oiv` package installer**.
For GTA VI it also comes with the **OpenSix mod loader**, which loads the mods folder, ASI plugins, addon peds and
addon vehicles.

It is written from scratch in C# (.NET 10, WPF) with small C++ game plugins. It ships no game files and no encryption
keys: everything is read from your own copy of the game.

## Previews

| | |
|---|---|
| ![A GTA VI car in the model viewer](docs/images/model-viewer-gta6.png) | ![Jason playing a melee clip in the animation previewer](docs/images/animation-previewer-gta6.png) |
| Model viewer: a GTA VI car with its interior, LODs, skeleton and bounds | Animation previewer: GTA VI clips play on a matching, textured model |
| ![GTA VI map blips in the texture viewer](docs/images/texture-viewer-gta6.png) | ![A GTA VI sound bank in the audio player](docs/images/audio-player-gta6.png) |
| Texture viewer: list or grid, mip levels, export and replace | Audio player: GTA VI sound banks, with WAV export |
| ![GTA VI metadata in the text viewer](docs/images/text-viewer-gta6.png) | ![The GTA VI mods and asi folders](docs/images/mods-folder-gta6.png) |
| Text and metadata editor: GTA VI PSO as XML, with folding and search | Mods folder: edited copies, addon peds and vehicles, and ASI plugins, loaded by the OpenSix mod loader |

## Supported games

| Game | Platform | Archives | What works |
|---|---|---|---|
| GTA V Legacy and Enhanced | PC | RPF7 (NG, AES, open) | Browse, search, extract, **edit and rebuild archives**, mods folder, ASI loader, `.oiv` packages, texture/model/collision/audio/text/meta viewers, openFormats import and export |
| GTA V | PS3, Xbox 360, PS4 | RPF7 | Browse and extract (with your own console keys), console textures and models |
| Red Dead Redemption 2 | PC | RPF8 | Browse nested archives, search, extract; textures, audio, metadata and YLDB text tables |
| GTA IV / Episodes from Liberty City | PC | IMG3, RPF2, RPF3 | Browse, search, extract, edit; GXT text, textures, models, animations, collisions, `.oiv` 1.x packages |
| Max Payne 3 | PC | RPF4 | Browse, search, extract, edit; textures, models, audio, text |
| GTA VI | Xbox Series | RPF9 | Browsing and extraction, viewers for some formats; experimental: mods folder, in-place archive editing, GTA V model import |

The [feature checklist](docs/FEATURES.md) lists, item by item, what is done and what is still missing for each game.

## Features

- **Archive browser** with a folder tree, file list, address bar, back/forward history, favorites and recent archives.
  Nested archives open like folders. Global search looks through every archive of the game.
- **Edit mode** for GTA V, GTA IV and Max Payne 3 archives: add, replace, rename and delete files, create folders,
  rebuild and defragment archives. Edited GTA V archives keep their encryption, so the unmodified game reads them.
- **Mods folder** support: copy archives to `<game>\mods` and edit the copies; the game loads them through the OpenSix
  plugin while the originals stay untouched.
- **ASI Manager**: installs OpenSix's own open-source ASI loader (`dinput8.dll` for GTA V Legacy, `version.dll` for
  GTA V Enhanced) and `OpenSix.asi`, which redirects archive loads to the mods folder.
- **Experimental**: a "mods" folder and in-place archive editing for GTA VI (Xbox Series) archives, a plugin for the
  larp runner (`xinput1_4.dll`, in the download and as its own `OpenSix-GTA6-Mod-Loader` zip) that reads the `mods`
  folder, loads `*.asi` plugins from the game's `asi` folder, adds addon peds and vehicles and can add an in-game
  console, a model porter for GTA V peds and any model file, rigged or not (**Tools > Port Model to GTA VI**,
  **Tools > Import GTA V Ped**), a vehicle porter (beta, **Tools > Port Vehicle to GTA VI**), an animation importer
  (**Tools > Import Animations to GTA VI**: FBX, glTF, BVH, Unreal PSA or GTA V clips onto Jason or Lucia, previewed
  before install) and addon sounds (**Tools > Addon Sounds for GTA VI**). Each tool previews its result first.
  Results in game are experimental.
- **GTA VI mod packages** (`.o6mod`): one file that installs with a double-click and uninstalls again, made with
  **Tools > GTA VI package builder** and listed in **Tools > Installed GTA VI packages**.
- **Package installer** for `.oiv` packages (format 2.x for GTA V, 1.x for GTA IV, EFLC and Max Payne 3), with
  pre-flight checks and an installation log.
- **Viewers and editors**
  - Textures: preview, mip levels, alpha, export to DDS/PNG/BMP/JPEG, replace and add textures.
  - Models, fragments and drawable dictionaries with LODs, skeletons, bounds and embedded textures; collisions and
    navmeshes.
  - Animations: clip dictionaries and vehicle animations play on a matching model.
  - Audio: AWC playback and WAV export.
  - Text: XML, meta, PSO and RBF metadata as editable XML, GXT/GXT2/YLDB text tables, script disassembly, with syntax
    highlighting and search.
- **openFormats** import and export (ODR, ODD, OFT, OTD, OBN, OAC, OXT and more) for working with 3D and texture tools.
- **Command-line tool** (`opensix.exe`, in the download) for listing, extracting, converting and editing files in
  scripts; see the [command-line guide](docs/user-guide/cli.md).
- Light and dark themes, and an interface in 17 languages.

## Download

Every push to `main` is built by [GitHub Actions](https://github.com/mybugga/OpenSix/actions/workflows/build.yml).
Tagged versions are published on the [Releases](https://github.com/mybugga/OpenSix/releases) page as a zip. The game
loaders are also there on their own: `OpenSix-ASI-Loader-GTAV-<version>.zip` (GTA V) and
`OpenSix-GTA6-Mod-Loader-<version>.zip` (GTA VI through larp: mods folder, ASI plugins, addon peds and
vehicles).

1. Download `OpenSix-<version>-win-x64.zip` from the latest release, or the `OpenSix-...-win-x64` artifact of the
   newest successful build on the Actions tab (you need to be signed in to GitHub to download artifacts).
2. Unzip it anywhere and run `OpenSix.App.exe`. The build is self-contained: no .NET install is needed.
3. Pick your game in the game picker. OpenSix looks for installed games itself, or you can choose the game folder.

Nothing is installed; settings, key files and name lists are kept in `%LOCALAPPDATA%\OpenSix`.

## Game keys

Most RAGE archives are encrypted. **OpenSix contains no keys and no game data.** The source only holds SHA-256
fingerprints, which identify the right key without revealing it. The keys are found in, or imported from, files you
already have:

- **GTA V**: the AES key is found in your own `GTA5.exe`; the remaining NG key material is imported once with
  **Tools > Import keys**.
- **GTA IV, EFLC and Max Payne 3**: the key is found in the game's own executable.
- **RDR2**: imported with **Import keys** from a compatible key file.
- **GTA V console archives**: AES keys you supply.
- **GTA VI**: found in the game's own executable.

File names that the archives store only as hashes are resolved from your own game files and cached locally. For GTA VI,
the name lists (archive paths, bone names, built-in script methods) are built in the background from your own game
files when the game is selected, and **Tools > Rebuild GTA VI name lists** builds them again. OpenSix ships no names.

## Building from source

Requirements: Windows, the [.NET 10 SDK](https://dotnet.microsoft.com/download), and Visual Studio 2022 or later with
the *Desktop development with C++* workload and CMake (for the game plugins).

```powershell
# 1. Game plugins (ASI loader, OpenSix.asi) and the xmem.dll helper, built with CMake + MSVC
cmake -S plugins -B artifacts/plugins-build -A x64
cmake --build artifacts/plugins-build --config Release
powershell -File plugins/tests/run.ps1          # optional: plugin tests

# 2. The app, the command-line tool and the tests
dotnet build OpenSix.slnx -c Release
dotnet test tests/OpenSix.Core.Tests -c Release

# 3. A self-contained build in artifacts/publish/OpenSix
dotnet publish src/OpenSix.App/OpenSix.App.csproj -c Release -r win-x64 --self-contained true -o artifacts/publish/OpenSix
```

The app also builds without step 1; it then has no ASI plugins to install.

Tests that need real game files skip themselves unless you point them at a game folder with environment variables:
`OPENSIX_GTAV_LEGACY`, `OPENSIX_RDR2`, `OPENSIX_GTA6` (plus `OPENSIX_GTA6_KEYS`, `OPENSIX_RDR2_KEYS` for key files).
Set `OPENSIX_DATA_FOLDER` to a scratch folder to keep test or development runs away from your real settings.

### Project layout

```
src/OpenSix.Core        Formats, crypto and archive I/O (no UI)
src/OpenSix.App         WPF desktop app
src/OpenSix.Cli         Command-line tool (opensix.exe)
tests/OpenSix.Core.Tests
plugins/                C++ game plugins: GTA V ASI loader, OpenSix.asi (mods folder), GTA VI mod loader, xmem.dll
docs/user-guide/        The user guide
docs/                   Feature checklist, release notes, licences and screenshots
```

### Releases

Push a tag such as `v1.0.0`. The [Build workflow](.github/workflows/build.yml) builds the plugins and the app, runs the
tests and publishes `OpenSix-1.0.0-win-x64.zip` and the two loader zips as a GitHub release.

## Clean-room policy

OpenSix is **not** derived from OpenIV's code:

1. No decompiled or disassembled code from OpenIV, or from any other closed-source tool, is committed.
2. File formats are implemented from the game files themselves, public documentation and open-source projects with
   compatible licences.
3. Matching OpenIV's *behaviour and UI* is fine; copying its code or assets (icons, images) is not.
4. No game encryption keys or game files are stored in this repository.

## Licence

OpenSix is released under the [GNU General Public License v3.0](LICENSE) (GPL-3.0), since version 0.5.0; earlier
versions were released under the MIT licence. Third-party code and libraries keep their own licences; see
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Credits

OpenSix builds on the work of others: [forge9](https://github.com/nineforge0/forge9) (RPF9 reading),
[bcdec](https://github.com/iOrange/bcdec) (block texture decoding), [MinHook](https://github.com/TsudaKageyu/minhook),
[AvalonEdit](https://github.com/icsharpcode/AvalonEdit), [NLayer](https://github.com/naudio/NLayer),
[NVorbis](https://github.com/NVorbis/NVorbis), [Concentus](https://github.com/lostromb/concentus) and
[PCRE.NET](https://github.com/ltrzesniewski/pcre-net). The GTA VI animation importer's retargeting, clip encoding and
Unreal PSA reading are ported from the GTA-6-Webshooters converter (GPL-3.0), and the model porter's auto-rigger
from [VicePeds](https://github.com/FrosttysBots/VicePeds) (MIT). GTA V `.ysc` decompilation uses your own copy of njames93's
[GTA V Script Decompiler](https://github.com/njames93/GTA-V-Script-Decompiler); it is not bundled.

## Disclaimer

OpenSix is an unofficial fan project. It is **not affiliated with, endorsed by or sponsored by Rockstar Games or
Take-Two Interactive**, nor by OpenIV or its authors (New Technology Studio). Grand Theft Auto, Red Dead Redemption,
Max Payne and their logos are trademarks of Take-Two Interactive Software. The game artwork shown in the screenshots
and game picker belongs to its owners.

OpenSix does not include any game files. **You need your own, legally owned copy of each game**, and you should use
OpenSix only with it, and only in single-player. Modding online modes can get your account banned. Back up your game
files before editing them. The software is provided as is, without warranty.
