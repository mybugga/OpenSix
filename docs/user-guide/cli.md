# Command line

`opensix.exe` (in the `cli` folder of the download) does from a terminal what the app does, plus GTA VI tools that have
no window yet. `opensix help` lists every command; `opensix gta6 help` the GTA VI ones. A command with the wrong
arguments prints just its own usage. The examples here say `opensix`; in PowerShell, inside the `cli` folder, type
`.\opensix.exe` instead. New to porting? Start with [Put a GTA V mod into GTA VI](porting.md).

## What it finds by itself

- **Game folder** (GTA VI commands): `--game <folder>` or `--mods <game>\mods`, else the `OPENSIX_GAME_DIR` variable, else
  the GTA VI folder last opened in the app.
- **Keys**: the ones imported in the app (`--keys` picks another file). Commands that don't read archives need none.
- **Blender** (porters, animation import): `--blender <blender.exe>`, else the `BLENDER` variable, else the one chosen in
  the app's options, else the newest in Program Files or in any Steam library.

Flags such as `--install` also accept `--install yes` / `--install no`. An option a command doesn't have is refused before it
does anything, and the closest one it has is named.

The porters (`port-auto`, `port`, `vehicle-port`, `weapon-port`, `clothing-port`, `object-port`) install what they make. With
`--pack-only` they just make the pack, a file to share or to put into a mod package, and change neither the game nor the mods
folder. Packs of weapons and objects leave out what is GTA V's own: gunshots, and the parts and textures a mod leaves to GTA V. A gunshot you give yourself (`weapon-port --shot`) goes in. `--dry-run` (or `--dry`) says what would come out and whether the [mod loader](mods.md#install-the-mod-loader) is new enough for it, and changes neither as
well. `port-auto` then only prints the settings; the others port to find out, which takes as long as usual. `--install`, which some of them needed before, is still taken and changes nothing.

## Common tasks

```powershell
# List and extract
opensix gta6 ls "<game>\packs.rpf"
opensix extract "<GTA V>\x64e.rpf\levels\gta5\_citye\downtown_01\dt1_01.rpf\dt1_01.ydr" dt1_01.ydr

# Port GTA V peds found in a folder, a .zip, .rar or .7z, or a dlc.rpf, and install them
opensix gta6 port-auto "C:\Downloads\my-ped"
opensix gta6 pack-list
opensix gta6 pack-uninstall <name>

# Give any model file (FBX, glTF, VRM, .blend, OBJ, Collada, USD, 3DS, PLY, STL) GTA V's skeleton, rigged or not,
# and check it in Blender
opensix gta6 rig-model character.fbx --out .\character-rig

# Import animations onto Jason as one dictionary, into the mods folder
opensix gta6 import-anim dance.fbx walk.bvh --dict my_moves --install

# Make a particle effect of your own from one of the game's, into the mods folder
opensix gta6 particle-make scr_css_fmm scr_css_fmm_fist_impact --name my_smash --size 2.5 --colour C8B090 --install

# The same with the Particle Builder (particles.md): layer by layer, in a project file or live in its open window
opensix gta6 effect-new smash.o6fx scr_css_fmm scr_css_fmm_fist_impact --name my_smash
opensix gta6 effect-set smash.o6fx --layer spike --colour 40A0FF --size 2
opensix gta6 effect-view smash.o6fx look.png
opensix gta6 effect-build smash.o6fx --out my_smash.o6mod

# Pose an animation by hand, or let an AI do it (see "Scene Builder" below)
opensix gta6 anim-help

# Check Blender and its add-ons for the porters
opensix gta6 blender-check
```

## GTA VI's mod loader

