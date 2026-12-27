# Put a GTA V mod into GTA VI

You have a GTA V mod from a website, usually a `.rar` or `.zip`, and want it in GTA VI. You don't need to unpack it. The
porters are early: many mods work, some come out wrong. The game's own files are never changed.

## Once, before the first mod

1. Open your GTA VI folder in OpenSix and [install mods support](mods.md#install). Choose a key for the
   [in-game console](console.md) when it asks: you need the console to see your mods in the game.
2. Import the GTA V keys ([how](getting-started.md#import-keys)). Most mods hold a `dlc.rpf`, which can't be opened without them.
3. For peds and vehicles, install [Blender](https://www.blender.org) 4.2 or newer. `.\opensix.exe gta6 blender-check` (see
   below) says what else is missing and where to get it. Clothes, weapons and objects don't need Blender.
4. Check the free space. The first mod of a kind copies the game files it adds to into the mods folder, once:

| Kind | Copied the first time, about |
|---|---|
| Peds, clothes | up to 13 GB |
| Objects | 72 GB |
| Vehicles | 77 GB, and 19 GB more to register them as your own (not when an addon weapon is installed) |
| Weapons | 24 GB, and 27 GB more for their own gunshots |

   Kinds share copies: with vehicles installed, objects need no more space. Copying takes minutes; each file is named before
   it is copied. If the drive has too little room, nothing is copied and OpenSix says how much it needs.

## Port a mod in OpenSix

Clothes, weapons and objects can be ported in a window: **Tools > Port Outfit**, **Port Weapon** or **Port Prop to GTA VI**.

1. Close the game.
2. Choose the mod with **File** or **Folder**, or drop it on the window. It lists what the mod holds.
3. Untick what you don't want (of a weapon or object mod you can take everything or one thing), and set the options you need.
   Rest the mouse on one to read what it does. Empty ones are chosen for you, and those under **More options** are rarely needed.
4. Press **Port**. The window says what comes over, what is left out and what had to be guessed. Nothing is installed yet.
   While it works, the preview shows each model step by step, from how the mod has it to how the game will read it. Turn it with the
   mouse, click a step to go back to it, and choose another colour or level of detail above it. **Cancel** stops the port.
5. Press **Install to mods**. It says first what has to be copied and asks. If you change the mod or an option, port again.

The list on the left shows what is installed; **Uninstall** takes the selected one out. Peds and vehicles have windows of their own
in the same menu.

## Port a mod on the command line

1. Close the game.
2. Open the `cli` folder of the OpenSix download in Explorer, type `powershell` in the address bar and press Enter.
3. Type the line for your kind of mod, with your file in quotes (dragging the file into the window types its path):

| Kind | Type this | See it in the game's console |
|---|---|---|
| Ped | `.\opensix.exe gta6 port-auto "C:\Downloads\my ped.rar"` | `ped <name>`, or `setmodel <name>` to play as it |
| Vehicle | `.\opensix.exe gta6 vehicle-port "C:\Downloads\my car.rar"` | `veh <name>` |
| Weapon | `.\opensix.exe gta6 weapon-port "C:\Downloads\my gun.rar"` | `weapon <name>` |
| Clothes | `.\opensix.exe gta6 clothing-port "C:\Downloads\my shirt.rar"` | `wear <name>` |
| Object | `.\opensix.exe gta6 object-port "C:\Downloads\my statue.rar"` | `obj <name>` |
| 3D model (`.blend`, `.fbx`, `.glb`, `.obj`...) as an object | `.\opensix.exe gta6 object-port "C:\Downloads\my axe.blend" --size 1.5` | `obj <name>` |

4. Read what it prints: the name to use in the game, what it left out and why, and what it had to guess.
5. Start the game, open the console and type the command from the last column. **Tab** completes the name.

A mod can also be a `.7z`, a `dlc.rpf` or an unpacked folder. If OpenSix says it can't unpack an archive, unpack it yourself and
give its folder.

A mod that replaces a GTA V weapon comes over as a new weapon beside the game's own. That needs GTA V on this PC.

Every kind is installed at once. With `--pack-only` behind the line OpenSix only makes the pack, says where it is, and changes
neither the game nor the mods folder.

## Share what you ported

Ask the mod's maker first. Then put the pack into a mod package (`.o6mod`), which others open with OpenSix to install it and can
take out again:

- In the app: port the mod (Tools > Port Outfit, Port Weapon, Port Prop or Port Vehicle to GTA VI) and click **Add to package...**.
  The package builder opens with it; fill in the name, the author and a picture, and save the package.
- Weapons and props are ported once more for that, without what is GTA V's own, as that can't be shared: a shared weapon sounds
  like the GTA VI weapon it is made from unless you give it a gunshot of your own (**Own gunshot**, a WAV file), and lacks the parts its mod leaves to GTA V (some mods bring no magazine); a texture of
  GTA V's own stays plain. The window says what was left out.
- Packages with weapons or props need OpenSix 0.8.0. Peds, clothes and vehicles install with 0.7.0 too.
- A weapon or prop doesn't install over another mod's of the same name: take that one out first.

## Take it out again

Close the game first.

| Kind | What is installed | Take one out |
|---|---|---|
| Ped, clothes | `.\opensix.exe gta6 pack-list` | `.\opensix.exe gta6 pack-uninstall <name>` |
| Vehicle | `.\opensix.exe gta6 mods-check` (lines with `vehicle`) | `.\opensix.exe gta6 vehicle-uninstall <name>` |
| Weapon | `.\opensix.exe gta6 weapon-list` | `.\opensix.exe gta6 weapon-uninstall <WEAPON_...>` |
| Object | `.\opensix.exe gta6 object-list` | `.\opensix.exe gta6 object-uninstall <name>` |

## What doesn't work yet

- **Peds**: women's textures may come out too dark.
- **Vehicles**: see the list under [Vehicle porter](cli.md#vehicle-porter-beta). A port takes several minutes.
- **Weapons**: without GTA V on this PC a weapon has no gunshot of its own and lacks the parts its mod leaves to GTA V. OpenSix
  looks for GTA V in the usual Epic, Rockstar and Steam folders; `--gtav "<your GTA V folder>"` names another one.
  A weapon moves, reloads and kicks like the GTA VI weapon it is made from, and shares its ammunition. Glass, glowing parts and
  stickers are left out, so a scope has no lens. Only the parts a mod fits by default come along: no extra scopes, silencers or
  bigger magazines. A dropped weapon lies on the ground in the shape of a revolver. When a small SMG is reloaded with rounds left,
  its new magazine sometimes hangs beside the gun and falls; the game's own W-10 does that too. The left hand holds the place where
  the GTA VI weapon has its handguard, so on a gun with a shorter one it can lie open beside the barrel.
  A gun you gave yourself with the console is gone after you load a save, one of the game's own too; give it to yourself again.
  Before you uninstall a weapon, keep a copy of your save: a gun you carry should then be gone from it, for good once you save
  again. We read that in the game's files and haven't tried it.
- **Clothes**: prints, beards, belts and holsters are left out, and so is a garment whose colour files are missing. Loading a save takes ported clothes off again. Clothes that replace the game's own (`--replace`) show on everyone who wears that item, people in the street too. A chest rig takes a jacket's place instead of going over it.
- **Objects**: lights, animations and coming apart are lost. An object whose collision is flat can't be moved.
- **Maps and scripts** (`.ymap`, `.asi`, `.dll`, `.cs`) can't be ported.

Every option is in [Command line](cli.md). If something goes wrong, see [Troubleshooting](troubleshooting.md).
