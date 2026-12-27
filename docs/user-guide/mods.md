# Mods

Edit the game through **copies in its "mods" folder**, not the game's own files: the game loads the copies instead, the
originals stay as they are, and deleting the copies undoes everything. Turn on **Edit mode** to change archives; OpenSix
offers to copy an archive to "mods" the first time you edit it.

## GTA V

GTA V only loads the "mods" folder (and edited archives) with two plugins in the game folder. Install both from
**Tools > ASI Manager**:

| File | What it does |
|---|---|
| `dinput8.dll` (Legacy) or `version.dll` (Enhanced) | the ASI loader: loads every `*.asi` in the game folder and in its `asi` folder |
| `OpenSix.asi` | makes the game read archives from "mods" in place of its own (OpenIV.asi does the same) |

If another program's loader is already there (Script Hook V, Ultimate ASI Loader), installing keeps it as
`<name>.opensix-backup` and Uninstall puts it back. Logs: `asiloader.log` and `OpenSix.log` in the game folder.

Archives that OpenIV saved without encryption need OpenIV.asi; **Tools > Encrypt OpenIV archives** makes them work with
OpenSix.asi.

## GTA VI (larp)

On PC, GTA VI runs through larp. OpenSix's plugin, `xinput1_4.dll` beside `larp.exe`, makes it:

- read `<game>\mods\<path>` in place of any game file that has a copy there (loose files too);
- add the peds, clothes, vehicles, weapons, objects, animations and sounds OpenSix installs;
- load every `*.asi` in `<game>\asi` once the game has loaded.

### Install

Turn on Edit mode in the GTA VI folder and click **Install mods support** in the banner, or open **Tools > ASI Manager**,
which for GTA VI shows:

- **Mods support**: install, update (offered when this OpenSix has a newer plugin) or uninstall. Uninstall puts back the
  `xinput1_4.dll` that was there before.
- **larp**: where larp is, and the game folder larp is set to. larp reads the game from `game_dir` in its `options.ini`.
  If that is not the folder OpenSix edits, nothing you install loads: **Use this game** fixes it.

After a game update, see
[Troubleshooting](troubleshooting.md#after-a-game-update).

### What OpenSix keeps in the mods folder

The mods folder holds only the archive copies the game reads (`packs.rpf`, `levels.rpf`, `anim.rpf`, ...) and the
texture database copies under `data\`. Everything else of OpenSix's is in `mods\opensix\`:

| Path | What |
|---|---|
| `redirects\` | one file per installed thing (`10-peds.txt`, `20-vehicle~my_car.txt`, `30-anim+my_moves.txt`, `80-edits.txt`, ...): the entries the plugin swaps or adds at run time. The plugin reads them in name order, so your own Edit mode changes (`80-edits.txt`) win. |
| `state\` | what is installed: `peds.json`, `vehicles.json`, `weapons.json`, `objects.json`, `edits.json`, `ped-import.json`, `loader.txt` (where the mods support plugin was last installed or ran from, so OpenSix finds a plugin you copied in by hand), and `animations.json`, `clothing.json` and `assets.json` (the animations, clothes, props, particles and sounds the in-game menu lists) |
| `scenes\` | how the animations of the [Scene Builder](animations.md) are played, for the console |
| `packs\` | the installed ped, clothing and vehicle packs (`.o6ped`, `.o6veh`); weapons and props are kept in `weapons\` and `objects\` |
| `weapons\`, `objects\` | the models of the installed addon weapons and objects |
| `edits\` | the contents of your Edit mode replacements |
| `vehicles.txt` | addon vehicle names the plugin registers on their donors; only there when a vehicle needs it (vehicles ported with their own metadata, the usual case, do not) |
| `backups\` | old files OpenSix replaced, such as the single `opensix-redirects.txt` older versions wrote, and in `ttdb\` the texture databases as they were before the textures of addon peds, clothes and weapons went in. OpenSix goes back to these files when you add or remove one. If those of the peds and clothes are gone, it makes them again from the game's own files; without the weapons' one, some unused pictures stay behind after the last weapon is taken out |
| `console\` | the [in-game console](console.md): `console.ini` (its key, set when mods support is installed or in the ASI Manager), the `binds.cfg`, `history.txt` and `autoexec.cfg` it keeps and reads, and `names.txt`: names of the game's vehicles, props and effects it knows |
| `dev\` | research switches for developers; leave empty |

**Don't edit or delete these by hand**: uninstall a pack, a vehicle or an edit with the tool that installed it. Each tool
only rewrites its own file in `redirects\`, and when it rebuilds what it added to an archive it moves the other tools'
data out of the way and back, so installing in any order is safe. A file you add yourself to `redirects\` (without an
`# owner` line, named `90-...` to load last) is read but never changed.

If installing or removing peds or clothes is interrupted (closed, crash, out of memory), do it again: the mods come out
right. What had been written until then stays unused in `packs.rpf`, though, so the file can stay some hundred MB larger.

Known limit: the game's four ped texture files each have room for about 2,200 more textures. The textures of clothes you take out
keep their place there for now. When a file is full, or more than 256 MB of them have piled up, the next install or uninstall of clothes adds
every installed pack anew without them, which takes longer and can't be cancelled; the window says so. OpenSix leaves that to you when it
doesn't know where some of the textures come from, as with clothes taken out by an older version: if an install then stops with "has no
room for ... more textures", run `opensix gta6 pack-rebuild` and install again.

An older OpenSix kept all these files directly in `mods\`; OpenSix moves them into `mods\opensix\` the first time it
opens the folder. `opensix gta6 mods-check` lists what each tool installed and checks that every archive copy still holds
every tool's data.
