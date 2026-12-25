# Make your own animation or scene

The Scene Builder makes animations for GTA VI by hand: Jason, Lucia or up to four peds, alone or with vehicles, objects and walls.
You need GTA VI set up in OpenSix and [mods](mods.md) working.

## Your first animation

1. Open **Tools > Scene Builder for GTA VI**. **New...** starts empty, or from something ready: a walk, a handshake, two people in a
   car, flying a plane or a helicopter, climbing a wall, lifting a car, opening a chest, shooting.
2. Pick a bone: click a joint in the picture, or find it in the list on the left (`forearm`, `finger`). Every bone of the body can be
   turned, each finger joint too. The face can't yet.
3. Go to a frame on the time line and drag the bone's rings. That sets a **key**. The frames between two keys are filled in.
4. Press play. **Undo** takes a step back, **Save** keeps your work as a project (`.o6anim`).
5. Close the game, press **Install to mods**, and start the game again.
6. In the game, open the [console](console.md) and type `animscene` and the name you gave it.

**The other hand?** **Mirror...** swaps left and right: of one pose, of the frames of the keys you picked, or of the whole animation.
What the hands hold on or carry changes hands too. For the second step of a walk, copy the first pose to a later frame and mirror it.

**A pose you'll want again?** **Save this one...**, under **Ready pose**, keeps the pose of a ped under a name of yours. It is then in
that list for every animation, for Jason and Lucia alike.

**Where do they look?** Choose someone, something or a camera under **Look at** on the right, and press **Look there from this frame
on**. Head and neck follow it, however both move, as far as a head can turn. **Frames** says until when.

**It looks stiff?** Start from one of the game's own movements: **From the game or a file...** on the right finds some 52,000
dictionaries of them, such as `jason walk`. It becomes keys that you can change.

## Hands and fingers

You needn't turn each finger joint. Click a ped, choose a shape under **Hand pose** on the right, and press **Left**, **Right** or
**Both**. There are eleven, such as fist, grip, trigger finger, pointing and web shooter, and **Relaxed**, as a hand hangs by itself. A
hand that you don't shape hangs so, too.

- A shape is a key like any other. For a hand that closes, key **Relaxed** where it starts and **Fist** where it is closed. On the
  time line the fingers of a hand share one row; click its name to see each of them.
- To change a single finger, pick the hand or a finger and press **Go closer** (F). Then drag the finger's rings. **Reset camera**
  shows everything again.
- A ready pose of the whole body shapes the hands too, such as round a steering wheel, so use it before you shape them yourself.
- A hand can also close by itself when it takes something: see **In a hand** below.

## Two peds, cars, planes

**Add...** puts a second ped, a vehicle, an object or a wall into the scene.

- **Two peds**: click one in the list on the right to pose it. **Hands and feet that hold on** keeps his hand on hers while both move.
- **In a vehicle**: add one, click the ped and choose its **Seat**. Cars, bikes, boats, planes and helicopters all work. The ready
  pose **In its seat, as the game does it** has them sit as the game's own people do there, the driver's hands on the wheel,
  handlebars or sticks.
- **Flying**: start with **New... > Flying a plane** or **Flying a helicopter** and change it. For another one, put it up in the air, tick
  **Its engine runs** and key its way. In the game it starts up there, and when the scene is over you fly on.
- **Vehicles and props you ported** are in the same lists as the game's, at the top and marked **ported**, once they are installed. Who
  gets your scene needs them too: the package names them.
- **Climbing or lifting**: a wall only stands for one in the game. Go up to a real one there and face it: `animscene` puts you right before it,
  as in the builder. Tick **Climbs** so the game lifts the ped too.

## Objects that open, turn or are carried

- **One that is in the game already**: stand near it in the game and type `near` in the console. It names what is around you and copies
  the nearest one's name. In the builder choose **Add... > Prop...**, paste the name, take the prop and tick **It is in the game
  already**. The scene is then played at that object, and everybody stands to it as in the builder. If it hangs high up, as a
  windmill on its mast does, put it that much higher in the builder too, or you float beside it: `near` tells by how much.
- **A lid, a door, blades**: click the object. If its model has parts that move by themselves, they are in the list on the left, and
  you turn them like a bone. **Turn round...** keeps blades or wheels turning. When you look for a prop, you can have only those
  with moving parts listed. **New... > Opening a chest** shows how a lid and the hands on it go together.
- **In a hand**: click the object, and under **Carried** choose who holds it and where. **Hand** closes the hand round it, such as
  **Grip**, for as long as it holds it. The shapes don't know the object's size: a thick one may need the fingers keyed instead. It can
  also be thrown and caught.

An object made in one piece can only move as a whole: a windmill turns its blades, but it has no hatch to open. About a third of
the game's objects have moving parts.

## Guns and shooting

Scenes with guns have only been checked outside the game so far: nobody has played one in it yet.