`opensix gta6 mods-loader` says which [mod loader](mods.md#install-the-mod-loader) is installed and which one this OpenSix has;
`--update` installs or updates it (close the game first). The first time, `--runner <folder>` says where `larp.exe`, `vodka.exe` or `tequila.exe` is.
Commands that need a newer one stop before they change anything and say so.

## Change GTA VI's files

These do what [Edit mode](mods.md#change-a-file-yourself) does in the app, and the two know each other's changes. A path goes
through the archives, nested ones too:

```powershell
# See what is there, and take a file out
opensix gta6 ls "<game>\data.rpf\models\weapons.rpf"
opensix gta6 extract "<game>\data.rpf\models\weapons.rpf\w_me_baseballbat_01.zft" bat.zft

# Replace it. Only the new file is saved, in the "mods" folder; the game's archive stays as it is
opensix gta6 mods-replace "<game>\data.rpf\models\weapons.rpf\w_me_baseballbat_01.zft" my_bat.zft

# The same for a texture and a sound
opensix gta6 texture-replace "<game>\data\ttdb\ui\platform.ttpf" 0xA55E8BE9366FB118 logo.png
opensix gta6 sound-replace "<path of a sound bank>.awc" 0x1A2B3C4D shot.wav

# What you changed, and taking it back
opensix gta6 mods-edits
opensix gta6 mods-restore "<game>\data.rpf\models\weapons.rpf\w_me_baseballbat_01.zft"

# After an update of the game: put your changes in again
opensix gta6 mods-reapply
```

A path in the "mods" folder (`<game>\mods\data.rpf\...`) is the same file as the game loads it, with what mods and you changed.
A model or another resource of a different size keeps its graphics part and grows its other one; `--flags <hex>` gives its page flags
instead.
Of a file that the update changed too, `mods-reapply` keeps the game's new one unless you add `--anyway`; `mods-restore waiting` drops
the changes that wait.

`opensix gta6 mods-convert` does without the [Legacy copies](mods.md#legacy-mods-folders) in the "mods" folder: `--dry-run` lists them, and once you
have tried the game, `--delete-old` deletes them and `--back` goes back to them.

## Mod packages

```powershell
opensix gta6 package-info saber.o6mod
opensix gta6 package-install saber.o6mod --update-loader
opensix gta6 package-list
opensix gta6 package-uninstall "Lightsaber"
opensix gta6 package-build .\saber\package.json saber.o6mod
```

`package-info` says what a package holds and which mod loader it needs. `package-install` stops when yours is older, unless
`--update-loader` lets it update the loader first (with `--runner <folder>` when OpenSix doesn't know where larp is). It asks before it
installs; `--yes` skips that.

## Scene Builder

The [Scene Builder](animations.md) (Tools > Scene Builder for GTA VI) makes animations by hand. Everything in it can also be done with
commands, so an AI that can run commands on your PC (such as Claude Code) can make an animation with you:

1. Open the Scene Builder and press **Work with an AI**. It copies instructions for the AI.
2. Paste them to your AI and say what you want.
3. Its changes show in your window as it makes them. Change things yourself in between; Undo takes its last step back.

`live` stands for the open window. With a project file (`.o6anim`) instead, the commands work without a window.

```powershell
opensix gta6 anim-show live
opensix gta6 anim-bones --filter arm
opensix gta6 anim-key live L_UpperArm 15 --aim up
opensix gta6 anim-view live pose.png --frames 0,15,30 --views front,left
opensix gta6 anim-play live
opensix gta6 anim-wait live --since 4

opensix gta6 anim-new wave.o6anim --ped lucia --last-frame 90
opensix gta6 anim-apply wave.o6anim edits.json
opensix gta6 anim-build wave.o6anim --out wave.o6mod

# The pose of frame 0 again at frame 30, left and right swapped
opensix gta6 anim-copy wave.o6anim 0 30
opensix gta6 anim-mirror wave.o6anim --frame 30

# The head follows the other one's from frame 10 to 50
opensix gta6 anim-new handshake.o6anim --template handshake
opensix gta6 anim-look handshake.o6anim ped2/Head --from 10 --to 50

# A pose of your own, used in another animation
opensix gta6 anim-save-pose wave.o6anim greeting 15
opensix gta6 anim-pose handshake.o6anim greeting 0 --who ped2

# An object whose lid opens
opensix gta6 anim-props --filter chest --with-parts
opensix gta6 anim-new open_chest.o6anim
opensix gta6 anim-add open_chest.o6anim prop --model prop_am_con_chest_lockup_01a --name chest --at 0,-0.8,0
opensix gta6 anim-key open_chest.o6anim Lid 10 --who chest
opensix gta6 anim-key open_chest.o6anim Lid 40 --who chest --turn-by -80,0,0
# It goes to again at the end, to play over and over
opensix gta6 anim-loop open_chest.o6anim
# Someone who opens it, ready made
opensix gta6 anim-new chest.o6anim --template open-chest

# Someone at the wheel, as the game's own people sit there
opensix gta6 anim-new drive.o6anim
opensix gta6 anim-add drive.o6anim vehicle --model asterope2 --name car --engine on
opensix gta6 anim-place drive.o6anim ped1 --seat car
opensix gta6 anim-pose drive.o6anim in-seat 0

# The vehicles you ported, to use like the game's own
opensix gta6 anim-vehicles --filter ported

# A flight to change, with cameras that go along
opensix gta6 anim-new flight.o6anim --template fly-plane
opensix gta6 anim-view flight.o6anim film.png --camera cuts --frames 0,60,90,150

# A right hand that makes a fist, and a left one that closes round a stick
opensix gta6 anim-pose wave.o6anim relaxed 0 --bone R_Hand
opensix gta6 anim-pose wave.o6anim fist 20 --bone R_Hand
opensix gta6 anim-add wave.o6anim box --name stick --size 0.035,0.035,0.25 --at 0.5,-0.4,0
opensix gta6 anim-carry wave.o6anim stick --on ped1 --spot L_Hand --hand grip --turn -90,0,0 --point 0.057,-0.1,0.033 --from 20 --to 60
opensix gta6 anim-view wave.o6anim hand.png --near ped1/R_Hand --frames 0,10,20

# Smoke on the right hand from frame 10 on
opensix gta6 particle-list smoke
opensix gta6 anim-add wave.o6anim effect --effect anm_fire/anm_fire_smoke_bbq --on ped1 --spot R_Hand --from 10

# A pistol in both hands that shoots three times
opensix gta6 anim-weapons --filter pistol
opensix gta6 anim-new shots.o6anim
opensix gta6 anim-add shots.o6anim weapon --model pistol_service --name gun --on ped1
opensix gta6 anim-pose shots.o6anim aim-pistol-2h 0
opensix gta6 anim-hold shots.o6anim L_Hand --on gun
opensix gta6 anim-shoot shots.o6anim gun 10 --times 3 --every 12

# A camera that comes nearer, and one from the side after it. Then a look at the film
opensix gta6 anim-add wave.o6anim camera --at 1,-4,1.6 --look-at ped1
opensix gta6 anim-key wave.o6anim PLACE 0 --who camera
opensix gta6 anim-key wave.o6anim PLACE 40 --who camera --at 0.6,-2.2,1.7 --look-at ped1/Head
opensix gta6 anim-add wave.o6anim camera --name side --at 3,0,1.5 --look-at ped1 --frame 45
opensix gta6 anim-view wave.o6anim film.png --camera cuts --frames 0,20,40,60
```

`anim-build --out wave.o6mod` makes one file of the scene to share: others open it with OpenSix or use `package-install`. `anim-build --install`
adds the scene to your own mods folder, and `anim-uninstall <dictionary>` takes it out. In the game, type `animscene <name>` in the [console](console.md). `anim-help` explains the rest, with the JSON for `anim-apply`. Only programs running as
you can reach the window.

## Ped porter

`opensix gta6 port-auto <file|folder|.zip|.rar|.7z|dlc.rpf>...` finds the GTA V peds in what you give it, chooses their
settings, ports them with Blender and installs them. `--pack-only` only builds the packs; `--dry-run` stops after printing the settings.
Women's textures may come out too dark for now. A pack (`.o6ped`) you give it is installed at once.
`pack-list` and `pack-uninstall <name>` list the installed ones and take them out; close the game first.

## Vehicle porter (beta)

`opensix gta6 vehicle-port <model.yft|folder|dlc.rpf|.zip|.rar|.7z>` ports a GTA V vehicle onto the GTA VI vehicle that fits it best.
Results vary by model: some come out with flickering detail (cab, underbody, dashboard), wrong lamp colours, the game's
own wheels, or the donor's name. On some models small parts (lamps, trim, wheel arches) are missing from about 15 metres away; close
by they are there. It needs [Blender](https://www.blender.org) 4.2 or newer, and a port takes several minutes.
Close the game first: `vehicle-port` installs the vehicle at once, unless you add `--pack-only`. `vehicle-uninstall <name>`
takes it out, and `vehicle-install <file.o6veh>` installs a finished pack.

Cars ported with OpenSix 0.10.2 or older tear into spikes once they have been in a crash. Port them again with the same `--name`:
the new one takes the old one's place.

OpenSix 0.10.3 and older also made the GTA VI vehicle a port is built on look like the port, and with some (`comet7`) the game crashed.
The next `vehicle-install`, `vehicle-port` or `vehicle-uninstall` puts the game's own vehicles back. `vehicle-install <file.o6veh>
--donor-redirect yes` brings the old behavior back, crashes included.

Each GTA VI vehicle can carry one ported vehicle. If the best one is taken, the next best is used, which may fit worse; the log
says so. When none is free, the port stops and asks you to uninstall one.

In the mod shops, a ported vehicle keeps paint, wheels, engine and the like. The parts, liveries and off-road kits of the GTA VI
vehicle it is made from aren't offered, as they don't fit it. Painting has been tried in the game on one pickup.

Ported vehicles can be registered as your own at a Pay 'n' Spray. Those installed with OpenSix 0.9.1 or older can when
an addon weapon is installed too; otherwise run `opensix gta6 vehicle-shops` once.
Registering costs what it does for the GTA VI vehicle yours is made from. It has been tried in the
game on one pickup: it stayed registered after saving and loading and after starting the game again, and the mod shops only take
registered vehicles. The game says itself that unowned vehicles are lost when you load a save, so register one you want to keep.
If you uninstall a vehicle you have registered, your save still loads, but the vehicle is gone from it and the
money isn't refunded.

## Weapon porter (early)

`opensix gta6 weapon-port <dlc.rpf|.zip|.rar|.7z|folder>` installs the weapons of a GTA V add-on weapon mod as new GTA VI weapons.
Each one gets its own name (from the mod's text), its own weapon wheel slot and pictures, its range, damage, clip size and rate of fire (one shot a
pull or automatic), and the mod's own model with the parts it comes with (magazine, barrel, sights, stock), held by its grip. From
your GTA V it also gets its own gunshot, and the parts the mod leaves to GTA V: the installation is looked for in the usual Epic,
Rockstar and Steam folders, and `--gtav <GTA V folder>` names another one. `--shot <file.wav>` gives it a gunshot of your own instead, which a pack can share too (use only a sound you may share). It is held, aimed and
reloaded like the GTA VI weapon it is made from: the one of its kind most like it in how it is held (one hand or both), fed
(a magazine or not) and fired. It keeps that one when it is ported again; `--donor WEAPON_...` picks another. Give one in game with the console: `weapon weapon_pistol44`. A gun from the console or a menu, or one an enemy dropped, counts as unowned, and the game drops unowned guns when you load a save, its own too; just give it again. The game says you can stow a few unowned long guns in the trunk of your personal vehicle to keep them; that hasn't been tried with ported guns. You carry two sidearms and two long guns at most, and small SMGs count as sidearms. If a new gun doesn't show up, drop one of the same kind first: hold Tab, point at it in the weapon wheel and hold R. `weapon-list` lists them and
`weapon-uninstall <WEAPON_...>` takes one out; `weapon-install <file.o6weapon>` installs a pack made with `--pack-only`, which
goes on the GTA VI weapon it was made from or, when that has no room left, not at all. A replace mod (models only, for a weapon GTA V already has)
needs your GTA V: it comes over as the GTA V weapon it is for, with that weapon's name, damage and sound. Close the game first.

How far its shots scatter follows the mod too, as far as GTA VI's own guns of the kind go. That is only checked in the files: it
should show in fast aimed fire alone, which wasn't measured in game.

If you uninstall a weapon while a save still has it, the save should load without the gun, and once you save again the gun is
gone for good, even if you install it again. That comes from the game's files and wasn't tried, so keep a copy of the save first.

The weapons' gunshots are added to the game's sound tables on top of the addon sounds installed at that moment. After adding
or removing addon sounds, run `opensix gta6 weapon-sounds`: new sounds stay silent until then. If it fails, the weapons'
sounds stay as they were. `opensix gta6 mods-check` tells when it is needed.

## Clothing porter (early)

`opensix gta6 clothing-port <folder|.zip|.rar|.7z|.oiv|.rpf|.ydd>` turns GTA V clothes, hair, hats and glasses into a pack for GTA VI. Blender isn't needed.

- **New clothes** (the default): every colour of the mod becomes something anyone can wear. In game, open the console and type `wear <name>`; Tab lists what is installed (a name ends in the mod's own colour letter, which needn't start at `a`), and `wear off` puts back what you wore. Loading a save takes the clothes off again: type `wear <name>` once more.
- **In place of the game's:** `--replace worn` replaces what Jason or Lucia has on by default, `--replace <part>` a garment you name. This changes it for everyone in the game who wears it, people in the street too, not just for you. The mod's colours are dealt out in turn over the versions the game has of that garment: with one colour they all look the same, with six the seventh version gets the first again. Their own colours and tints are gone. `pack-uninstall` brings the game's own back.
- `--for jason|lucia|male|female` says whom it is fitted to (otherwise the mod's folder names decide; when they don't say, it is fitted to Jason and the log says that this is a guess), `--as <kind>` what it is worn as when its slot doesn't say (top, bottom, shoes, hair, hat, glasses, earrings, watch, mask, gloves, necklace, headphones, bracelet, vest, bag), and `--only uppr_004_u,...` picks some of the mod's garments.
- The pack is installed at once (close the game first), unless you add `--pack-only`. `pack-list` and `pack-uninstall <name>` list packs and take them out. A pack replaces the installed one of the same name, but clothes never take the place of a ped of their name: give them another with `--name`.
- A garment needs its own colour files beside its mesh: `uppr_diff_000_a_uni.ytd` and so on for `uppr_000_u.ydd`. Without them it is left out, and the log names the missing file.

The bare arms and legs GTA V clothes bring are left out, as GTA VI draws the wearer's own (`--keep-skin` keeps them). Tops and trousers that cover about the same skin as the game's garment they are modelled on also take over its marks for covered skin; the log says how much they cover, and `--donor-masks` or `--no-donor-masks` decides it by hand.

GTA V keeps masks, watches, chains, bags, vests and more in slots whose names don't say what is in them (`accs`, `berd`, `task`, `teef`, `hand`, `decl`). What such a garment is worn as is told by where it sits on the body, and the log says so. When it could be one of two kinds, the likelier one is taken and the other is named; `--as <kind>` decides it. Left out, each with its reason: prints, beards, belts and holsters, teeth and eyes, and empty stand-ins; there is no kind for those yet. A tie counts as a necklace. This was tried on GTA V's own male characters: on seven the limits had not been set by, none of 78 pieces got a wrong kind, and 13 were called uncertain. For women's clothes it has only been checked by numbers on two mods, so look at what the log takes them for.

Each kind has one place on the body, shared with the game's own clothes. A chest rig (`vest`) goes where an open jacket goes, so it takes the jacket's place instead of going over it; it can be worn over a shirt. The game itself takes glasses off when you put on a mask. The game doesn't let you put on every garment in every outfit; the console then says that it didn't go on.

Glasses and masks from a character mod are moved from the head they were made for onto Jason's or Lucia's, if the mod has that head. A mask hides only the parts of the face it covers. Rigs and backpacks made for a bigger body are lowered onto the shoulders and drawn in to the chest and back.

A character modelled in a pose of its own needs its `.yft` beside the clothes: without it they are taken to stand in GTA V's usual pose and come out in the wrong place.

Every port ends with a check: lining that shows outside the cloth, skin that comes through it (as made, with the arms down, with the arms held forward and in a step), rigs and bags that hang off the shoulders or the back, glasses and masks too high or too low on the face, and what was guessed. It can't tell how the shading, colours and movement look, and it measures the fit of clothes worn on the skin only, not of shoes, hair, hats or glasses. So have a look in the game, too. Glasses and masks have only been tried on Jason in the game; earrings, headphones and bracelets not at all.

Hair, lace and torn hems are cut along their see-through edges and drawn solid, so fine strands look coarser than in GTA V or are left out, narrow slits can show in long hair, and long hair gets many more triangles.

## Object porter (early)

`opensix gta6 object-port <.ydr|.yft|.blend|.fbx|.glb|.obj|.zip|.rar|.7z|.rpf|folder>` installs the models of a GTA V object mod as new GTA VI props, with
their textures and collision. Spawn them with the console: `obj <name>` holds it in place,
`obj <name> loose` lets it fall. An object is named after its model; if the game has a prop of that name already, it gets
`_addon` behind it, and the output says so. `--object <model>` takes one model of a pack, `--name <name>` gives it another name, and
`--replace <game prop>` shows it instead of a prop of the game. `object-list` lists them and `object-uninstall <name>` takes
one out, or all those of the mod it names; `object-install <file.o6prop>` installs a pack made with `--pack-only`. Only props that don't move or break can be replaced, and the new model vanishes at
the old one's distance. Close the game first. Objects fall and are pushed if they do in GTA V, which the mod's `.ytyp` tells,
or GTA V itself; `--movable` makes them if neither does. An object whose collision is flat always
stays where it is put; the output names it. It also names what an object loses: lights, animation, coming apart. A sign or flag that comes in several colours gets the first one; `--colours` adds
the others as `<name>_tint1`, `<name>_tint2` and so on. Textures the mod doesn't include (GTA V's own) come from your GTA V
installation, which is looked for in the usual Epic, Rockstar and Steam folders; `--gtav <GTA V folder>` names another one. The
output says which one it uses. Without GTA V those textures are left plain. The first run reads the names of all the game's props,
about a minute, and keeps them until one of the game's `.rpf` files changes in size or date; if you ever put in one with the same
size and date, delete `Names\gta6-archetypes.bin` in OpenSix's data folder.

A model file of another program works too, by itself or in an archive or folder with its textures: `.blend`, FBX, glTF, VRM, OBJ,
Collada, USD, 3DS, PLY and STL. OpenSix reads it with [Blender](https://www.blender.org) 4.2 or newer (`--blender <blender.exe>`
names another one than it finds; no add-on is needed). What is visible becomes one object, so hide floors, backdrops and the like
in Blender first. Such files often have no real size: the output says how large the object is, and `--size <metres>` sets its
longest side. It stays where it is put unless you add `--movable`.

```
opensix gta6 object-port "C:\Downloads\axe.zip" --name my_axe --size 1.5 --movable
```

## Developer commands

`opensix gta6 help` also lists commands for looking into formats (`packs-find`, `vehicle-info`, ...). Their arguments
change without notice; they aren't needed for modding.
