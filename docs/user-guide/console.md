# The in-game console (GTA VI)

OpenSix's mod loader for GTA VI (the plugin beside larp.exe, vodka.exe or tequila.exe) can add a console to the game: a panel that drops
over the top of the screen, where you type commands to spawn vehicles, peds and objects, give weapons, teleport, change
the time and weather, and check whether a model is in the game.

![The in-game console completing a spawn command with addon vehicle names](../images/console-gta6.jpg)

## Turning it on

When you install the mod loader, OpenSix asks which key opens the console. The suggested key is **`** (the key left of 1);
press another key in the box to pick that one, or tick **Leave the console out**. To change it later, open
**Tools > ASI Manager** and use **Change...** on the **In-game console** panel. The key is saved in
`mods\opensix\console\console.ini` (`key = TILDE`, or `key = off`) and read when the game starts.

Pick a key nothing else uses. VODKA acts on F5, F6, F8 and F10 itself, Tequila on F3 and F5 to F11, and letters are
game controls. With the console
off (or no `console.ini`), the plugin adds nothing to the game and hooks nothing for it.

## Using it

- The key, or **Esc**, opens and closes it. While it is open, the game doesn't react to what you type.
- **Enter** runs the line. Several commands go on one line with `;` between them: `time 22; weather rain`.
- Hints show under the line as you type: the commands that match, then the one you're typing and the names it takes.
- **Tab** completes the word you're typing: command names, then vehicle, ped and prop names, weapons, particle effects, keys, weather.
  Press it again to list every choice.
- **Up** and **Down** bring back earlier lines (the last 100 are kept between games). **PageUp** and **PageDown** scroll.
- `help` lists the commands by group; `help <command>` says how to use one, `help all` lists everything.

## Commands

| Group | Commands |
|---|---|
| Spawn | `spawn <model>` (whatever kind the model is; an object stands still, as with `obj`), `veh <model> [empty]` (and puts you in it; `empty` leaves you outside), `car`, `ped <model>`, `obj <model> [loose]` (stands still; `loose` lets it fall and be pushed), `dv` (deletes the vehicle you're in, or the last thing you spawned; the game may bring back one that wasn't spawned from the console, such as a car from traffic, and one you registered at a Pay 'n' Spray), `clearspawned` |
| Player | `weapon <name>`, `setmodel <ped>` (alone: back to yourself), `wear <clothes>` (addon clothes, or a kit as `0x...`; `wear off`: what you wore before; `wear list`: which clothes you have on; loading a save takes them off, so put them on again then), `god [on/off]`, `heal`, `noclip [on/off]`, `tp <x> <y> <z>`, `tp wp` (to the waypoint), `pos` (prints and copies where you are) |
| Vehicle | `fix`, `lights <on/off/game>`, `extra <number> <on/off>`, `door <number>` (opens one, from 0; `door bonnet`, `door boot`, `door all`, `door shut`) |
| World | `time <hour> [minute]`, `freezetime [on/off]`, `weather <name>`, `freezeweather [on/off]` |
| Models | `model <name>` (is it in the game, what kind, which addon), `info` (what you aim at, or the vehicle you're in), `near [text]` (what is around you, the nearest first, and copies its name), `hash <name>` |
| Testing | `animscene <name>`, `animwalk <walk>` and `anim <dictionary> <clip>` ([below](#animations)), `stopanim`, `sound <event> <soundset>`, `particle <dictionary> <effect> [scale]` (on the ground in front of you; `particle loop <dictionary> <effect>` keeps one going until `particle stop`; `particle list [text]` finds names): try out what you installed; `seat` (where you, the seat and the wheel are in a vehicle) |
| Loader | `mods` (what the mods folder adds), `status` (what the plugin reported, and whether game commands can run now), `log [filter]`, `openlog` |
| Console | `bind <key> "<commands>"`, `unbind <key>`, `binds`, `alias <name> "<commands>"`, `exec <file>`, `history`, `echo`, `clear` |

A model can be given by name or as its hash (`0x...`). Weather names: sunny, clear, clouds, overcast, darkovercast, misty,
fog, drizzle, shower, rain, thunder, thunderstorm, hurricane, sandstorm.

Every command answers with one line: what it did, or why it couldn't ("isn't a model in the game", "didn't load within
5 seconds", "get in a vehicle first"). Commands that use the game wait until the game's scripts run (not on loading
screens); `status` says why when they can't.

## Animations

Animations made in the [Scene Builder](animations.md) are played by their names:

- `animscene my_scene` plays it with every ped, vehicle and object in it, and `animscene stop` ends it. `with <ped>` takes another ped
  as the second one. A scene that was made before a wall plays at the wall you face. It also ends when you die, are arrested or use `tp`.
- `animwalk my_walk run my_run idle my_idle` has you walk, run and stand with your own; `run` and `idle` can be left out.
  `animwalk off` ends it.

`anim <dictionary> <clip>` plays any single clip, the game's too, on you. Words after it say how:

| Words | |
|---|---|
| `loop`, `keep` | over and over; stay in the last pose |
| `walk`, `arms`, `rightarm`, `leftarm`, `head` | only these play, and you can walk meanwhile |
| `untilmove` | ends when you move |
| `speed 1.5`, `blend 0.5` | how fast, and how many seconds it takes to come in and go out |
| `on last`, `on aimed` | what you spawned last, or aim at, plays it: a ped, an object or a vehicle |
| `mask`, `flags` | bits of the game's own settings, for who knows them |

## Binds and command files

`bind F5 "veh my_car"` runs that line whenever you press F5 with the console closed. Binds are kept in
`mods\opensix\console\binds.cfg`. `exec <file>` runs a file of commands from the same folder, one per line (`#` starts a
comment), and `autoexec.cfg` there runs once each game, as soon as you're in the world.

## Other mods

The console is made to sit beside other mods: it puts its hooks in after the ASI plugins have loaded, every hook passes
the game's own call through untouched, it reads the keyboard without hooking the game window, and it changes nothing in
the game while it is closed. If something still clashes, turn it off in the ASI Manager.
