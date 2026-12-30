using System.Globalization;
using System.Numerics;
using System.Text.Encodings.Web;
using System.Text.Json;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Packages;
using OpenSix.Core.Formats.Gta6.Port;

// The Scene Builder from the command line: makes and changes animation projects (.o6anim), or the animation in an open
// Scene Builder window, where its user sees each change. Answers are JSON, for scripts and AIs.
static partial class Gta6Cli
{
    const string AnimationsUsage = """
        Scene Builder: <anim> is an animation project (.o6anim), or "live" for the open Scene Builder window. Changes
        to a live animation show in the window at once, as steps its user can undo. Answers are JSON.
        opensix gta6 anim-help                            how to make an animation with these, with the edits' JSON and examples
        opensix gta6 anim-windows                         the open Scene Builder windows
        opensix gta6 anim-new <file.o6anim> [--name <name>] [--ped jason|lucia] [--last-frame 60] [--fps 30] [--steps on|off]
                                [--author <name>] [--template <template>] [--game <game>]
                                                          --template starts from a scene: walk, run, handshake, drive,
                                                          car-talk, fly-plane, fly-heli, wall-climb, car-lift or
                                                          open-chest
        opensix gta6 anim-set <anim> [--name <name>] [--ped jason|lucia] [--last-frame <n>] [--fps <n>] [--steps on|off]
                                [--part body|upper|arms|right-arm|left-arm|head] [--loops on|off] [--keeps-pose on|off]
                                [--stops-when-moving on|off] [--speed 1] [--blend-in <seconds>] [--blend-out <seconds>]
                                [--flags <play,task,limbs,physics>] [--author <name>] [--game <game>]
                                                          change the settings; --steps marks where the feet come down.
                                                          From --part on they say how the game plays it: with what of the
                                                          body (the rest walks or drives on), over and over, keeping the
                                                          last pose, until the ped moves, how fast, how softly it starts
                                                          and ends. --flags adds bits of the game's own
        opensix gta6 anim-add <anim> ped|box|vehicle|prop [--model <name>] [--name <name>] [--ped jason|lucia] [--size <w,d,h>]
                                [--at <x,y,z>] [--heading <degrees>] [--seat <object/seat>] [--climbs on|off]
                                [--in-world on|off] [--engine on|off] [--game <game>]
                                                          add a ped (up to four) or something they use; --model is the
                                                          game's name of the vehicle or prop. --in-world is for one that
                                                          the game has there already: the scene is played at that one.
                                                          --engine on has a vehicle's engine run, and its rotors turn
        opensix gta6 anim-add <anim> effect --effect <dictionary/effect|file.o6fx> [--name <name>] [--on <who>] [--spot <bone>]
                                [--at <x,y,z>] [--heading <degrees>] [--turn <x,y,z>] [--scale 1] [--from <frame>]
                                [--to <frame>] [--game <game>]
                                                          add one of the game's particle effects (particle-list finds
                                                          them) or one of the Particle Builder's: at a place of the scene,
                                                          or on a ped's bone, a vehicle or a prop, and it goes with that.
                                                          It starts at --from. --to stops one that goes on and on, which
                                                          otherwise ends with the scene; the game can't stop one that
                                                          ends by itself
        opensix gta6 anim-add <anim> camera [--name <name>] [--at <x,y,z>] [--look-at <who[/bone]|x,y,z>] [--turn <x,y,z>] [--fov 50]
                                [--on <who>] [--spot <bone>] [--frame <n>] [--game <game>]
                                                          add a camera that the game shows the scene through, from --frame
                                                          on; the first one is on from the start. Without --at it is before
                                                          the first ped, without --look-at or --turn it looks at them. --fov is
                                                          how much it sees: degrees from the lower edge to the upper one.
                                                          --on has it go along with a ped or object, its horizon level, or with
                                                          --spot fixed to a bone of that; --at and --turn are from there then
        opensix gta6 anim-cut <anim> <frame> <camera|player|none>
                                                          show the scene through a camera from a frame on, through the
                                                          player's own (player), or take the cut there away (none)
        opensix gta6 anim-weapons [--filter <text>] [--limit 300] [--game <game>]
                                                          the game's weapons, with what they are among and the names people
                                                          know them by
        opensix gta6 anim-add <anim> weapon --model <name> [--name <name>] [--on <ped>] [--spot R_Hand] [--from <frame>]
                                [--to <frame>] [--at <x,y,z>] [--heading <degrees>] [--game <game>]
                                                          add a weapon with the parts it comes with. --on puts it in a
                                                          ped's hand by its grip, with the fingers round it; without --on
                                                          it lies before the first ped. anim-pose has hold-pistol,
                                                          aim-pistol, aim-pistol-2h, hold-rifle and aim-rifle for them,
                                                          and anim-new the templates shoot-pistol and shoot-rifle
        opensix gta6 anim-shoot <anim> <weapon|ped> <frame> [--times 1] [--every <frames>] [--recoil on|off] [--real on|off]
                                [--game <game>]           have a weapon shoot: a flash at its muzzle, and the arm that has it
                                                          gives way. Without --every, as fast as it shoots by itself. Only
                                                          --real on has bullets fly in the game, which hurt and break what
                                                          they hit
        opensix gta6 anim-place <anim> <who> [the options of anim-add]
                                                          change where a ped, object, effect or camera is, a ped's seat
                                                          (--seat none stands up), who it is, and whether the game lifts it
                                                          as it climbs; what an effect is on (--on none: the scene) and when
                                                          it plays (--to -1: to the end of the scene); what a camera looks at
                                                          and goes along with (--on none: nothing)
        opensix gta6 anim-remove <anim> <who>             take a ped, object, effect or camera out
        opensix gta6 anim-vehicles [--filter <text>] [--limit 300] [--game <game>]
        opensix gta6 anim-props [--filter <text>] [--with-parts] [--limit 300] [--game <game>]
                                                          the game's vehicles or props, with what they are among.
                                                          Those you ported come first when they are installed, and
                                                          --filter ported lists them alone.
                                                          --with-parts lists only props with parts that move by themselves
                                                          (a lid, a door, blades), and these
        opensix gta6 anim-spots <anim> <who> [--filter <text>] [--game <game>]
                                                          an object's parts that move by themselves, the biggest first,
                                                          its seats and the points on it to hold on
        opensix gta6 anim-pose <anim> <pose> <frame> [--who <ped>] [--bone L_Hand|R_Hand] [--game <game>]
                                                          key a ready pose of the body: stand, sit, in-seat, drive, ride,
                                                          climb-left, climb-right, lift-low or lift-high, or one of your own
                                                          by its name. in-seat is how the game's own people sit on the ped's
                                                          seat, a driver's hands on the controls. Or a shape of both hands,
                                                          or of the one --bone names: relaxed, flat, spread, fist, grip,
                                                          clasp, trigger, pinch, point, thumbs-up, peace or web
        opensix gta6 anim-poses                           the poses there are for anim-pose
        opensix gta6 anim-save-pose <anim> <name> <frame> [--who <ped>] [--yes] [--game <game>]
                                                          keep the pose a ped is in at a frame as one of your own, for any
                                                          animation and any ped. --yes has it take the place of one that has
                                                          the name
        opensix gta6 anim-delete-pose <name>              throw one of your own away
        opensix gta6 anim-clips [<words>] [--dictionary <name|file>] [--ped jason|lucia] [--limit 100] [--game <game>]
                                                          find the game's own movements by words of their names, such as
                                                          "jason walk"; without words, what there is. A dictionary's whole
                                                          name lists its clips; with --dictionary the words choose among them
        opensix gta6 anim-take <anim> <dictionary|file> [<clip> [<next ped's clip>...]] [--frame <n>] [--from <n>] [--to <n>]
                                [--bones <a,b>] [--accuracy <cm>] [--cycle] [--who <ped>] [--game <game>]
                                                          take a movement of the game's, or one from an animation file, as
                                                          keys from --frame on. --from and --to take a part of it, by the
                                                          clip's own frames as anim-clips has them (the same twice: one
                                                          pose), --bones some bones with all they carry,
                                                          --cycle one round of a walk or the like, to loop.
                                                          More clips are for the ped's partners, who are put in place
        opensix gta6 anim-loop <anim> [--frames <n>] [--who <ped|object>] [--game <game>]
                                                          make the end go over into the start: over the last frames
                                                          everyone and everything comes back to how it is at frame 0, with
                                                          what hands hold on to and heads look at. How far a ped has
                                                          walked stays, and what was moved away too unless --who names it
        opensix gta6 anim-mirror <anim> [--who <ped>] [--frame <n>] [--from <frame>] [--to <frame>] [--game <game>]
                                                          swap a ped's left and right, with what its hands hold on and
                                                          have in them: the pose at a frame, from one frame to another,
                                                          or all of it
        opensix gta6 anim-look <anim> <who[/bone]|x,y,z> [--who <ped>] [--from <frame>] [--to <frame>] [--game <game>]
                                                          have a ped's head and neck follow a ped, an object, a part of it,
                                                          a camera or a point of the scene (Z over the ground), as far as a
                                                          head can turn
        opensix gta6 anim-hold <anim> <hand or foot> [--who <ped>] [--from <frame>] [--to <frame>] [--on <who>] [--spot <name>]
                                [--point <x,y,z>] [--hand <shape>] [--game <game>]
                                                          keep a hand or foot on a point while the rest moves; without
                                                          --spot and --point, where it is at the first frame. --hand closes
                                                          the hand meanwhile, such as grip (the shapes of anim-pose)
        opensix gta6 anim-carry <anim> <object> --on <who> [--spot <bone>] [--from <frame>] [--to <frame>] [--point <x,y,z>]
                                [--turn <x,y,z>] [--hand <shape>] [--keep] [--thrown] [--falls] [--game <game>]
                                                          put an object in a ped's hand (the right one without --spot), on
                                                          another bone or on another object. --hand closes the hand round
                                                          it, such as grip or trigger, as long as it has it. --keep leaves
                                                          it as it is now, --thrown brings it there through the air from
                                                          where it was let go before, --falls drops it when it is let go
        opensix gta6 anim-release <anim> [--who <who>] [--bones <a,b>] [--from <frame>] [--to <frame>] [--game <game>]
                                                          take holds and looks away
        opensix gta6 anim-bones [--ped jason|lucia] [--filter <text>] [--game <game>]
                                                          the bones that can be posed: parent, place, and where each axis points
        opensix gta6 anim-show <anim> [--frame <n>] [--bones <a,b>] [--from <frame>] [--to <frame>] [--game <game>]
                                                          the settings and keys, with --frame also where every bone is
                                                          then. Many keys are only counted: --bones, --from and --to
                                                          list those meant
        opensix gta6 anim-key <anim> <bone> <frame> [--turn <x,y,z>] [--turn-by <x,y,z>] [--aim <direction>] [--place <x,y,z>]
                                [--reach <x,y,z>] [--at <x,y,z>] [--look-at <who[/bone]|x,y,z>] [--fov <degrees>] [--who <who>]
                                [--ease smooth|linear|hold|flow] [--game <game>]
                                                          key a bone: turned from its rest pose, turned further, or pointed
                                                          up, down, left, right, forward, back or along x,y,z; --place moves
                                                          ROOT (metres); --reach bends the arm or leg to bring a hand
                                                          or foot to a point of the scene. Without any, it is keyed as
                                                          it stands. An object's bones are PLACE, which moves the whole
                                                          of it, and its parts (--turn, --turn-by, --place). A camera's are
                                                          PLACE (--at, --look-at, --turn, --turn-by) and FOV (--fov)
        opensix gta6 anim-spin <anim> <bone> --axis <x|y|z|direction> [--turns 1] [--from <frame>] [--to <frame>] [--who <who>]
                                [--game <game>]           turn a bone or an object's part round and round at one speed:
                                                          blades, a wheel, a somersault (ROOT). --turns 0.25 is a quarter,
                                                          and less than 0 turns the other way
        opensix gta6 anim-delete <anim> [--bones <a,b>] [--from <frame>] [--to <frame>] [--who <who>] [--game <game>]
        opensix gta6 anim-move <anim> <frames> [--bones <a,b>] [--from <frame>] [--to <frame>] [--who <who>] [--game <game>]
                                                          delete keys, or move them by a number of frames
        opensix gta6 anim-copy <anim> <from frame> <to frame> [--bones <a,b>] [--who <who>] [--game <game>]
                                                          key the pose of one frame at another
        opensix gta6 anim-apply <anim> <edits.json|-> [--game <game>]
                                                          make a list of edits, all or none (- reads them from the input)
        opensix gta6 anim-view <anim> <out.png> [--frames <0,15,30>] [--views <front,left,...>] [--near <who[/bone]>]
                                [--camera <camera|cuts>] [--size 400] [--walking] [--game <game>]
                                                          draw the poses: a column for each frame, a row for each view
                                                          (front, back, left, right, top, quarter); --near looks closely
                                                          at a ped, object or effect, or a bone such as ped1/R_Hand.
                                                          --camera looks through a camera instead, or through the one that
                                                          is on at each frame (cuts). --walking has the ped walk with what
                                                          --part leaves out, as in the game
        opensix gta6 anim-build <anim> [--out <name.o6mod|name.zcd>] [--version 1.0] [--install] [--game <game>]
                                                          make the clips, one for each ped. A .o6mod is the whole scene in
                                                          one file to share, with the effects made for it: others open it
                                                          with OpenSix, or package-install it. A .zcd has the clips alone.
                                                          --install brings the scene into your own game (restart it then)
        opensix gta6 anim-installed [--game <game>]       the installed clip dictionaries
        opensix gta6 anim-uninstall <dictionary> [--game <game>]
                                                          take one out again (close the game first)
        Only for an open window ("live", or the file it has open):
        opensix gta6 anim-goto <anim> <frame> [--who <who>] [--bone <bone>]
        opensix gta6 anim-play <anim>                     also anim-pause, anim-undo and anim-redo
        opensix gta6 anim-save <anim> [--out <file.o6anim>]
        opensix gta6 anim-wait <anim> --since <revision> [--timeout 60]
                                                          wait until the animation has changed after that revision (every
                                                          answer gives the present one), such as by the user
        """;

