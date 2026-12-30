# Troubleshooting

## Where the logs are

| What | Log |
|---|---|
| OpenSix itself | `%LOCALAPPDATA%\OpenSix\logs\crash-<time>.txt` after an error that closed it |
| GTA V ASI loader / OpenSix.asi | `asiloader.log`, `OpenSix.log` in the game folder |
| GTA VI mod loader | `opensix-mods.log` and `opensix-asi.log` in larp's `logs` folder |
| GTA VI mod loader's last report | `opensix-status.txt` in larp's `logs` folder (OpenSix reads it) |
| Package installer | `%TEMP%\OpenSix\PackageInstaller-*.log` |

Logs are rewritten each time the game starts.

## GTA VI: "OpenSix could not set up your GTA VI mods as expected"

The mod loader shows this message box once the game has started when something stops your mods from loading. The same text
appears in OpenSix as a banner the next time you open the game folder, and in the ASI Manager.

| Message | What to do |
|---|---|
| No GTA VI game folder is set for larp | set `game_dir` in larp's `options.ini` (or run larp's configure), or use **Use this game** in the ASI Manager |
| The GTA VI game folder larp is set to ... does not exist | the same: point larp at the right folder |
| Line N of ... is not valid | a mod's manifest line is broken: reinstall the mod that wrote it |
| ... is saved as UTF-16 | a manifest was saved by Notepad as "Unicode": save it as UTF-8 |
| ..., so the mod is left out. Install the mod again. | the game was updated, or a file of the mod is gone or damaged: reinstall it from **Tools > Installed GTA VI packages**, or with the tool that installed it |
| ..., so the files you changed are left out | the same for your own changes: **Tools > Changed GTA VI files** puts them in again |
| The plugin could not hook the game's file reads | another tool hooks the same functions: try without it |

`opensix-mods.log` lists every place the mod loader looked for the game folder, each file it redirected, and each line it
skipped with its line number. In the game, the [console](console.md)'s `status` and `log` commands show the same without
leaving it.

## After a game update

A game update can change what addon peds and vehicles rely on. If they stop working after an update, wait for an
OpenSix update, then update the mod loader from the ASI Manager.

What you changed and installed is made for the version of the archives there was then. Where the update brought another one, the
game reads its own new files until your changes and mods are put in again. OpenSix shows a banner that says what is out:

- **Your own changes**: press **Put in again**. A file that the update changed too is asked about first, as your version doesn't have
  what is new in it. A texture that no longer fits goes on waiting: replace it again, or restore it to take it off the list.
  **Tools > Changed GTA VI files** shows which ones wait. On the command line: `opensix gta6 mods-reapply`.
- **Mods**: install them again. **Tools > Installed GTA VI packages** marks those that are out and has **Reinstall...** for them; what
  you ported or installed without a package goes in again with the tool you used. Peds and clothes all come back together as
  soon as you install one of them again. So do the vehicles, the weapons and the props.

[Legacy copies](mods.md#legacy-mods-folders) of archives stay copies of the old files, and the game goes on reading them. Delete them
(`packs.rpf`, `levels.rpf`, ...; not the `opensix` folder). What was in them is out of the game then, and the same banner says what
that is: put your own changes in again, and install the mods again, before you start the game.

This has only been tried with a made-up update, not a real one yet, so keep your mods' files.

`opensix gta6 mods-check` tells whether any tool's data was cut off, written over or left out.

For GTA V, OpenSix warns when `mods\update\update.rpf` is older than the game's and offers to copy the new one.

## The vehicle porter is slow or Blender fails while baking

The vehicle porter bakes the model's textures in Blender on the best graphics card it finds (NVIDIA, AMD, Intel or
Apple), and on the processor when there is none; the log's `DEVICE` line says which. A bake that fails on the graphics
card is done again on the processor. To always use the processor, type
`$env:OPENSIX_BLENDER_DEVICE="CPU"` in the PowerShell window before the port command. Porting the same vehicle again reuses the earlier bake, so only the first port of a model takes long.

## OpenSix shows an error window and closes

Its details are saved in `%LOCALAPPDATA%\OpenSix\logs`. Attach the newest `crash-*.txt` to a bug report.
