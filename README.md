<p align="center">
  <img src="src/OpenSix.App/Assets/Logo.png" alt="OpenSix" width="420">
</p>

<p align="center">
  <b>An open-source, OpenIV-style modding toolkit and mod loader for Rockstar's RAGE-engine games.</b><br>
  Browse, view, extract and edit the archives of GTA VI, GTA V, GTA IV, Red Dead Redemption 2 and Max Payne 3,<br>
  and bring GTA V vehicles, weapons, clothes, props, peds, models and animations into GTA VI.
</p>

<p align="center">
  <a href="https://opensix.org"><b>opensix.org</b></a>: pictures, films and the download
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
the GTA VI mod loader, the in-game console, troubleshooting, and the command line.

## What it is

OpenSix is a desktop app for Windows that opens the archives Rockstar's RAGE-engine games ship with (RPF, IMG) and the
files inside them: models, textures, animations, audio, text tables and metadata. It works the way OpenIV does: a
folder tree and file list over the game folder, read-only by default, an **Edit mode** for changing archives in place,
a **mods folder** so the original game files stay untouched, an **ASI manager** and an **`.oiv` package installer**.
For GTA VI it also comes with the **OpenSix mod loader**, tools that port GTA V vehicles, weapons, clothes, props, peds
and any 3D model, builders for your own scenes and particle effects, animation and sound import, and `.o6mod` files to
share the result; see [GTA VI modding](#gta-vi-modding).

**New in 0.10:** GTA VI mods and your own changes [no longer copy the game's archives](#change-the-games-files), which took up
to 77 GB each. Changed files stand out in the file list and open beside the original, and everything can be put in again after
a game update. Mod packages say which mod loader they need, and one button updates it. See the
[release notes](docs/release-notes/v0.10.0.md). Since then, OpenSix finds Tequila by itself
([0.10.2](docs/release-notes/v0.10.2.md)), ported cars stay whole after a crash ([0.10.3](docs/release-notes/v0.10.3.md)), and they no
longer replace the game's own cars, which could crash it ([0.10.4](docs/release-notes/v0.10.4.md)).

It is written from scratch in C# (.NET 10, WPF) with small C++ game plugins. It ships no game files and no encryption
keys: everything is read from your own copy of the game.

## Make it with an AI

![Jason climbs a wall: first in the Scene Builder, where an AI makes the scene, then in GTA VI](docs/images/ai-wall-climb.webp)

*"Make Jason climb a wall, and film it with two cameras."* Press **Work with an AI** in the [Scene Builder](#scene-builder)
or the [Particle Builder](#particle-builder) and paste the copied text to an AI that can run commands on your PC, such as
Claude Code. It works in your open window: you see each change as it is made, can change things in between, and can undo
what you don't like. These are recordings of the real windows, with the AI's work sped up, and of the result in the game.

| | |
|---|---|
| ![Jason lifts a car: an AI opens its door and trunk in the Scene Builder, then the scene plays in GTA VI](docs/images/ai-car-lift.webp) | ![An AI makes a blue shock wave in the Particle Builder, then it goes off in GTA VI](docs/images/ai-blue-smash.webp) |
| *"Open the door and the trunk while he lifts the car, and film it from two sides."* | *"Turn the game's punch dust into a big blue shock wave."* |

## New moves and effects

| | | | |
|---|---|---|---|
| ![Jason flies low over a beach in GTA VI](docs/images/action-fly.webp) | ![Lightning runs down an axe Jason holds up under a dark sky](docs/images/action-lightning.webp) | ![Jason lifts a car with a hand gesture and it blows up](docs/images/action-car.webp) | ![Jason dives onto a rooftop and raises an axe](docs/images/action-land.webp) |
| **Flying.** Moves posed in the Scene Builder. | **Lightning.** An effect made in the Particle Builder. | **A car in the air.** A script lifts it, then blows it up. | **A hard landing.** The axe is a 3D model added as a prop. |

Make moves in the [Scene Builder](#scene-builder) and effects in the [Particle Builder](#particle-builder), and add props
from your own 3D models. A script run by the mod loader plays them at the press of a key, and one
[`.o6mod` file](#mod-packages-o6mod) installs it all. Recorded in GTA VI.

## GTA VI modding

GTA VI runs on PC through larp, VODKA or Tequila. The OpenSix mod loader (`xinput1_4.dll`, installed from **Tools > ASI
Manager**) loads the game's `mods` folder, the `*.asi` plugins in its `asi` folder, and what the tools below install.
Each tool shows its result before anything is installed, and everything it installs
can be uninstalled again. These tools are experimental: how a port looks in game varies by model.
[Put a GTA V mod into GTA VI](docs/user-guide/porting.md) goes from the downloaded mod to the game, step by step.

### Change the game's files

Turn on **Edit mode**, select a file in one of GTA VI's archives and choose **Replace**. Only your version is saved, in the mods
folder, and the mod loader gives it to the game in place of its own. A change takes about as much space as the changed file, even
in the 77 GB `levels.rpf`.

- Changed files have an orange name and a dot on their icon, and open beside the game's original.
- **Restore original** takes one back. **Tools > Changed GTA VI files** lists them all.
- After a game update, OpenSix says which changes and mods aren't in the game any more. **Put in again** brings your changes back.
  This was tried with a made-up update, not with a real one yet.
- A mods folder with the full copies that OpenSix 0.9.1 and older made still works. **Tools > Legacy mods folder** converts it and
  gives the space back.

See the [mods guide](docs/user-guide/mods.md#gta-vi-larp).

### Vehicle porter (beta)

**Tools > Port Vehicle to GTA VI** turns a GTA V vehicle (its `.yft` files, their folder, a `dlc.rpf`, or a `.zip`, `.rar` or `.7z`) into an
addon vehicle built on the GTA VI vehicle that fits it best (wheels, seat and steering wheel). Blender bakes its
materials, the preview shows the finished body with its textures, and installed vehicles can be previewed, uninstalled
or saved as a pack to share. Cars, trucks, buses, motorbikes, boats, planes and helicopters have been ported.

| | |
|---|---|
| ![A ported BMW M4 in the vehicle porter's preview](docs/images/vehicle-porter-gta6.png) | ![The ported BMW M4 driving in GTA VI](docs/images/vehicle-port-ingame-drive.jpg) |
| The vehicle porter, previewing a ported BMW M4 | The same M4 on the road in GTA VI |
| ![The ported BMW M4 with its trunk open](docs/images/vehicle-port-ingame-trunk.jpg) | ![The ported BMW M4 with its doors, hood and trunk open](docs/images/vehicle-port-ingame-open.jpg) |
| Trunk, lamps and badges in game | Doors, hood and trunk open on their own hinges |
| ![A ported GMC Sierra beside Jason](docs/images/port-gmc-sierra.jpg) | ![A ported Mercedes S500 beside Jason](docs/images/port-mercedes-s500.jpg) |
| GMC Sierra Denali | Mercedes S500 |
| ![A ported Boeing 747 on the runway](docs/images/port-boeing-747.jpg) | ![A ported AS350 police helicopter](docs/images/port-as350.jpg) |
| Boeing 747 | AS350 helicopter |

### Peds and any 3D model

**Tools > Port Model to GTA VI** ports GTA V peds (their folder, their `.ydd`, `.ytd` and `.yft` files or a `dlc.rpf`) and
any model file: FBX, glTF/GLB, VRM, .blend, OBJ, Collada, USD, 3DS, PLY or STL, rigged or not. A model's own skeleton is
matched to GTA V's by its bone names (Mixamo, Unreal, VRoid, Rigify, Daz, Character Creator, Biped, MMD and more); a
model without one gets a new skeleton with skin weights from the auto-rigger. Ported peds spawn as addon peds.

| | |
|---|---|
| ![CJ from San Andreas beside Jason in GTA VI](docs/images/ped-cj-ingame.jpg) | ![Three peds from GTA V mods on a beach in GTA VI](docs/images/peds-ingame.jpg) |
| CJ beside Jason (ped by EZEKIEL_RN) | Coast guard (Evolution Gaming), state trooper (badass22) and navy officer (Hong Yi Team) |

### Weapons (early)

**Tools > Port Weapon to GTA VI** takes a GTA V weapon mod as you downloaded it (`.zip`, `.rar`, `.7z`, `dlc.rpf` or a
folder). Each weapon comes over as a new one with its own name, weapon wheel slot, pictures, damage, range, clip size and
rate of fire. With GTA V on the same PC it gets its own gunshot too, or you give it one of yours (a WAV file). Mods that
replace a GTA V weapon can be ported as well. The preview shows the model step by step as it is made.

| | |
|---|---|
| ![A ported pistol in the Port Weapon window](docs/images/weapon-porter-gta6.png) | ![Ported weapons in GTA VI's weapon wheel](docs/images/weapon-wheel-ingame.jpg) |
| The Port Weapon window with a finished pistol | Ported weapons in the weapon wheel, with pictures drawn from their own models |
| ![Jason holding a ported shotgun](docs/images/weapon-shotgun-ingame.jpg) | ![Jason holding a candy cane bat](docs/images/weapon-candycane-ingame.jpg) |
| Heavy Shotgun Mk II | Candy Cane Bat |

### Clothes (early)

**Tools > Port Outfit to GTA VI** brings clothes, hair, hats, glasses, masks and bags over in every colour of the mod and
fits them to Jason or Lucia. Wear them as new items with the console (`wear <name>`), or have them replace one of the
game's own garments. Blender isn't needed.

| | |
|---|---|
| ![Ported jeans in the Port Outfit window](docs/images/outfit-porter-gta6.png) | ![Jason in a ported shirt, jeans and sneakers](docs/images/outfit-ingame.jpg) |
| The Port Outfit window with finished jeans | Shirt, jeans and sneakers from GTA V mods, worn together |
| ![Jason with a ported chest rig and face mask](docs/images/outfit-rig-ingame.jpg) | ![A ported red shirt in place of one of the game's](docs/images/outfit-replaced-ingame.jpg) |
| Chest rig and face mask | A mod's shirt in place of one of the game's own |

### Props (early)

**Tools > Port Prop to GTA VI** ports GTA V props with their textures and collision, and makes props from your own 3D models:
`.blend`, FBX, glTF, VRM, OBJ, Collada, USD, 3DS, PLY and STL (read with Blender 4.2 or newer). They stand still, or fall
and can be pushed, and one can be shown in place of a prop of the game.

![A goat statue from a GTA V mod in the Port Prop window](docs/images/prop-porter-gta6.png)

### Animations

**Tools > Import Animations to GTA VI** puts FBX, DAE, glTF/GLB, BVH, Unreal PSA or GTA V `.ycd` animations onto Jason or
Lucia as one clip dictionary. Mixamo, HumanIK / Rokoko, Unreal, Biped, CMU and GTA rigs map by bone name, every clip
plays on the ped before you install it, and installed clips show in the in-game menu under **Animations > Addons**.

![GTA V nightclub dances playing on Jason in the animation importer](docs/images/animation-importer-gta6.png)

### Scene Builder

**Tools > Scene Builder for GTA VI** makes animations and whole scenes of your own. Pick a bone of Jason or Lucia, go to a
frame, drag its rings, and the frames between are filled in. Add up to four people, vehicles, the game's props with
their moving parts, particle effects and film cameras. Hands and feet hold on to a wall, a steering wheel or each other
while the rest moves.

Start from a walk, a handshake, a drive, a flight, a climb or one of the game's own movements. In the game,
`animscene <name>` in the console plays the scene, and one `.o6mod` file shares it. Scenes with guns can be made too, but
nobody has played one in the game yet. See [the guide](docs/user-guide/animations.md).

| | |
|---|---|
| ![A propeller plane flown by Jason in a scene in GTA VI](docs/images/scene-plane.webp) | ![A helicopter flown by Jason in a scene in GTA VI](docs/images/scene-helicopter.webp) |
| A flight: the plane rolls into a turn and out of it | A helicopter with turning rotors, from outside and from the cockpit |

### Particle Builder

**Tools > Particle Builder for GTA VI** makes a new effect (smoke, fire, sparks) from one of the game's, with your colour,
size, speed, direction and layers. Its preview is approximate, and an AI can work in the open window here too. See
[the guide](docs/user-guide/particles.md).

| | |
|---|---|
| ![The Particle Builder with a blue smash effect](docs/user-guide/images/particle-builder.png) | ![The same blue smash effect in GTA VI](docs/images/particle-ingame.jpg) |
| A blue smash effect in the Particle Builder | The same effect in the game |

### Addon sounds

**Tools > Addon Sounds for GTA VI** adds new wave banks, registers them in the game's audio config and makes the sounds
in them playable by name.

### Mod packages (`.o6mod`)

A whole mod fits in one `.o6mod` file: the peds, vehicles, clothes, props and weapons you ported, your scenes and effects,
replacements of game files, textures, animation dictionaries and ASI plugins. Players install it with a double-click or by dropping it on OpenSix. The installer says in
plain words what the package installs, warns when it holds ASI plugins and checks it against the player's game first; a
failed or cancelled install takes out what it had put in, and **Tools > Installed GTA VI packages** uninstalls it again.
Packages are made in **Tools > GTA VI package builder**, and **Add to package** in the windows that port vehicles,
clothes, props and weapons puts the finished port straight into it. The game reads a package's data straight from the package, and
the installer updates the mod loader first when the package needs a newer one.

| | |
|---|---|
| ![A vehicle package in the GTA VI package builder](docs/images/package-builder-gta6.png) | ![The same package in the Package Installer](docs/images/package-installer-gta6.png) |
| Package builder: details, icon, licence, items, and a check against your own game | Package installer: what the package installs, checked before anything changes |

### In-game console

The mod loader can add a drop-down console over the game, opened with the key left of 1 or one you choose: spawn
vehicles, peds and objects, give weapons, teleport, set the time and weather, check whether a model is in the game, try
installed animations, sounds and particles, and read the mod loader's status and log. It has Tab completion, hints as you type,
history, binds and aliases. See the [console guide](docs/user-guide/console.md).

![The in-game console completing a spawn command with addon vehicle names](docs/images/console-gta6.jpg)

### Scripts for ScriptHookVI

The mod loader also runs `*.asi` scripts written for ScriptHookVI. The `OpenSix-GTA6-Mod-Loader` zip has an SDK with an
example script, and `shv` in the console lists, unloads and reloads scripts.

## Previews

| | |
|---|---|
| ![A GTA VI car in the model viewer](docs/images/model-viewer-gta6.png) | ![Jason playing a melee clip in the animation previewer](docs/images/animation-previewer-gta6.png) |
| Model viewer: a GTA VI car with its interior, LODs, skeleton and bounds | Animation previewer: GTA VI clips play on a matching, textured model |
| ![GTA VI map blips in the texture viewer](docs/images/texture-viewer-gta6.png) | ![A GTA VI sound bank in the audio player](docs/images/audio-player-gta6.png) |
| Texture viewer: list or grid, mip levels, export and replace | Audio player: GTA VI sound banks, with WAV export |
| ![GTA VI metadata in the text viewer](docs/images/text-viewer-gta6.png) | |
| Text and metadata editor: GTA VI PSO as XML, with folding and search | |

## Supported games

| Game | Platform | Archives | What works |
|---|---|---|---|
| GTA V Legacy and Enhanced | PC | RPF7 (NG, AES, open) | Browse, search, extract, **edit and rebuild archives**, mods folder, ASI loader, `.oiv` packages, texture/model/collision/audio/text/meta viewers, openFormats import and export |
| GTA V | PS3, Xbox 360, PS4 | RPF7 | Browse and extract (with your own console keys), console textures and models |
| Red Dead Redemption 2 | PC | RPF8 | Browse nested archives, search, extract; textures, audio, metadata and YLDB text tables |
| GTA IV / Episodes from Liberty City | PC | IMG3, RPF2, RPF3 | Browse, search, extract, edit; GXT text, textures, models, animations, collisions, `.oiv` 1.x packages |
| Max Payne 3 | PC | RPF4 | Browse, search, extract, edit; textures, models, audio, text |
| GTA VI | Xbox Series | RPF9 | Browse and extract; textures, models, audio, animations and more open in viewers; experimental: changing files without copying archives, the [GTA VI mod loader and tools](#gta-vi-modding) (vehicle, weapon, clothes, prop, ped and model porters, scene and particle builders, animation and sound import, `.o6mod` packages, in-game console, ScriptHookVI scripts) |

The [feature checklist](docs/FEATURES.md) lists, item by item, what is done and what is still missing for each game.

## Features

- **Archive browser** with a folder tree, file list, address bar, back/forward history, favorites and recent archives.
  Nested archives open like folders. Global search looks through every archive of the game.
- **Edit mode** for GTA V, GTA IV and Max Payne 3 archives: add, replace, rename and delete files, create folders,
  rebuild and defragment archives. Edited GTA V archives keep their encryption, so the unmodified game reads them.
- **Mods folder** support: for GTA V, archives are copied to `<game>\mods` and the copies edited; for GTA VI, only what
  changed is kept there. The game loads them through the OpenSix plugin while the originals stay untouched.
- **ASI Manager**: installs OpenSix's own open-source ASI loader (`dinput8.dll` for GTA V Legacy, `version.dll` for
  GTA V Enhanced) and `OpenSix.asi`, which redirects archive loads to the mods folder.
- **GTA VI modding** (experimental): changed files and mods in GTA VI (Xbox Series) archives without copying them,
  the OpenSix mod loader for larp, VODKA and Tequila (in the download and as its own `OpenSix-GTA6-Mod-Loader` zip), porters for
  GTA V vehicles, weapons, clothes, props, peds and any 3D model, animation and sound import, scene and particle
  builders, `.o6mod` packages, an in-game console and scripts written for ScriptHookVI. See
  [GTA VI modding](#gta-vi-modding).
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
Tagged versions are published on the [Releases](https://github.com/mybugga/OpenSix/releases) page as a setup and a zip. The game
loaders are also there on their own: `OpenSix-ASI-Loader-GTAV-<version>.zip` (GTA V) and
`OpenSix-GTA6-Mod-Loader-<version>.zip` (GTA VI through larp, VODKA or Tequila: mods folder, ASI plugins, ScriptHookVI scripts and
what OpenSix installs).

1. Download `OpenSix-<version>-setup.exe` from the latest release and run it. It needs no administrator rights and no
   .NET install, puts OpenSix in the Start menu, and keeps it up to date from then on. Windows may warn about an
   unknown publisher, because the setup isn't signed with a paid certificate: **More info > Run anyway**.
   To use OpenSix without installing it, take `OpenSix-<version>-win-x64.zip`, or the `OpenSix-...-win-x64` artifact of the
   newest successful build on the Actions tab (you need to be signed in to GitHub to download artifacts).
2. Open OpenSix from the Start menu, or unzip it anywhere and run `OpenSix.App.exe`.
3. Pick your game in the game picker. OpenSix looks for installed games itself, or you can choose the game folder.

Settings, key files and name lists are kept in `%LOCALAPPDATA%\OpenSix`; uninstalling OpenSix leaves them there.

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
installer/              The Windows setup (Inno Setup)
tools/updates/          Signing key and feed for the in-app updates
docs/user-guide/        The user guide
docs/                   Feature checklist, release notes, licences and screenshots
```

### Releases

Push a tag such as `v1.0.0`. The [Build workflow](.github/workflows/build.yml) builds the plugins and the app, runs the
tests and publishes the setup (built from [installer/OpenSix.iss](installer/OpenSix.iss) with Inno Setup 6), the app, command
line and loader zips, and the `update.json` that installed copies read, as a GitHub release. The
[release feed](docs/FEATURES.md#release-feed) has to be signed with a key made once for the repository.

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
