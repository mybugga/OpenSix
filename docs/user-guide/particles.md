# Make your own particle effect

The Particle Builder makes a new effect for GTA VI (smoke, fire, sparks, dust) from one of the game's own. The game's effect stays
as it is; yours is added beside it under a name of its own. You need GTA VI set up in OpenSix and [mods](mods.md) working.

![The Particle Builder with a blue smash effect](images/particle-builder.png)

1. Open **Tools > Particle Builder for GTA VI**.
2. On the left, search for an effect to start from (`smoke`, `fire`, `impact`) and click it. It plays in the middle.
3. On the right, give it a **Name** (small letters, digits and `_`) and, under **Shown as**, what the in-game menu calls it.
4. Change its colour, size, amount, life, speed and direction. **Whole effect** changes all of it; pick a layer to change only that
   one, or untick a layer to leave it out. Double-click a slider to set it back.
5. Close the game, press **Install to mods**, and start the game again. The first time, OpenSix asks to copy one of the game's
   archives (about half a GB) into the mods folder.
6. In the game, open the [console](console.md) and type the line the window shows, for example `particle blue_smash blue_smash`.

**Save** keeps your work as a project (`.o6fx`) to go on with later. **Save .o6mod...** makes a package to share: others open it with
OpenSix to install it.

## Good to know

- **The preview is approximate.** Colours, light and marks on the ground look different in the game.
- **Not every effect is in the list.** Effects that draw 3D models are left out, as a copy may not find them. So are those that show
  nothing until the game sets one of their values, such as a pressure.
- **You see nothing in the game?** The effect appears on the ground right in front of you, so your character may hide a small one: look down
  or turn the camera. Some effects may still show nothing; try another one to start from.
- Your own pictures can't be used yet, only the ones the effect has.
- **There is room for 107 effects of your own.** With the mods support plugin of OpenSix 0.8.0 or older it is 14, and the game stops
  while it starts with more. OpenSix tells you before you get there: update mods support when it offers to.

## Take it out again

Close the game, then:

```powershell
opensix gta6 particle-installed
opensix gta6 particle-uninstall blue_smash
```

An effect that came in a `.o6mod` goes when you uninstall the package.

## In a scene

The [Scene Builder](animations.md#smoke-fire-sparks) plays effects together with an animation: on a hand, a car or at a place, from the
frame you choose.

## With an AI

Press **Work with an AI** and paste the copied text to an AI that can run commands on your PC, such as Claude Code. Its changes show in
your open window as it makes them, and Undo takes its last step back. The same commands work on a `.o6fx` file without a window:
see `opensix gta6 effect-help`.
