# Command line

`opensix.exe` (in the `cli` folder of the download) does from a terminal what the app does, plus GTA VI tools that have
no window yet. `opensix help` lists every command; `opensix gta6 help` the GTA VI ones. A command with the wrong
arguments prints just its own usage.

## What it finds by itself

- **Game folder** (GTA VI commands): `--game <folder>` or `--mods <game>\mods`, else the `OPENSIX_GAME_DIR` variable, else
  the GTA VI folder last opened in the app.
- **Keys**: the ones imported in the app (`--keys` picks another file). Commands that don't read archives need none.
- **Blender** (porters, animation import): `--blender <blender.exe>`, else the `BLENDER` variable, else the one chosen in
  the app's options, else the newest in Program Files or in any Steam library.

Flags such as `--install` also accept `--install yes` / `--install no`.

## Common tasks

```powershell
# List and extract
opensix gta6 ls "<game>\packs.rpf"
opensix extract "<GTA V>\x64e.rpf\levels\gta5\_citye\downtown_01\dt1_01.rpf\dt1_01.ydr" dt1_01.ydr

# Port GTA V peds found in a folder or dlc.rpf, and install them
opensix gta6 port-auto "C:\Downloads\my-ped" --install
opensix gta6 pack-list
opensix gta6 pack-uninstall <name>

# Give any model file (FBX, glTF, VRM, .blend, OBJ, Collada, USD, 3DS, PLY, STL) GTA V's skeleton, rigged or not,
# and check it in Blender (docs/formats/gta6-model-import.md)
opensix gta6 rig-model character.fbx --out .\character-rig

# Import animations onto Jason as one dictionary, into the mods folder
opensix gta6 import-anim dance.fbx walk.bvh --dict my_moves --install

# Check Blender and its add-ons for the porters
opensix gta6 blender-check
```

## Vehicle porter (beta)

`opensix gta6 vehicle-port <model.yft|folder|dlc.rpf|.zip> --install` ports a GTA V vehicle onto the GTA VI vehicle that fits it best.
Results vary by model: some come out with flickering detail (cab, underbody, dashboard), wrong lamp colours, the game's
own wheels, or the donor's name. Close the game before installing (`vehicle-install`) or removing (`vehicle-uninstall`)
a vehicle.

## Developer commands

`opensix gta6 help` also lists commands for looking into formats (`packs-find`, `vehicle-info`, ...). Their arguments
change without notice; they aren't needed for modding.
