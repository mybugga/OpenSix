# Troubleshooting

## Where the logs are

| What | Log |
|---|---|
| OpenSix itself | `%LOCALAPPDATA%\OpenSix\logs\crash-<time>.txt` after an error that closed it |
| GTA V ASI loader / OpenSix.asi | `asiloader.log`, `OpenSix.log` in the game folder |
| GTA VI plugin | `opensix-mods.log` and `opensix-asi.log` in larp's `logs` folder |
| GTA VI plugin's last report | `opensix-status.txt` in larp's `logs` folder (OpenSix reads it) |
| Package installer | `%TEMP%\OpenSix\PackageInstaller-*.log` |

Logs are rewritten each time the game starts.

## GTA VI: "OpenSix could not set up your GTA VI mods as expected"

The plugin shows this message box once the game has started when something stops your mods from loading. The same text
appears in OpenSix as a banner the next time you open the game folder, and in the ASI Manager.

| Message | What to do |
|---|---|
| No GTA VI game folder is set for larp | set `game_dir` in larp's `options.ini` (or run larp's configure), or use **Use this game** in the ASI Manager |
| The GTA VI game folder larp is set to ... does not exist | the same: point larp at the right folder |
| Line N of ... is not valid | a mod's manifest line is broken: reinstall the mod that wrote it |
| ... is saved as UTF-16 | a manifest was saved by Notepad as "Unicode": save it as UTF-8 |
| The plugin could not hook the game's file reads | another tool hooks the same functions: try without it |

`opensix-mods.log` lists every place the plugin looked for the game folder, each file it redirected, and each line it
skipped with its line number. In the game, the [console](console.md)'s `status` and `log` commands show the same without
leaving it.

## After a game update

A game update can change what addon peds and vehicles rely on. If they stop working after an update, wait for an
OpenSix update, then update mods support from the ASI Manager.

The copies in the mods folder are copies of the old game files, and OpenSix goes on using them: installing or rebuilding
doesn't take in the game's new ones. So after an update, take out what you installed, delete the archive copies (`packs.rpf`,
`levels.rpf`, ...; not the `opensix` folder) and install your mods again. This hasn't been tried with a real game update yet,
so keep your mods' files.

`opensix gta6 mods-check` tells whether any tool's data in the archive copies was cut off or written over.

For GTA V, OpenSix warns when `mods\update\update.rpf` is older than the game's and offers to copy the new one.

## The vehicle porter is slow or Blender fails while baking

The vehicle porter bakes the model's textures in Blender on the best graphics card it finds (NVIDIA, AMD, Intel or
Apple), and on the processor when there is none; the log's `DEVICE` line says which. A bake that fails on the graphics
card is done again on the processor. To always use the processor, type
`$env:OPENSIX_BLENDER_DEVICE="CPU"` in the PowerShell window before the port command. Porting the same vehicle again reuses the earlier bake, so only the first port of a model takes long.

## OpenSix shows an error window and closes

Its details are saved in `%LOCALAPPDATA%\OpenSix\logs`. Attach the newest `crash-*.txt` to a bug report.