    const string AnimationsGuide = """
        Making an animation for GTA VI with opensix
        ===========================================
        Work with the user: they open OpenSix > Tools > Scene Builder, and you use "live" as the animation. They see every
        change as you make it, can change it too, and can undo what you did. Without a window, use a file: anim-new makes one.

        A loop that works:
          1. opensix gta6 anim-show live                      settings, keys, the frame and bone the user is at, the revision
          2. opensix gta6 anim-bones --filter arm             names, parents, and where each bone's axes point at rest
          3. opensix gta6 anim-key live L_UpperArm 15 --aim up        or many edits at once with anim-apply
          4. opensix gta6 anim-view live pose.png --frames 0,15,30 --views front,left        then look at the picture
          5. opensix gta6 anim-play live                      show the user
          6. opensix gta6 anim-wait live --since 12           wait for the user's own changes, then read them ("changedBy")
        Ask the user before anim-build --install: it changes their mods folder.

        Space: metres, Z up. The ped faces -Y, so its left is +X. The origin is near its hips; its feet are about 1 m below.
        Bones: SKEL_ may be left out, and "l upper arm" is found too. A bone carries the bones after it, so pose from the
        body outwards: Spine, Clavicle, UpperArm, Forearm, Hand. ROOT carries everything; Pelvis the legs.
        Turns: degrees about the bone's own X, Y and Z, from its rest pose. --aim is easier for limbs: it points the bone
        (UpperArm: towards the elbow) in a direction of the ped's. Use --turn-by afterwards to twist or correct.
        Keys: a bone moves between its keys only. Key it as it stands (anim-key with no turn) at the frame a movement starts,
        then its new pose where the movement ends. Before its first key a bone has that key's pose, so key the rest pose
        (--turn 0,0,0) at frame 0 first. Ease is how a bone leaves a key: smooth (it stops at the next one), linear, hold, or
        flow (through the keys without stopping, as a body moves that doesn't rest).
        Hands: anim-pose live fist 20 --bone R_Hand makes the right hand a fist at frame 20; without --bone both. The shapes are
        relaxed, flat, spread, fist, grip (round a handle), clasp (round another hand), trigger (a finger on it), pinch, point,
        thumbs-up, peace and web (as Spider-Man's when he shoots a web). They are keys: key relaxed where the hand starts to close,
        and change single fingers afterwards. Finger00 to Finger02 are the thumb, 10 to 13 the index finger, 40 to 43 the little one;
        in both hands a joint bends further with --turn-by 0,0,-20. Look at them with anim-view --near ped1/R_Hand. Fingers without
        keys hang relaxed. A ready pose of the body shapes the hands too: key it first.
        Loops: anim-loop live has peds and objects end as they start, and the game play it over and over. A lid that has opened goes
        to again over the last 10 frames (--frames 20: more slowly). What turns round and round loops by itself, with whole turns.
        Left and right: anim-mirror live swaps them for the whole ped, --frame 20 for one pose. For the second step of a walk or a
        blow with the other hand, copy and mirror: anim-copy live 0 15, then anim-mirror live --frame 15.
        Poses of your own: anim-save-pose live kick 20 keeps the pose that ped1 is in at frame 20, with the hands where they hold on.
        anim-pose live kick 50 --who ped2 keys it, here and in any other animation, on Jason and Lucia alike: the ped stays where it
        is and faces the way it does. anim-poses lists them.
        Where they look: anim-look live ped2/Head --from 10 --to 50 has ped1's head and neck follow ped2 while both move; a thing in
        their own hand (phone), a part (chest/Lid), a camera or a point (0,-2,1.5) work too. It takes the head 12 frames to turn
        there before --from, and as many to turn back. It goes 80 degrees to a side at most, and doesn't follow what is behind
        them. Keys of the head and neck count for the rest of the time.
        Travel: --place on ROOT moves the ped; the game then moves the ped itself along. Bend the knees with ROOT lowered.

        Starting from the game's own movements
        --------------------------------------
        The game has some 52,000 dictionaries of clips. A movement of the game's, changed, looks better than one made from
        nothing: anim-clips lists what there is, anim-clips jason walk finds dictionaries by words, anim-clips <dictionary> has the
        clips of one, and
          anim-take live <dictionary> <clip>                          takes a clip as keys that can be changed
          anim-take live <dictionary> <clip> --frame 40 --from 12 --to 12        only its pose at frame 12, keyed at frame 40
          anim-take live <dictionary> <clip> --bones R_Clavicle       only the right arm, over what the rest does
          anim-take live <dictionary> <his clip> <her clip>           a pair (a hug, a handshake), put together as the game has them
        Keys stay within about 1 cm of the clip; --accuracy 4 makes far fewer keys, which are easier to change.

        While the user walks, and walks of their own
        --------------------------------------------
        An animation of the whole body holds the ped where the animation has it. For one to walk around with (a wave, a phone
        call, a bottle at the mouth), say what of the body plays it: anim-set live --part upper (arms, right-arm, left-arm,
        head). The game goes on walking, running or driving with the rest. Key only what plays, and look at it with
        anim-view --walking. --loops on repeats it, --keeps-pose on stays in the last pose, --stops-when-moving on ends an
        animation of the whole body when the user walks off.
        A walk or run: anim-new walk.o6anim --template walk (or run) is one round of Jason's own, and anim-take live <dictionary>
        move --cycle one round of any other. Change it, and keep the last pose the same as the first with anim-loop. In the
        game animwalk walk run run has the user go with them.

        More than one ped, vehicles, walls
        ----------------------------------
        Start from a scene that is near: anim-new talk.o6anim --template car-talk (handshake, drive, car-talk, wall-climb,
        car-lift, fly-plane, fly-heli, open-chest). Or build one: anim-add live ped --ped lucia --at 0,-1,0 --heading 180 puts
        Lucia a metre before ped1, face to face. The peds are ped1 to ped4; every edit takes "who" (--who), ped1 without it.
        Places in the scene: metres from where ped1 stands unmoved, Z over the ground for --at. For --reach and --point the
        scene's own Z counts: the ground is at -1. A heading of 0 faces -Y, as ped1 does.
        Seats: anim-add live vehicle --model bison --name car, then anim-place live ped1 --seat car (the driver's; anim-spots
        live car --filter seat lists the others) and anim-pose live in-seat 0. They sit as the game's own people do on that very seat, in cars,
        on bikes and boats, in planes and helicopters, a driver with both hands on the wheel, the yoke, the sticks or the handlebars.
        Holds keep hands and feet where they belong while the body moves, and follow what they are on:
        anim-hold live L_Hand --on car --spot steeringwheel --point 0.17,0.09,0. On another ped: --on ped2 --spot R_Hand. With
        --hand grip the hand is closed while it holds, and has its keys' shape before and after.
        Climbing: anim-place live ped1 --climbs on, move ROOT up with --place, hold each hand and foot while it is on the wall.
        Objects move with keys too: anim-key live PLACE 40 --who car --place 0,0,0.5 --turn 0,0,0.
        Things to carry: anim-add live prop --model prop_am_basketball_01a --name ball (anim-props --filter ball finds more), then
        anim-carry live ball --on ped1 --to 20 --point 0.1,0,-0.14 has it on his right palm, and anim-carry live ball --on ped2
        --from 35 --point 0.1,0,-0.14 --thrown throws it to ped2. --point and --turn are in the hand's own space: X along the
        fingers, Y to the thumb, and out of the palm -Z in the right hand, Z in the left. --hand grip closes the hand round it when
        it takes it, and opens it when it lets go. A stick some 3.5 cm thick lies in a grip with --turn 90,0,0 --point
        0.057,-0.1,-0.033 (0.033 in the left hand): held 10 cm above its origin, its top at the thumb. A box needs --turn -90,0,0
        for that.

        Planes and helicopters
        ----------------------
        anim-new flight.o6anim --template fly-plane (or fly-heli) is a flight to change: the pilot's hands stay on what they fly it with, and two
        cameras go along. Or build one: anim-add live vehicle --model mammatus --name plane --at 0,0,60 --engine on, then ped1's seat and in-seat
        as above. It starts 60 m over the ground then, and with --engine on its propellers and rotors turn.
        Key its way: anim-key live PLACE 0 --who plane, then anim-key live PLACE 60 --who plane --place 0,-90,0 --turn 0,30,20. Ahead is
        -Y; in --turn the first number dips the nose, the second leans it to its left, the third turns it left. Lean it into a turn. 90 m in 60 frames
        is 45 m/s, a small plane's pace. --ease flow goes through the keys without stopping, linear keeps one speed.
        anim-spots live plane --filter yoke finds what it is flown with (cyclic and collective in a helicopter), aileron, rudder and elevator what
        moves on the wings and tail. Key these too: anim-key live yoke_dside 20 --who plane --turn-by 0,-25,0, and hold the hands on them.
        In the game animscene brings it up there with the player in it. When the scene is over they fly on at the speed it had at its end.

        Objects that open, turn and swing
        ---------------------------------
        Many objects have parts that move by themselves: a lid, a door, blades, a laptop's screen. anim-props --filter fridge
        --with-parts finds such props; anim-spots live fridge names the parts of one in the scene, where they hang and where their
        axes point. Key them like bones: anim-key live Door 10 --who fridge, then anim-key live Door 30 --who fridge --turn-by
        0,0,-100. anim-spin live Blade_Base --who windmill --axis back --turns 3 turns blades at one speed. A hand held on a part
        (anim-hold live R_Hand --on fridge --spot door --point 0.05,-0.6,0.9) goes with it, as does what is carried on it. See how it
        is done in anim-new chest.o6anim --template open-chest.
        A vehicle's doors, bonnet, wheels and rotors are parts too. An object in one piece can only be moved as a whole.
        Only the object moves? Then leave the peds without keys: whoever plays it can walk about meanwhile.
        One that stands in the game already: anim-place live windmill --in-world on plays the scene at the nearest one there.

        Weapons and shooting
        --------------------
        anim-new shoot.o6anim --template shoot-pistol (or shoot-rifle) has ped1 raise a gun, shoot and lower it again. Or build one:
          anim-weapons --filter pistol                              their names, and what people know them by
          anim-add live weapon --model pistol_service --on ped1     in the right hand as the game has it, with the fingers round it
          anim-pose live aim-pistol-2h 20                           as the game's own people aim; aim-pistol is with one hand, hold-pistol
                                                                    has it low, and hold-rifle and aim-rifle are for long guns. Add
                                                                    the gun before: the hand turns so that it points ahead
          anim-hold live L_Hand --on pistol_service                 the other hand where the game has it on that gun
          anim-shoot live ped1 30 --times 3                         three shots from frame 30 on
        The arm gives way to each shot and comes back, as keys of its own; --recoil off leaves it as it is. The shots are keys too, of the
        weapon's SHOT: anim-move and anim-delete with --who pistol_service --bones SHOT move them and take them away. A weapon changes hands,
        is thrown and dropped as the ball above. While a hand is round a grip, its fingers take no keys. Look with --near ped1/R_Hand.
        In the game animscene brings the weapon and takes it away again; what the player has in the hand is put away meanwhile. The shots are
        flashes, without a sound, and hurt nobody. With --real on bullets fly along the barrel, as if who has the weapon had fired, and
        hurt and break what they hit. Ask the user before you use that.

        Effects
        -------
        anim-add live effect --effect scr_css_fmm/scr_css_fmm_fist_impact --on ped1 --spot R_Hand --from 20 has a blow of ped1's
        right hand land at frame 20. particle-list smoke finds the game's effects by a word of their names. Without --on the effect
        is at a place of the scene (--at 0,-1,0.5). An effect goes the way it was made for, mostly up: --turn 90,0,0 tips it over
        forwards, and on a hand it is turned as the hand is.
        One of your own: effect-new fire.o6fx <dictionary> <effect>, change it (opensix gta6 effect-help), then --effect fire.o6fx.
        It is kept in the animation, and anim-build --install brings it into the game with the clips.
        anim-view draws effects roughly, with an orange cross where each is. Many of the game's do nothing until the game sets
        something about them, and don't show there ("showsByItself" of effect-show).

        Cameras
        -------
        The game can show the scene through cameras of its own, as a film. anim-add live camera puts one before ped1 that looks at
        them, and the scene is seen through it from frame 0 on. --at is where it is, Z over the ground; --look-at what it looks at:
        ped1/Head, car, or a point of the scene such as 0,-1,1.5. --fov is how much it sees, in degrees from the picture's lower edge to
        the upper one: 50 is about what the player's own camera sees, 20 has a face from afar fill the picture, 80 is a wide view.
        It moves by keys. Key it as it is, anim-key live PLACE 0 --who camera, then where it goes, anim-key live PLACE 60 --who camera --at
        1.5,-2,1.2 --look-at ped1/Head --fov 35. --look-at is meant for that frame: where they walk on, key it again on the way.
        --ease flow goes through the keys without stopping. --turn 10,0,45 tilts it down by 10 degrees and turns it 45 to its left.
        Cuts: anim-add live camera --name side --at 3,0,1.6 --frame 40 is on from frame 40; anim-cut live 70 camera goes back to the
        first; anim-cut live 90 player shows the player's own camera. Then look at what the game will show, before the user does:
        anim-view live film.png --camera cuts --frames 0,20,40,60. An empty picture is the player's own camera.
        One that goes along: anim-add live camera --name chase --on plane --at 9,7,2.5 --look-at plane stays that far from the plane wherever that
        flies, turns with its heading and keeps the horizon level. --spot chassis fixes it to the plane instead, so that the world tilts; ped1 with
        --spot Head sees what they see. anim-place live camera --on car has one that is there go along from where it is; --on none lets it go.
        They have their own camera again when the scene is over or stopped. Cameras need animscene, like all that is no clip.

        What plays in the game
        ----------------------
        A clip moves only its own ped or object (name_ped1, name_ped2, name_windmill). In the game's console, animscene name
        plays them together: it brings the partner, the car and the props, starts all from one place, and takes them away
        again. What has --in-world on is the nearest one that is there; near in the console names what is around the user.
        A wall is never brought, it only stands for one: a scene that ped1 begins before a wall is played right before the one the
        user faces, up to 3 metres further away than in the scene. From a menu's list each clip is played alone.

        Sharing
        -------
        anim-build live --out dance.o6mod makes one file of the scene, with its effects and all that animscene needs. Others open it
        with OpenSix (or opensix gta6 package-install), which can take it out again as well. anim-set live --author <name> says
        who made it. Written again with --version 1.1, it takes the older one's place where that is installed. For someone who is to
        go on working on it, the project itself (.o6anim) is the file to give.

        Edits for anim-apply (one undo step, all or none):
          [
            {"op":"set","name":"wave","author":"Someone","lastFrame":60,"fps":30,"ped":"jason","footsteps":true},
            {"op":"key","bone":"L_UpperArm","frame":0,"turn":[0,0,0]},
            {"op":"key","bone":"L_UpperArm","frame":15,"aim":"0.6,0,0.8","ease":"smooth"},
            {"op":"key","bone":"L_Forearm","frame":20,"turnBy":[0,0,25]},
            {"op":"key","bone":"ROOT","frame":30,"place":[0,-0.5,0]},
            {"op":"copy","from":0,"to":60,"bones":["L_UpperArm"]},
            {"op":"move","by":5,"from":15,"to":20,"bones":["L_Forearm"]},
            {"op":"delete","from":50,"to":59},
            {"op":"add","what":"ped","ped":"lucia","at":[0,-1,0],"heading":180},
            {"op":"add","what":"box","name":"wall","size":[4,0.3,6],"at":[0,-2,0]},
            {"op":"set","who":"ped2","at":[0,-0.9,0]},
            {"op":"add","what":"vehicle","model":"mammatus","name":"plane","at":[0,0,60],"engineOn":true},
            {"op":"set","who":"ped1","seat":"plane"},
            {"op":"pose","pose":"in-seat","frame":0},
            {"op":"pose","who":"ped2","pose":"stand","frame":0},
            {"op":"pose","who":"ped2","pose":"fist","bone":"L_Hand","frame":10},
            {"op":"key","who":"ped2","bone":"R_Hand","frame":20,"reach":[0.05,-0.5,0.1]},
            {"op":"hold","who":"ped1","bone":"R_Hand","from":20,"to":40,"on":"ped2","spot":"R_Hand"},
            {"op":"release","who":"ped1","from":30},
            {"op":"take","clips":"<dictionary>","clip":"<clip>","frame":0,"with":["<ped2's clip>"],"bones":["Spine0"]},
            {"op":"set","part":"upper","loops":true,"speed":1,"blendIn":0.3,"blendOut":0.3},
            {"op":"loop","frames":10},
            {"op":"mirror","who":"ped1","from":20,"to":40},
            {"op":"look","who":"ped2","lookAt":"ped1","from":0,"to":40},
            {"op":"hold","who":"ball","on":"ped1","spot":"R_Hand","hand":"grip","from":0,"to":20,"falls":true},
            {"op":"key","who":"fridge","bone":"Door","frame":30,"turnBy":[0,0,-100]},
            {"op":"spin","who":"windmill","bone":"Blade_Base","axis":"back","turns":3,"from":0,"to":60},
            {"op":"add","what":"effect","name":"smoke","effect":"<dictionary>/<effect>","on":"ped1","spot":"R_Hand","from":10},
            {"op":"set","who":"smoke","to":40,"scale":2,"turn":[90,0,0]},
            {"op":"add","what":"weapon","model":"pistol_service","name":"gun","on":"ped1","spot":"R_Hand"},
            {"op":"shoot","who":"gun","frame":30,"times":3,"every":10,"recoil":true},
            {"op":"add","what":"camera","name":"side","at":[3,0,1.6],"lookAt":"ped1/Head","fov":40,"frame":40},
            {"op":"key","who":"side","frame":60,"at":[2,-2,1.4],"lookAt":"ped2","fov":30},
            {"op":"set","who":"side","on":"plane","spot":"chassis"},
            {"op":"cut","frame":80,"who":"player"},
            {"op":"remove","who":"wall"}
          ]
        """;

