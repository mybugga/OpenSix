# Mods

OpenSix changes a game through the **"mods" folder** in the game's folder and leaves the game's own files as they are, so
every change can be taken back. Turn on **Edit mode** to change archives.

## GTA V

GTA V loads **copies of its archives** from the "mods" folder in place of its own. OpenSix offers to copy an archive there the
first time you edit it; deleting the copy undoes everything. The game only loads that folder (and edited archives) with two
plugins in the game folder. Install both from **Tools > ASI Manager**:

| File | What it does |
|---|---|
| `dinput8.dll` (Legacy) or `version.dll` (Enhanced) | the ASI loader: loads every `*.asi` in the game folder and in its `asi` folder |
| `OpenSix.asi` | makes the game read archives from "mods" in place of its own (OpenIV.asi does the same) |

If another program's loader is already there (Script Hook V, Ultimate ASI Loader), installing keeps it as
`<name>.opensix-backup` and Uninstall puts it back. Logs: `asiloader.log` and `OpenSix.log` in the game folder.

Archives that OpenIV saved without encryption need OpenIV.asi; **Tools > Encrypt OpenIV archives** makes them work with
OpenSix.asi.

## GTA VI (larp)

On PC, GTA VI runs through larp. OpenSix's **mod loader**, the plugin `xinput1_4.dll` beside `larp.exe` (or `vodka.exe`
or `tequila.exe`), makes it:

- read what you changed and what your mods bring in place of its own files, from `<game>\mods`;
- add the peds, clothes, vehicles, weapons, objects, animations and sounds OpenSix installs;
- load every `*.asi` in `<game>\asi` once the game has loaded.

With Tequila, use **Classic**, its normal way to run the game. The mod loader hasn't been tried with its experimental native version.

**Nothing of the game is copied for that.** The mod loader gives the game its own archives with your changes and mods in them, so a
change takes about as much space as the changed file, even in the 77 GB `levels.rpf`.

### Install the mod loader

Turn on Edit mode in the GTA VI folder and click **Install mod loader** in the banner, or open **Tools > ASI Manager**,
which for GTA VI shows:

- **Mod loader**: install, update (offered when this OpenSix has a newer one) or uninstall. Uninstall puts back the
  `xinput1_4.dll` that was there before.
- **larp**: where larp is, and the game folder larp is set to. larp reads the game from `game_dir` in its `options.ini`.
  If that is not the folder OpenSix edits, nothing you install loads: **Use this game** fixes it.

OpenSix also offers it when something needs it or a newer one, such as changing a file or installing a mod. The command line has
`opensix gta6 mods-loader --update`.