**New... > Shooting a pistol** and **Shooting a rifle** are whole scenes to change. In a scene of your own:

1. Click the ped. **Add... > Weapon...** finds a gun by what you know it by, such as `duke` or `shotgun`. It goes into the ped's right
   hand, and the fingers close round it as the game has them.
2. Click the ped again, choose a **Ready pose** with a pistol or a long gun, held low or aiming, and press **Key it at this frame**. The
   hand turns so that the gun in it points where the game's people aim: so the gun comes first, then the pose.
3. Most guns want the other hand too. Click the ped, pick the left hand, choose the gun beside **Hold on** and press **Hold from this
   frame on**.
4. Click the gun, go to the frame of the first shot and press **Shoot from this frame on**. With **The arm gives way** each shot
   pushes the arm back. Every shot is a key in the row **Shots**: drag it to another frame, or delete it.

In the game a shot is a flash without a sound, and hurts nobody. Tick **Real bullets in the game** before you press the button, and it
is a real one: it hurts and breaks what it hits. The gun is in one piece, so its slide and magazine don't move. The window leaves out a
part of five weapons, such as the RPG's rocket; the game puts its weapons together itself. What you have in your own hand is put away
while the scene plays.

## Smoke, fire, sparks

**Add... > Effect...** puts one of the game's particle effects into the scene, **Effect of your own...** one you made and saved in the
[Particle Builder](particles.md).

- **Where**: at a place, or on a hand, a car or an object. There it goes along with it.
- **When**: from a frame on. Smoke or a fire goes on to the end, or to the frame you stop it at. A bang ends by itself; the game can't
  cut it short.
- **Edit effect...** changes its colour, size and more in the Particle Builder. The game's own effect stays as it is, and yours is
  installed together with the scene.

The preview shows effects roughly; colours and light differ in the game.

## Film it

**Add... > Camera** makes a camera that sees what you see at that moment. `animscene` then shows the scene through it in the game, and
you have your own view back at the end.

- **Aim it**: tick **Look through it**, and moving the view moves the camera. Click the picture and press C to turn it on the spot
  instead of going round what it sees. **Turn it to** points it at a person, a head or an object.
- **Have it move**: press **K** at one frame, go to another and move the view there. It goes from one to the other. **Field of view**
  zooms the same way: a smaller number brings things nearer.
- **Have it go along**: under **Goes with** choose a person, a car or a plane. The camera keeps its distance and stays level. **Fixed
  to** ties it to one part, such as the cockpit or a head, and it leans and turns with that.
- **More than one**: go to the frame where the next one is to start, and add it there. The row **Seen through** over the keys shows
  which one is on. Drag its edges to cut earlier or later.
- **Watch the film**: set **View**, under the picture, to **As the game shows it** and press play.

Where no camera is on, the game shows the player's own. In a scene around a car, the cameras go along when you drive it.

## How the game plays it

The button beside **In the game** says how, and changes it:

- over and over, or staying in the last pose;
- with the whole body, or only the arms or the head **while you walk, run or drive**;
- until you move, how fast, and how softly it starts and ends.

**Loop...** makes an animation go over and over without a jump. Over the last frames everyone and everything comes back to how it was
at the start: a lid that opened goes to again. How far someone has walked stays. Something you moved away stays there too, unless you
pick it and loop it alone.

**Your own walk**: start with **New... > A walk** (and **A run**), change it and install it. `animwalk my_walk run my_run` in the console
then has you walk and run with them, as fast as you go. `animwalk off` ends it.

## What to type in the game

| Type | What it does |
|---|---|
| `animscene my_scene` | plays it with everyone and everything in it. What isn't there is brought, and goes again at the end |
| `animscene my_scene with <ped>` | the same with another ped as the second one. If they are taller or smaller, their hands can be some centimetres off |
| `animwalk my_walk [run my_run] [idle my_idle]` | you walk, run and stand with your own animations |
| `stopanim` | ends it |

From an in-game menu's animation list, each ped's part is played on its own, without the partner or the car.

## Share it

**Save .o6mod...** puts the whole scene into one file: its movements, the effects you made for it, and what `animscene` needs. Others
open the file with OpenSix, which installs it and can take it out again. Your name, under **Author**, is shown to who installs it.
Save a better version later, and installing it takes the older one's place.

To let someone go on working on it, give them your project (`.o6anim`) instead.

## Take it out again

Close the game, then:

```powershell
opensix gta6 anim-installed
opensix gta6 anim-uninstall builder_my_scene
```

Effects of your own that came with it stay, as other scenes may play them: see
[how to take them out](particles.md#take-it-out-again).

## With an AI

Press **Work with an AI** and paste the copied text to an AI that can run commands on your PC, such as Claude Code. Its changes show in
your open window as it makes them, you can change things in between, and Undo takes its last step back. What you type into a field is
for what was picked when you clicked into it, and while you type or choose something the window doesn't go to where the AI works.
See `opensix gta6 anim-help`.