    static readonly JsonSerializerOptions AnswerJson = new(Gta6AnimationEdit.Json) { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // An animation to work on: the project in a file, or in an open window (then the file may be null).
    sealed record OpenAnimation(Gta6AnimationProject Project, string? File, string? Pipe, Gta6LiveState? State);

    static OpenAnimation FindAnimation(string target)
    {
        var windows = Gta6AnimationLive.Windows();
        if (target.Equals("live", StringComparison.OrdinalIgnoreCase))
            return windows.Count switch
            {
                1 => Live(windows[0].Pipe, windows[0].State),
                0 => throw new InvalidOperationException("No Scene Builder window is open. Open it in OpenSix under Tools > Scene Builder, or name a project file."),
                _ => throw new InvalidOperationException("Several Scene Builder windows are open: name the file of the one you mean (anim-windows lists them), or have the user close the others."),
            };
        string file = Path.GetFullPath(target);
        // A file that a window has open is changed there: its user would overwrite a change of the file.
        foreach (var (pipe, state) in windows)
            if (state.File != null && Path.GetFullPath(state.File).Equals(file, StringComparison.OrdinalIgnoreCase))
                return Live(pipe, state);
        return new OpenAnimation(Gta6AnimationProject.Load(File.ReadAllText(file)), file, null, null);
    }

    static OpenAnimation Live(string pipe, Gta6LiveState state) => new(Gta6AnimationProject.Load(state.Project), state.File, pipe, state);

    static int AskWindow(string target, Gta6LiveRequest request)
    {
        string pipe = FindAnimation(target).Pipe ?? throw new InvalidOperationException($"No Scene Builder window has {target} open; this command is for an open one.");
        return PrintAnimation(Live(pipe, Gta6AnimationLive.Ask(pipe, request).State!));
    }

    static int EditAnimation(string target, IReadOnlyList<Gta6AnimationEdit> edits, Dictionary<string, string> options, Lazy<Rpf9Keys> keys)
    {
        var animation = FindAnimation(target);
        // A window has another folder to look for files from.
        static string? Whole(string? file) => File.Exists(file) ? Path.GetFullPath(file) : file;
        edits = [.. edits.Select(edit => edit with { Clips = Whole(edit.Clips), Effect = Whole(edit.Effect) })];
        if (animation.Pipe != null)
            return PrintAnimation(Live(animation.Pipe, Gta6AnimationLive.Ask(animation.Pipe, new Gta6LiveRequest(Gta6LiveCommand.Edit) { Edits = edits }).State!));
        var edited = Gta6AnimationEdit.ApplyAll(animation.Project, edits, SceneAssets(options, keys));
        File.WriteAllText(animation.File!, edited.Save());
        return PrintAnimation(animation with { Project = edited });
    }

    static Gta6SceneModels SceneModels(Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (game, mods) = Folders(options);
        return new Gta6SceneModels(game, keys, mods);
    }

    // Reads the game only for what an edit needs of it.
    static Gta6SceneAssets SceneAssets(Dictionary<string, string> options, Lazy<Rpf9Keys> keys)
    {
        var skeletons = new Dictionary<bool, Gta6TargetSkeleton>();
        var models = new Lazy<Gta6SceneModels>(() => SceneModels(options, keys.Value));
        var clips = new Lazy<Gta6ClipLibrary>(() => new Gta6ClipLibrary(Folders(options).Game, keys.Value));
        var effects = new Lazy<Gta6ParticleLibrary>(() => new Gta6ParticleLibrary(Folders(options).Game, keys.Value));
        Gta6TargetSkeleton Skeleton(bool female) => skeletons.TryGetValue(female, out var skeleton) ? skeleton
            : skeletons[female] = Gta6PedAssembly.LoadPlayerSkeleton(Folders(options).Game, keys.Value, female);
        var seats = new Lazy<Gta6SeatClips>(() => new Gta6SeatClips(models.Value, clips.Value, new Gta6VehicleLayouts(Folders(options).Game, keys.Value), Skeleton));
        return new Gta6SceneAssets(Skeleton, thing => thing.Kind == Gta6ObjectKind.Box ? Gta6SceneModel.Box(thing.Size) : models.Value.Load(thing),
            (source, female) => clips.Value.Read(source, female, Skeleton(female)), dictionary => effects.Value.Read(dictionary), (vehicle, seat) => seats.Value.Find(vehicle, seat));
    }

    static int NewAnimation(string file, Dictionary<string, string> options, Lazy<Rpf9Keys> keys)
    {
        if (File.Exists(file))
            throw new InvalidOperationException($"{file} exists already: anim-set changes it.");
        var assets = SceneAssets(options, keys);
        var project = options.TryGetValue("template", out var template) ? Gta6SceneTemplate.Find(template).Create(assets) : new Gta6AnimationProject();
        project.Name = Path.GetFileNameWithoutExtension(file);
        AnimationSettings(options).Apply(project, assets);
        File.WriteAllText(file, project.Save());
        return PrintAnimation(new OpenAnimation(project, Path.GetFullPath(file), null, null));
    }

    static Gta6AnimationEdit AnimationSettings(Dictionary<string, string> options) => new()
    {
        Op = Gta6EditKind.Set,
        Name = options.GetValueOrDefault("name"),
        Author = options.GetValueOrDefault("author"),
        Ped = PedOption(options),
        LastFrame = options.ContainsKey("last-frame") ? CliOptions.Int(options, "last-frame", 0) : null,
        Fps = options.ContainsKey("fps") ? CliOptions.Float(options, "fps", 0) : null,
        Footsteps = OnOff(options.GetValueOrDefault("steps"), "steps"),
        Part = options.TryGetValue("part", out var part) ? CliOptions.Choice<Gta6PlayPart>("part", part.Replace("-", "")) : null,
        Loops = OnOff(options.GetValueOrDefault("loops"), "loops"),
        KeepsPose = OnOff(options.GetValueOrDefault("keeps-pose"), "keeps-pose"),
        StopsWhenMoving = OnOff(options.GetValueOrDefault("stops-when-moving"), "stops-when-moving"),
        Speed = options.ContainsKey("speed") ? CliOptions.Float(options, "speed", 1) : null,
        BlendIn = options.ContainsKey("blend-in") ? CliOptions.Float(options, "blend-in", 0) : null,
        BlendOut = options.ContainsKey("blend-out") ? CliOptions.Float(options, "blend-out", 0) : null,
        Flags = options.GetValueOrDefault("flags")?.Split(',').Select(Bits).ToArray(),
    };

    static ulong Bits(string text)
    {
        text = text.Trim();
        bool hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        return ulong.TryParse(hex ? text[2..] : text, hex ? NumberStyles.HexNumber : NumberStyles.None, CultureInfo.InvariantCulture, out ulong bits) ? bits
            : throw new ArgumentException("--flags takes four numbers, play, task, limbs and physics, such as 4,0,0x8000,0.");
    }

    static Gta6PlayerPed? PedOption(Dictionary<string, string> options) => options.TryGetValue("ped", out var ped) ? CliOptions.Choice<Gta6PlayerPed>("ped", ped) : null;

    static bool? OnOff(string? text, string option) =>
        text switch { null => null, "on" => true, "off" => false, _ => throw new ArgumentException($"--{option} is on or off.") };

    // What anim-add and anim-place have in common.
    static Gta6AnimationEdit PartEdit(Gta6AnimationEdit edit, Dictionary<string, string> options) => edit with
    {
        Name = options.GetValueOrDefault("name"),
        Ped = PedOption(options),
        Model = options.GetValueOrDefault("model"),
        Size = Vector(options.GetValueOrDefault("size"), "size"),
        At = Vector(options.GetValueOrDefault("at"), "at"),
        Heading = options.ContainsKey("heading") ? CliOptions.Float(options, "heading", 0) : null,
        Seat = options.GetValueOrDefault("seat") is { } seat ? NoneOr(seat) : null,
        Climbs = OnOff(options.GetValueOrDefault("climbs"), "climbs"),
        InWorld = OnOff(options.GetValueOrDefault("in-world"), "in-world"),
        EngineOn = OnOff(options.GetValueOrDefault("engine"), "engine"),
        Effect = options.GetValueOrDefault("effect"),
        Scale = CliOptions.FloatOrNull(options, "scale"),
        On = options.GetValueOrDefault("on") is { } on ? NoneOr(on) : null,
        Spot = options.GetValueOrDefault("spot") is { } spot ? NoneOr(spot) : null,
        Turn = Vector(options.GetValueOrDefault("turn"), "turn"),
        From = options.ContainsKey("from") ? CliOptions.Int(options, "from", 0) : null,
        To = options.ContainsKey("to") ? CliOptions.Int(options, "to", 0) : null,
        LookAt = options.GetValueOrDefault("look-at"),
        Fov = CliOptions.FloatOrNull(options, "fov"),
    };

    static Gta6AnimationEdit AddEdit(string what, Dictionary<string, string> options) =>
        PartEdit(new Gta6AnimationEdit { Op = Gta6EditKind.Add, What = CliOptions.Choice<Gta6SceneThing>("what", what), Frame = options.ContainsKey("frame") ? CliOptions.Int(options, "frame", 0) : null }, options);

    // An edit has an empty text for nothing.
    static string NoneOr(string text) => text.Equals("none", StringComparison.OrdinalIgnoreCase) ? "" : text;

    // What anim-hold and anim-carry have in common.
    static Gta6AnimationEdit HoldEdit(Dictionary<string, string> options) => new()
    {
        Op = Gta6EditKind.Hold,
        From = CliOptions.Int(options, "from", 0),
        To = options.ContainsKey("to") ? CliOptions.Int(options, "to", 0) : null,
        On = options.GetValueOrDefault("on"),
        Spot = options.GetValueOrDefault("spot"),
        Point = Vector(options.GetValueOrDefault("point"), "point"),
        Hand = options.GetValueOrDefault("hand"),
    };

    static Gta6AnimationEdit CarryEdit(string thing, Dictionary<string, string> options) => HoldEdit(options) with
    {
        Who = thing,
        Turn = Vector(options.GetValueOrDefault("turn"), "turn"),
        Keep = options.ContainsKey("keep") ? true : null,
        Thrown = options.ContainsKey("thrown") ? true : null,
        Falls = options.ContainsKey("falls") ? true : null,
    };

    static Gta6AnimationEdit TakeEdit(string source, string[] clips, Dictionary<string, string> options) => KeysEdit(Gta6EditKind.Take, options) with
    {
        Clips = source,
        Clip = clips.FirstOrDefault(),
        With = clips.Length > 1 ? clips[1..] : null,
        Frame = options.ContainsKey("frame") ? CliOptions.Int(options, "frame", 0) : null,
        Accuracy = options.ContainsKey("accuracy") ? CliOptions.Float(options, "accuracy", 0) : null,
        Cycle = options.ContainsKey("cycle") ? true : null,
    };

    static Gta6AnimationEdit KeyEdit(string bone, string frame, Dictionary<string, string> options) => new()
    {
        Op = Gta6EditKind.Key,
        Who = options.GetValueOrDefault("who"),
        Bone = bone,
        Frame = int.Parse(frame, CultureInfo.InvariantCulture),
        Turn = Vector(options.GetValueOrDefault("turn"), "turn"),
        TurnBy = Vector(options.GetValueOrDefault("turn-by"), "turn-by"),
        Aim = options.GetValueOrDefault("aim"),
        Place = Vector(options.GetValueOrDefault("place"), "place"),
        Reach = Vector(options.GetValueOrDefault("reach"), "reach"),
        At = Vector(options.GetValueOrDefault("at"), "at"),
        LookAt = options.GetValueOrDefault("look-at"),
        Fov = CliOptions.FloatOrNull(options, "fov"),
        Ease = options.TryGetValue("ease", out var ease) ? CliOptions.Choice<Gta6KeyEase>("ease", ease) : null,
    };

    static float[]? Vector(string? text, string option)
    {
        if (text == null)
            return null;
        var values = text.Split(',').Select(part => float.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ? value : float.NaN).ToArray();
        return values.Length == 3 && values.All(float.IsFinite) ? values : throw new ArgumentException($"--{option} takes three numbers, such as 0,-45,10.");
    }

    static Gta6AnimationEdit KeysEdit(Gta6EditKind kind, Dictionary<string, string> options) => new()
    {
        Op = kind,
        Who = options.GetValueOrDefault("who"),
        Bones = AnimationBones(options),
        From = options.ContainsKey("from") ? CliOptions.Int(options, "from", 0) : null,
        To = options.ContainsKey("to") ? CliOptions.Int(options, "to", 0) : null,
    };

    static string[]? AnimationBones(Dictionary<string, string> options) =>
        options.GetValueOrDefault("bones")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    static IReadOnlyList<Gta6AnimationEdit> ReadEdits(string file) => Gta6AnimationEdit.Read(file == "-" ? Console.In.ReadToEnd() : File.ReadAllText(file));

    // ------------------------------------------------------------------ answers

    static int PrintJson(object value)
    {
        Console.WriteLine(JsonSerializer.Serialize(value, AnswerJson));
        return 0;
    }

    static float[] Rounded(Vector3 value, int digits) => [MathF.Round(value.X, digits) + 0f, MathF.Round(value.Y, digits) + 0f, MathF.Round(value.Z, digits) + 0f];

    // Which keys an answer lists: those of some bones or frames, or all. An animation with more than MostListed has them counted.
    sealed record KeyFilter(string[]? Bones, int? From, int? To)
    {
        const int MostListed = 300;

        public static readonly KeyFilter None = new(null, null, null);

        public object Of(Gta6AnimationProject project, Gta6ScenePart part)
        {
            var tracks = part.Keys.Where(track => track.Key != Gta6SceneObject.Shot).Where(track => Bones == null || Bones.Any(name => Gta6AnimationEdit.IsNamed(track.Key, name)));
            if (this == None && project.Parts.Sum(other => other.Keys.Sum(track => track.Value.Count)) > MostListed)
                return tracks.ToDictionary(track => Gta6AnimationEdit.ShortName(track.Key), track => track.Value.Count);
            return tracks.ToDictionary(track => Gta6AnimationEdit.ShortName(track.Key), track => track.Value.Where(key => key.Key >= (From ?? 0) && key.Key <= (To ?? int.MaxValue)).Select(key =>
                part is Gta6SceneCamera camera ? KeyOf(camera, track.Key, key.Key, key.Value.Ease) : new
                {
                    Frame = key.Key,
                    Turn = Rounded(Gta6AnimationProject.ToAngles(key.Value.Rotation), 2),
                    Place = part is Gta6SceneObject || track.Key == part.MovingBone ? Rounded(key.Value.Offset, 4) : null,
                    key.Value.Ease,
                }));
        }

        // As they are given: where the camera is in the scene or from what it goes with, and not from where it was put.
        static object KeyOf(Gta6SceneCamera camera, string track, int frame, Gta6KeyEase ease)
        {
            var seen = camera.View(frame);
            return track == Gta6SceneCamera.Zoom ? new { Frame = frame, Fov = seen.FieldOfView, Ease = ease }
                : new { Frame = frame, At = Rounded(seen.At, 3), Turn = Rounded(Gta6CameraView.ToAngles(seen.Place.Turn), 2), Ease = ease };
        }
    }

    static object Seen(Gta6CameraView view) => new { At = Rounded(view.At, 3), Turn = Rounded(Gta6CameraView.ToAngles(view.Place.Turn), 2), Fov = MathF.Round(view.FieldOfView, 2) };

    static int PrintAnimation(OpenAnimation animation, object? pose = null, KeyFilter? listed = null)
    {
        var project = animation.Project;
        listed ??= KeyFilter.None;
        return PrintJson(new
        {
            project.Name,
            project.Author,
            Fps = project.FramesPerSecond,
            project.LastFrame,
            Seconds = MathF.Round(project.Duration, 3),
            Footsteps = project.FootSteps,
            Plays = new
            {
                project.Play.Part, project.Play.Loops, project.Play.KeepsPose, project.Play.StopsWhenMoving, project.Play.Speed, project.Play.BlendIn, project.Play.BlendOut,
                Flags = project.Play.Extra, InWords = project.Play.Describe(),
            },
            animation.File,
            Live = animation.State is not { } state ? null : new
            {
                state.Revision,
                state.ChangedBy,
                state.Unsaved,
                state.Playing,
                state.Frame,
                state.Who,
                Bone = state.Bone is { } bone ? Gta6AnimationEdit.ShortName(bone) : null,
                SelectedKeys = state.SelectedKeys.Select(key => new { Bone = Gta6AnimationEdit.ShortName(key.Bone), key.Frame }),
            },
            KeysAfterLastFrame = project.Parts.Sum(part => part.Keys.Sum(track => track.Value.Keys.Count(frame => frame > project.LastFrame))),
            Peds = project.Peds.Select(ped => new
            {
                ped.Name,
                Ped = ped.Female ? Gta6PlayerPed.Lucia : Gta6PlayerPed.Jason,
                At = ped.SeatOf == null ? Rounded(ped.At, 3) : null,
                Heading = ped.SeatOf == null ? ped.Heading : (float?)null,
                Seat = ped.SeatOf == null ? null : $"{ped.SeatOf}/{ped.Seat}",
                ped.Climbs,
                Holds = ped.Holds.Select(hold => new { Limb = Gta6AnimationEdit.ShortName(hold.Limb), hold.From, hold.To, hold.On, Spot = SpotName(hold.Spot), Point = Rounded(hold.Point, 3), Hand = hold.HandPose?.Name }),
                Looks = ped.Looks.Select(look => new { look.At, look.From, look.To }),
                Keys = listed.Of(project, ped),
            }),
            Objects = project.Objects.Select(thing => new
            {
                thing.Name,
                thing.Kind,
                thing.Model,
                Size = thing.Kind == Gta6ObjectKind.Box ? Rounded(thing.Size, 3) : null,
                At = Rounded(thing.At, 3),
                thing.Heading,
                InWorld = thing.InWorld ? true : (bool?)null,
                EngineOn = thing.EngineOn ? true : (bool?)null,
                Holds = thing.Holds.Select(hold => new
                {
                    hold.From, hold.To, hold.On, Spot = SpotName(hold.Spot), Point = Rounded(hold.Point, 3), Hand = hold.HandPose?.Name, hold.Thrown, hold.Falls,
                }),
                Keys = listed.Of(project, thing),
                Shots = ShotsOf(thing),
            }),
            Effects = project.Effects.Select(effect => new
            {
                effect.Name,
                Plays = $"{effect.Particles.Dictionary}/{effect.Particles.Effect}",
                Own = effect.IsOwn ? new { effect.Particles.Name, Changes = Adjustment(effect.Particles.Changes), ChangedLayers = effect.Particles.Changes.Layers.Keys } : null,
                effect.From,
                effect.To,
                effect.Scale,
                effect.On,
                Spot = SpotName(effect.Spot),
                At = Rounded(effect.At, 3),
                effect.Heading,
                Turn = Rounded(Gta6AnimationProject.ToAngles(effect.Turn), 2),
            }),
            Cameras = project.Cameras.Select(camera => new { camera.Name, camera.On, Spot = SpotName(camera.Spot), Start = Seen(camera.View(0)), Keys = listed.Of(project, camera) }),
            Cuts = project.Cuts.Select(cut => new { Frame = cut.Key, SeenThrough = cut.Value ?? Gta6AnimationProject.PlayersCamera }),
            Pose = pose,
        });
    }

    static string? SpotName(string? spot) => spot == null ? null : Gta6AnimationEdit.ShortName(spot);

    static int ShowAnimation(string target, Dictionary<string, string> options, Lazy<Rpf9Keys> keys)
    {
        var animation = FindAnimation(target);
        var listed = new KeyFilter(AnimationBones(options), options.ContainsKey("from") ? CliOptions.Int(options, "from", 0) : null, options.ContainsKey("to") ? CliOptions.Int(options, "to", 0) : null);
        if (!options.ContainsKey("frame"))
            return PrintAnimation(animation, null, listed);
        int frame = CliOptions.Int(options, "frame", 0);
        if (frame < 0 || frame > animation.Project.LastFrame)
            throw new ArgumentException($"--frame is 0 to {animation.Project.LastFrame}.");
        var assets = SceneAssets(options, keys);
        var scene = new Gta6Scene(animation.Project, assets);
        return PrintAnimation(animation, new
        {
            Frame = frame,
            Peds = animation.Project.Peds.ToDictionary(ped => ped.Name, ped =>
            {
                var skeleton = assets.Skeleton(ped.Female);
                var (_, position) = scene.Bones(ped, frame);
                return Posable(skeleton).ToDictionary(bone => Gta6AnimationEdit.ShortName(skeleton.Bones[bone]), bone => new
                {
                    Position = Rounded(position[bone], 3),
                    Turn = Rounded(Gta6AnimationProject.ToAngles(ped.Sample(skeleton, skeleton.Bones[bone], frame).Rotation), 2),
                });
            }),
            Objects = animation.Project.Objects.ToDictionary(thing => thing.Name, thing => Rounded(scene.Place(thing, frame).Position, 3)),
            Effects = animation.Project.Effects.ToDictionary(effect => effect.Name, effect => Rounded(scene.Place(effect, frame).Position, 3)),
            Cameras = animation.Project.Cameras.ToDictionary(camera => camera.Name, camera => Seen(scene.View(camera, frame))),
            SeenThrough = animation.Project.CameraAt(frame)?.Name ?? Gta6AnimationProject.PlayersCamera,
        }, listed);
    }

    static IEnumerable<int> Posable(Gta6TargetSkeleton skeleton) => Enumerable.Range(0, skeleton.Bones.Length).Where(bone => Gta6ScenePed.IsPosable(skeleton.Bones[bone]));

    static int PrintBones(Dictionary<string, string> options, Lazy<Rpf9Keys> keys)
    {
        string filter = options.GetValueOrDefault("filter") ?? "";
        var assets = SceneAssets(options, keys);
        var resting = new Gta6AnimationProject();
        resting.Peds[0].Female = PedOption(options) == Gta6PlayerPed.Lucia;
        var skeleton = assets.Skeleton(resting.Peds[0].Female);
        var (rotation, position) = new Gta6Scene(resting, assets).Bones(resting.Peds[0], 0);
        return PrintJson(Posable(skeleton).Where(bone => skeleton.Bones[bone].Contains(filter, StringComparison.OrdinalIgnoreCase)).Select(bone => new
        {
            Bone = Gta6AnimationEdit.ShortName(skeleton.Bones[bone]),
            Parent = skeleton.Parents[bone] >= 0 ? Gta6AnimationEdit.ShortName(skeleton.Bones[skeleton.Parents[bone]]) : null,
            Position = Rounded(position[bone], 3),
            XAxis = Rounded(Vector3.Transform(Vector3.UnitX, rotation[bone]), 2),
            YAxis = Rounded(Vector3.Transform(Vector3.UnitY, rotation[bone]), 2),
            ZAxis = Rounded(Vector3.Transform(Vector3.UnitZ, rotation[bone]), 2),
        }));
    }

    static int PrintSpots(string target, string who, Dictionary<string, string> options, Lazy<Rpf9Keys> keys)
    {
        var project = FindAnimation(target).Project;
        var thing = project.Object(who) ?? throw new ArgumentException($"The animation has no object \"{who}\". A ped is held by its bones: anim-bones lists them.");
        string filter = options.GetValueOrDefault("filter") ?? "";
        var assets = SceneAssets(options, keys);
        var model = assets.Model(thing);
        var resting = new Gta6AnimationProject();
        var still = resting.AddObject(thing.Kind, thing.Model);
        var scene = new Gta6Scene(resting, assets);
        const int MostParts = 40;
        var parts = model.Parts.All.Where(part => part.Bone.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
        return PrintJson(new
        {
            thing.Name,
            Low = Rounded(model.Low, 3),
            High = Rounded(model.High, 3),
            PartsFound = parts.Length,
            Parts = parts.Take(MostParts).Select(part =>
            {
                var axes = scene.Axes(still, part.Bone, 0);
                return new
                {
                    part.Bone, part.On, Size = MathF.Round(part.Size, 2), At = Rounded(model.Spots[part.Bone].Position, 3),
                    XAxis = Rounded(Vector3.Transform(Vector3.UnitX, axes), 2), YAxis = Rounded(Vector3.Transform(Vector3.UnitY, axes), 2), ZAxis = Rounded(Vector3.Transform(Vector3.UnitZ, axes), 2),
                };
            }),
            Seats = model.Seats.Order(),
            Spots = model.Spots.Where(spot => spot.Key.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToDictionary(spot => spot.Key, spot => new
            {
                At = Rounded(spot.Value.Position, 3), Turn = MathF.Abs(spot.Value.Turn.W) > 0.99999f ? null : Rounded(Gta6AnimationProject.ToAngles(spot.Value.Turn), 1),
            }),
        });
    }

    // The game's clip dictionaries with all the words in their names, and the clips of the only one found; or those of the one asked for.
    static int PrintClips(string words, Dictionary<string, string> options, Lazy<Rpf9Keys> keys)
    {
        string? dictionary = options.GetValueOrDefault("dictionary"), more = null;
        string[] named = dictionary != null ? words.Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
        int most = CliOptions.Int(options, "limit", 100);
        if (dictionary == null)
        {
            var library = new Gta6ClipLibrary(Folders(options).Game, keys.Value);
            if (words.Length == 0)
                return PrintJson(new { Dictionaries = library.Names.Count, Topics = Gta6ClipLibrary.Topics.Select(topic => new { topic.Title, topic.Words, Found = library.Find(topic.Words).Count() }) });
            var found = library.Meant(words);
            if (found.Count != 1)
                return PrintJson(new { Found = found.Count, Dictionaries = found.Take(most) });
            dictionary = found[0];
            if (library.Find(dictionary + "@").Count() is > 0 and var others)
                more = $"{others} dictionaries have names that go on after this one: anim-clips {dictionary}@ lists them.";
        }
        var clips = SceneAssets(options, keys).Clips!(dictionary, PedOption(options) == Gta6PlayerPed.Lucia).Clips
            .Where(clip => named.All(word => clip.Name.Contains(word, StringComparison.OrdinalIgnoreCase))).ToArray();
        return PrintJson(new
        {
            Dictionary = dictionary,
            More = more,
            Found = clips.Length,
            Clips = clips.Take(most)
                .Select(clip => new { clip.Name, LastFrame = clip.FrameCount - 1, Fps = clip.FramesPerSecond, Seconds = MathF.Round(clip.Duration, 3) }),
        });
    }

    // The game's vehicles or props, or those with a text in their name or class; no more than --limit of the many props.
    static int PrintModels(Gta6ObjectKind kind, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var found = SceneModels(options, keys).Find(kind, options.GetValueOrDefault("filter") ?? "");
        return PrintJson(new { Found = found.Count, Models = found.Take(CliOptions.Int(options, "limit", 300)) });
    }

    static int PrintMovingProps(Dictionary<string, string> options, Rpf9Keys keys)
    {
        const int MostParts = 12;
        var models = SceneModels(options, keys);
        var found = models.WithParts(models.Find(Gta6ObjectKind.Prop, options.GetValueOrDefault("filter") ?? ""));
        return PrintJson(new
        {
            Found = found.Count,
            Models = found.Take(CliOptions.Int(options, "limit", 300)).Select(model => new
            {
                model.Prop.Name, model.Prop.Class, Parts = model.Parts.Count, Biggest = model.Parts.Take(MostParts).ToDictionary(part => part.Bone, part => MathF.Round(part.Size, 2)),
            }),
        });
    }

    static int PrintWindows() => PrintJson(Gta6AnimationLive.Windows().Select(window => new
    {
        Gta6AnimationProject.Load(window.State.Project).Name,
        window.State.File,
        window.State.Unsaved,
        window.State.Revision,
    }));

    static int ViewAnimation(string target, string output, Dictionary<string, string> options, Lazy<Rpf9Keys> keys)
    {
        var animation = FindAnimation(target);
        int last = animation.Project.LastFrame;
        string? camera = options.GetValueOrDefault("camera"), sides = options.GetValueOrDefault("views");
        if (camera != null && sides != null)
            throw new ArgumentException("--views shows the scene from its sides, --camera through a camera: give one of them.");
        var frames = options.GetValueOrDefault("frames")?.Split(',').Select(frame => int.Parse(frame, CultureInfo.InvariantCulture)).ToArray()
            ?? [.. new[] { 0, last / 4, last / 2, last * 3 / 4, last }.Distinct()];
        Gta6PoseView[] views = camera != null ? [] : [.. (sides ?? "front,left").Split(',').Select(view => CliOptions.Choice<Gta6PoseView>("views", view.Trim()))];
        var picture = new Gta6PosePictureOptions(frames, views, CliOptions.Int(options, "size", 400), options.GetValueOrDefault("near"), options.ContainsKey("walking"), camera);
        byte[] png = animation.Pipe != null ? Gta6AnimationLive.Ask(animation.Pipe, new Gta6LiveRequest(Gta6LiveCommand.View) { Picture = picture }).Picture!
            : DrawPicture(animation.Project, picture, options, keys);
        File.WriteAllBytes(output, png);
        if (camera != null)
            return PrintJson(new
            {
                Picture = Path.GetFullPath(output),
                Pictures = frames.Select(frame => $"frame {frame}: {(animation.Project.Camera(camera) ?? animation.Project.CameraAt(frame))?.Name ?? "the player's own camera, not drawn"}"),
                InARow = Math.Min(Gta6PosePicture.MostAcross, frames.Length), Floor = "squares of a metre",
            });
        return PrintJson(new { Picture = Path.GetFullPath(output), Columns = frames.Select(frame => $"frame {frame}"), Rows = views, Colours = "a ped's left side is blue, its right side red; objects are light blue; an orange cross is where an effect is, whose particles are only roughly as in the game" });
    }

    static byte[] DrawPicture(Gta6AnimationProject project, Gta6PosePictureOptions picture, Dictionary<string, string> options, Lazy<Rpf9Keys> keys)
    {
        string game = Folders(options).Game;
        var names = Gta6BoneNames.TryLoad(Gta6BoneNames.DefaultFile);
        var peds = project.Peds.Select(ped => ped.Female).Distinct().ToDictionary(female => female, female => Gta6PedAssembly.LoadDefault(game, keys.Value, female, names));
        return Gta6PosePicture.Draw(female => peds[female], SceneModels(options, keys.Value), project, picture, SceneAssets(options, keys).Clips, new Gta6ParticleLibrary(game, keys.Value).Read);
    }

    static int BuildAnimation(string target, Dictionary<string, string> options, Lazy<Rpf9Keys> keys)
    {
        string? output = options.GetValueOrDefault("out");
        bool install = options.ContainsKey("install"), shares = IsPackage(output);
        if (output == null && !install)
            throw new InvalidOperationException("Give --out <name.o6mod> to write the scene as a package to share, --out <name.zcd> for its clips alone, --install to add it to the mods folder, or both.");
        if (options.ContainsKey("version") && !shares)
            throw new ArgumentException("--version is that of a package: give --out <name.o6mod> too.");
        var project = FindAnimation(target).Project;
        if (!project.HasKeys)
            throw new InvalidOperationException("The animation has no keys yet.");
        string dictionary = project.DictionaryName;
        var assets = SceneAssets(options, keys);
        var built = Gta6AnimationImporter.Build(dictionary, project, assets);
        var (data, flags, clips) = built;
        string scene = Gta6SceneFile.Write(project, assets);
        var own = !install && !shares ? [] : project.OwnEffects.Select(effect =>
            (Built: Gta6ParticleInstaller.Build(Folders(options).Game, keys.Value, effect), Label: effect.Label ?? effect.Name)).ToArray();
        if (shares)
            Gta6ScenePackage.Write(output!, project, built, scene, own, SceneModels(options, keys.Value).PortedIn(project), options.GetValueOrDefault("version"));
        else if (output != null)
            File.WriteAllBytes(output, data);
        var log = new List<string>();
        if (install)
        {
            var (game, mods) = Folders(options);
            if (own.Length > 0)
                Gta6ParticleInstaller.RequireRoom(game, mods, keys.Value, [.. own.Select(effect => effect.Built.Dictionary)]);
            string[] archives = own.Length > 0 ? ["anim.rpf", "data.rpf"] : ["anim.rpf"];
            Gta6ModsArchive.Need(mods, archives);
            foreach (string archive in archives)
                Gta6ModsArchive.Ready(game, mods, archive, keys.Value);
            log.AddRange(Gta6AnimationImporter.Install(mods, keys.Value, dictionary, data, flags, Gta6AnimationImporter.Catalog(clips, "", ""), scene: scene));
            foreach (var (effect, label) in own)
                log.AddRange(Gta6ParticleInstaller.Install(mods, keys.Value, effect, label));
            SceneModels(options, keys.Value).NameForConsole(mods);
        }
        return PrintJson(new
        {
            Dictionary = dictionary, Clips = clips.Select(clip => clip.Name), clips[0].Frames, Seconds = MathF.Round(clips[0].Seconds, 3), File = output == null ? null : Path.GetFullPath(output),
            PageFlags = flags.ToString("X16", CultureInfo.InvariantCulture), Installed = install, Log = install ? log : null,
            Next = install ? $"Restart the game; the clips are in the menu under Animations > Addons, and the console plays them together: animscene {dictionary}."
                : shares ? $"Others open it with OpenSix, or use opensix gta6 package-install, and play it with animscene {dictionary} in the game's console." : null,
        });
    }

    static int UninstallAnimation(string dictionary, Dictionary<string, string> options, Rpf9Keys keys)
    {
        string mods = Folders(options).Mods;
        var installed = Gta6AnimationImporter.Installed(mods);
        if (!installed.Contains(dictionary))
            throw new InvalidOperationException($"No clip dictionary {dictionary} is installed. Installed: {(installed.Count == 0 ? "none" : string.Join(", ", installed))}.");
        return PrintJson(new { Uninstalled = dictionary, Log = Gta6AnimationImporter.Uninstall(mods, keys, dictionary) });
    }

    static int WaitForAnimation(string target, Dictionary<string, string> options)
    {
        const int Interval = 300;
        int since = CliOptions.Int(options, "since", 0);
        var end = DateTime.UtcNow.AddSeconds(CliOptions.Float(options, "timeout", 60));
        var animation = FindAnimation(target);
        string pipe = animation.Pipe ?? throw new InvalidOperationException($"No Scene Builder window has {target} open.");
        while (animation.State!.Revision <= since && DateTime.UtcNow < end)
        {
            Thread.Sleep(Interval);
            animation = Live(pipe, Gta6AnimationLive.Ask(pipe, new Gta6LiveRequest(Gta6LiveCommand.State)).State!);
        }
        return PrintAnimation(animation);
    }
}
