# ScriptHookVI SDK for OpenSix (GTA VI under larp)

OpenSix's GTA VI mod loader runs scripts written for ScriptHookVI: `*.asi` files that import `ScriptHookVI.dll`.
This folder has everything needed to write one.

```
inc\       scripthook_vi.h (the functions), native_caller.h (calling natives), natives.h (named natives),
           nod_renderer.h (the menu bridge: drawing and input for a menu of your own)
lib\       ScriptHookVI.lib, to link your script against
example\   MyScript: a script with its DllMain, ready to build and change
```

## Build the example

- **build.bat**: needs Visual Studio with "Desktop development with C++". Double-click it, or run it from a terminal;
  it makes `example\MyScript.asi`.
- **CMake**: `cmake -S example -B build -A x64`, then `cmake --build build --config Release`.

Scripts are 64-bit DLLs named `*.asi`. Build them with the static runtime (`/MT`, as both of these do), so players need
no Visual C++ redistributable.

## Run it

1. Install OpenSix's mod loader: OpenSix puts `xinput1_4.dll` and `ScriptHookVI.dll` beside `larp.exe` (or
   `vodka.exe` or `tequila.exe`). By hand: copy both there.
2. Copy `MyScript.asi` into the game folder's `asi` folder (`<game_dir>\asi`).
3. Start the game. Once the game shows its window and has loaded, F7 heals the player and F11 turns invincibility on
   and off.

What the loader does, and what scripts write with `shviLog`, is in larp's `logs\opensix-asi.log`. A script that crashes
is stopped and named there; the game keeps running.

## Rebuild without restarting the game

With OpenSix's in-game console on, `shv unload` unloads every plugin that uses ScriptHookVI, so its `.asi` can be
overwritten; build it again, then `shv reload` loads every plugin of the `asi` folder that isn't loaded (rebuilt ones and
new ones). `shv` alone lists the plugins and their scripts. Scripts can do the same with `shviReloadPlugins` and
`shviRequestUnload`.

Before a plugin goes, its scripts run on for ten frames in which `shviIsShuttingDown` says 1: give back there what would
stay in the world without them (objects, effects, cameras, controls), then return from `ScriptMain`.

## Writing scripts

- `DllMain` registers the script with `scriptRegister(module, ScriptMain)` and takes it away with
  `scriptUnregister(module)`. Do nothing else heavy in `DllMain`.
- `ScriptMain` runs on the game's script thread, once per frame, up to each `WAIT(ms)`. It must loop forever: when it
  returns, the script ends.
- Call natives (`natives.h`, or `shvi::invoke<Result>(hash, args...)` for any other) only from `ScriptMain`. Called from
  `DllMain`, a keyboard handler or a thread of your own they do nothing and return zero.
- `keyboardHandlerRegister` gets every key going down and up while the game has the focus and the in-game console is
  shut; set a flag there and act on it in `ScriptMain`, as the example does. A script that reads keys itself can ask
  whether the console has them: `opensixConsoleOpen` in `xinput1_4.dll` (`int (*)(void)`, look it up with
  `GetProcAddress`) says 1 then.
- `worldGetAllPeds`, `worldGetAllVehicles` and `worldGetAllObjects` list the entities around the player. The game has a
  fixed number of handles and crashes when they run out, so a quarter of them is always left to it: in a busy place a
  list can miss entities that have no handle yet.
- `presentCallbackRegister` is called on the render thread with the game's swap chain each frame, for drawing your own.
- `shviGetHostBridge` hands out the menu bridge (`nod_renderer.h`): register a UI callback and every frame it gets a draw
  API (rectangles, text, lines, clipping, icons) and the input (mouse, arrows, Enter, Backspace, Tab, and the toggle:
  Insert or numpad *). It runs on the render thread: draw there, call natives from `ScriptMain`. ScriptHookVI's own Nod
  Menu runs on it unchanged.

The headers are ScriptHookVI 1.0's SDK, under the MIT licence (`inc\LICENSE-ScriptHookVI.txt`).
