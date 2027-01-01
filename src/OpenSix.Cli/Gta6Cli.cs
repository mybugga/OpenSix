using System.Globalization;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;

static partial class Gta6Cli
{
    const string Usage = """
        opensix gta6 ls <archive>                         list the archive's entries (index, path, sizes)
        opensix gta6 replace <archive> <entry> <input>    replace an entry's data IN PLACE (keeps the table and
                                                          trailer byte-identical, which is what GTA VI requires).
                                                          Refuses when the replacement does not fit the entry's slot
                                                          or the entry is nested/resource/payload-encrypted.
        opensix gta6 replace-table <archive> <entry> <input>
                                                          Replace by rewriting the archive table. Larger replacements
                                                          fit, but the game may refuse the resulting archive because
                                                          its trailer no longer matches the table.

        opensix gta6 asset-stage <manifest.json> [--game <game>] [--output <new mods directory>]
                                                          Validate experimental native GTA VI asset additions.
                                                          With --output, build a fresh larp mods overlay.
        opensix gta6 sound-rel-order <input.dat166.rel> [<output.dat166.rel>]
                                                          Check a Sounds REL for the order the game looks names up in
                                                          (index in low-byte buckets, sound set rows by event). With an
                                                          output, write a fixed copy. Exit code 1 when out of order and
                                                          no output is given.
        opensix gta6 sound-rel-fix <input.dat166.rel> <output.dat166.rel> [--game <game>]
                                [--banks <Pack>\<bank>[,...]] [--category frontend_game] [--module <name>]
                                                          Make a Sounds REL's addon sounds playable: add the banks its
                                                          simple sounds name to its encrypted bank name table, put
                                                          rows that name a simple sound without a category behind a
                                                          category wrapper, and restore the lookup order.
        opensix gta6 audio-bank-register <audioconfig.dat26.rel> <names> <out-config> <out-names>
                                --banks <bank>=<file.awc>[,<bank>=<file.awc>...] [--pack Core.Resident] [--like alarms]
                                                          Register addon wave banks added to a pack's archive, so the
                                                          game loads them: a WaveSlot, WaveSlotsList entry and BankSizes
                                                          row each, copying the category fields of --like. List the
                                                          banks in the order of their entries in the pack's archive.

        opensix gta6 import-anim <file|folder>... --dict <name> [--game <game>] [--out <name.zcd>] [--install]
                                [--female] [--mods <game>\mods] [--archive <nested archive>] [--fps 30] [--in-place]
                                [--keep-rest-frames] [--label-prefix <text>] [--clip-prefix <text>] [--blender <blender.exe>]
                                [--gtav <GTA V folder | ped .ydd/.yft>] [--travel mover|root] [--footsteps]
                                                          Import animations onto Jason (or Lucia with --female) as one
                                                          clip dictionary: glTF/GLB, BVH, Unreal PSA and GTA V .ycd
                                                          directly, FBX, DAE and other Blender formats through
                                                          Blender. A .ycd plays on GTA V's skeleton: --gtav gives the
                                                          GTA V folder (found by itself in common places) or a ped
                                                          .ydd / .yft. Mixamo,
                                                          HumanIK/Rokoko, Unreal, Biped, CMU and GTA rigs map by name.
                                                          --out writes the .zcd (its page flags are printed for
                                                          asset-stage); --install adds it to <mods>\anim.rpf with its
                                                          clips under Animations > Addons, replacing an older version.
                                                          --in-place removes the root's travel (walk / run cycles).
                                                          Otherwise the ped goes where the clip goes; with --travel
                                                          root only its body does, and returns at the end.
                                                          --footsteps marks where the feet come down.

        opensix gta6 import-ped <gtav-ped-folder|part.ydd> --target jason [--outfit current|all] [--mods <game>\mods]
                                [--game <game>] [--only top,bottom,shoes,head,skin,eyes,hair,beard] [--eyes on|off]
                                [--dry-run]
                                                          Import a GTA V ped (component .ydd/.ytd files, .yft skeleton)
                                                          onto a GTA VI ped, through the mods folder: its upper body
                                                          over every top the target's outfits wear, lower body over
                                                          trousers and shorts, feet over shoes and boots, head shape and
                                                          face texture, skin tone, and short grooms over its hair and
                                                          beard. --outfit all (the default) takes every outfit's parts,
                                                          so it works whatever a saved game wears. --dry-run prints the
                                                          plan only. --target takes jason or a ped model name.
        opensix gta6 uninstall-ped [--mods <game>\mods] [--game <game>]
                                                          Undo every GTA V ped import: what it changed is the game's
                                                          own again, or another mod's.

        opensix gta6 add-ped <new-name> --like <donor-model> [--mods <game>\mods] [--game <game>]
                                                          Add a ped model beside the stock ones (none is renamed): the
                                                          new name spawns as the donor, with the donor's kit, skeleton
                                                          and parts. Up to 19 peds fit.

        opensix gta6 build-parts <model.glb> --map <mesh>=<gta6 part>,... --out <dir> [--textures <ytd dir>] [--retarget off]
                                                          Build custom part entries from a skinned glTF (GTA V bone
                                                          names, as converter/ fits them): every entry of each mapped
                                                          GTA VI part, any size, with the mesh's colour texture.
        opensix gta6 install-parts <dir> [--mods <game>\mods] [--game <game>]
                                                          Add the built parts to packs.rpf as the game reads it, in
                                                          place of the replaced entries.
        opensix gta6 add-textures <dir> [--game <game>]   Add the built parts' colour textures to the ped texture
                                                          databases as new textures (re-running replaces them).
        opensix gta6 register-textures <dir> [--game <game>]
                                                          List them in the parts' texture registries
                                                          (metaped_textures_<x>), which the game requires.
        opensix gta6 install-kit <dir> --like <donor> [--game <game>]
                                                          Point the donor's kit at them (albedo; the legacy peds'
                                                          normal and material maps).

        Model porter (the same as OpenSix's Tools > Port Model to GTA VI):
        opensix gta6 port <options.json> [--pack <out.o6ped>] [--pack-only] [--work <dir>] [--blender <blender.exe>]
                                                          Port a model as an addon ped: import it in Blender, fit it to
                                                          GTA VI's skeleton, build its parts and textures into a pack
                                                          file (one per model, like a dlc.rpf) and put it into the mods
                                                          folder. Options: see Gta6PortOptions (old converter configs
                                                          load too).

        The porters install what they make: port, port-auto, clothing-port, vehicle-port, weapon-port and object-port. With
        --pack-only they just make the pack, a file to share or to put into a mod package, and change neither the game nor the
        mods folder. (Packs of weapons and objects leave out what is GTA V's own: gunshots, parts and textures.) --dry-run
        (or --dry) says what would come out and whether the mod loader is new enough for it, and changes neither as well;
        port-auto then only prints the settings, the others port to find out, which takes as long as usual. --install,
        needed before, is still taken.
        opensix gta6 rig-model <model file> [--out <dir>] [--rig auto|always|never] [--stiff]
                               [--markers <name>=<x>,<y>,<z>;...] [--blender <blender.exe>]
                                                          Import a model file as the porter does (FBX, glTF, VRM,
                                                          .blend, OBJ, Collada, USD, 3DS, PLY, STL) and give it GTA V's
                                                          skeleton: its own bones renamed (Mixamo, Unreal, VRoid,
                                                          Rigify, Daz, Character Creator, Biped, Source, MMD...), or a
                                                          new skeleton with skin weights when it has none (--rig always:
                                                          even when it has one). Writes source.blend and source.glb to
                                                          --out, and prints the markers a new skeleton was placed by
                                                          (chin, L.shoulder, L.elbow, L.wrist, groin, L.knee, L.ankle and
                                                          the R. ones); --markers moves any of them (Blender's x, y, z in
                                                          metres). --stiff: pieces that mostly follow one bone don't bend
                                                          (robots, armour). The port options take the same as "rig".
        opensix gta6 port-auto <file|folder|.zip|.rar|.7z|dlc.rpf>... [--pack-only] [--dry-run]
                                                          Find the GTA V peds (or packs) in what is given, choose their
                                                          settings and port them (--dry-run: only print the settings).
        opensix gta6 clothing-port <folder|.zip|.rar|.7z|.oiv|.rpf|.ydd> [--name <name>] [--for jason|lucia|male|female]
                                   [--replace <part>|worn] [--as <kind>] [--donor <part>] [--only <uppr_000_u,...>]
                                   [--label <text>] [--keep-skin] [--donor-masks|--no-donor-masks] [--work <dir>] [--pack-only]
                                   [--dry-run]
                                                          Port GTA V clothes, hair, hats or glasses into a pack: as new
                                                          clothes, or in place of a part of the game (worn: of what the
                                                          wearer has on by default). pack-uninstall takes it out.
        opensix gta6 pack-install <file.o6ped>...         Install model packs (each replaces one of the same name), rebuilding once.
        opensix gta6 pack-uninstall <name>                Take a model pack out (the last one out leaves mods as it was).
        opensix gta6 pack-list                            The model packs installed in the mods folder.
        opensix gta6 pack-rebuild                         Rebuild what the installed packs add.
        opensix gta6 mods-check                           List what each tool installed in the mods folder and check
                                                          every changed archive: data cut off or written over, what
                                                          isn't in the game since an update of it, entries two tools
                                                          change, and vehicles with metadata under the game's or each
                                                          other's names (exit code 1 when something is wrong).
        opensix gta6 mods-loader [--update] [--runner <folder>]
                                                          The mod loader: OpenSix's plugin beside larp.exe (or
                                                          vodka.exe or tequila.exe),
                                                          which gives the game what is changed and added in the mods
                                                          folder. Says which one there is; --update installs or updates it.
                                                          --runner is the folder of that program, needed once.
        opensix gta6 mods-convert [--dry-run]             Do without the full copies of the game's archives that OpenSix
                                                          made before 0.10 ("Legacy copies"): what mods and you changed
                                                          in them is kept, and the copies move to mods\opensix\legacy.
                                                          --dry-run only lists them.
        opensix gta6 mods-convert --delete-old [--yes] | --back
                                                          Delete the old copies once the game was tried, or go back to them.
        opensix gta6 blender-check [--blender <exe>]      Find Blender and check Sollumz and PyMateria.
        opensix gta6 blender-install-sollumz <zip> [--blender <exe>]
                                                          Install the Sollumz add-on into Blender from its release zip.

        Vehicle porter (BETA: results vary by model; see docs/user-guide/cli.md):
        opensix gta6 vehicle-port <model.yft|folder|dlc.rpf|.zip|.rar|.7z> [--name <name>] [--donor <gta6 vehicle>] [--work <dir>]
                                  [--display-name <text>] [--make <text>] [--pack-only] [--dry-run] [--blender <exe>]
                                                          Port a GTA V vehicle as a GTA VI addon on the best-fitting
                                                          donor (or --donor): its body in the donor's bodies, its own
                                                          textures, hinges, lamps and names, into a vehicle pack.
        opensix gta6 vehicle-check <file.o6veh>           Check a vehicle pack: its far models against its close one, and
                                                          its driver's place against the seat.
        opensix gta6 vehicle-install <file.o6veh>         Install a vehicle pack (the game must be closed).
        opensix gta6 vehicle-uninstall <name>             Take a vehicle pack out.
        opensix gta6 vehicle-shops                        Let the addon vehicles be registered as your own at a Pay 'n'
                                                          Spray. Those installed since OpenSix 0.10.0 can be already.
        opensix gta6 weapon-port <dlc.rpf|.zip|.rar|.7z|folder>... [--donor <WEAPON_*>] [--weapon <WEAPON_*>] [--gtav <GTA V folder>]
                                [--shot <file.wav>] [--pack-only] [--dry-run]
                                                          Install the weapons of GTA V add-on weapon mods as GTA VI addon
                                                          weapons, each on a GTA VI weapon of its kind (or --donor): its
                                                          own name, slot, range, stats and model, and from your GTA V
                                                          its own gunshot and the parts its mod leaves to GTA V (a
                                                          magazine). GTA V is looked for in the usual places; --gtav
                                                          names another folder. --shot gives a gunshot of your
                                                          own instead, which --pack-only can share.
        opensix gta6 weapon-install <file.o6weapon>...    Install weapon packs (the game must be closed).
        opensix gta6 weapon-uninstall <WEAPON_*>          Take an addon weapon out.
        opensix gta6 weapon-list                          List the addon weapons.
        opensix gta6 weapon-sounds                        Rebuild the addon weapons' gunshots after addon sounds were
                                                          added or removed, which stay silent until then.
        opensix gta6 object-port <.ydr|.yft|.blend|.fbx|.glb|.obj|.zip|.rar|.7z|.rpf|folder> [--object <model>] [--name <new name>] [--replace <game prop>]
                                [--size <metres>] [--gtav <GTA V folder>] [--movable] [--colours] [--pack-only] [--dry-run]
                                [--blender <blender.exe>]
                                                          Install the models of a GTA V object mod as GTA VI addon props
                                                          (only one with --object, under another name with --name), or one
                                                          of them instead of a prop of the game. A name the game has
                                                          already gets _addon behind it. GTA V's own textures that a
                                                          mod uses come from your GTA V, which is looked for in the
                                                          usual places; --gtav names another folder. Objects fall and
                                                          are pushed if they do in GTA V; --movable makes them, for
                                                          mods that don't say (no .ytyp). --colours
                                                          adds each other colour a sign or the like can have in
                                                          GTA V as an object of its own (<name>_tint<number>).
                                                          A model file of another program (.blend, FBX, glTF, VRM,
                                                          OBJ, Collada, USD, 3DS, PLY, STL) is read with Blender; what
                                                          is visible in it becomes one object, --size metres along
                                                          its longest side, or as large as the file has it.
        opensix gta6 object-install <file.o6prop>...      Install prop packs (the game must be closed).
        opensix gta6 object-uninstall <name>              Take an addon object out, or all those of a mod (as object-list
                                                          names it).
        opensix gta6 object-list                          List the addon objects.

        Developer commands, for looking into formats (their arguments change without notice):
            export-ped, name-hash, packs-extract, packs-find, packs-place, kits-find, kit-textures, kit-albedo-test,
            pso-slots, pso-maps, ydd-tex, ytd-raw, ytd-list, ttpf-alias, ttpf-read, tex-find, paint-parts, unpaint-parts,
            part-info, vehicle-info, vehicle-donors, vehicle-registry, vehicle-bounds, vehicle-body, ped-outfits,
            redirect-copy

        <entry> is either an entry index (printed by `ls`) or the entry's path inside the archive. For a path, the
        entry must have one (not every entry is named in the archive).

        Use --keys <file> to override the OpenSix GTA VI key file (default: %LOCALAPPDATA%\OpenSix\Keys\gta6-keys.bin).
        Without --game (or --mods), commands use OPENSIX_GAME_DIR, else the GTA VI folder last opened in OpenSix.
        """;