After a game update, see
[Troubleshooting](troubleshooting.md#after-a-game-update).

### Change a file yourself

In Edit mode, open an archive in the game folder, select a file and choose **Replace**. Textures and sounds are replaced in the
windows that show them. Only your version is saved, which takes a moment; the game reads it from its next start.

- The file now shows your version. Its name is orange, its icon has an orange dot and the Attributes column says **Changed**, or
  **Changed by a mod** when a mod brought it.
- Opening a changed file shows the game's original on the left and the new version on the right: textures in one window, other files
  in two, titled **Original** and **Changed**. Closing the changed one closes both.
- **Restore original** in the right-click menu brings the game's own back. **Tools > Changed GTA VI files** lists everything you
  changed and restores one, some or all of it.
- When a mod changed the same file, the game reads yours. If you change only a part of it, such as one texture of several, your version
  is made from the mod's and has both changes. OpenSix says so.
- A model, or another resource, needs a new file of the same size. For one of another size use the porters, or `mods-replace` on
  the [command line](cli.md#change-gta-vis-files).
- In the texture databases (`data\ttdb\...ttpf`), single textures of the formats BC1 and BC7 can be replaced.
- Files can't be added to GTA VI's archives, deleted from them or renamed.

**Options > "mods" folder** can have changes written into the game's own files instead, when they fit in the old place. OpenSix can't
restore those. **Copy to "mods" folder** still makes a full copy of an archive if you want one: the game reads the copy then, and
your changes go there.

### Mod packages

A mod package (`.o6mod`) is one file with everything a mod has: peds, clothes, vehicles, weapons, props, animations, particle effects,
replaced files and textures, and ASI plugins with their settings. Double-click it, or open it with **Tools > Package Installer**.
**Tools > Installed GTA VI packages** takes it out again, all of it.

The installer says which mod loader the package needs. When yours is older, **Update and install** updates it and goes on with the
package; when there is none, **Install the mod loader and this package** does. If the game is running, it asks you to close it first.
When the package needs a newer mod loader than your OpenSix has, the button is **Update OpenSix...**.

Make your own with **Tools > GTA VI package builder**. Its **Mod loader** row says which version the package needs, and because of which
item. You can ask for a newer one there, but not for an older one than the items need. OpenSix 0.9.1 and older don't know that number
and install without checking it.

### Legacy mods folders

OpenSix 0.9.1 and older copied whole archives of the game into the "mods" folder to change them, up to 77 GB each. These
**Legacy copies** still work, but they aren't needed any more. A banner offers to convert such a folder; you find it under
**Tools > Legacy mods folder** too, and as `opensix gta6 mods-convert`. Close the game first.

1. **Convert** keeps the data of your mods and everything you changed, also files changed inside a copy. It checks that the game will
   read the same as before, then switches over. That takes some minutes. If it is interrupted, it is finished or undone the next time.
2. The old copies wait in `mods\opensix\legacy\`. Start the game and see whether your mods work as before.
3. **Delete old copies** then gives you the space back. **Go back** returns to them instead, as long as you haven't installed, removed or
   changed anything since.

A copy from another version of the game, or a damaged one, can't be converted. To do without it, delete it (`mods\levels.rpf`, for
example, not the `opensix` folder). OpenSix then says what was in it: install those mods again, and press **Put in again** for what
you changed yourself. Do that before you start the game, which would look for their data in the wrong place until then. Mod packages
made earlier need no converting.

Don't use OpenSix 0.9.1 or older on a folder without such copies: it makes them again, without what is changed in the same archives
already, and the game may then leave that out or read wrong data for it. The same goes for a copy of an archive that you put into the
"mods" folder yourself. OpenSix tells you the next time you change something. **Convert** then brings both together, or delete the copy.

### What OpenSix keeps in the mods folder

Everything of OpenSix's is in `mods\opensix\`:

| Path | What |
|---|---|
| `redirects\` | one list per installed thing (`10-peds.txt`, `20-vehicle~my_car.txt`, `30-anim+my_moves.txt`, `80-edits.txt`, ...): the entries the mod loader swaps or adds at run time, and where their data lies. It reads them in name order, so your own changes (`80-edits.txt`) win. |
| `edits\` | your versions of the files and textures you changed |
| `packages\`, `pieces\`, `textures\`, `textures.txt` | the installed mod packages, which the game reads from while it runs, the data that belongs to no single package, the changed parts of the texture databases, and the list that puts those together |
| `packs\` | the installed ped, clothing and vehicle packs (`.o6ped`, `.o6veh`); weapons and props are kept in `weapons\` and `objects\` |
| `weapons\`, `objects\` | the models of the installed addon weapons and objects |
| `state\` | what is installed and changed: `packages.json`, `peds.json`, `vehicles.json`, `weapons.json`, `objects.json`, `ped-import.json`, `edits.json` and `textures.json` (the replaced files and textures, yours and those of packages), `loader.txt` (where the mod loader was last installed or ran from, so OpenSix finds one you copied in by hand), `animations.json`, `clothing.json` and `assets.json` (what the in-game menu lists), and in `direct\` and `loose\` how the data is laid into each archive and texture database |
| `scenes\` | how the animations of the [Scene Builder](animations.md) are played, for the console |
| `vehicles.txt` | addon vehicle names the mod loader registers on their donors; only there when a vehicle needs it (vehicles ported with their own metadata, the usual case, do not) |
| `backups\` | old files OpenSix replaced, such as the single `opensix-redirects.txt` older versions wrote, and in `ttdb\` the texture databases as they were before the textures of addon peds, clothes and weapons went in. OpenSix goes back to these when you add or remove one. If those of the peds and clothes are gone, it makes them again from the game's own files; without the weapons' one, some unused pictures stay behind after the last weapon is taken out |
| `console\` | the [in-game console](console.md): `console.ini` (its key, set when the mod loader is installed or in the ASI Manager), the `binds.cfg`, `history.txt` and `autoexec.cfg` it keeps and reads, and `names.txt`: names of the game's vehicles, props and effects it knows |
| `legacy\` | the old copies of a converted [Legacy mods folder](#legacy-mods-folders), until you delete them |
| `dev\` | research switches for developers; leave empty |

**Don't edit or delete these by hand**: uninstall a pack, a vehicle or an edit with the tool that installed it. Each tool
only rewrites its own list in `redirects\`, and when it rebuilds what it added to an archive it moves the other tools'
data out of the way and back, so installing in any order is safe. A list you add yourself to `redirects\` (without an
`# owner` line, named `90-...` to load last) is read but never changed.

A file you put into the "mods" folder yourself, under the path it has in the game's folder, is read in place of the game's own too.

If installing or removing peds or clothes is interrupted (closed, crash, out of memory), do it again: the mods come out right.

Known limit: the game's four ped texture files each have room for about 2,200 more textures. The textures of clothes you take out
keep their place there for now. When a file is full, or more than 256 MB of them have piled up, the next install or uninstall of clothes adds
every installed pack anew without them, which takes longer and can't be cancelled; the window says so. OpenSix leaves that to you when it
doesn't know where some of the textures come from, as with clothes taken out by an older version: if an install then stops with "has no
room for ... more textures", run `opensix gta6 pack-rebuild` and install again.

An older OpenSix kept all these files directly in `mods\`; OpenSix moves them into `mods\opensix\` the first time it
opens the folder. `opensix gta6 mods-check` lists what each tool installed and checks that every archive holds every tool's data where
its list says.