    public static int Run(List<string> args, Dictionary<string, string> options)
    {
        if (args.Count < 2 || args[1] is "help" || options.ContainsKey("help"))
        {
            Console.Error.WriteLine(Usage + Environment.NewLine + FilesUsage + Environment.NewLine + PackagesUsage + Environment.NewLine + AnimationsUsage + Environment.NewLine + ParticlesUsage + Environment.NewLine + EffectsUsage);
            return args.Count >= 2 && args[1] == "help" ? 0 : 2;
        }

        var keys = new Lazy<Rpf9Keys>(() => LoadKeys(options));
        switch (args[1])
        {
            case "ls" when args.Count == 3:
                return List(args[2], keys.Value);
            case "replace" when args.Count == 5:
                return Replace(args[2], args[3], args[4], keys.Value, inPlace: true);
            case "replace-table" when args.Count == 5:
                return Replace(args[2], args[3], args[4], keys.Value, inPlace: false);
            case "asset-stage" when args.Count == 3:
                return PrintLog(OpenSix.Core.Formats.Gta6.Gta6AssetAddons.Stage(args[2], Folders(options).Game,
                    options.GetValueOrDefault("output"), keys.Value));
            case "sound-rel-order" when args.Count is 3 or 4:
            {
                var (log, inOrder) = OpenSix.Core.Formats.Gta6.Gta6AssetAddons.OrderSoundModule(args[2], args.Count == 4 ? args[3] : null);
                PrintLog(log);
                return inOrder || args.Count == 4 ? 0 : 1;
            }
            case "sound-rel-fix" when args.Count == 4:
                return PrintLog(OpenSix.Core.Formats.Gta6.Gta6AssetAddons.FixSoundModule(args[2], args[3], Folders(options).Game,
                    options.GetValueOrDefault("module"),
                    (options.GetValueOrDefault("banks") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                    options.GetValueOrDefault("category") ?? "frontend_game"));
            case "audio-bank-register" when args.Count == 6 && options.ContainsKey("banks"):
                return PrintLog(OpenSix.Core.Formats.Gta6.Gta6AssetAddons.RegisterAudioBanks(args[2], args[3], args[4], args[5],
                    options.GetValueOrDefault("pack") ?? "Core.Resident", options.GetValueOrDefault("like") ?? "alarms",
                    options["banks"].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(bank =>
                        bank.Split('=', 2) is [var name, var file] ? (name, file)
                            : throw new InvalidOperationException($"Give each bank as <bank>=<file.awc>, not '{bank}'.")).ToArray()));
            case "import-anim" when args.Count >= 3 && options.ContainsKey("dict"):
                return ImportAnimations(args.Skip(2).ToList(), options, keys.Value);
            case "anim-help" when args.Count == 2:
                Console.WriteLine(AnimationsGuide + Environment.NewLine + Environment.NewLine + AnimationsUsage);
                return 0;
            case "anim-windows" when args.Count == 2:
                return PrintWindows();
            case "anim-new" when args.Count == 3:
                return NewAnimation(args[2], options, keys);
            case "anim-set" when args.Count == 3:
                return EditAnimation(args[2], [AnimationSettings(options)], options, keys);
            case "anim-add" when args.Count == 4:
                return EditAnimation(args[2], [AddEdit(args[3], options)], options, keys);
            case "anim-cut" when args.Count == 5:
                return EditAnimation(args[2], [new Gta6AnimationEdit { Op = Gta6EditKind.Cut, Frame = int.Parse(args[3], CultureInfo.InvariantCulture), Who = args[4] }], options, keys);
            case "anim-place" when args.Count == 4:
                return EditAnimation(args[2], [PartEdit(new Gta6AnimationEdit { Op = Gta6EditKind.Set, Who = args[3] }, options)], options, keys);
            case "anim-remove" when args.Count == 4:
                return EditAnimation(args[2], [new Gta6AnimationEdit { Op = Gta6EditKind.Remove, Who = args[3] }], options, keys);
            case "anim-vehicles" when args.Count == 2:
                return PrintModels(Gta6ObjectKind.Vehicle, options, keys.Value);
            case "anim-props" when args.Count == 2 && options.ContainsKey("with-parts"):
                return PrintMovingProps(options, keys.Value);
            case "anim-props" when args.Count == 2:
                return PrintModels(Gta6ObjectKind.Prop, options, keys.Value);
            case "anim-weapons" when args.Count == 2:
                return PrintModels(Gta6ObjectKind.Weapon, options, keys.Value);
            case "anim-shoot" when args.Count == 5:
                return EditAnimation(args[2], [ShootEdit(args[3], args[4], options)], options, keys);
            case "anim-spots" when args.Count == 4:
                return PrintSpots(args[2], args[3], options, keys);
            case "anim-pose" when args.Count == 5:
                return EditAnimation(args[2], [new Gta6AnimationEdit
                {
                    Op = Gta6EditKind.Pose, Who = options.GetValueOrDefault("who"), Pose = args[3], Bone = options.GetValueOrDefault("bone"), Frame = int.Parse(args[4], CultureInfo.InvariantCulture),
                }], options, keys);
            case "anim-poses" when args.Count == 2:
                return PrintPoses();
            case "anim-save-pose" when args.Count == 5:
                return SavePose(args[2], args[3], int.Parse(args[4], CultureInfo.InvariantCulture), options, keys);
            case "anim-delete-pose" when args.Count == 3:
                Gta6OwnPoses.Delete(args[2]);
                return PrintPoses();
            case "anim-hold" when args.Count == 4:
                return EditAnimation(args[2], [HoldEdit(options) with { Who = options.GetValueOrDefault("who"), Bone = args[3] }], options, keys);
            case "anim-carry" when args.Count == 4:
                return EditAnimation(args[2], [CarryEdit(args[3], options)], options, keys);
            case "anim-clips":
                return PrintClips(string.Join(' ', args.Skip(2)), options, keys);
            case "anim-take" when args.Count >= 4:
                return EditAnimation(args[2], [TakeEdit(args[3], [.. args.Skip(4)], options)], options, keys);
            case "anim-release" when args.Count == 3:
                return EditAnimation(args[2], [KeysEdit(Gta6EditKind.Release, options)], options, keys);
            case "anim-bones" when args.Count == 2:
                return PrintBones(options, keys);
            case "anim-show" when args.Count == 3:
                return ShowAnimation(args[2], options, keys);
            case "anim-key" when args.Count == 5:
                return EditAnimation(args[2], [KeyEdit(args[3], args[4], options)], options, keys);
            case "anim-spin" when args.Count == 4:
                return EditAnimation(args[2], [new Gta6AnimationEdit
                {
                    Op = Gta6EditKind.Spin, Who = options.GetValueOrDefault("who"), Bone = args[3], Axis = options.GetValueOrDefault("axis"),
                    Turns = options.ContainsKey("turns") ? CliOptions.Float(options, "turns", 1) : null,
                    From = options.ContainsKey("from") ? CliOptions.Int(options, "from", 0) : null, To = options.ContainsKey("to") ? CliOptions.Int(options, "to", 0) : null,
                }], options, keys);
            case "anim-delete" when args.Count == 3:
                return EditAnimation(args[2], [KeysEdit(Gta6EditKind.Delete, options)], options, keys);
            case "anim-move" when args.Count == 4:
                return EditAnimation(args[2], [KeysEdit(Gta6EditKind.Move, options) with { By = int.Parse(args[3], CultureInfo.InvariantCulture) }], options, keys);
            case "anim-copy" when args.Count == 5:
                return EditAnimation(args[2], [new Gta6AnimationEdit
                {
                    Op = Gta6EditKind.Copy, Who = options.GetValueOrDefault("who"), Bones = AnimationBones(options),
                    From = int.Parse(args[3], CultureInfo.InvariantCulture), To = int.Parse(args[4], CultureInfo.InvariantCulture),
                }], options, keys);
            case "anim-loop" when args.Count == 3:
                return EditAnimation(args[2], [new Gta6AnimationEdit
                {
                    Op = Gta6EditKind.Loop, Who = options.GetValueOrDefault("who"), Frames = options.ContainsKey("frames") ? CliOptions.Int(options, "frames", 0) : null,
                }], options, keys);
            case "anim-mirror" when args.Count == 3:
                return EditAnimation(args[2], [MirrorEdit(options)], options, keys);
            case "anim-look" when args.Count == 4:
                return EditAnimation(args[2], [LookEdit(args[3], options)], options, keys);
            case "anim-apply" when args.Count == 4:
                return EditAnimation(args[2], ReadEdits(args[3]), options, keys);
            case "anim-view" when args.Count == 4:
                return ViewAnimation(args[2], args[3], options, keys);
            case "anim-build" when args.Count == 3:
                return BuildAnimation(args[2], options, keys);
            case "anim-installed" when args.Count == 2:
                return PrintJson(Gta6AnimationImporter.Installed(Folders(options).Mods));
            case "anim-uninstall" when args.Count == 3:
                return UninstallAnimation(args[2], options, keys.Value);
            case "anim-goto" when args.Count == 4:
                return AskWindow(args[2], new Gta6LiveRequest(Gta6LiveCommand.GoTo) { Frame = int.Parse(args[3], CultureInfo.InvariantCulture), Who = options.GetValueOrDefault("who"), Bone = options.GetValueOrDefault("bone") });
            case "anim-play" when args.Count == 3:
                return AskWindow(args[2], new Gta6LiveRequest(Gta6LiveCommand.Play));
            case "anim-pause" when args.Count == 3:
                return AskWindow(args[2], new Gta6LiveRequest(Gta6LiveCommand.Pause));
            case "anim-undo" when args.Count == 3:
                return AskWindow(args[2], new Gta6LiveRequest(Gta6LiveCommand.Undo));
            case "anim-redo" when args.Count == 3:
                return AskWindow(args[2], new Gta6LiveRequest(Gta6LiveCommand.Redo));
            case "anim-save" when args.Count == 3:
                return AskWindow(args[2], new Gta6LiveRequest(Gta6LiveCommand.Save) { File = options.TryGetValue("out", out var copy) ? Path.GetFullPath(copy) : null });
            case "anim-wait" when args.Count == 3 && options.ContainsKey("since"):
                return WaitForAnimation(args[2], options);
            case "import-ped" when args.Count == 3:
                return ImportPed(args[2], options, keys.Value);
            case "uninstall-ped" when args.Count == 2:
                return UninstallPed(options, keys.Value);
            case "add-ped" when args.Count == 3 && options.ContainsKey("like"):
                return AddPed(args[2], options["like"], options, keys.Value);
            case "export-ped" when args.Count is 2 or 3 && options.ContainsKey("out"):
                return ExportPed(args.Count == 3 ? args[2] : null, options, keys.Value);
            case "build-parts" when args.Count == 3 && options.ContainsKey("out") && options.ContainsKey("map"):
                return BuildParts(args[2], options, keys.Value);
            case "port" when args.Count == 3:
                return Port(args[2], options, keys.Value);
            case "name-hash" when args.Count >= 3:
                foreach (string text in args.Skip(2))
                    Console.WriteLine($"{Rpf9Names.Hash(text):X16} {text}");
                return 0;
            case "vehicle-port" when args.Count == 3:
                return VehiclePort(args[2], options, keys.Value);
            case "vehicle-install" when args.Count == 3:
                return PrintLog(OpenSix.Core.Formats.Gta6.Port.Gta6VehicleInstaller.Install(args[2], Folders(options).Game, Folders(options).Mods, keys.Value,
                    options.GetValueOrDefault("donor-redirect") is { } redirect ? redirect.Equals("yes", StringComparison.OrdinalIgnoreCase) : null));
            case "vehicle-uninstall" when args.Count == 3:
                return PrintLog(OpenSix.Core.Formats.Gta6.Port.Gta6VehicleInstaller.Uninstall(args[2], Folders(options).Game, Folders(options).Mods, keys.Value));
            case "vehicle-shops" when args.Count == 2:
                return PrintLog(OpenSix.Core.Formats.Gta6.Port.Gta6ItemInstaller.Rebuild(Folders(options).Game, Folders(options).Mods, keys.Value) is { Count: > 0 } done
                    ? done : ["No addon vehicle with a name of its own is installed."]);
            case "weapon-port" when args.Count >= 3:
                return PortWeapons(args[2..], options, keys.Value);
            case "weapon-install" when args.Count >= 3:
                return PrintLog(OpenSix.Core.Formats.Gta6.Port.Gta6WeaponPort.InstallPacks(args[2..], Folders(options).Game, Folders(options).Mods, keys.Value));
            case "weapon-uninstall" when args.Count == 3:
                return PrintLog(OpenSix.Core.Formats.Gta6.Port.Gta6WeaponPort.Uninstall(args[2], Folders(options).Game, Folders(options).Mods, keys.Value));
            case "weapon-sounds" when args.Count == 2:
                return PrintLog(OpenSix.Core.Formats.Gta6.Port.Gta6WeaponPort.RebuildSounds(Folders(options).Game, Folders(options).Mods, keys.Value));
            case "weapon-list" when args.Count == 2:
                return PrintLog([.. OpenSix.Core.Formats.Gta6.Port.Gta6WeaponPort.Load(Folders(options).Mods).Weapons
                    .Select(w => $"{w.Name}  \"{w.DisplayName}\"  on {w.Donor}  (from {w.Source})")]);
            case "object-port" when args.Count == 3:
                return PortObject(args[2], options, keys.Value);
            case "object-install" when args.Count >= 3:
                return PrintLog(OpenSix.Core.Formats.Gta6.Port.Gta6ObjectPort.InstallPacks(args[2..], Folders(options).Game, Folders(options).Mods, keys.Value));
            case "object-uninstall" when args.Count == 3:
                return PrintLog(OpenSix.Core.Formats.Gta6.Port.Gta6ObjectPort.Uninstall(args[2], Folders(options).Game, Folders(options).Mods, keys.Value));
            case "object-list" when args.Count == 2:
                return PrintLog([.. OpenSix.Core.Formats.Gta6.Port.Gta6ObjectPort.Load(Folders(options).Mods).Objects
                    .Select(o => o.Replaces == null ? $"{o.Name}  (from {o.Source})" : $"{o.Name}  instead of {o.Replaces}  (from {o.Source})")]);
            case "particle-list" when args.Count is 2 or 3:
                return ListParticles(args.Count == 3 ? args[2] : "", options, keys.Value);
            case "particle-show" when args.Count == 3:
                return ShowParticles(args[2], options, keys.Value);
            case "particle-make" when args.Count == 4 && options.ContainsKey("name"):
                return MakeParticles(args[2], args[3], options, keys.Value);
            case "particle-installed" when args.Count == 2:
                return ListInstalledParticles(options);
            case "particle-uninstall" when args.Count == 3:
                return PrintLog(OpenSix.Core.Formats.Gta6.Gta6ParticleInstaller.Uninstall(Folders(options).Mods, keys.Value, args[2]));
            case "particle-names" when args.Count == 2:
                return NameParticles(options, keys.Value);
            case "effect-help" when args.Count == 2:
                Console.WriteLine(EffectsGuide + Environment.NewLine + Environment.NewLine + EffectsUsage);
                return 0;
            case "effect-windows" when args.Count == 2:
                return PrintEffectWindows();
            case "effect-new" when args.Count == 5:
                return NewEffect(args[2], args[3], args[4], options, keys.Value);
            case "effect-show" when args.Count == 3:
                return PrintEffect(FindEffect(args[2]), EffectSource(options, keys.Value));
            case "effect-set" when args.Count == 3:
                return EditEffect(args[2], [EffectSettings(options)], options, keys.Value);
            case "effect-start" when args.Count == 5:
                return EditEffect(args[2], [new Gta6ParticleEdit { Dictionary = args[3], Effect = args[4] }], options, keys.Value);
            case "effect-apply" when args.Count == 4:
                return EditEffect(args[2], Gta6ParticleEdit.Read(args[3] == "-" ? Console.In.ReadToEnd() : File.ReadAllText(args[3])), options, keys.Value);
            case "effect-view" when args.Count == 4:
                return ViewEffect(args[2], args[3], options, keys.Value);
            case "effect-build" when args.Count == 3:
                return BuildEffect(args[2], options, keys.Value);
            case "effect-undo" when args.Count == 3:
                return AskEffectWindow(args[2], new Gta6ParticleRequest(Gta6ParticleCommand.Undo), options, keys.Value);
            case "effect-redo" when args.Count == 3:
                return AskEffectWindow(args[2], new Gta6ParticleRequest(Gta6ParticleCommand.Redo), options, keys.Value);
            case "effect-save" when args.Count == 3:
                return AskEffectWindow(args[2], new Gta6ParticleRequest(Gta6ParticleCommand.Save) { File = options.TryGetValue("out", out var project) ? Path.GetFullPath(project) : null }, options, keys.Value);
            case "effect-wait" when args.Count == 3 && options.ContainsKey("since"):
                return WaitForEffect(args[2], options, keys.Value);
            case "rig-model" when args.Count == 3:
                return RigModel(args[2], options);
            case "port-auto" when args.Count >= 3:
                return PortAuto(args.Skip(2).ToList(), options, keys.Value);
            case "clothing-port" when args.Count == 3:
                return ClothingPort(args[2], options, keys.Value);
            case "pack-install" when args.Count >= 3:
                return AddonLines(options, (game, mods) => OpenSix.Core.Formats.Gta6.Port.Gta6AddonInstaller.Install(args.Skip(2).ToList(), game, mods, keys.Value, new ConsoleProgress()));
            case "pack-uninstall" when args.Count == 3:
                return AddonLines(options, (game, mods) => OpenSix.Core.Formats.Gta6.Port.Gta6AddonInstaller.Uninstall(args[2], game, mods, keys.Value, new ConsoleProgress()));
            case "pack-rebuild" when args.Count == 2:
                return AddonLines(options, (game, mods) => OpenSix.Core.Formats.Gta6.Port.Gta6AddonInstaller.Rebuild(game, mods, keys.Value, new ConsoleProgress()));
            case "mods-check" when args.Count == 2:
                return ModsCheck(options, keys.Value);
            case "mods-loader" when args.Count == 2:
                return ModsLoader(options);
            case "mods-convert" when args.Count == 2:
                return ModsConvert(options, keys.Value);
            case "pack-list" when args.Count == 2:
            {
                var (_, mods) = Folders(options);
                var state = OpenSix.Core.Formats.Gta6.Port.Gta6AddonInstaller.Load(mods);
                foreach (var pack in state.Packs)
                    Console.WriteLine($"{pack.Name,-24} based on {pack.Donor,-24} {pack.File}");
                Console.WriteLine($"{state.Packs.Count} pack(s) installed.");
                return 0;
            }
            case "blender-check" when args.Count == 2:
            {
                string blender = BlenderPath(options);
                var status = OpenSix.Core.Tools.BlenderRunner.ProbeAsync(blender).GetAwaiter().GetResult();
                Console.WriteLine($"Blender:   {status.ExecutablePath} {status.Version ?? "(did not start)"} {(status.VersionOk ? "ok" : $"needs {OpenSix.Core.Tools.BlenderStatus.Minimum}+")}");
                Console.WriteLine($"Sollumz:   {status.Sollumz ?? "not installed/enabled (blender-install-sollumz <zip>; " + OpenSix.Core.Tools.BlenderRunner.SollumzReleases + ")"}");
                Console.WriteLine($"PyMateria: {(status.PyMateria ? "ok" : "missing: in Blender, Edit > Preferences > Add-ons > Sollumz, install the optional dependency")}");
                if (status.Problem != null)
                    Console.WriteLine($"Problem:   {status.Problem}");
                return status.Ready ? 0 : 1;
            }
            case "blender-install-sollumz" when args.Count == 3:
                foreach (string line in OpenSix.Core.Tools.BlenderRunner.InstallSollumzAsync(BlenderPath(options), args[2]).GetAwaiter().GetResult())
                    Console.WriteLine(line);
                return 0;
            case "install-kit" when args.Count == 3 && options.ContainsKey("like"):
                return AddonLines(options, (game, mods) => OpenSix.Core.Formats.Gta6.Gta6AddonParts.InstallKit(game, Path.Combine(mods, "packs.rpf"), keys.Value, options["like"], args[2],
                    ownNormals: options.GetValueOrDefault("normals") == "own"));
            case "kit-albedo-test" when args.Count == 4 && options.ContainsKey("parts"):
                return KitAlbedoTest(args[2], args[3], options, keys.Value);
            case "packs-extract" when args.Count == 4:
            {
                var (game, _) = Folders(options);
                using var packs = Rpf9Archive.Open(Path.Combine(game, "packs.rpf"), keys.Value, Rpf9Names.Shared());
                var entry = packs.Entries.First(e => string.Equals(e.Path, args[2], StringComparison.OrdinalIgnoreCase));
                File.WriteAllBytes(args[3], packs.Extract(entry));
                Console.WriteLine($"{entry.Path}: {entry.Size:N0} bytes, compression {entry.Compression}");
                return 0;
            }
            case "pso-slots" when args.Count == 4:
                foreach (var (g, j, c, k) in OpenSix.Core.Formats.Gta6.Gta6TextureRegistry.Slots(File.ReadAllBytes(args[2]), uint.Parse(args[3], NumberStyles.HexNumber)))
                    Console.WriteLine($"{g} {j} {c:X2} {k:X16}");
                return 0;
            case "pso-maps" when args.Count == 3:
                foreach (string line in OpenSix.Core.Formats.Gta6.Gta6TextureRegistry.Describe(File.ReadAllBytes(args[2])))
                    Console.WriteLine(line);
                return 0;
            case "kit-textures" when args.Count >= 3:
            {
                var (game, _) = Folders(options);
                var materials = OpenSix.Core.Formats.Gta6.Gta6PedMaterials.Load(game, keys.Value);
                foreach (string part in args.Skip(2))
                    foreach (var (albedo, normal, material) in materials.KitTextures(part))
                        Console.WriteLine($"{part}: albedo {albedo:X16} normal {normal:X16} material {material:X16}");
                return 0;
            }
            case "ydd-tex" when args.Count == 5:
            {
                // An embedded texture of a .ydd as raw BGRA, and its channel means.
                var drawable = OpenSix.Core.Formats.Gtav.Drawable.LoadAll(File.ReadAllBytes(args[2]), Path.GetFileName(args[2]))[0];
                var texture = drawable.EmbeddedTextures!.Textures.First(t => string.Equals(t.Name, args[3], StringComparison.OrdinalIgnoreCase));
                var bgra = OpenSix.Core.Imaging.BcDecoder.DecodeToBgra(texture, 0);
                File.WriteAllBytes(args[4], bgra);
                double[] mean = new double[4];
                for (int i = 0; i < bgra.Length; i++)
                    mean[i % 4] += bgra[i];
                Console.WriteLine($"{texture.Name} {texture.Width}x{texture.Height} {texture.Format}: mean B {mean[0] / (bgra.Length / 4):F0} G {mean[1] / (bgra.Length / 4):F0} R {mean[2] / (bgra.Length / 4):F0} A {mean[3] / (bgra.Length / 4):F0}");
                return 0;
            }
            case "ytd-raw" when args.Count == 4:
            {
                var texture = OpenSix.Core.Formats.Gtav.TextureDictionary.Load(File.ReadAllBytes(args[2])).Textures[0];
                File.WriteAllBytes(args[3], OpenSix.Core.Imaging.BcDecoder.DecodeToBgra(texture, 0));
                Console.WriteLine($"{texture.Name} {texture.Width} {texture.Height} {texture.Format}");
                return 0;
            }
            case "ytd-list" when args.Count >= 3:
                foreach (string file in args.Skip(2))
                    try
                    {
                        var dictionary = OpenSix.Core.Formats.Gtav.TextureDictionary.Load(File.ReadAllBytes(file));
                        Console.WriteLine($"{Path.GetFileName(file)}: {string.Join(", ", dictionary.Textures.Select(t => $"{t.Name} {t.Width}x{t.Height}"))}");
                    }
                    catch (Exception error) { Console.WriteLine($"{Path.GetFileName(file)}: {error.Message}"); }
                return 0;
            case "packs-place" when args.Count == 3:
            {
                var (game, _) = Folders(options);
                using var packs = Rpf9Archive.Open(Path.Combine(game, "packs.rpf"), keys.Value, Rpf9Names.Shared());
                ulong hash = Rpf9Names.Hash(args[2]);
                var entry = packs.Entries.First(e => e.NameHash == hash && !e.IsArchive);
                var place = packs.TablePlace(entry);
                Console.WriteLine($"record {Convert.ToHexString(packs.DecryptedTable().AsSpan(place.RecordAt, 24))} row {Convert.ToHexString(place.Row)}");
                for (int i = 0; i < place.Items.Length; i += 8)
                    Console.WriteLine($"  item {i / 8}: {Convert.ToHexString(place.Items.AsSpan(i, 8))}");
                return 0;
            }
            case "kits-find" when args.Count >= 3:
            {
                // Which ped kit files (.zkit, in character_kits_streamed) hold each 64-bit value.
                var (game, _) = Folders(options);
                using var packs = Rpf9Archive.Open(Path.Combine(game, "packs.rpf"), keys.Value, Rpf9Names.Shared());
                var kitsEntry = packs.Entries.First(e => e.IsArchive && e.NameHash == Rpf9Names.Hash("packs/base/data/character_kits_streamed"));
                using var kits = packs.OpenNested(kitsEntry);
                var values = args.Skip(2).Select(h => BitConverter.GetBytes(ulong.Parse(h, NumberStyles.HexNumber))).ToList();
                foreach (var entry in kits.Entries.Where(e => e.IsResource))
                {
                    byte[] data;
                    try { data = kits.Extract(entry); } catch (Exception) { continue; }
                    foreach (var value in values)
                        for (int at = data.AsSpan().IndexOf(value), from = 0; at >= 0; from += at + 8, at = data.AsSpan(from).IndexOf(value))
                        {
                            int place = from + at;
                            Console.WriteLine($"{BitConverter.ToUInt64(value):X16} in {entry.Path ?? $"0x{entry.NameHash:X16}"} at 0x{place:X}:");
                            for (int k = -4; k < 12; k++)
                                if (place + k * 8 >= 0 && place + k * 8 + 8 <= data.Length)
                                    Console.WriteLine($"    {k * 8,4}: {BitConverter.ToUInt64(data, place + k * 8):X16}");
                        }
                }
                return 0;
            }
            case "packs-find" when args.Count >= 4:
                return PacksFind(args[2], args.Skip(3).Select(h => ulong.Parse(h, NumberStyles.HexNumber)).ToList(), options, keys.Value);
            case "ttpf-alias" when args.Count == 5:
                OpenSix.Core.Formats.Gta6.Gta6TexturePack.Alias(args[2], ulong.Parse(args[3], NumberStyles.HexNumber), ulong.Parse(args[4], NumberStyles.HexNumber));
                Console.WriteLine("aliased");
                return 0;
            case "tex-find" when args.Count == 4:
            {
                var (game, _) = Folders(options);
                var database = new OpenSix.Core.Formats.Gta6.Gta6TextureDatabase(game);
                ulong hash = ulong.Parse(args[2], NumberStyles.HexNumber);
                if (database.Find(hash) is not var (pack, entry))
                {
                    Console.WriteLine("not in any texture database");
                    return 1;
                }
                var texture = pack.ReadTexture(entry, "t", out int first);
                File.WriteAllBytes(args[3], OpenSix.Core.Imaging.BcDecoder.DecodeToBgra(texture, 0));
                Console.WriteLine($"{pack.Path}: {texture.Width}x{texture.Height} format {entry.DxgiFormat} levels {entry.Levels} (first read {first})");
                return 0;
            }
            case "ttpf-read" when args.Count == 5:
                return TtpfRead(args[2], ulong.Parse(args[3], NumberStyles.HexNumber), args[4]);
            case "register-textures" when args.Count == 3:
                return AddonLines(options, (game, mods) => OpenSix.Core.Formats.Gta6.Gta6AddonParts.RegisterTextures(game, Path.Combine(mods, "packs.rpf"), keys.Value, args[2]));
            case "add-textures" when args.Count == 3:
                return AddonLines(options, (game, mods) => OpenSix.Core.Formats.Gta6.Gta6AddonParts.AddTextures(game, mods, args[2]));
            case "unpaint-parts" when args.Count == 2:
                return AddonLines(options, OpenSix.Core.Formats.Gta6.Gta6AddonParts.Unpaint);
            case "paint-parts" when args.Count == 3 && options.ContainsKey("like"):
                return PaintParts(args[2], options, keys.Value);
            case "install-parts" when args.Count == 3:
                return InstallParts(args[2], options, keys.Value);
            case "part-info" when args.Count >= 3:
                return PartInfo(args.Skip(2).ToList(), options, keys.Value);
            case "vehicle-info" when args.Count >= 4:
                return VehicleInfo(args[2], args.Skip(3).ToList(), options, keys.Value);
            case "vehicle-check" when args.Count == 3:
                return VehicleCheck(args[2]);
            case "vehicle-donors" when args.Count == 3:
                return VehicleDonors(args[2], options, keys.Value);
            case "vehicle-registry" when args.Count >= 5:
            {
                // vehicle-registry <in.psin> <out.psin> <name>=<donor>...: the class registry with addon records added.
                var log = new List<string>();
                var pairs = args.Skip(4).Select(a => a.Split('=')).Select(p => (p[0], p[1])).ToList();
                File.WriteAllBytes(args[3], OpenSix.Core.Formats.Gta6.Port.Gta6VehicleRegistry.AddVehicles(File.ReadAllBytes(args[2]), pairs, log));
                return PrintLog(log);
            }
            case "vehicle-bounds" when args.Count == 4:
                return VehicleBounds(args[2], args[3], options, keys.Value);
            case "vehicle-body" when args.Count == 6:
                return VehicleBody(args[2], args[3], args[4], args[5], options, keys.Value);
            case "ped-outfits" when args.Count >= 3:
                return PedOutfits(args.Skip(2).ToList(), options, keys.Value);
            case "redirect-copy" when args.Count == 5:
                return RedirectCopy(int.Parse(args[2], CultureInfo.InvariantCulture), args[3], args[4], options, keys.Value);
            case "extract" when args.Count == 4:
                return ExtractFile(args[2], args[3], keys.Value);
            case "mods-replace" when args.Count == 4:
                return ModsReplace(args[2], args[3], options, keys.Value);
            case "mods-edits" when args.Count == 2:
                return ModsEditsList(options);
            case "mods-restore" when args.Count == 3:
                return ModsRestore(args[2], options, keys.Value);
            case "mods-reapply" when args.Count == 2:
                return ModsReapply(options, keys.Value);
            case "textures" when args.Count == 3:
                return Textures(args[2], keys.Value);
            case "texture-export" when args.Count == 5:
                return TextureExport(args[2], args[3], args[4], options, keys.Value);
            case "texture-replace" when args.Count == 5:
                return TextureReplace(args[2], args[3], args[4], options, keys.Value);
            case "sounds" when args.Count == 3:
                return Sounds(args[2], keys.Value);
            case "sound-export" when args.Count == 5:
                return SoundExport(args[2], args[3], args[4], keys.Value);
            case "sound-replace" when args.Count == 5:
                return SoundReplace(args[2], args[3], args[4], options, keys.Value);
            case "meta-export" when args.Count == 4:
                return MetaExport(args[2], args[3], keys.Value);
            case "script-export" when args.Count == 4:
                return ScriptExport(args[2], args[3], keys.Value);
            case "anim-export" when args.Count == 4:
                return AnimExport(args[2], args[3], keys.Value);
            case "package-info" when args.Count == 3:
                return PackageInfo(args[2]);
            case "package-install" when args.Count == 3:
                return PackageInstall(args[2], options);
            case "package-uninstall" when args.Count == 3:
                return PackageUninstall(args[2], options);
            case "package-list" when args.Count == 2:
                return PackageList(options);
            case "package-build" when args.Count == 4:
                return PackageBuild(args[2], args[3]);
            default:
                return ShowUsage(args[1]);
        }
    }

    // The usage of the one command that was typed wrong, when it is a known command; all of it otherwise.
    static int ShowUsage(string command)
    {
        var block = new List<string>();
        foreach (string line in (Usage + "\n" + FilesUsage + "\n" + PackagesUsage).Split('\n').Select(l => l.TrimEnd('\r')))
        {
            string text = line.TrimStart();
            if (text.StartsWith($"opensix gta6 {command} ", StringComparison.Ordinal) || text == $"opensix gta6 {command}")
                block.Add(line);
            else if (block.Count > 0 && (text.Length == 0 || text.StartsWith("opensix ", StringComparison.Ordinal)))
                break;
            else if (block.Count > 0)
                block.Add(line);
        }
        if (block.Count == 0)
        {
            Console.Error.WriteLine(DeveloperCommands.Contains(command)
                ? $"\"{command}\" is a developer command: check its arguments in Gta6Cli.cs."
                : $"Unknown command \"{command}\".\n\n{Usage}\n{FilesUsage}\n{PackagesUsage}");
            return 2;
        }
        Console.Error.WriteLine("The arguments don't match this command:");
        foreach (string line in block)
            Console.Error.WriteLine(line);
        Console.Error.WriteLine("Run \"opensix gta6 help\" to list every command.");
        return 2;
    }

    static readonly string[] DeveloperCommands = ["export-ped", "name-hash", "packs-extract", "packs-find", "packs-place", "kits-find",
        "kit-textures", "kit-albedo-test", "pso-slots", "pso-maps", "ydd-tex", "ytd-raw", "ytd-list", "ttpf-alias", "ttpf-read", "tex-find",
        "paint-parts", "unpaint-parts", "part-info", "vehicle-info", "vehicle-check", "vehicle-donors", "vehicle-registry", "vehicle-bounds", "vehicle-body",
        "ped-outfits", "redirect-copy"];

    static Rpf9Keys LoadKeys(Dictionary<string, string> options)
    {
        string path = options.GetValueOrDefault("keys") ?? Rpf9Keys.DefaultFile;
        if (!File.Exists(path))
            throw new FileNotFoundException(
                $"No GTA VI key file at {path}. Point --keys at a file produced by OpenSix's \"GTA VI keys\" import.",
                path);
        return Rpf9Keys.Load(path);
    }

    static int List(string path, Rpf9Keys keys)
    {
        // The path may go into nested archives (data.rpf\models\weapons.rpf).
        var (archive, close) = OpenSix.Core.Formats.Gta6.Gta6ArchivePath.OpenArchive(path, keys, Rpf9Names.Shared(), OpenSix.Core.Formats.Gta6.Port.Gta6ModsArchive.ChangesFor(path));
        using var closing = new Closing(close);
        Console.WriteLine($"{Path.GetFileName(path)}  {archive.Entries.Count} entries, trailer {archive.Header.TrailerSize:N0} bytes, " +
            $"schedule {archive.KeySchedule}{(archive.IsSalvaged ? " (salvaged)" : "")}");
        foreach (var entry in archive.Entries)
        {
            string name = entry.Path ?? $"<hash:{entry.NameHash:x16}>";
            string kind = entry.IsResource ? "res" : entry.IsEncrypted ? "enc" : "   ";
            Console.WriteLine($"{entry.Index,5}  {kind}  off=0x{entry.Offset:x10} stored={entry.StoredSize,12:N0} size={entry.Size,12:N0}  {name}{(entry.ChangedBy is { } owner ? $"  (changed by {owner})" : "")}");
        }
        return 0;
    }

    static int Replace(string archivePath, string entryRef, string inputPath, Rpf9Keys keys, bool inPlace)
    {
        int index;
        using (var archive = Rpf9Archive.Open(archivePath, keys, Rpf9Names.Shared()))
            index = ResolveEntry(archive, entryRef);
        var replacement = Rpf9Replacement.FromFile(inputPath);
        var edit = new Rpf9EntryEdit([index], replacement);
        if (inPlace)
        {
            Rpf9Archive.EditInPlace(archivePath, keys, [edit]);
            Console.WriteLine($"Replaced entry {index} of {Path.GetFileName(archivePath)} in place ({replacement.Length:N0} bytes).");
        }
        else
        {
            Rpf9Archive.Edit(archivePath, keys, [edit]);
            Console.WriteLine($"Replaced entry {index} of {Path.GetFileName(archivePath)} by rewriting the table.");
            Console.WriteLine("WARNING: GTA VI validates each archive's table against its end-of-file trailer. The game may refuse this archive.");
        }
        return 0;
    }

    // The game folder and mods folder from --game and --mods (each defaults from the other: <game>\mods), else
    // OPENSIX_GAME_DIR, else the GTA VI folder chosen in the OpenSix app.
    static (string Game, string Mods) Folders(Dictionary<string, string> options)
    {
        string? game = options.GetValueOrDefault("game"), mods = options.GetValueOrDefault("mods");
        if (game == null && mods != null && Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(mods))).Equals("mods", StringComparison.OrdinalIgnoreCase))
            game = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(mods)));
        if (game == null && Environment.GetEnvironmentVariable("OPENSIX_GAME_DIR") is { Length: > 0 } fromEnvironment)
            game = fromEnvironment;
        if (game == null && OpenSix.Core.SavedSettings.Gta6GameFolder() is { } saved)
        {
            if (!savedFolderShown)
                Console.Error.WriteLine($"Using the game folder {saved} (from OpenSix's settings; --game picks another).");
            savedFolderShown = true;
            game = saved;
        }
        if (game == null)
            throw new InvalidOperationException("Give the GTA VI game folder with --game (or its mods folder with --mods <game>\\mods), " +
                "or open the game once in OpenSix so it remembers the folder.");
        if (!File.Exists(Path.Combine(game, "packs.rpf")))
            throw new FileNotFoundException($"{game} has no packs.rpf: it is not a GTA VI game folder.");
        return (game, mods ?? Path.Combine(game, "mods"));
    }

    static bool savedFolderShown;

    static string TargetModel(string target) => target.ToLowerInvariant() switch
    {
        "jason" => OpenSix.Core.Formats.Gta6.Gta6PedAssembly.JasonModel,
        "lucia" => OpenSix.Core.Formats.Gta6.Gta6PedAssembly.LuciaModel,
        _ => target,
    };

    // Animations from outside files retargeted onto Jason / Lucia as one clip dictionary, written and / or installed.
    static int ImportAnimations(List<string> inputs, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (game, mods) = Folders(options);
        string dictionary = options["dict"];
        bool install = options.ContainsKey("install");
        string? output = options.GetValueOrDefault("out");
        if (!install && output == null)
            throw new InvalidOperationException("Give --out <name.zcd> to write the dictionary, --install to add it to the mods folder, or both.");
        var files = OpenSix.Core.Formats.Gta6.Gta6AnimationImporter.Inputs(inputs);
        var ped = OpenSix.Core.Formats.Gta6.Gta6PedAssembly.LoadDefault(game, keys, options.ContainsKey("female"),
            OpenSix.Core.Formats.Gta6.Gta6BoneNames.TryLoad(OpenSix.Core.Formats.Gta6.Gta6BoneNames.DefaultFile));
        var target = OpenSix.Core.Formats.Gta6.Gta6TargetSkeleton.From(ped.ViewSkeleton);
        float fps = CliOptions.Float(options, "fps", 30);
        var retarget = new OpenSix.Core.Formats.Gta6.Gta6RetargetOptions(fps, options.ContainsKey("in-place"), options.ContainsKey("keep-rest-frames"))
        {
            Travel = CliOptions.Choice<OpenSix.Core.Formats.Gta6.Gta6ClipTravel>("travel", options.GetValueOrDefault("travel") ?? "mover"),
            FootSteps = options.ContainsKey("footsteps"),
        };
        Console.WriteLine($"Importing {files.Count} file(s) onto {ped.Name} ({target.Bones.Length} bones) as {dictionary}...");
        bool female = options.ContainsKey("female");
        var (data, flags, clips) = OpenSix.Core.Formats.Gta6.Gta6AnimationImporter.Build(dictionary, files, target, retarget,
            options.GetValueOrDefault("blender"), options.GetValueOrDefault("clip-prefix"),
            () => OpenSix.Core.Formats.Gta6.Gta6AnimationReaders.LoadGtavSkeleton(options.GetValueOrDefault("gtav") ?? OpenSix.Core.Formats.Gtav.GtavAudioFolder.FindInstalled()
                ?? throw new InvalidOperationException("Give the GTA V game folder (or a ped .ydd / .yft) with --gtav to import .ycd clips."), female));
        foreach (var clip in clips)
        {
            Console.WriteLine($"  {clip.Name,-32} {clip.Frames,6} frames {clip.Seconds,7:0.00} s  {clip.Mapped,2} bones matched  <- {clip.Source}");
            if (clip.Mapped < 12)
                Console.WriteLine($"    few bones matched; unrecognised: {string.Join(", ", clip.Unmapped.Take(16))}");
        }
        if (output != null)
        {
            File.WriteAllBytes(output, data);
            Console.WriteLine($"Wrote {output} ({data.Length:N0} bytes, page flags {flags:X16}).");
        }
        if (install)
        {
            string prefix = options.GetValueOrDefault("label-prefix") ?? "", clipPrefix = options.GetValueOrDefault("clip-prefix") ?? "";
            var catalog = OpenSix.Core.Formats.Gta6.Gta6AnimationImporter.Catalog(clips, prefix, clipPrefix);
            PrintLog(OpenSix.Core.Formats.Gta6.Gta6AnimationImporter.Install(mods, keys, dictionary, data, flags, catalog, options.GetValueOrDefault("archive")));
            Console.WriteLine("Restart the game to load it.");
        }
        return 0;
    }

    static int PortWeapons(IReadOnlyList<string> sources, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (game, mods) = Folders(options);
        var (gtav, gtavKeys) = Gtav(options, "The weapons sound like their donors and lack the parts their mods leave to GTA V.");
        return PortFiles(options, "weapon-install", OpenSix.Core.Formats.Gta6.Port.Gta6ClothingPort.PackName(sources[0]) + OpenSix.Core.Formats.Gta6.Port.Gta6WeaponPack.Extension,
            OpenSix.Core.Formats.Gta6.Port.Gta6WeaponPort.Archives(sounding: false),
            (output, pack) => OpenSix.Core.Formats.Gta6.Port.Gta6WeaponPort.Install(sources, game, mods, keys, gtavKeys, options.GetValueOrDefault("donor"),
                options.GetValueOrDefault("weapon"), gtav, output, pack: pack, shot: options.GetValueOrDefault("shot")));
    }

    // The porters install what they make, unless told only to make it or to try.
    static bool Installs(Dictionary<string, string> options)
    {
        if (options.ContainsKey("pack-only") && options.ContainsKey("install"))
            throw new ArgumentException("--pack-only makes the pack without installing it: leave out --install, or --pack-only.");
        return !options.ContainsKey("pack-only") && !options.ContainsKey("dry-run");
    }

    // Ports weapons or objects, which change these archives: into the mods folder, into a pack (its path, given second), or on
    // trial into a folder (given first) that is deleted again.
    static int PortFiles(Dictionary<string, string> options, string installer, string packName, IEnumerable<string> archives, Func<string?, string?, IReadOnlyList<string>> port)
    {
        if (Installs(options))
            return PrintLog(port(null, null));
        if (!options.ContainsKey("dry-run"))
        {
            string pack = Path.Combine(OpenSix.Core.AppDataFolder.Path, "Porter", packName);
            PrintLog(port(null, pack));
            return NotInstalled(pack, installer, LoaderProblem(options, archives));
        }
        string trial = Directory.CreateTempSubdirectory("opensix-dry-run-").FullName;
        try
        {
            PrintLog(port(trial, null));
            return PrintLog([.. InTheWay(LoaderProblem(options, archives)), "Not installed: this was a dry run."]);
        }
        finally
        {
            Directory.Delete(trial, recursive: true);
        }
    }

    // What is said of a pack that was made and not installed.
    static int NotInstalled(string pack, string installer, string? problem) => PrintLog(
        [.. InTheWay(problem), $"Not installed: the pack is {pack} (gta6 {installer} installs it)."]);

    static IEnumerable<string> InTheWay(string? problem) => problem == null ? [] : ["It can't be installed as things are now. " + problem];

    static string? LoaderProblem(Dictionary<string, string> options, IEnumerable<string> archives) => OpenSix.Core.Formats.Gta6.Port.Gta6ModsArchive.Problem(Folders(options).Mods, archives);

    // The GTA V folder (--gtav, or one in the usual places) and keys, for what a mod leaves to GTA V; says which folder, or
    // what the port does without.
    static (string? Folder, OpenSix.Core.Crypto.GtaVKeys? Keys) Gtav(Dictionary<string, string> options, string without)
    {
        var keys = OpenSix.Core.Crypto.GtaVKeys.TryLoadFromDirectory(OpenSix.Core.Crypto.GtaVKeys.DefaultDirectory, out var found) ? found : null;
        string? folder = options.GetValueOrDefault("gtav") ?? (keys == null ? null : OpenSix.Core.Formats.Gtav.GtavAudioFolder.FindInstalled());
        Console.WriteLine(folder != null ? $"GTA V: {folder}."
            : $"GTA V: {(keys == null ? "OpenSix has no keys for it" : "no folder found; give yours with --gtav")}. {without}");
        return (folder, keys);
    }

    static int PortObject(string source, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (game, mods) = Folders(options);
        var (gtav, gtavKeys) = Gtav(options, "Textures of its own that the mod uses stay plain.");
        return PortFiles(options, "object-install", OpenSix.Core.Formats.Gta6.Port.Gta6ClothingPort.PackName(source) + OpenSix.Core.Formats.Gta6.Port.Gta6ObjectPack.Extension,
            [OpenSix.Core.Formats.Gta6.Port.Gta6ObjectPort.Levels],
            (output, pack) => OpenSix.Core.Formats.Gta6.Port.Gta6ObjectPort.Install(source, game, mods, keys, gtavKeys, options.GetValueOrDefault("object"), options.GetValueOrDefault("name"),
                options.GetValueOrDefault("replace"), gtav, options.ContainsKey("movable"), options.ContainsKey("colours"), output, pack: pack,
                size: OpenSix.Core.Formats.Gta6.Port.Gta6ObjectPort.Size(options.GetValueOrDefault("size")), blender: options.GetValueOrDefault("blender")));
    }

    static int ImportPed(string sourcePath, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (game, mods) = Folders(options);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var names = Rpf9Names.Shared();
        var source = OpenSix.Core.Formats.Gta6.Gta6PedSource.Scan(sourcePath);
        Console.WriteLine($"Source: {source.Name}, {source.Components.Count} components ({string.Join(", ", source.Components.Select(c => c.Slot).Distinct())}), " +
            $"skeleton {(source.SkeletonPath != null ? Path.GetFileName(source.SkeletonPath) : "none")}");
        string model = TargetModel(options.GetValueOrDefault("target", "jason"));
        bool all = !string.Equals(options.GetValueOrDefault("outfit", "all"), "current", StringComparison.OrdinalIgnoreCase);
        var progress = new ConsoleProgress();
        var target = OpenSix.Core.Formats.Gta6.Gta6PedImporter.ReadTarget(game, keys, names, model, all, progress);
        Console.Error.WriteLine();
        int? tone = OpenSix.Core.Formats.Gta6.Gta6PedImporter.SkinColour(source) is { } colour ? OpenSix.Core.Formats.Gta6.Gta6PedImporter.NearestSkinTone(colour) : null;
        var rows = OpenSix.Core.Formats.Gta6.Gta6PedImportPlan.Build(source, target, tone);
        if (options.GetValueOrDefault("only") is { } only)
        {
            var kinds = only.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(kind => CliOptions.Choice<OpenSix.Core.Formats.Gta6.Gta6ImportKind>("only", kind)).ToHashSet();
            foreach (var row in rows)
                row.Enabled &= kinds.Contains(row.Kind);
        }
        if (options.GetValueOrDefault("eyes") is { } eyes)
            foreach (var row in rows.Where(row => row.Kind == OpenSix.Core.Formats.Gta6.Gta6ImportKind.Eyes))
                row.Enabled = eyes.Equals("on", StringComparison.OrdinalIgnoreCase);
        Console.WriteLine($"Target: {model}, {(all ? "every outfit" : "its default outfit")}; game {game}; mods {mods}");
        Console.WriteLine($"Plan ({rows.Count(row => row.Enabled)} of {rows.Count} rows enabled):");
        foreach (var row in rows)
            Console.WriteLine($"  [{(row.Enabled ? "x" : " ")}] {row.Kind,-8} {row.Source,-40} -> {row.Target}{(row.Note.Length > 0 ? $"  ({row.Note})" : "")}");
        Console.WriteLine($"Read and planned in {clock.Elapsed.TotalSeconds:F1} s.");
        if (options.ContainsKey("dry-run"))
            return 0;
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
        var result = OpenSix.Core.Formats.Gta6.Gta6PedImporter.Import(source, target, rows, game, mods, keys, names, progress, cancel.Token);
        Console.Error.WriteLine();
        foreach (string line in result.Log)
            Console.WriteLine(line);
        if (result.Failures.Count > 0)
        {
            Console.WriteLine($"{result.Failures.Count} problems:");
            foreach (string failure in result.Failures)
                Console.WriteLine("  " + failure);
        }
        Console.WriteLine($"Files written under {mods}: {string.Join(", ", result.Files)}");
        Console.WriteLine($"Total {clock.Elapsed.TotalSeconds:F1} s; check {(result.Verified ? "passed" : "FAILED")}.");
        return result.Verified ? 0 : 1;
    }

    static int UninstallPed(Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (game, mods) = Folders(options);
        var progress = new ConsoleProgress();
        var result = OpenSix.Core.Formats.Gta6.Gta6PedImporter.Uninstall(game, mods, keys, progress);
        Console.Error.WriteLine();
        foreach (string line in result.Log)
            Console.WriteLine(line);
        Console.WriteLine($"Done in {result.Elapsed.TotalSeconds:F1} s.");
        return 0;
    }

    static int AddPed(string name, string donor, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (game, mods) = Folders(options);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (string line in OpenSix.Core.Formats.Gta6.Gta6AddonPeds.AddPed(game, mods, keys, name, donor))
            Console.WriteLine(line);
        Console.WriteLine($"Done in {clock.Elapsed.TotalSeconds:F1} s.");
        return 0;
    }

    // A GTA VI ped (its skeleton, parts and skin weights) as binary glTF, for Blender: the default man (Jason) or woman
    // (--female), or a ped model dressed by its kits (--body names its body fragment, ambient_malebody by default).
    static int ExportPed(string? model, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (game, _) = Folders(options);
        bool female = options.ContainsKey("female");
        var names = OpenSix.Core.Formats.Gta6.Gta6BoneNames.TryLoad(OpenSix.Core.Formats.Gta6.Gta6BoneNames.DefaultFile);
        var ped = model == null
            ? OpenSix.Core.Formats.Gta6.Gta6PedAssembly.LoadDefault(game, keys, female, names)
            : OpenSix.Core.Formats.Gta6.Gta6PedAssembly.LoadDressed(game, keys, model,
                options.GetValueOrDefault("body", female ? "ambient_femalebody" : "ambient_malebody"), names: names);
        OpenSix.Core.Formats.Gltf.GltfSkinnedWriter.Write(options["out"], ped.ViewSkeleton, ped.Drawables, ped.Parts);
        Console.WriteLine($"{ped.Name}: {ped.ViewSkeleton.Bones.Count} bones, {ped.Drawables.Count} parts ({string.Join(", ", ped.Parts)}) -> {options["out"]}");
        foreach (string issue in ped.Issues)
            Console.WriteLine("  note: " + issue);
        return 0;
    }

    // Custom parts from a skinned glTF (converter/): --map mesh=target,... each mesh built into every entry of the GTA VI
    // part it replaces, colour textures from the .ytd files of --textures.
    static int BuildParts(string gltf, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (game, _) = Folders(options);
        var map = options["map"].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(pair => pair.Split('=', 2)).Select(pair => new OpenSix.Core.Formats.Gta6.Gta6AddonPartMap(pair[0], pair[1])).ToList();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (string line in OpenSix.Core.Formats.Gta6.Gta6AddonParts.Build(gltf, map, options.GetValueOrDefault("textures"), game, keys,
            options["out"], retarget: options.GetValueOrDefault("retarget", "on") != "off",
            variants: options.TryGetValue("variants", out var v) ? v.Split(',').Select(p => p.Split('=')).ToDictionary(p => p[0], p => p[1]) : null,
            layers: options.TryGetValue("layers", out var l) ? l.Split(',').Select(p => p.Split('='))
                .ToDictionary(p => p[0], p => p[1].Split('+').Select(int.Parse).ToArray()) : null))
            Console.WriteLine(line);
        Console.WriteLine($"Done in {clock.Elapsed.TotalSeconds:F1} s.");
        return 0;
    }

    // Test: the model's kit with the albedo of each --parts part=0|embedded replaced, redirected.
    static int KitAlbedoTest(string model, string built, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (game, mods) = Folders(options);
        var parts = options["parts"].Split(',').Select(p => p.Split('=')).ToDictionary(p => p[0], p => p[1]);
        foreach (string line in OpenSix.Core.Formats.Gta6.Gta6AddonParts.KitAlbedoTest(game, Path.Combine(mods, "packs.rpf"), keys, model, parts, built,
            options.TryGetValue("normal", out var n) ? ulong.Parse(n, NumberStyles.HexNumber) : null,
            options.TryGetValue("material", out var m) ? ulong.Parse(m, NumberStyles.HexNumber) : null))
            Console.WriteLine(line);
        return 0;
    }

    // Which plain files of packs.rpf whose path starts with <prefix> hold each 64-bit value (little-endian), and where.
    static int PacksFind(string prefix, List<ulong> values, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (game, _) = Folders(options);
        using var packs = Rpf9Archive.Open(Path.Combine(game, "packs.rpf"), keys, Rpf9Names.Shared());
        foreach (var entry in packs.Entries.Where(e => !e.IsArchive && e.Path != null && e.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
        {
            byte[] data = packs.Extract(entry);
            foreach (ulong value in values)
            {
                var pattern = BitConverter.GetBytes(value);
                var hits = new List<int>();
                for (int at = data.AsSpan().IndexOf(pattern), from = 0; at >= 0; from += at + 1, at = data.AsSpan(from).IndexOf(pattern))
                    hits.Add(from + at);
                if (hits.Count > 0)
                    Console.WriteLine($"{value:X16} in {entry.Path} ({data.Length:N0} bytes) at {string.Join(", ", hits.Select(h => $"0x{h:X}"))}");
            }
        }
        return 0;
    }

    // Decodes one texture of a texture database to raw BGRA (<out>.bgra, width/height printed): a read-back check.
    static int TtpfRead(string file, ulong hash, string output)
    {
        var pack = OpenSix.Core.Formats.Gta6.Gta6TexturePack.Open(file);
        var entry = pack.Find(hash) ?? throw new InvalidOperationException("not found");
        var texture = pack.ReadTexture(entry, "check", out int first);
        File.WriteAllBytes(output, OpenSix.Core.Imaging.BcDecoder.DecodeToBgra(texture, 0));
        Console.WriteLine($"{texture.Width} {texture.Height} first {first} format {entry.DxgiFormat} page {entry.Page}");
        return 0;
    }

    static string BlenderPath(Dictionary<string, string> options) =>
        OpenSix.Core.Tools.BlenderRunner.Resolve(options.GetValueOrDefault("blender"))
        ?? throw new FileNotFoundException(options.ContainsKey("blender")
            ? $"There is no Blender at {options["blender"]}."
            : "Blender was not found: install it, choose it in OpenSix's options, or pass --blender <blender.exe>.");

    static int PrintLog(IReadOnlyList<string> log)
    {
        foreach (string line in log)
            Console.WriteLine(line);
        return 0;
    }

    // The clothing porter: a GTA V clothing mod to a pack of parts and kits, installed unless --pack-only.
    static int ClothingPort(string source, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (game, mods) = Folders(options);
        bool install = Installs(options);
        var port = new OpenSix.Core.Formats.Gta6.Port.Gta6ClothingOptions
        {
            Name = OpenSix.Core.Formats.Gta6.Port.Gta6PortSource.ModelName(options.GetValueOrDefault("name") ?? OpenSix.Core.Formats.Gta6.Port.Gta6ClothingPort.PackName(source)),
            Label = options.GetValueOrDefault("label"),
            Wearer = options.GetValueOrDefault("for")?.ToLowerInvariant(),
            Kind = options.GetValueOrDefault("as")?.ToLowerInvariant(),
            Donor = options.GetValueOrDefault("donor"),
            Replace = options.GetValueOrDefault("replace") is not { } replace ? null : replace.Equals("worn", StringComparison.OrdinalIgnoreCase) ? "" : replace,
            Only = [.. (options.GetValueOrDefault("only") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)],
            KeepSkin = options.ContainsKey("keep-skin"),
            DonorMasks = options.ContainsKey("no-donor-masks") ? false : options.ContainsKey("donor-masks") ? true : null,
        };
        if (port.Wearer is not (null or "jason" or "lucia" or "male" or "female"))
            throw new InvalidOperationException("--for takes jason, lucia, male or female.");
        string work = options.GetValueOrDefault("work") ?? Path.Combine(OpenSix.Core.AppDataFolder.Path, "Porter", port.Name);
        string pack = Path.Combine(work, port.Name + OpenSix.Core.Formats.Gta6.Port.Gta6ModelPack.Extension);
        if (install)
            OpenSix.Core.Formats.Gta6.Port.Gta6ModsArchive.Need(mods, "packs.rpf");
        PrintLog(OpenSix.Core.Formats.Gta6.Port.Gta6ClothingPort.Build(source, port, game, keys, work, pack,
            OpenSix.Core.Crypto.GtaVKeys.TryLoadFromDirectory(OpenSix.Core.Crypto.GtaVKeys.DefaultDirectory, out var gtavKeys) ? gtavKeys : null));
        return install ? PrintLog(OpenSix.Core.Formats.Gta6.Port.Gta6AddonInstaller.Install(pack, game, mods, keys, new ConsoleProgress()))
            : NotInstalled(pack, "pack-install", OpenSix.Core.Formats.Gta6.Port.Gta6AddonInstaller.Problem(mods, [pack]));
    }

    const string VehicleBeta = "The vehicle porter is in beta: some models come out with flickering detail (cab, underbody, " +
        "dash), wrong lamp colours, the game's own wheels and the donor's name. See docs/user-guide/cli.md.";

    // vehicle-check <pack.o6veh>: what a port checks of its own result, for a pack made before it did.
    static int VehicleCheck(string pack)
    {
        var (manifest, files) = OpenSix.Core.Formats.Gta6.Port.Gta6VehiclePackManifest.Read(pack);
        foreach (string line in OpenSix.Core.Formats.Gta6.Port.Gta6VehicleSelfCheck.Run(manifest, files))
            Console.WriteLine($"{manifest.Name}: {line}");
        return 0;
    }

    // The vehicle porter: a GTA V vehicle (.yft or its folder) to a GTA VI vehicle pack, on the best-fitting donor (or
    // --donor), installed unless --pack-only.
    static int VehiclePort(string source, Dictionary<string, string> options, Rpf9Keys keys)
    {
        Console.WriteLine(VehicleBeta);
        var (game, mods) = Folders(options);
        bool install = Installs(options);
        if (install)
            OpenSix.Core.Formats.Gta6.Port.Gta6ModsArchive.Need(mods, OpenSix.Core.Formats.Gta6.Port.Gta6VehicleInstaller.Archives);
        var gtav = OpenSix.Core.Crypto.GtaVKeys.TryLoadFromDirectory(OpenSix.Core.Crypto.GtaVKeys.DefaultDirectory, out var found) ? found : null;
        string name = options.GetValueOrDefault("name") ?? OpenSix.Core.Formats.Gta6.Port.Gta6VehicleSource.ModelName(source, gtav)
            ?? throw new ArgumentException($"{source} holds no vehicle model: give its name with --name.");
        string work = options.GetValueOrDefault("work") ?? Path.Combine(OpenSix.Core.AppDataFolder.Path, "port", "vehicles", name);
        string pack = OpenSix.Core.Formats.Gta6.Port.Gta6VehiclePort.PortAsync(source, name, game, keys, BlenderPath(options), work,
            options.GetValueOrDefault("donor"), Console.WriteLine, displayName: options.GetValueOrDefault("display-name"),
            makeName: options.GetValueOrDefault("make"), gtavKeys: gtav,
            takenDonors: OpenSix.Core.Formats.Gta6.Port.Gta6VehicleInstaller.TakenDonors(mods, name)).GetAwaiter().GetResult();
        return install ? PrintLog(OpenSix.Core.Formats.Gta6.Port.Gta6VehicleInstaller.Install(pack, game, mods, keys))
            : NotInstalled(pack, "vehicle-install", LoaderProblem(options, OpenSix.Core.Formats.Gta6.Port.Gta6VehicleInstaller.Archives));
    }

    // The model porter: import, fit, build the pack, install it unless --pack-only.
    static int Port(string optionsPath, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (game, mods) = Folders(options);
        bool install = Installs(options);
        var port = OpenSix.Core.Formats.Gta6.Port.Gta6PortOptions.Load(optionsPath);
        string work = options.GetValueOrDefault("work") ?? Path.Combine(OpenSix.Core.AppDataFolder.Path, "port", "work", port.Name);
        string pack = options.GetValueOrDefault("pack") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(optionsPath))!, port.Name + OpenSix.Core.Formats.Gta6.Port.Gta6ModelPack.Extension);
        if (install)
            OpenSix.Core.Formats.Gta6.Port.Gta6ModsArchive.Need(mods, "packs.rpf");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var lines = OpenSix.Core.Formats.Gta6.Port.Gta6ModelPort.PortAsync(port, game, keys, work, BlenderPath(options), pack,
            install ? mods : null, line =>
            {
                if (line.StartsWith("FIT", StringComparison.Ordinal) || line.StartsWith("textures:", StringComparison.Ordinal) ||
                    line.StartsWith("imported", StringComparison.Ordinal) || line.Contains("Error", StringComparison.Ordinal) || line.Contains("Traceback", StringComparison.Ordinal))
                    Console.WriteLine("  blender: " + line);
            }, new ConsoleProgress()).GetAwaiter().GetResult();
        Console.Error.WriteLine();
        foreach (string line in install ? lines : [.. lines, .. InTheWay(OpenSix.Core.Formats.Gta6.Port.Gta6AddonInstaller.Problem(mods, [pack]))])
            Console.WriteLine(line);
        Console.WriteLine($"Done in {clock.Elapsed.TotalSeconds:F0} s: {pack}{(install ? "" : " (not installed; gta6 pack-install installs it)")}");
        return 0;
    }

    // A model file imported and given GTA V's skeleton, as the porter's first step does, to check the rig in Blender.
    static int RigModel(string model, Dictionary<string, string> options)
    {
        var port = new OpenSix.Core.Formats.Gta6.Port.Gta6PortOptions
        {
            Name = OpenSix.Core.Formats.Gta6.Port.Gta6PortSource.ModelName(Path.GetFileNameWithoutExtension(model)),
            Source = Path.GetFullPath(model),
        };
        if (options.GetValueOrDefault("rig") is { } mode)
            port.Rig.Mode = Enum.TryParse<OpenSix.Core.Formats.Gta6.Port.Gta6PortRigMode>(mode, ignoreCase: true, out var parsed)
                ? parsed : throw new ArgumentException($"--rig takes auto, always or never, not {mode}.");
        port.Rig.Stiff = options.ContainsKey("stiff");
        if (options.GetValueOrDefault("markers") is { } markers)
            port.Rig.Markers = markers.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToDictionary(
                m => m.Split('=', 2)[0],
                m => m.Split('=', 2) is [_, var place] && place.Split(',') is { Length: 3 } xyz
                    ? xyz.Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray()
                    : throw new ArgumentException($"Give each marker as <name>=<x>,<y>,<z>, not '{m}'."));
        string work = Path.GetFullPath(options.GetValueOrDefault("out") ?? Path.Combine(OpenSix.Core.AppDataFolder.Path, "port", "rig", port.Name));
        OpenSix.Core.Formats.Gta6.Port.Gta6ModelPort.ImportAsync(port, work, BlenderPath(options), line =>
        {
            if (line.StartsWith("RIG", StringComparison.Ordinal) || line.StartsWith("texture", StringComparison.Ordinal) || line.StartsWith("imported", StringComparison.Ordinal) ||
                line.StartsWith("read ", StringComparison.Ordinal) || line.StartsWith("left out", StringComparison.Ordinal) || line.StartsWith("the model was", StringComparison.Ordinal) ||
                line.Contains("Error", StringComparison.Ordinal) || line.Contains("Traceback", StringComparison.Ordinal))
                Console.WriteLine(line);
        }).GetAwaiter().GetResult();
        string stem = OpenSix.Core.Formats.Gta6.Port.Gta6ModelPort.SourceStem(work);
        Console.WriteLine($"Done: {stem}.blend and {stem}.glb");
        return 0;
    }

    // Drag-and-drop porting from the command line: whatever is given is detected, set up and ported.
    static int PortAuto(List<string> paths, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (game, mods) = Folders(options);
        string work = Path.Combine(OpenSix.Core.AppDataFolder.Path, "port", "work", "_dropped");
        var gtav = OpenSix.Core.Crypto.GtaVKeys.TryLoadFromDirectory(OpenSix.Core.Crypto.GtaVKeys.DefaultDirectory, out var found) ? found : null;
        var prepared = OpenSix.Core.Formats.Gta6.Port.Gta6PortSource.Prepare(paths.Select(Path.GetFullPath).ToList(), work, gtav);
        foreach (string note in prepared.Notes)
            Console.WriteLine(note);
        if (prepared.Kind == OpenSix.Core.Formats.Gta6.Port.Gta6PortSourceKind.Packs)
        {
            if (options.ContainsKey("dry-run"))
                return PrintLog([.. InTheWay(OpenSix.Core.Formats.Gta6.Port.Gta6AddonInstaller.Problem(mods, prepared.Files)), "Not installed: this was a dry run."]);
            if (!Installs(options))
                throw new ArgumentException("What you gave is a finished pack: there is nothing to make without installing it.");
            foreach (string pack in prepared.Files)
                foreach (string line in OpenSix.Core.Formats.Gta6.Port.Gta6AddonInstaller.Install(pack, game, mods, keys, new ConsoleProgress()))
                    Console.WriteLine(line);
            return 0;
        }
        if (prepared.Kind != OpenSix.Core.Formats.Gta6.Port.Gta6PortSourceKind.Peds)
            return 1;
        // One ped that fails doesn't stop the others; each is reported at the end.
        var results = new List<string>();
        foreach (var ped in prepared.Peds)
        {
            var installed = OpenSix.Core.Formats.Gta6.Port.Gta6AddonInstaller.Load(mods).Packs;
            var port = OpenSix.Core.Formats.Gta6.Port.Gta6PortSource.Suggest(ped, game, keys, installed);
            string file = Path.Combine(OpenSix.Core.AppDataFolder.Path, "port", "work", port.Name, port.Name + ".json");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            port.Save(file);
            Console.WriteLine($"{ped.Name}: model {port.Name}, {port.Body}, based on {port.Donor}{(port.Scale != 1 ? $", size {port.Scale:0.##}" : "")}{(ped.Dictionary != null ? $", single-file ({ped.Dictionary})" : "")}");
            foreach (var part in port.Parts)
                Console.WriteLine($"  {(part.Enabled ? "+" : "-")} {part.Drawable} {part.Variant}{(part.Layers is { } l ? $" layers {string.Join(",", l)}" : "")} -> {string.Join(", ", part.Targets)}");
            Console.WriteLine($"  settings: {file}");
            if (options.ContainsKey("dry-run"))
                continue;
            try
            {
                Port(file, options, keys);
                results.Add($"{port.Name}: ported");
            }
            catch (Exception error) when (error is InvalidDataException or InvalidOperationException or IOException or NotSupportedException
                or KeyNotFoundException or FormatException)
            {
                Console.WriteLine($"{port.Name}: failed: {error.Message}");
                results.Add($"{port.Name}: FAILED ({error.Message})");
            }
        }
        if (options.ContainsKey("dry-run"))
            return PrintLog([.. InTheWay(LoaderProblem(options, ["packs.rpf"])), "Not ported or installed: this was a dry run."]);
        foreach (string result in results)
            Console.WriteLine(result);
        return results.Any(r => r.Contains("FAILED", StringComparison.Ordinal)) ? 1 : 0;
    }

    // What each owner installed, and whether the archives still hold every owner's data where its lines say.
    static int ModsCheck(Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (game, mods) = Folders(options);
        foreach (string line in OpenSix.Core.Formats.Gta6.Port.Gta6ModsLayout.PrepareToRead(mods))
            Console.WriteLine(line);
        foreach (var file in Rpf9Manifest.Read(mods))
            Console.WriteLine($"{Path.GetFileName(file.Path),-48} {file.Owner,-32} {file.Lines.Count(),6} line(s)");
        // (Also the packs' own folders, such as pack/story000, but not what OpenSix keeps for itself.)
        var archives = Directory.EnumerateFiles(mods, "*.rpf", SearchOption.AllDirectories)
            .Where(file => !Path.GetRelativePath(mods, file).StartsWith("opensix", StringComparison.OrdinalIgnoreCase)).Concat(Rpf9Overlay.Archives(mods)).ToList();
        var problems = OpenSix.Core.Formats.Gta6.Port.Gta6ModsRewind.Validate(mods, keys, archives,
            (archive, lines) => Console.WriteLine($"{Path.GetFileName(archive)}: the data of {lines} line(s) is checked.")).ToList();
        if (OpenSix.Core.Formats.Gta6.Port.Gta6LegacyCopies.PutOver(mods) is { } putOver)
            problems.Add(putOver);
        // (Read back only from archives that hold their data.)
        bool isWhole = problems.Count == 0;
        var names = isWhole ? OpenSix.Core.Formats.Gta6.Port.Gta6VehicleInstallCheck.SharedNames(mods, keys) : [];
        bool? weaponSounds = isWhole ? OpenSix.Core.Formats.Gta6.Port.Gta6WeaponPort.SoundsAreCurrent(game, mods, keys) : null;
        foreach (var (name, changed) in OpenSix.Core.Formats.Gta6.Gta6LooseFile.Changed(mods))
            Console.WriteLine($"{Path.GetFileName(name)}: {changed:N0} bytes of it are mods' data.");
        problems.AddRange(OpenSix.Core.Formats.Gta6.Gta6LooseFile.Problems(mods));
        if (OpenSix.Core.Formats.Gta6.Port.Gta6GameUpdate.ModsOut(game, mods, keys).Names is { Count: > 0 } modsOut)
            problems.Add($"out of the game since its files changed, until they are installed again: {string.Join(", ", modsOut)}.");
        if (OpenSix.Core.Formats.Gta6.Port.Gta6GameUpdate.Waiting(mods) is > 0 and var waiting)
            problems.Add($"{waiting} file(s) and textures that you replaced are out of the game since its files changed: opensix gta6 mods-reapply puts them in again.");
        if (weaponSounds == false)
            problems.Add("the addon weapons' sounds were made before the addon sounds installed now, some of which may be silent: run opensix gta6 weapon-sounds.");
        if (OpenSix.Core.Formats.Gta6.Port.Gta6ItemInstaller.IsOutdated(mods))
            problems.Add("an older OpenSix tool has installed weapons here since, which are missing in the game: run opensix gta6 vehicle-shops, and don't use that tool any more.");
        foreach (string problem in problems.Concat(names))
            Console.WriteLine("PROBLEM: " + problem);
        foreach (var (entry, owners) in Rpf9Manifest.Conflicts(mods))
        {
            bool onTop = weaponSounds == true && owners[^1] == OpenSix.Core.Formats.Gta6.Port.Gta6WeaponPort.SoundsOwner;
            Console.WriteLine($"Shared: {entry} is changed by {string.Join(" and ", owners)} " +
                (onTop ? "(the last is made on top of the others: nothing is lost)." : "(the later one wins in the game)."));
        }
        PrintLegacyCopies(game, mods);
        Console.WriteLine(problems.Count == 0 ? "Every archive holds every tool's data where its lines say." : $"{problems.Count} problem(s).");
        return problems.Count + names.Count == 0 ? 0 : 1;
    }

    static int AddonLines(Dictionary<string, string> options, Func<string, string, IReadOnlyList<string>> action)
    {
        var (game, mods) = Folders(options);
        foreach (string line in action(game, mods))
            Console.WriteLine(line);
        return 0;
    }

    // Paints the built parts' colour textures over the albedos the donor's kit gives those parts.
    static int PaintParts(string built, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (game, mods) = Folders(options);
        foreach (string line in OpenSix.Core.Formats.Gta6.Gta6AddonParts.Paint(game, mods, keys, options["like"], built))
            Console.WriteLine(line);
        return 0;
    }

    // Adds parts built by build-parts to packs.rpf in the mods folder and saves their run-time redirects.
    static int InstallParts(string built, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (game, mods) = Folders(options);
        string packs = OpenSix.Core.Formats.Gta6.Port.Gta6ModsArchive.Ready(game, mods, "packs.rpf", keys);
        foreach (string line in OpenSix.Core.Formats.Gta6.Gta6AddonParts.Install(packs, keys, built))
            Console.WriteLine(line);
        return 0;
    }

    // A part's geometry bounds, skeleton and skin bones (to see how a slot places its mesh).
    static int PartInfo(List<string> parts, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (game, _) = Folders(options);
        var body = OpenSix.Core.Formats.Gta6.Gta6PedAssembly.LoadBodySkeleton(game, keys, "ambient_malebody");
        foreach (string name in parts)
        {
            if (OpenSix.Core.Formats.Gta6.Gta6PedAssembly.ExtractPart(game, keys, name) is not var (data, flags, kind))
            {
                Console.WriteLine($"{name}: not found");
                continue;
            }
            var drawable = OpenSix.Core.Formats.Gta6.Gta6DrawableFile.Load(data, flags, kind).Drawables[0];
            Console.WriteLine($"{name}: skeleton {drawable.Skeleton?.Bones.Count ?? 0} bones");
            foreach (var bone in drawable.Skeleton?.Bones ?? [])
                Console.WriteLine($"  own bone {bone.Id:X8} {bone.Name} parent {bone.Parent}");
            for (int lod = 0; lod < 1; lod++)
                foreach (var geometry in drawable.Model.Lods[lod])
                {
                    var p = geometry.Positions();
                    var lo = p.Aggregate(new System.Numerics.Vector3(float.MaxValue), System.Numerics.Vector3.Min);
                    var hi = p.Aggregate(new System.Numerics.Vector3(float.MinValue), System.Numerics.Vector3.Max);
                    var ids = drawable.SkinBoneIds.GetValueOrDefault(geometry) ?? [];
                    Console.WriteLine($"  LOD {lod}: {geometry.VertexCount} vertices, {lo} .. {hi}, rigid {geometry.RigidBoneIndex}, bones " +
                        string.Join(" ", ids.Take(12).Select(id => body.IndexOf(id) is >= 0 and var i ? body.Bones[i].Name : $"{id:X8}")));
                }
        }
        return 0;
    }

    // A vehicle's fragments (`levels.rpf/levels/americas/vehicles/vehicles_<class>.rpf/<name>.zft`): skeleton, shaders,
    // the textures it names, and each LOD's geometries (to pick a template for a vehicle port).
    // GTA VI vehicles ranked by how close their wheels, seat and steering wheel are to a model's (export_vehicle.py's stem).
    static int VehicleDonors(string partsStem, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (game, _) = Folders(options);
        using var levels = Rpf9Archive.Open(Path.Combine(game, "levels.rpf"), keys, Rpf9Names.Shared());
        var model = OpenSix.Core.Formats.Gta6.Port.Gta6VehicleDonors.ModelBones(partsStem);
        foreach (var (bone, _) in OpenSix.Core.Formats.Gta6.Port.Gta6VehicleDonors.MatchedBonesFor(model))
            Console.WriteLine($"model {bone}: {(model.TryGetValue(bone, out var p) ? $"{p.X:F2} {p.Y:F2} {p.Z:F2}" : "-")}");
        var classes = options.GetValueOrDefault("classes")?.Split(',');
        var shape = OpenSix.Core.Formats.Gta6.Port.Gta6VehiclePart.Load(partsStem).Where(p => !p.Bone.StartsWith("wheel_", StringComparison.OrdinalIgnoreCase))
            .SelectMany(p => p.Positions).Where((_, i) => i % 50 == 0).ToList();
        var ranked = OpenSix.Core.Formats.Gta6.Port.Gta6VehicleDonors.Rank(levels, model, classes, new Progress<string>(c => Console.Error.WriteLine($"... {c}")), shape,
            [.. OpenSix.Core.Formats.Gta6.Port.Gta6VehicleDonors.ModelSliding(partsStem).Where(b => b.StartsWith("door_", StringComparison.OrdinalIgnoreCase))],
            modelHinges: OpenSix.Core.Formats.Gta6.Port.Gta6VehicleDonors.ModelHinges(partsStem),
            hull: OpenSix.Core.Formats.Gta6.Port.Gta6VehicleDonors.IsBoat(model) ? OpenSix.Core.Formats.Gta6.Port.Gta6BoatHull.Of(OpenSix.Core.Formats.Gta6.Port.Gta6VehiclePart.Load(partsStem)
                .Where(p => !p.Bone.StartsWith("wheel_", StringComparison.OrdinalIgnoreCase)).SelectMany(p => p.Positions)) : null);
        foreach (var donor in ranked.Take(CliOptions.Int(options, "top", 20)))
            Console.WriteLine($"{donor.Score,6:F2} {donor.Class,-16} {donor.Name,-24} stretch x{donor.Fit.Scale.X:F2} y{donor.Fit.Scale.Y:F2} moved {donor.Fit.Offset.Y:F2} {donor.Fit.Offset.Z:F2}  " + string.Join("  ", donor.Bones.Select(b => $"{b.Key} {b.Value.X:F2} {b.Value.Y:F2} {b.Value.Z:F2}")));
        Console.WriteLine($"({ranked.Count} vehicles)");
        return 0;
    }

    // A donor vehicle body entry with a GTA V vehicle's parts (export_vehicle.py's stem) in place of its geometry, written
    // as <out>.bin (inflated resource) and <out>.txt (its page flags and kind), then read back.
    // vehicle-bounds <class> <entry> [--pack <pack.o6veh>] [--fragment yes] [--raw <file>]: the body fragment's collision
    // composite, its children one a line; the pack's built entry of that name when a pack is given, else the game's. With
    // --fragment, the fragment's group and child records and the deformable pieces' rest copies too; with --raw, the
    // entry's inflated resource is written to <file> (and its page flags to <file>.flags).
    static int VehicleBounds(string vehicleClass, string entryName, Dictionary<string, string> options, Rpf9Keys keys)
    {
        byte[] data;
        ulong flags;
        if (options.GetValueOrDefault("pack") is { } packPath)
        {
            var (manifest, files) = OpenSix.Core.Formats.Gta6.Port.Gta6VehiclePackManifest.Read(packPath);
            var packed = manifest.Entries.FirstOrDefault(e => string.Equals(e.Entry, entryName, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException($"The pack has no {entryName}.");
            (data, flags) = (files[packed.File], packed.Flags);
        }
        else
        {
            var (game, _) = Folders(options);
            using var levels = Rpf9Archive.Open(Path.Combine(game, "levels.rpf"), keys, Rpf9Names.Shared());
            var nested = levels.Entries.First(e => e.IsArchive && e.NameHash == Rpf9Names.Hash($"levels/americas/vehicles/vehicles_{vehicleClass}"));
            using var archive = levels.OpenNested(nested);
            var entry = archive.Entries.First(e => e.NameHash == Rpf9Names.Hash(entryName) && e.IsResource);
            (data, flags) = (archive.Extract(entry), entry.ResourceFlags!.Value);
        }
        if (options.GetValueOrDefault("raw") is { } raw)
        {
            // The entry's inflated resource and its page flags, for probing.
            File.WriteAllBytes(raw, data);
            File.WriteAllText(raw + ".flags", flags.ToString("X16"));
        }
        if (OpenSix.Core.Formats.Gta6.Port.Gta6VehicleCollision.Read(data, flags) is not { } composite)
        {
            Console.WriteLine($"{entryName}: no collision composite.");
            return 1;
        }
        foreach (string line in OpenSix.Core.Formats.Gta6.Port.Gta6VehicleCollision.Describe(composite))
            Console.WriteLine(line);
        // --fragment yes: the fragment's records about the composite (groups, children, rest copies).
        if (options.GetValueOrDefault("fragment") is "yes" or "true")
            foreach (string line in OpenSix.Core.Formats.Gta6.Port.Gta6VehicleCollision.DescribeFragment(data, flags))
                Console.WriteLine(line);
        return 0;
    }

    static int VehicleBody(string vehicleClass, string donorEntry, string partsStem, string output, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (game, _) = Folders(options);
        using var levels = Rpf9Archive.Open(Path.Combine(game, "levels.rpf"), keys, Rpf9Names.Shared());
        var nested = levels.Entries.First(e => e.IsArchive && e.NameHash == Rpf9Names.Hash($"levels/americas/vehicles/vehicles_{vehicleClass}"));
        using var archive = levels.OpenNested(nested);
        var entry = archive.Entries.First(e => e.NameHash == Rpf9Names.Hash(donorEntry) && e.IsResource);
        var parts = OpenSix.Core.Formats.Gta6.Port.Gta6VehiclePart.Load(partsStem);
        var audit = options.ContainsKey("audit") ? new List<string>() : null;
        var stem = partsStem;
        var textures = OpenSix.Core.Formats.Gta6.Port.Gta6VehicleTextures.Load(Path.GetFileName(stem), stem);
        string donorName = OpenSix.Core.Formats.Gta6.Port.Gta6VehiclePort.BodySuffixes.Where(s => s.Length > 0 && donorEntry.EndsWith(s, StringComparison.Ordinal))
            .Select(s => donorEntry[..^s.Length]).FirstOrDefault(donorEntry);
        var whole = archive.Entries.FirstOrDefault(e => e.NameHash == Rpf9Names.Hash(donorName) && e.IsResource);
        var cage = whole == null ? null : OpenSix.Core.Formats.Gta6.Port.Gta6VehicleDamageCage.Read(archive.Extract(whole), whole.ResourceFlags!.Value, whole.Flags & 0xFF);
        var result = OpenSix.Core.Formats.Gta6.Port.Gta6VehicleBody.Build(archive.Extract(entry), entry.ResourceFlags!.Value, entry.Flags & 0xFF, parts,
            textures: textures, modelBones: OpenSix.Core.Formats.Gta6.Port.Gta6VehicleDonors.ModelBones(stem), audit: audit, cage: cage);
        if (audit != null)
            File.WriteAllLines(options["audit"], audit);
        foreach (string note in result.Notes)
            Console.WriteLine(note);
        File.WriteAllBytes(output + ".bin", result.Data);
        File.WriteAllText(output + ".txt", $"{result.Flags:X16} {entry.Flags & 0xFF}");
        var check = OpenSix.Core.Formats.Gta6.Gta6DrawableFile.Load(result.Data, result.Flags, entry.Flags & 0xFF);
        foreach (string issue in check.Issues)
            Console.WriteLine($"read back: {issue}");
        var drawable = check.Drawables[0];
        for (int lod = 0; lod < 4; lod++)
            if (drawable.Model.Lods[lod].Count > 0)
                Console.WriteLine($"read back LOD {lod}: {drawable.Model.Lods[lod].Count} geometries, {drawable.Model.Lods[lod].Sum(g => g.VertexCount):N0} vertices, " +
                    $"{drawable.Model.Lods[lod].Sum(g => g.Indices.Length / 3):N0} triangles; shaders {string.Join(" ", drawable.Model.Lods[lod].Select(g => g.ShaderIndex))}");
        Console.WriteLine($"flags {result.Flags:X16}, {result.Data.Length:N0} bytes");
        if (options.GetValueOrDefault("obj") is { } obj)
        {
            // A preview: the most detailed level, one object per geometry named after its shader.
            using var writer = new StreamWriter(obj);
            int based = 1, n = 0;
            foreach (var geometry in drawable.Model.Lods.First(lod => lod.Count > 0))
            {
                writer.WriteLine($"o g{n++}_shader{geometry.ShaderIndex}");
                var positions = geometry.Positions();
                foreach (var p in positions)
                    writer.WriteLine(FormattableString.Invariant($"v {p.X} {p.Y} {p.Z}"));
                for (int i = 0; i + 2 < geometry.Indices.Length; i += 3)
                    writer.WriteLine($"f {geometry.Indices[i] + based} {geometry.Indices[i + 1] + based} {geometry.Indices[i + 2] + based}");
                based += positions.Length;
            }
        }
        if (options.ContainsKey("streams"))
        {
            foreach (string line in OpenSix.Core.Formats.Gta6.Port.Gta6VehicleBody.DescribeStreams(archive.Extract(entry), entry.ResourceFlags!.Value))
                Console.WriteLine(line);
        if (options.ContainsKey("models"))
            foreach (string line in OpenSix.Core.Formats.Gta6.Port.Gta6VehicleBody.DescribeModels(archive.Extract(entry), entry.ResourceFlags!.Value))
                Console.WriteLine(line);
        if (options.ContainsKey("roles"))
            foreach (string line in OpenSix.Core.Formats.Gta6.Port.Gta6VehicleBody.DescribeShaders(archive.Extract(entry), entry.ResourceFlags!.Value, entry.Flags & 0xFF))
                Console.WriteLine(line);
        if (options.GetValueOrDefault("values") is { } valuesSlot)
            foreach (string line in OpenSix.Core.Formats.Gta6.Port.Gta6VehicleBody.DescribeVertexValues(archive.Extract(entry), entry.ResourceFlags!.Value, entry.Flags & 0xFF, int.Parse(valuesSlot)))
                Console.WriteLine(line);
        // --vertices <shader>[:<bone>]: that shader's geometries' values per bone (each vertex of the bone when given).
        if (options.GetValueOrDefault("vertices") is { } verticesText)
            foreach (string line in OpenSix.Core.Formats.Gta6.Port.Gta6VehicleBody.DescribeShaderVertices(archive.Extract(entry), entry.ResourceFlags!.Value, entry.Flags & 0xFF,
                int.Parse(verticesText.Split(':')[0]), verticesText.Split(':').ElementAtOrDefault(1)))
                Console.WriteLine(line);
        if (options.GetValueOrDefault("shader") is { } shaderText)
            foreach (string line in OpenSix.Core.Formats.Gta6.Port.Gta6VehicleBody.DescribeShader(archive.Extract(entry), entry.ResourceFlags!.Value, int.Parse(shaderText)))
                Console.WriteLine(line);
        if (options.ContainsKey("pagemap"))
        {
            Console.WriteLine($"donor flags {entry.ResourceFlags:X16} page map " + OpenSix.Core.Formats.Gta6.Port.Gta6VehicleBody.DescribePageMap(archive.Extract(entry), entry.ResourceFlags!.Value));
            Console.WriteLine($"built flags {result.Flags:X16} page map " + OpenSix.Core.Formats.Gta6.Port.Gta6VehicleBody.DescribePageMap(result.Data, result.Flags));
        }
        }
        return 0;
    }

    static int VehicleInfo(string vehicleClass, List<string> names, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (game, _) = Folders(options);
        using var levels = Rpf9Archive.Open(Path.Combine(game, "levels.rpf"), keys, Rpf9Names.Shared());
        ulong archiveHash = Rpf9Names.Hash($"levels/americas/vehicles/vehicles_{vehicleClass}");
        var nested = levels.Entries.FirstOrDefault(e => e.IsArchive && e.NameHash == archiveHash)
            ?? throw new InvalidDataException($"levels.rpf has no vehicles_{vehicleClass} archive.");
        using var archive = levels.OpenNested(nested);
        Console.WriteLine($"vehicles_{vehicleClass}: at 0x{nested.Offset:X} in levels.rpf (file {new FileInfo(Path.Combine(game, "levels.rpf")).Length:X}), {nested.Size:N0} bytes, id {archive.Header.ArchiveId:X16}");
        bool bones = options.ContainsKey("bones");
        if (options.GetValueOrDefault("list") is { } filter)
        {
            foreach (var e in archive.Entries.Where(e => (e.Path ?? "").Contains(filter, StringComparison.OrdinalIgnoreCase)))
                Console.WriteLine($"{e.Index,5} {(e.IsResource ? $"res kind {e.Flags & 0xFF} {e.ResourceFlags:X16} items {archive.TablePlace(e).Items.Length / 8} {(options.ContainsKey("items") ? Convert.ToHexString(archive.TablePlace(e).Items) + " stored " + e.StoredSize.ToString("N0") : "")}" : "file"),-12} {e.Size,12:N0}  {e.Path}");
            Console.WriteLine($"({archive.Entries.Count} entries, {archive.Entries.Count(e => e.Path == null)} unnamed)");
            return 0;
        }
        foreach (string name in names)
        {
            ulong hash = Rpf9Names.Hash(name);
            var entry = archive.Entries.FirstOrDefault(e => e.NameHash == hash && e.IsResource && OpenSix.Core.Formats.Gta6.Gta6DrawableFile.IsDrawableKind(e.Flags));
            if (entry == null)
            {
                Console.WriteLine($"{name}: not found");
                continue;
            }
            var file = OpenSix.Core.Formats.Gta6.Gta6DrawableFile.Load(archive.Extract(entry), entry.ResourceFlags!.Value, entry.Flags);
            Console.WriteLine($"{name}: kind {entry.Flags & 0xFF}, {file.Drawables.Count} drawable(s)");
            foreach (var drawable in file.Drawables)
            {
                var skeleton = drawable.Skeleton;
                Console.WriteLine($" drawable {drawable.Name}: {skeleton?.Bones.Count ?? 0} bones, {drawable.Shaders.Count} shaders, " +
                    $"{drawable.DatabaseTextures.Count} database textures, bound {(drawable.Bound != null ? "yes" : "no")}");
                if (skeleton != null)
                    foreach (var bone in skeleton.Bones.Where(b => bones || !b.Name.StartsWith("0x")))
                        Console.WriteLine($"  bone {bone.Index,3} {bone.Name,-28} parent {bone.Parent,3} at {bone.Translation.X:F3} {bone.Translation.Y:F3} {bone.Translation.Z:F3}");
                for (int s = 0; s < drawable.Shaders.Count; s++)
                {
                    Console.WriteLine($"  shader {s,2} {drawable.Shaders[s].NameHash:X8} textures {drawable.Shaders[s].Textures.Count}");
                    if (options.ContainsKey("params"))
                    {
                        var known = new[] { "DiffuseTex", "BumpTex", "SpecularTex", "DetailTex", "DirtTex", "DamageTex", "NormalTex", "MaterialTex", "AlbedoTex", "EmissiveTex", "MaskTex", "TintPaletteTex", "PaintTex", "DecalTex", "LiveryTex", "OcclusionTex", "ColorTex", "ColourTex" }
                            .ToDictionary(n => OpenSix.Core.Hashing.GtaHash.Joaat(n), n => n);
                        var viewed = drawable.Model.Shaders[s].Textures;
                        foreach (var (param, texHash) in drawable.Shaders[s].Textures)
                            Console.WriteLine($"     {param:X8} {(known.TryGetValue(param, out var n) ? n : ""),-14} {texHash:X8} {viewed.GetValueOrDefault(param == OpenSix.Core.Formats.Gta6.Gta6Shader.DiffuseTexture ? OpenSix.Core.Formats.Gtav.DrawableShader.DiffuseSampler : param)}");
                    }
                }
                foreach (var (texture, textureHash) in drawable.DatabaseTextures.Take(40))
                    Console.WriteLine($"  texture {textureHash:X16} {texture}");
                for (int lod = 0; lod < drawable.Model.Lods.Length; lod++)
                {
                    var geometries = drawable.Model.Lods[lod];
                    if (geometries.Count == 0)
                        continue;
                    Console.WriteLine($"  LOD {lod}: {geometries.Count} geometries, {geometries.Sum(g => g.VertexCount)} vertices, {geometries.Sum(g => g.Indices.Length) / 3} triangles");
                    foreach (var geometry in geometries.Take(lod == 0 ? 60 : 0))
                        Console.WriteLine($"    shader {geometry.ShaderIndex,2} {geometry.VertexCount,6} verts {geometry.Indices.Length / 3,6} tris stride {geometry.Stride} " +
                            $"rigid {geometry.RigidBoneIndex?.ToString() ?? "-"} skin {(drawable.SkinBoneIds.GetValueOrDefault(geometry)?.Length ?? 0)}");
                }
            }
        }
        return 0;
    }

    // Each model's outfit count and the parts its default outfit wears (to pick a donor for a custom ped).
    static int PedOutfits(List<string> models, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (game, _) = Folders(options);
        foreach (string model in models)
        {
            try
            {
                var outfits = OpenSix.Core.Formats.Gta6.Gta6PedAssembly.Outfits(game, keys, model);
                var ped = OpenSix.Core.Formats.Gta6.Gta6PedAssembly.LoadDressed(game, keys, model, options.GetValueOrDefault("body", "ambient_malebody"));
                Console.WriteLine($"{model}: {outfits.Count} outfit(s); default wears {string.Join(", ", ped.Parts)}");
                if (options.ContainsKey("kits"))
                    foreach (var part in OpenSix.Core.Formats.Gta6.Gta6PedAssembly.OutfitParts(game, keys, model))
                        Console.WriteLine($"  kit {part.Kit:X8} drawable {part.Drawable:X16} albedo {part.Albedo:X16} normal {part.Normal:X16} material {part.Material:X16}");
            }
            catch (Exception error) when (error is InvalidDataException or NotSupportedException or InvalidOperationException)
            {
                Console.WriteLine($"{model}: {error.Message}");
            }
        }
        return 0;
    }

    // Test of run-time redirects: <target> (an entry of nested archive <nested> of mods\packs.rpf) is read from an
    // appended copy of <source>'s data once the larp plugin patches the mounted table.
    static int RedirectCopy(int nested, string target, string source, Dictionary<string, string> options, Rpf9Keys keys)
    {
        var (_, mods) = Folders(options);
        string packs = Path.Combine(mods, "packs.rpf");
        var redirect = Rpf9Redirect.CopyTest(packs, keys, nested, target, source);
        Rpf9Manifest.Merge(mods, Rpf9ManifestLayer.Dev, "dev:redirect-copy", [redirect]);
        Console.WriteLine($"{target} -> appended copy of {source}: {redirect.ToLine()}");
        return 0;
    }

    static string Trim(string text) => text.Length > 110 ? text[..107] + "..." : text;

    // Reports written on the reporting thread, in order (Progress<T> would post them to the thread pool).
    sealed class ConsoleProgress : IProgress<OpenSix.Core.Formats.Gta6.Gta6ImportProgress>
    {
        readonly object gate = new();
        public void Report(OpenSix.Core.Formats.Gta6.Gta6ImportProgress value)
        {
            lock (gate)
                Console.Error.Write($"\r{Trim(value.Message),-110}");
        }
    }

    sealed class Closing(Action close) : IDisposable
    {
        public void Dispose() => close();
    }

    static int ResolveEntry(Rpf9Archive archive, string entryRef)
    {
        if (int.TryParse(entryRef, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index))
        {
            if (index < 0 || index >= archive.Entries.Count)
                throw new InvalidOperationException($"{archive.Name} has no entry {index} (0 to {archive.Entries.Count - 1}).");
            return index;
        }
        var match = archive.Entries.FirstOrDefault(e =>
            string.Equals(e.Path, entryRef, StringComparison.OrdinalIgnoreCase));
        if (match == null)
            throw new InvalidOperationException($"{archive.Name} has no entry named \"{entryRef}\". Try `opensix gta6 ls` to list entries by index.");
        return match.Index;
    }
}
