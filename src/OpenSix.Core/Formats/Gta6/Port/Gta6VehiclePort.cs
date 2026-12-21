using System.IO.Compression;
using System.Text.Json;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Crypto;
using OpenSix.Core.Hashing;
using OpenSix.Core.Tools;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>A built body entry of a vehicle pack: which donor entry it replaces, and its resource.</summary>
public sealed record Gta6VehiclePackEntry(string Entry, string File, ulong Flags, uint Kind);

/// <summary>
/// A ported vehicle (<c>.o6veh</c>, a zip): <c>manifest.json</c> and the built body entries. <see cref="Name"/> is the new
/// model name, built on <see cref="Donor"/> (of class <see cref="Class"/>), whose body entries the pack's replace.
/// </summary>
public sealed class Gta6VehiclePackManifest
{
    public const string Extension = ".o6veh";

    public int Version { get; set; } = 1;
    public string Name { get; set; } = "";
    public string Donor { get; set; } = "";
    public string Class { get; set; } = "";
    public string Source { get; set; } = "";
    public List<Gta6VehiclePackEntry> Entries { get; set; } = [];
    public List<string> Notes { get; set; } = [];
    /// <summary>Whether the bodies carry the model's own wheels (the game's shared rims and tyres are then left off).</summary>
    public bool OwnWheels { get; set; }
    /// <summary>The name and make the game shows for the vehicle (its own text labels); null keeps the donor's.</summary>
    public string? DisplayName { get; set; }
    public string? MakeName { get; set; }
    /// <summary>
    /// The donor's roof siren mounts kept fitted for the model's light bar (part entries of its class archive), and the
    /// body bone they hang from instead of the chassis (null: the chassis); see <see cref="Gta6SirenPlan"/>. Empty for a
    /// model without a roof light bar.
    /// </summary>
    public List<string> SirenMounts { get; set; } = [];
    public string? SirenAnchor { get; set; }
    /// <summary>
    /// The GTA VI rim (a RIMS mod of common_vehicle, rim_retro_003...) the addon's configs and spawn generators fit in
    /// place of the donor's, the closest to the model's own (see <see cref="Gta6VehicleRims"/>); null keeps the donor's.
    /// </summary>
    public string? Rim { get; set; }
    /// <summary>
    /// How far each of the donor's lamp bones moved to the model's lamp (x, y, z in metres, by bone name): the install moves
    /// the lamps' glow points in the class registry's light table with them (see <see cref="Gta6VehicleRegistry.MoveLights"/>).
    /// </summary>
    public Dictionary<string, float[]> LampMoves { get; set; } = [];

    public static (Gta6VehiclePackManifest Manifest, Dictionary<string, byte[]> Files) Read(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var manifest = ReadManifest(zip, path);
        return (manifest, manifest.Entries.ToDictionary(e => e.File, e => Read(zip, e.File)));
    }

    /// <summary>The pack's manifest alone (none of its bodies read).</summary>
    public static Gta6VehiclePackManifest ReadManifest(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return ReadManifest(zip, path);
    }

    static Gta6VehiclePackManifest ReadManifest(ZipArchive zip, string path) =>
        JsonSerializer.Deserialize<Gta6VehiclePackManifest>(Read(zip, "manifest.json"), Gta6PortOptions.Json)
            ?? throw new InvalidDataException($"{path} has no manifest.");

    static byte[] Read(ZipArchive zip, string name)
    {
        using var stream = (zip.GetEntry(name) ?? throw new InvalidDataException($"The pack has no {name}.")).Open();
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    public void Write(string path, IReadOnlyDictionary<string, byte[]> files)
    {
        string temporary = path + ".tmp";
        using (var zip = ZipFile.Open(temporary, ZipArchiveMode.Create))
        {
            using (var stream = zip.CreateEntry("manifest.json").Open())
                stream.Write(JsonSerializer.SerializeToUtf8Bytes(this, Gta6PortOptions.Json));
            foreach (var (name, data) in files)
                using (var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open())
                    stream.Write(data);
        }
        File.Move(temporary, path, overwrite: true);
    }
}

/// <summary>
/// Ports a GTA V vehicle (<c>.yft</c>) to GTA VI in one go: its meshes are read through Blender and Sollumz, the GTA VI
/// vehicle whose wheels and driver's seat sit most like the model's is picked as the donor, and the donor's body
/// entries (<c>&lt;donor&gt;</c>, <c>_hi</c>, <c>_mid</c>) are rebuilt with the model in them, fitted over the donor's
/// wheels. Installing adds them as the model's own entries and registers its name (the larp plugin's
/// <c>opensix-vehicles.txt</c>), with the donor's presets.
/// </summary>
public static partial class Gta6VehiclePort
{
    public static readonly string[] BodySuffixes = ["", "_hi", "_mid"];

    public static string NestedPath(string vehicleClass) => $"levels/americas/vehicles/vehicles_{vehicleClass}";

    /// <summary>
    /// The .yft to port: the file given, or in a folder the <c>_hi</c> one (GTA V's detailed body) of
    /// <paramref name="preferred"/> when the folder holds that vehicle, else of its first vehicle, else its largest model.
    /// </summary>
    public static string FindModel(string source, string? preferred = null)
    {
        if (File.Exists(source) && !Gta6VehicleSource.IsPackaged(source))
            return source;
        if (!Directory.Exists(source))
            throw new FileNotFoundException($"{source} is neither a .yft, a folder, a dlc.rpf nor a .zip.");
        var models = Directory.GetFiles(source, "*.yft", SearchOption.AllDirectories);
        var bodies = Gta6VehicleSource.Bodies(models.Select(Path.GetFileName).OfType<string>());
        string? body = preferred != null && bodies.Contains(preferred, StringComparer.OrdinalIgnoreCase) ? preferred : bodies.FirstOrDefault();
        return models.FirstOrDefault(m => body != null && Path.GetFileName(m).Equals(body + "_hi.yft", StringComparison.OrdinalIgnoreCase))
            ?? models.OrderByDescending(m => new FileInfo(m).Length).FirstOrDefault()
            ?? throw new FileNotFoundException($"{source} holds no .yft.");
    }

    // The <vehicleClass> of the model's entry in a vehicles.meta beside it (the mod's), else null.
    static string? ModVehicleClass(string model)
    {
        string? folder = Path.GetDirectoryName(Path.GetFullPath(model));
        string meta = folder == null ? "" : Path.Combine(folder, "vehicles.meta");
        if (!File.Exists(meta))
            return null;
        string stem = Path.GetFileNameWithoutExtension(model);
        if (stem.EndsWith("_hi", StringComparison.OrdinalIgnoreCase))
            stem = stem[..^3];
        try
        {
            var document = System.Xml.Linq.XDocument.Load(meta);
            var item = document.Descendants("Item").FirstOrDefault(i => string.Equals((string?)i.Element("modelName"), stem, StringComparison.OrdinalIgnoreCase))
                ?? document.Descendants("Item").FirstOrDefault(i => i.Element("modelName") != null);
            return ((string?)item?.Element("vehicleClass"))?.Trim();
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    // The model's sliding doors (GTA V bone flags: export_vehicle.py's "sliding") that the donor turns on hinges instead:
    // the V-Class's side doors, on granger3600lx, swung out like a car's (2026-12-16). GTA VI's sliding doors are bones of
    // their own flags (see Gta6VehicleBody.SlidingBones): minivan's door_dside_r and door_pside_r, the middle door
    // door_pside_m of shifter, spritz, yougaxl and youga2 (youga2 both sides). Said, as a warning; the donor isn't changed.
    static string? SlidingNote(string stem, string donor, byte[] data, ulong flags, uint kind)
    {
        var doors = Gta6VehicleDonors.ModelSliding(stem).Where(b => b.StartsWith("door_", StringComparison.OrdinalIgnoreCase)).ToList();
        if (doors.Count == 0)
            return null;
        var donorSliding = Gta6VehicleBody.SlidingBones(data, flags, kind);
        var swinging = doors.Where(d => !donorSliding.Contains(d, StringComparer.OrdinalIgnoreCase)).ToList();
        if (swinging.Count == 0)
            return $"Sliding doors: the model's {string.Join(", ", doors)} slide on {donor}'s sliding doors of those names.";
        return $"WARNING: sliding doors: the model's {string.Join(", ", swinging)} slide (GTA V bone flags: translation limits), but {donor}'s doors of those names " +
            $"turn on hinges, so they swing open like a car's ({donor}'s sliding bones: {(donorSliding.Count == 0 ? "none" : string.Join(", ", donorSliding))}). " +
            "A donor whose doors of those names slide (class vans: minivan's door_dside_r and door_pside_r) would slide them.";
    }

    // The model's doors that open another way than the donor's of that name (gullwing, scissor, butterfly against a car's
    // swinging door): the port turns the donor's door bones to the model's hinge axes (Gta6VehicleBody.TurnDoor), as no
    // GTA VI car but vitello (scissor) has doors that don't swing. Said, so the tester knows to open them.
    static string? DoorsNote(IReadOnlyDictionary<string, System.Numerics.Vector3> hinges, string donor, byte[] data, ulong flags, uint kind)
    {
        var axes = Gta6VehicleBody.DoorAxes(data, flags, kind);
        var differ = hinges.Where(h => Gta6DoorAxes.IsDoor(h.Key) && axes.TryGetValue(h.Key, out var axis) && Gta6DoorAxes.Kind(axis) != Gta6DoorAxes.Kind(h.Value)).ToList();
        if (differ.Count == 0)
            return hinges.Any(h => Gta6DoorAxes.IsDoor(h.Key) && Gta6DoorAxes.Kind(h.Value) != Gta6DoorKind.Swing)
                ? $"Doors: the model's open as {donor}'s of those names do ({string.Join(", ", hinges.Where(h => Gta6DoorAxes.IsDoor(h.Key)).Select(h => $"{h.Key} {Gta6DoorAxes.Name(h.Value)}"))})."
                : null;
        return $"Doors: the model's {string.Join(", ", differ.Select(h => $"{h.Key} ({Gta6DoorAxes.Name(h.Value)})"))} open another way than {donor}'s of those names "
            + $"({string.Join(", ", differ.Select(h => Gta6DoorAxes.Name(axes[h.Key])))}); their bones are turned to the model's hinge axes, so they open as the model's do "
            + "(no GTA VI car has gullwing or butterfly doors; vitello's are scissor doors).";
    }

    static async Task ReadCollisionAsync(string blender, string model, string collisionFile, Action<string> log, CancellationToken cancellation)
    {
        if (File.Exists(collisionFile) && File.GetLastWriteTimeUtc(collisionFile) >= File.GetLastWriteTimeUtc(model)
            && File.GetLastWriteTimeUtc(collisionFile) >= File.GetLastWriteTimeUtc(BlenderRunner.ScriptPath("export_collision.py")))
            return;
        log($"Reading {Path.GetFileName(model)}'s collision in Blender");
        File.Delete(collisionFile);
        var output = new List<string>();
        int code = await BlenderRunner.RunAsync(blender, "export_collision.py", [model, collisionFile], null, output.Add, cancellation).ConfigureAwait(false);
        if (code != 0 || !File.Exists(collisionFile))
            log($"  no collision read ({output.LastOrDefault() ?? "Blender failed"}); the donor's stays.");
        else
            log(output.LastOrDefault(line => line.StartsWith("COLLISION_OK", StringComparison.Ordinal)) ?? "COLLISION_OK");
    }

    public static async Task<string> PortAsync(string source, string name, string gameFolder, Rpf9Keys keys, string blender, string work,
        string? donorName = null, Action<string>? log = null, CancellationToken cancellation = default, bool reuseExport = true,
        string? displayName = null, string? makeName = null, GtaVKeys? gtavKeys = null)
    {
        log ??= _ => { };
        // Blender runs in its own folder: the export's paths must not be relative.
        work = Path.GetFullPath(work);
        Directory.CreateDirectory(work);
        string model = FindModel(Gta6VehicleSource.Prepare(source, work, gtavKeys, log), name);
        string stem = Path.Combine(work, Path.GetFileNameWithoutExtension(model));
        // Reading and baking takes minutes: an export newer than the model and its folder's files is used again.
        var sources = Directory.GetFiles(Path.GetDirectoryName(model)!).Select(File.GetLastWriteTimeUtc).Append(File.GetLastWriteTimeUtc(BlenderRunner.ScriptPath("export_vehicle.py")));
        // The model's own collision (a quick Sollumz import, no baking), for the donor's to be reshaped to: read by a
        // second Blender while the first bakes.
        string collisionFile = stem + "_collision.json";
        var collisionRead = ReadCollisionAsync(blender, model, collisionFile, log, cancellation);
        // (Exports from before the wheels were exported too are made again.)
        if (reuseExport && File.Exists(stem + ".json") && File.GetLastWriteTimeUtc(stem + ".json") > sources.Max()
            && File.ReadAllText(stem + ".json").Contains("\"wheels\": true", StringComparison.Ordinal))
            log($"Using the earlier export of {Path.GetFileName(model)}");
        else
        {
            log($"Reading {Path.GetFileName(model)} in Blender and baking its textures (several minutes)");
            // An earlier export must not stand in for a failed one.
            foreach (string old in new[] { ".json", ".bin", "_atlas.bgra", "_decals.bgra", "_spec.bgra" })
                File.Delete(stem + old);
            string textureFolder = Path.Combine(work, "textures");
            log($"  {WriteTextures(Path.GetDirectoryName(model)!, textureFolder, log)} textures decoded by OpenSix (for those Sollumz can't import)");
            var output = new List<string>();
            int code = await BlenderRunner.RunAsync(blender, "export_vehicle.py", [model, stem, "--wheels", "--textures", textureFolder], null, output.Add, cancellation).ConfigureAwait(false);
            foreach (string line in output.Where(line => line.StartsWith("DEVICE", StringComparison.Ordinal) || line.StartsWith("YTD_FAILED", StringComparison.Ordinal) || line.StartsWith("TEXTURE_FALLBACK", StringComparison.Ordinal)
                || line.StartsWith("TEXTURES", StringComparison.Ordinal) || line.StartsWith("DENSITY", StringComparison.Ordinal)
                || line.StartsWith("SPEC ", StringComparison.Ordinal) || line.StartsWith("DECALS", StringComparison.Ordinal)
                || line.StartsWith("TILE", StringComparison.Ordinal)))
                log($"  {line}");
            string? done = output.LastOrDefault(line => line.StartsWith("EXPORT_OK", StringComparison.Ordinal));
            if (code != 0 || done == null || !File.Exists(stem + ".json"))
                throw new InvalidOperationException($"Blender could not read {model}:{Environment.NewLine}{string.Join(Environment.NewLine, output.TakeLast(15))}");
            log(output.LastOrDefault(line => line.StartsWith("OCCLUSION", StringComparison.Ordinal)) is { } occlusion ? $"{done} ({occlusion.ToLowerInvariant()})" : done);
        }
        await collisionRead.ConfigureAwait(false);
        var collision = Gta6VehicleCollision.LoadModel(collisionFile);
        var parts = Gta6VehiclePart.Load(stem);
        // A colour map without a single coloured pixel: the bake saw none of the model's textures (the AMG One's, two builds
        // running, 2026-12-15). Said in the log and the pack's notes.
        string? greyAtlas = Gta6VehiclePart.LoadAtlas(stem) is var (atlasPixels, _, _) && parts.Any(p => p.Category == Gta6VehiclePart.Textured) && IsGrey(atlasPixels)
            ? $"WARNING: the baked colour map has no colour at all: the model's textures were not read (see the TEXTURES lines of the export)." : null;
        if (greyAtlas != null)
            log(greyAtlas);
        var bones = Gta6VehicleDonors.ModelBones(stem);
        var textures = Gta6VehicleTextures.Load(name, stem);
        if (Environment.GetEnvironmentVariable("OPENSIX_NOTEX") == "1")
            textures = null;

        using var levels = Rpf9Archive.Open(Path.Combine(gameFolder, "levels.rpf"), keys, Rpf9Names.TryLoad(Rpf9Names.DefaultFile));
        Gta6VehicleBody.Lap("export and textures loaded");
        log("Finding the GTA VI vehicle it fits best");
        // The mod's own vehicles.meta beside the model, when there is one, says what kind of vehicle it is: a motorcycle
        // gets no bicycle or scooter for a donor, a bicycle nothing else (the R6 fitted best on the aphid, a scooter, and
        // rode as one would, 2026-12-16).
        var classes = Gta6VehicleDonors.Classes(levels);
        string? modClass = ModVehicleClass(model);
        const string Cycles = "bicycles-scooters-mobility";
        // A plane only on GTA VI's planes, which are in two classes: flyers (216cstreamer, dodo, duster, jet, mallard,
        // mammatus, nimbus, shamal...) and military (lazer) (2026-12-16).
        string[] planeClasses = ["flyers", "military"];
        // A boat only on GTA VI's boats (the boats_* classes), by its vehicles.meta or, for a replace mod without one (the
        // Sea-Doo, GTA V's seashark2), by its bones (2026-12-17).
        bool boat = Gta6VehicleDonors.IsBoat(bones);
        IEnumerable<string> candidates = modClass switch
        {
            "VC_MOTORCYCLE" => classes.Where(c => c != Cycles),
            "VC_CYCLE" => classes.Where(c => c == Cycles),
            "VC_PLANE" => classes.Where(planeClasses.Contains),
            "VC_BOAT" => classes.Where(Gta6VehicleDonors.IsBoatClass),
            null when boat => classes.Where(Gta6VehicleDonors.IsBoatClass),
            _ => classes,
        };
        if (modClass != null)
            log($"The mod's vehicles.meta: {modClass}.");
        if (modClass == "VC_PLANE" && !Gta6VehicleDonors.IsPlane(bones))
            log("WARNING: the mod's vehicles.meta calls it a plane, but its bones are no plane's (propellers or landing gear, and ailerons, elevators or wings): matched as a car on the planes.");
        else if (Gta6VehicleDonors.IsPlane(bones) && !Gta6VehicleDonors.IsHelicopter(bones))
            log($"A plane: matched on its ailerons, elevators, rudder and pilot's seat; {Gta6VehicleDonors.Propellers(bones.Keys)} propellers.");
        if (modClass == "VC_BOAT" && !boat)
            log("WARNING: the mod's vehicles.meta calls it a boat, but its bones are no boat's (a propeller or rudder, and no wheels): matched as a car on the boats.");
        // A boat's hull (every vertex but its wheels'), which it is fitted by (see Gta6VehicleFit.Between).
        var hull = boat ? Gta6BoatHull.Of(parts.Where(p => !p.Bone.StartsWith("wheel_", StringComparison.OrdinalIgnoreCase)).SelectMany(p => p.Positions)) : null;
        if (hull != null)
            log(FormattableString.Invariant($"A boat: matched on its hull ({hull.Length:F2} m long, {hull.Beam:F2} m wide), its driver's seat and its {Gta6VehicleDonors.MatchedBonesFor(bones)[1].Bone}."));
        // (Every 50th of the model's vertices, for its shape along its length.)
        var shape = parts.Where(p => !p.Bone.StartsWith("wheel_", StringComparison.OrdinalIgnoreCase)).SelectMany(p => p.Positions).Where((_, i) => i % 50 == 0).ToList();
        var slidingDoors = Gta6VehicleDonors.ModelSliding(stem).Where(b => b.StartsWith("door_", StringComparison.OrdinalIgnoreCase)).ToList();
        // A roof light bar (on GTA V siren bones), for a donor GTA VI fits one on (see Gta6VehicleSirens).
        bool roofBar = Gta6VehicleSirens.RoofBar(parts).Count > 0;
        if (roofBar)
            log("The model has a roof light bar: donors with a roof siren mount of their own come first.");
        // The way the model's doors open (their hinge axes): a donor whose doors open that way first (see Gta6VehicleBody.TurnDoor).
        var hinges = Gta6VehicleDonors.ModelHinges(stem);
        var odd = hinges.Where(h => Gta6DoorAxes.IsDoor(h.Key) && Gta6DoorAxes.Kind(h.Value) != Gta6DoorKind.Swing).ToList();
        if (odd.Count > 0)
            log($"The model's doors open their own way: {string.Join(", ", odd.Select(h => $"{h.Key} {Gta6DoorAxes.Name(h.Value)}"))}.");
        var ranked = Gta6VehicleDonors.Rank(levels, bones, candidates, modelPoints: shape, modelSliding: slidingDoors, roofBar: roofBar, modelHinges: hinges,
            gearRetracts: Gta6VehicleDonors.ModelGearRetracts(stem), hull: hull);
        Gta6VehicleBody.Lap("donors ranked");
        var donor = donorName == null ? ranked.FirstOrDefault() ?? throw new InvalidDataException("No GTA VI vehicle has wheel, seat and steering (wheel or handlebar) bones like the model's.")
            : ranked.FirstOrDefault(d => string.Equals(d.Name, donorName, StringComparison.OrdinalIgnoreCase))
              ?? throw new InvalidDataException($"{donorName} is not a GTA VI vehicle with wheels, a seat and a steering wheel.");
        foreach (var other in ranked.Take(5))
            log($"  {other.Score:F2} {other.Class}/{other.Name} (stretch {other.Fit.Scale.X:F2} x {other.Fit.Scale.Y:F2})");
        log($"Donor: {donor.Name} ({donor.Class}); the model is stretched {donor.Fit.Scale.X:F2} across and {donor.Fit.Scale.Y:F2} along, " +
            $"moved {donor.Fit.Offset.X:F3} m right, {donor.Fit.Offset.Y:F2} m forward and {donor.Fit.Offset.Z:F2} m up to sit on its {(boat ? "hull" : "wheels")}.");

        // Opaque textured programs the donor draws only without bone indices: layouts of them with bone indices from other
        // vehicles (see Gta6VehicleBody.Build).
        // And the material ID of the model's PRIMARY paint, the donor's body shell's, from its most detailed body for all of
        // them (see Gta6VehicleBody.PrimaryPaintMaterial).
        var programs = new HashSet<uint>();
        byte[]? primaryMaterial = null;
        using (var donorArchive = levels.OpenNested(levels.Entries.First(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(NestedPath(donor.Class)))))
            foreach (string suffix in BodySuffixes)
                if (donorArchive.Entries.FirstOrDefault(e => e.IsResource && e.NameHash == Rpf9Names.Hash(donor.Name + suffix)) is { } bodyEntry)
                {
                    var bodyData = donorArchive.Extract(bodyEntry);
                    programs.UnionWith(Gta6VehicleBody.UnskinnedTexturePrograms(bodyData, bodyEntry.ResourceFlags!.Value, bodyEntry.Flags & 0xFF));
                    if (suffix == "_hi" || primaryMaterial == null)
                        primaryMaterial = Gta6VehicleBody.PrimaryPaintMaterial(bodyData, bodyEntry.ResourceFlags!.Value, bodyEntry.Flags & 0xFF) ?? primaryMaterial;
                }
        // The donor's material table, for its SECONDARY parts (see Gta6VehicleMetadata.MaterialTable).
        Gta6VehicleMaterialTable? materialTable = null;
        try
        {
            materialTable = Gta6VehicleMetadata.MaterialTable(Path.Combine(gameFolder, "packs.rpf"), keys, donor.Name);
        }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException or IOException)
        {
            log($"The donor's material table didn't read ({error.Message}); SECONDARY parts keep the paint's values.");
        }
        var skinnedLayouts = programs.Count == 0 ? [] : Gta6VehicleBody.FindSkinnedLayouts(levels, programs);
        Gta6VehicleBody.Lap("skinned layouts searched");
        if (programs.Count > 0)
            log($"Skinned layouts found for {skinnedLayouts.Count} of {programs.Count} opaque textured programs.");
        // A decal shader to borrow, for the bodies without one (see Gta6VehicleBody.Build), when the model has decals or a livery.
        var decalDonor = parts.Any(p => p.Category == Gta6VehiclePart.Decal) && textures?.Decals != null ? Gta6VehicleBody.FindDecalShader(levels) : null;
        Gta6VehicleBody.Lap("decal shader searched");
        if (decalDonor != null)
            log($"Decal shader to borrow for bodies without one: {Path.GetFileNameWithoutExtension(decalDonor.From)}'s.");

        var manifest = new Gta6VehiclePackManifest { Name = name, Donor = donor.Name, Class = donor.Class, Source = Path.GetFileName(model), DisplayName = displayName, MakeName = makeName };
        if (greyAtlas != null)
            manifest.Notes.Add(greyAtlas);
        // The GTA VI rim closest to the model's own, fitted in place of the donor's (see Gta6VehicleRims).
        if (Gta6VehicleRims.Model(parts, bones, stem) is { } modelRim && Gta6VehicleRims.Families(modClass) != null)
        {
            var rimMods = Gta6VehicleMetadata.CommonMods(Path.Combine(gameFolder, "packs.rpf"), keys).SlotOf
                .Where(kv => Gta6VehicleInfo.RimSlots.Contains(kv.Value)).Select(kv => kv.Key).ToHashSet();
            var rimLog = new List<string>();
            if (Gta6VehicleRims.Choose(levels, rimMods, modelRim, modClass, rimLog.Add) is { } rim)
            {
                manifest.Rim = rim.Rim;
                manifest.Notes.Add(rim.Note);
                log(rim.Note);
            }
            if (Environment.GetEnvironmentVariable("OPENSIX_RIMLOG") == "1")
                rimLog.ForEach(log);
            Gta6VehicleBody.Lap("rim chosen");
        }
        var files = new Dictionary<string, byte[]>();
        ulong nestedHash = Rpf9Names.Hash(NestedPath(donor.Class));
        using var archive = levels.OpenNested(levels.Entries.First(e => e.IsArchive && e.NameHash == nestedHash));
        // The model's roof light bar: left out for the game's on the donor's mount, which hangs where the model's bar stood.
        List<(string Bone, System.Numerics.Vector3 To)>? anchors = null;
        if (roofBar)
        {
            var fitted = parts.Select(donor.Fit.Apply).ToList();
            var bar = Gta6VehicleSirens.RoofBar(fitted);
            var mounts = Gta6VehicleSirens.Mounts(archive, donor.Name);
            var donorBase = archive.Entries.FirstOrDefault(e => e.IsResource && e.NameHash == Rpf9Names.Hash(donor.Name));
            var plan = mounts.Count == 0 || donorBase == null ? null
                : Gta6VehicleSirens.Plan(fitted, bar, mounts, Gta6DrawableFile.Load(archive.Extract(donorBase), donorBase.ResourceFlags!.Value, donorBase.Flags & 0xFF).Drawables[0]);
            if (plan == null)
            {
                string none = $"Light bar: {donor.Name} has no roof siren mount ({donor.Name}_siren_roof*), so the game fits no light bar on it; the model's bar is drawn as it is and never flashes.";
                log(none);
                manifest.Notes.Add(none);
            }
            else
            {
                foreach (string note in plan.Notes)
                    log(note);
                manifest.Notes.AddRange(plan.Notes);
                manifest.SirenMounts = [.. plan.Mounts];
                manifest.SirenAnchor = plan.Anchor;
                if (plan.Anchor != null)
                    anchors = [(plan.Anchor, plan.AnchorTo)];
                parts = [.. parts.Where((_, i) => !plan.Bar.Contains(i))];
            }
        }
        // The donor's bodies are read from the archive one at a time, then the three levels are built at once: each build
        // keeps its working state to its own thread and copies the parts it changes. The log and the pack keep their order.
        var bodies = new List<(string Name, byte[] Data, ulong Flags, uint Kind, Gta6VehicleTextures? Textures, IReadOnlyList<Gta6VehiclePart> Parts)>();
        foreach (string suffix in BodySuffixes)
        {
            cancellation.ThrowIfCancellationRequested();
            string entryName = donor.Name + suffix;
            var entry = archive.Entries.FirstOrDefault(e => e.IsResource && e.NameHash == Rpf9Names.Hash(entryName));
            if (entry == null)
                continue;
            if (entry.IsEncrypted)
                throw new NotSupportedException($"{entryName} is encrypted; encrypted vehicle bodies are not supported yet.");
            uint kind = entry.Flags & 0xFF;
            byte[] data = archive.Extract(entry);
            if (suffix == "_hi" && SlidingNote(stem, donor.Name, data, entry.ResourceFlags!.Value, kind) is { } sliding)
            {
                log(sliding);
                manifest.Notes.Add(sliding);
            }
            if (suffix == "_hi" && DoorsNote(hinges, donor.Name, data, entry.ResourceFlags!.Value, kind) is { } doors)
            {
                log(doors);
                manifest.Notes.Add(doors);
            }
            // The colour map at full size for the close body, a half and a quarter for the farther ones.
            var bodyTextures = textures == null ? null : textures with { Skip = suffix switch { "_hi" => 0, "_mid" => 1, _ => 2 } };
            IReadOnlyList<Gta6VehiclePart> bodyParts = suffix != "_hi" && Environment.GetEnvironmentVariable("OPENSIX_LODTEST") == "onlyhi"
                ? [.. parts.Where(p => p.Bone.StartsWith("turd", StringComparison.Ordinal))] : parts;
            bodies.Add((entryName, data, entry.ResourceFlags!.Value, kind, bodyTextures, bodyParts));
        }
        var modelAxes = Gta6VehicleDonors.ModelAxes(stem);
        var modelParents = Gta6VehicleDonors.ModelParents(stem);
        Task<Gta6VehicleBodyResult> BuildBody((string Name, byte[] Data, ulong Flags, uint Kind, Gta6VehicleTextures? Textures, IReadOnlyList<Gta6VehiclePart> Parts) body,
            IReadOnlyDictionary<string, System.Numerics.Vector3>? lampTargets) => Task.Run(() =>
        {
            var audit = new List<string>();
            var built = Gta6VehicleBody.Build(body.Data, body.Flags, body.Kind, body.Parts, donor.Fit, body.Textures, bones, skinnedLayouts, audit, collision,
                primaryMaterial, materialTable, anchors, decalDonor, hinges, modelAxes, modelParents, lampTargets);
            Gta6VehicleBody.Lap($"{body.Name} built");
            File.WriteAllLines(Path.Combine(work, body.Name + ".audit.tsv"), audit);
            Gta6VehicleBody.WriteObj(built.Data, built.Flags, body.Kind, Path.Combine(work, body.Name + ".preview.obj"));
            Gta6VehicleBody.Lap($"{body.Name} preview written");
            return built;
        }, cancellation);
        // The close body first: the others put their lamp bones where it put its own (see Gta6VehicleBody.Build).
        int close = bodies.FindIndex(body => body.Name.EndsWith("_hi", StringComparison.Ordinal));
        var builtBodies = new Gta6VehicleBodyResult[bodies.Count];
        if (close >= 0)
        {
            log($"Building {bodies[close].Name}");
            builtBodies[close] = await BuildBody(bodies[close], null).ConfigureAwait(false);
        }
        var rest = Enumerable.Range(0, bodies.Count).Where(i => i != close).ToList();
        if (rest.Count > 0)
            log($"Building {string.Join(", ", rest.Select(i => bodies[i].Name))} at once");
        var others = await Task.WhenAll(rest.Select(i => BuildBody(bodies[i], close >= 0 ? builtBodies[close].LampTargets : null))).ConfigureAwait(false);
        for (int k = 0; k < rest.Count; k++)
            builtBodies[rest[k]] = others[k];
        if ((close >= 0 ? builtBodies[close] : builtBodies.FirstOrDefault())?.LampMoves is { } lampMoves)
            manifest.LampMoves = lampMoves.ToDictionary(m => m.Key, m => new[] { m.Value.X, m.Value.Y, m.Value.Z });
        for (int i = 0; i < bodies.Count; i++)
        {
            var (entryName, _, _, kind, _, _) = bodies[i];
            var built = builtBodies[i];
            log($"{entryName}: {built.Notes[0]}");
            manifest.Notes.AddRange(built.Notes.Select(note => $"{entryName}: {note}"));
            manifest.OwnWheels |= built.Notes.Any(note => note.StartsWith("Wheels:", StringComparison.Ordinal));
            string file = entryName + ".bin";
            files[file] = built.Data;
            manifest.Entries.Add(new Gta6VehiclePackEntry(entryName, file, built.Flags, kind));
        }
        string pack = Path.Combine(work, name + Gta6VehiclePackManifest.Extension);
        manifest.Write(pack, files);
        log($"Pack: {pack}");
        return pack;
    }
}

public static partial class Gta6VehiclePort
{
    /// <summary>
    /// Every texture of the .ytd files in <paramref name="folder"/>, decoded by OpenSix, as <c>&lt;name&gt;.tga</c> (BGRA, top
    /// row first) in <paramref name="output"/>, for export_vehicle.py to take what Sollumz can't import, each as the GPU samples
    /// it (see <see cref="AsSampled"/>); the alpha-only ones are named in <see cref="AlphaOnlyList"/> there. How many were
    /// written.
    /// </summary>
    public static int WriteTextures(string folder, string output, Action<string> log)
    {
        Directory.CreateDirectory(output);
        int written = 0;
        var alphaOnly = new List<string>();
        foreach (string file in Directory.EnumerateFiles(folder, "*.ytd"))
        {
            Formats.Gtav.TextureDictionary dictionary;
            try
            {
                dictionary = Formats.Gtav.TextureDictionary.Load(File.ReadAllBytes(file));
            }
            catch (Exception error) when (error is InvalidDataException or NotSupportedException or ArgumentException)
            {
                log($"  {Path.GetFileName(file)}: not read ({error.Message})");
                continue;
            }
            foreach (var texture in dictionary.Textures)
            {
                try
                {
                    var bgra = AsSampled(texture, Imaging.BcDecoder.DecodeToBgra(texture));
                    if (texture.Format == Formats.Gtav.TextureFormat.A8)
                        alphaOnly.Add(texture.Name.ToLowerInvariant());
                    string name = string.Concat(texture.Name.ToLowerInvariant().Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
                    using var stream = File.Create(Path.Combine(output, name + ".tga"));
                    Span<byte> header = stackalloc byte[18];
                    header[2] = 2;
                    BitConverter.TryWriteBytes(header[12..], (ushort)texture.Width);
                    BitConverter.TryWriteBytes(header[14..], (ushort)texture.Height);
                    header[16] = 32;
                    header[17] = 0x28;
                    stream.Write(header);
                    stream.Write(bgra.AsSpan(0, texture.Width * texture.Height * 4));
                    written++;
                }
                catch (Exception error) when (error is InvalidDataException or NotSupportedException or ArgumentException)
                {
                    log($"  {Path.GetFileName(file)}/{texture.Name}: not decoded ({error.Message})");
                }
            }
        }
        File.WriteAllLines(Path.Combine(output, AlphaOnlyList), alphaOnly);
        return written;
    }

    /// <summary>The list <see cref="WriteTextures"/> leaves beside the textures: the alpha-only maps' names, one a line.</summary>
    public const string AlphaOnlyList = "alpha_only.txt";

    /// <summary>
    /// A texture's decoded pixels (BGRA) as the GPU samples them: an alpha-only map (A8) has no colour, and reads black. GTA V
    /// shares "black" and vehicle_generic_black_plastic so; mods that ship their own copies (kim4's) had them read white, by
    /// Sollumz and by OpenSix's decoder (which shows such a map as a white mask), and their trim, engine bay and underbody
    /// baked white, its black spec map a mirror (2026-12-20).
    /// </summary>
    internal static byte[] AsSampled(Formats.Gtav.Texture texture, byte[] bgra)
    {
        if (texture.Format == Formats.Gtav.TextureFormat.A8)
            for (int i = 0; i + 3 < bgra.Length; i += 4)
                bgra[i] = bgra[i + 1] = bgra[i + 2] = 0;
        return bgra;
    }

    // Whether every pixel of a BGRA map is grey (R = G = B), sampled.
    static bool IsGrey(byte[] bgra)
    {
        int step = Math.Max(4, bgra.Length / 200_000 / 4 * 4);
        for (int i = 0; i + 2 < bgra.Length; i += step)
            if (bgra[i] != bgra[i + 1] || bgra[i + 1] != bgra[i + 2])
                return false;
        return true;
    }
}

public sealed record Gta6InstalledVehicle(string Name, string Donor, string Class, string File);

public sealed class Gta6VehicleAddonState
{
    public int Version { get; set; } = 1;
    /// <summary>Whether the donor's body entries are redirected to the addon's body too (until the game links the addon's own).</summary>
    public bool DonorRedirect { get; set; } = true;
    /// <summary>Whether addons get their own vehicleinfo listed with the merged metadata files (the game makes them), rather than the larp plugin copying their donor's at run time.</summary>
    public bool NativeMetadata { get; set; } = true;
    public List<Gta6InstalledVehicle> Vehicles { get; set; } = [];
}

/// <summary>
/// Installs vehicle packs: each pack's body entries are appended to the mods copy of levels.rpf as new entries named after
/// the model, beside the donor's ("add" lines in the manifest file of owner <c>vehicle:&lt;name&gt;</c>); the model's name
/// goes into <see cref="Gta6ModsPaths.VehicleNames"/> with its donor, for the larp plugin to register with the donor's
/// presets. The donor itself is not changed. Every install or uninstall rebuilds all of it from where the vehicles' data
/// starts (<see cref="Gta6ModsRewind"/> moves other tools' data out of the way and back), so the archives never grow past
/// what the installed packs need. The game's own archives are never written: levels.rpf and data.rpf are copied into the
/// mods folder first.
/// </summary>
public static class Gta6VehicleInstaller
{
    public const string StateFile = Gta6ModsPaths.VehicleState, NamesFile = Gta6ModsPaths.VehicleNames;
    /// <summary>The start of every manifest owner of the vehicle installer (<c>vehicle:&lt;name&gt;</c>, <c>vehicle:registry:...</c>,
    /// <c>vehicle:meta:...</c>, <c>vehicle:meta-manifest</c>, <c>vehicle:text</c>).</summary>
    public const string OwnerPrefix = "vehicle:";

    public static Gta6VehicleAddonState Load(string modsFolder)
    {
        string path = Path.Combine(modsFolder, StateFile);
        return File.Exists(path) ? JsonSerializer.Deserialize<Gta6VehicleAddonState>(File.ReadAllText(path), Gta6PortOptions.Json) ?? new() : new();
    }

    static void Save(string modsFolder, Gta6VehicleAddonState state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(modsFolder, StateFile))!);
        File.WriteAllText(Path.Combine(modsFolder, StateFile), JsonSerializer.Serialize(state, Gta6PortOptions.Json));
    }

    /// <summary>
    /// The mods folder's copy of one of the game's archives, copied from the game first when there is none (levels.rpf is
    /// about 75 GB): the vehicle installer only ever appends to the copy.
    /// </summary>
    public static string ModsCopy(string gameFolder, string modsFolder, string name, List<string> log)
    {
        string copy = Path.Combine(modsFolder, name);
        if (File.Exists(copy))
            return copy;
        log.Add($"Copying {name} into the mods folder (once; the game's own stays as it is)...");
        Directory.CreateDirectory(modsFolder);
        string temporary = copy + ".opensix-copy";
        File.Copy(Path.Combine(gameFolder, name), temporary, overwrite: true);
        File.Move(temporary, copy);
        return copy;
    }

    public static IReadOnlyList<string> Install(string packFile, string gameFolder, string modsFolder, Rpf9Keys keys, bool? donorRedirect = null)
    {
        Gta6ModsLayout.Prepare(modsFolder);
        var (manifest, _) = Gta6VehiclePackManifest.Read(packFile);
        var state = Load(modsFolder);
        if (donorRedirect is bool redirect)
            state.DonorRedirect = redirect;
        if (state.Vehicles.Any(v => v.Name != manifest.Name && string.Equals(v.Donor, manifest.Donor, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"{manifest.Donor} already carries another installed vehicle; uninstall it first.");
        string folder = Path.Combine(modsFolder, Gta6AddonInstaller.PacksFolder);
        Directory.CreateDirectory(folder);
        string stored = Path.Combine(folder, manifest.Name + Gta6VehiclePackManifest.Extension);
        if (!string.Equals(Path.GetFullPath(stored), Path.GetFullPath(packFile), StringComparison.OrdinalIgnoreCase))
            File.Copy(packFile, stored, overwrite: true);
        state.Vehicles.RemoveAll(v => v.Name == manifest.Name);
        state.Vehicles.Add(new Gta6InstalledVehicle(manifest.Name, manifest.Donor, manifest.Class,
            Path.Combine(Gta6AddonInstaller.PacksFolder, manifest.Name + Gta6VehiclePackManifest.Extension)));
        Save(modsFolder, state);
        return Rebuild(gameFolder, modsFolder, keys);
    }

    public static IReadOnlyList<string> Uninstall(string name, string gameFolder, string modsFolder, Rpf9Keys keys)
    {
        Gta6ModsLayout.Prepare(modsFolder);
        var state = Load(modsFolder);
        if (state.Vehicles.RemoveAll(v => v.Name == name) == 0)
            throw new InvalidOperationException($"{name} is not installed.");
        Save(modsFolder, state);
        string namesPath = Path.Combine(modsFolder, NamesFile);
        if (File.Exists(namesPath))
            File.WriteAllLines(namesPath, File.ReadAllLines(namesPath).Where(line =>
                !(line.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var first, ..] && string.Equals(first, name, StringComparison.OrdinalIgnoreCase))));
        var log = Rebuild(gameFolder, modsFolder, keys).ToList();
        log.Add($"{name} uninstalled.");
        return log;
    }

    public static IReadOnlyList<string> Rebuild(string gameFolder, string modsFolder, Rpf9Keys keys)
    {
        var log = new List<string>(Gta6ModsLayout.Prepare(modsFolder));
        var state = Load(modsFolder);
        string levels = ModsCopy(gameFolder, modsFolder, "levels.rpf", log);
        // The vehicles' own owners in levels.rpf: each vehicle and each class registry (metadata and names are in other archives).
        static bool InLevels(string owner) => owner.StartsWith(OwnerPrefix, StringComparison.Ordinal) && !owner.StartsWith(MetadataOwnerPrefix, StringComparison.Ordinal)
            && owner != MetadataManifestOwner && owner != TextOwner;
        using var rewind = Gta6ModsRewind.Begin(modsFolder, keys, levels, InLevels);

        var classes = state.Vehicles.GroupBy(v => v.Class, StringComparer.OrdinalIgnoreCase).ToList();
        string RegistryGroup(string vehicleClass) => $"{OwnerPrefix}registry:{vehicleClass.ToLowerInvariant()}";
        var installed = state.Vehicles.Select(v => OwnerPrefix + v.Name).Concat(classes.Select(c => RegistryGroup(c.Key))).ToHashSet();
        foreach (string owner in Rpf9Manifest.Owners(modsFolder, OwnerPrefix))
            if (InLevels(owner) && !installed.Contains(owner))
                Rpf9Manifest.Remove(modsFolder, owner);

        // Each class registry with the addons' own vehicle records and archetypes (copies of their donors'), naming their
        // own body entries.
        foreach (var vehicles in classes)
        {
            string nested = Gta6VehiclePort.NestedPath(vehicles.Key), path = Gta6VehicleRegistry.EntryPath(vehicles.Key);
            byte[] original;
            using (var archive = Rpf9Archive.Open(levels, keys, Rpf9Names.TryLoad(Rpf9Names.DefaultFile)))
            using (var nestedArchive = archive.OpenNested(archive.Entries.First(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(nested))))
                original = nestedArchive.Extract(nestedArchive.Entries.First(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase)));
            var registryLog = new List<string>();
            var edited = Gta6VehicleRegistry.AddVehicles(original, [.. vehicles.Select(v => (v.Name, v.Donor))], registryLog);
            // The lamps' glow points where the pack moved its lamp bones: the donor's own rows while the donor's body is the
            // addon's too (the addon's archetype shares them), else a copy of the addon's own.
            foreach (var vehicle in vehicles)
                if (Gta6VehiclePackManifest.ReadManifest(Path.Combine(modsFolder, vehicle.File)).LampMoves is { Count: > 0 } lampMoves)
                    edited = Gta6VehicleRegistry.MoveLights(edited, state.DonorRedirect ? vehicle.Donor : vehicle.Name,
                        lampMoves.ToDictionary(m => m.Key, m => new System.Numerics.Vector3(m.Value[0], m.Value[1], m.Value[2])), ownCopy: !state.DonorRedirect, registryLog);
            var (redirect, _) = Gta6AddonParts.RedirectNestedFile(levels, keys, nested, path, edited);
            Rpf9Manifest.Write(modsFolder, Rpf9ManifestLayer.Vehicles, RegistryGroup(vehicles.Key), [redirect]);
            log.AddRange(registryLog.Select(line => $"{path}: {line}"));
        }

        foreach (var vehicle in state.Vehicles)
        {
            var (manifest, files) = Gta6VehiclePackManifest.Read(Path.Combine(modsFolder, vehicle.File));
            // The model's own entries (<name>, <name>_hi, <name>_mid): the game keeps a new vehicle model only when an asset of
            // its name exists. It doesn't link that asset to geometry yet, so the addon borrows the donor's loaded model
            // (the larp plugin), and the donor's body entries are redirected to the model's body: the donor looks like it too.
            var additions = new List<Rpf9Addition>();
            var redirects = new List<Rpf9Redirect>();
            foreach (var entry in manifest.Entries)
            {
                ulong hash = Rpf9Names.Hash(entry.Entry);
                Rpf9Entry? Find(Rpf9Archive archive) => archive.Entries.FirstOrDefault(e => e.IsResource && e.NameHash == hash);
                string own = manifest.Name + entry.Entry[manifest.Donor.Length..];
                string nested = Gta6VehiclePort.NestedPath(manifest.Class);
                additions.Add(Gta6AddonParts.AddEntry(levels, keys, nested, Find, own, files[entry.File], entry.Flags, entry.Kind));
                if (!state.DonorRedirect)
                {
                    log.Add($"{manifest.Name}: {own} added ({files[entry.File].Length:N0} bytes); {entry.Entry} left as it is.");
                    continue;
                }
                var (redirect, _, chunks) = Gta6AddonParts.RedirectEntry(levels, keys, nested, Find, files[entry.File], entry.Flags, entry.Kind, wholeChunks: true);
                redirects.Add(redirect);
                log.Add($"{manifest.Name}: {own} added and {entry.Entry} redirected to it ({files[entry.File].Length:N0} bytes, {chunks} streams).");
            }
            Rpf9Manifest.Write(modsFolder, Rpf9ManifestLayer.Vehicles, OwnerPrefix + manifest.Name, redirects, additions);
        }
        rewind.Finish();

        log.Add($"{state.Vehicles.Count} vehicle pack(s) installed; levels.rpf ends at {new FileInfo(levels).Length:N0} bytes.");
        log.AddRange(RebuildPacks(gameFolder, modsFolder, keys));
        return log;
    }

    const string MetadataOwnerPrefix = OwnerPrefix + "meta:", MetadataManifestOwner = OwnerPrefix + "meta-manifest", TextOwner = OwnerPrefix + "text";

    public static string MetadataGroup(string name) => $"{MetadataOwnerPrefix}{name.ToLowerInvariant()}";

    /// <summary>
    /// The addons' own per-vehicle metadata (<see cref="Gta6VehicleMetadata"/>) in mods\packs.rpf (rebuilt from where it starts
    /// there, the addon packs' and other tools' data moved out of the way and back), and the names file the larp plugin reads:
    /// <c>&lt;name&gt; &lt;donor&gt; [&lt;donor file joaat&gt;=&lt;addon file joaat&gt;]...</c>.
    /// </summary>
    public static IReadOnlyList<string> RebuildPacks(string gameFolder, string modsFolder, Rpf9Keys keys)
    {
        var log = new List<string>();
        var state = Load(modsFolder);
        string packs = ModsCopy(gameFolder, modsFolder, "packs.rpf", log);
        using var rewind = Gta6ModsRewind.Begin(modsFolder, keys, packs,
            owner => owner.StartsWith(MetadataOwnerPrefix, StringComparison.Ordinal) || owner == MetadataManifestOwner);

        var installed = state.Vehicles.Select(v => MetadataGroup(v.Name)).ToHashSet();
        foreach (string owner in Rpf9Manifest.Owners(modsFolder, MetadataOwnerPrefix))
            if (!installed.Contains(owner))
                Rpf9Manifest.Remove(modsFolder, owner);
        var dependencies = new Dictionary<string, List<Gta6VehicleDependency>>(StringComparer.OrdinalIgnoreCase);
        var merged = new List<string>();
        var shared = state.NativeMetadata && state.Vehicles.Count > 0 ? Gta6VehicleMetadata.SharedNames(packs, keys) : [];
        HashSet<uint>? wheelMods = null, cargoMods = null, lightBars = null;
        Gta6VehicleMetadata.Gta6CommonMods? commonMods = null;
        var labels = new Dictionary<uint, string>();
        foreach (var vehicle in state.Vehicles)
        {
            var (additions, swaps) = Gta6VehicleMetadata.Build(packs, keys, vehicle.Name, vehicle.Donor, log);
            dependencies[vehicle.Name] = swaps;
            if (state.NativeMetadata)
            {
                // Its own vehicleinfo, listed with the merged files: the game makes the addon from it.
                var (info, flags, kind, template) = Gta6VehicleMetadata.Extract(packs, keys, $"{vehicle.Donor.ToLowerInvariant()}/vehicleinfo");
                string packFile = Path.Combine(modsFolder, vehicle.File);
                var pack = File.Exists(packFile) ? Gta6VehiclePackManifest.Read(packFile).Manifest : null;
                bool ownWheels = pack?.OwnWheels == true;
                if (pack?.DisplayName is { Length: > 0 } displayName)
                    labels[GtaHash.Joaat(vehicle.Name.ToLowerInvariant())] = displayName;
                if (pack?.MakeName is { Length: > 0 } makeName)
                    labels[GtaHash.Joaat(vehicle.Name.ToLowerInvariant() + "_make")] = makeName;
                if (ownWheels)
                    wheelMods ??= Gta6VehicleMetadata.WheelMods(packs, keys);
                else
                    cargoMods ??= Gta6VehicleMetadata.CargoMods(packs, keys);
                // An emergency model's light bar: the donor's roof mounts and the game's bars stay (see Gta6SirenPlan).
                Gta6SirenFit? sirens = null;
                if (pack?.SirenMounts is { Count: > 0 } mounts)
                {
                    lightBars ??= Gta6VehicleMetadata.LightBarMods(packs, keys);
                    sirens = new Gta6SirenFit(mounts.Select(m => Rpf9Names.Hash(m.ToLowerInvariant())).ToHashSet(),
                        pack.SirenAnchor is { Length: > 0 } anchor ? Gta6VehicleSirens.BoneHash(anchor) : null, lightBars);
                }
                var (copy, copyFlags) = Gta6VehicleInfo.Copy(info, flags, vehicle.Donor, vehicle.Name, swaps.ToDictionary(s => s.Donor, s => s.Addon), shared, log,
                    ownWheels ? wheelMods : cargoMods,
                    pack?.DisplayName is { Length: > 0 } ? GtaHash.Joaat(vehicle.Name.ToLowerInvariant()) : null,
                    pack?.MakeName is { Length: > 0 } ? GtaHash.Joaat(vehicle.Name.ToLowerInvariant() + "_make") : null, sirens,
                    commonMods ??= Gta6VehicleMetadata.CommonMods(packs, keys),
                    pack?.Rim is { Length: > 0 } rim ? GtaHash.Joaat(rim) : null);
                if (pack?.Rim is { Length: > 0 })
                    log.Add($"{vehicle.Name}: rim {pack.Rim} in place of {vehicle.Donor}'s.");
                string entry = Gta6VehicleInfo.EntryName(vehicle.Name);
                additions.Add(Gta6AddonParts.AddEntry(packs, keys, Gta6VehicleMetadata.NestedPath, a => a.Entries.FirstOrDefault(e => e.NameHash == template),
                    entry, copy, copyFlags, kind, joaat: true));
                merged.Add(entry);
                log.Add($"{vehicle.Name}: {entry} added ({copy.Length:N0} bytes).");
            }
            Rpf9Manifest.Write(modsFolder, Rpf9ManifestLayer.Vehicles, MetadataGroup(vehicle.Name), [], additions);
        }
        if (merged.Count > 0)
        {
            var (manifest, _, _, _) = Gta6VehicleMetadata.Extract(packs, keys, Gta6VehicleInfo.ManifestPath, resource: false);
            var edited = Gta6VehicleInfo.AddMerged(manifest, merged, log);
            var (redirect, _) = Gta6AddonParts.RedirectNestedFile(packs, keys, Gta6VehicleMetadata.NestedPath, Gta6VehicleInfo.ManifestPath, edited);
            Rpf9Manifest.Write(modsFolder, Rpf9ManifestLayer.Vehicles, MetadataManifestOwner, [redirect]);
        }
        else
            Rpf9Manifest.Remove(modsFolder, MetadataManifestOwner);
        rewind.Finish();

        // The model names the larp plugin registers (each on its donor, with its own metadata files); other lines stay.
        string namesPath = Path.Combine(modsFolder, NamesFile);
        var ours = state.Vehicles.ToDictionary(v => v.Name, StringComparer.OrdinalIgnoreCase);
        var lines = File.Exists(namesPath) ? File.ReadAllLines(namesPath).ToList() : ["# new model, donor model, [donor file joaat=own file joaat]..."];
        lines.RemoveAll(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var first, ..] && ours.ContainsKey(first));
        // (An addon made from its own vehicleinfo needs nothing from the plugin.)
        if (!state.NativeMetadata)
            lines.AddRange(state.Vehicles.Select(v => string.Join(' ', new[] { v.Name, v.Donor }
                .Concat(dependencies[v.Name].Select(d => $"{d.Donor:X8}={d.Addon:X8}")))));
        // No file at all when nothing is listed (addons made from their own vehicleinfo, the usual case).
        if (lines.All(line => line.TrimStart().StartsWith('#') || line.Trim().Length == 0))
            File.Delete(namesPath);
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(namesPath)!);
            File.WriteAllLines(namesPath, lines);
        }
        log.Add($"Vehicle metadata: packs.rpf ends at {new FileInfo(packs).Length:N0} bytes.");
        log.AddRange(RebuildText(gameFolder, modsFolder, keys, labels));
        return log;
    }

    // The addons' names: their labels added to every language's global text (data.rpf/data/lang/<language>_final.rpf/
    // global.zldbmt, where the game finds a vehicle's name and make), appended to the mods copy of data.rpf (rebuilt from
    // where they start there, other tools' data moved out of the way and back).
    static List<string> RebuildText(string gameFolder, string modsFolder, Rpf9Keys keys, Dictionary<uint, string> labels)
    {
        var log = new List<string>();
        if (labels.Count == 0 && Rpf9Manifest.Find(modsFolder, TextOwner) == null)
            return log;
        string data = ModsCopy(gameFolder, modsFolder, "data.rpf", log);
        using var rewind = Gta6ModsRewind.Begin(modsFolder, keys, data, owner => owner == TextOwner);
        if (labels.Count == 0)
        {
            Rpf9Manifest.Remove(modsFolder, TextOwner);
            rewind.Finish();
            return log;
        }
        var languages = new List<(string Nested, byte[] Data, ulong Flags, uint Kind)>();
        using (var archive = Rpf9Archive.Open(data, keys, Rpf9Names.TryLoad(Rpf9Names.DefaultFile)))
            foreach (var nested in archive.Entries.Where(e => e.IsArchive && (e.Path ?? "").EndsWith("_final.rpf", StringComparison.OrdinalIgnoreCase)))
            {
                using var language = archive.OpenNested(nested);
                if (language.Entries.FirstOrDefault(e => e.IsResource && string.Equals(e.Path, "global.zldbmt", StringComparison.OrdinalIgnoreCase)) is { } entry)
                    languages.Add((nested.Path![..^4], language.Extract(entry), entry.ResourceFlags!.Value, entry.Flags & 0xFF));
            }
        var redirects = new List<Rpf9Redirect>();
        foreach (var (nested, text, flags, kind) in languages)
        {
            byte[] edited;
            try
            {
                edited = Gta6TextDatabase.AddLabels(text, flags, labels);
            }
            catch (Exception error) when (error is InvalidDataException or NotSupportedException)
            {
                log.Add($"Vehicle names: {nested} left as it is ({error.Message})");
                continue;
            }
            var (redirect, _, _) = Gta6AddonParts.RedirectEntry(data, keys, nested,
                a => a.Entries.FirstOrDefault(e => e.IsResource && string.Equals(e.Path, "global.zldbmt", StringComparison.OrdinalIgnoreCase)), edited, flags, kind, wholeChunks: true);
            redirects.Add(redirect);
        }
        Rpf9Manifest.Write(modsFolder, Rpf9ManifestLayer.Vehicles, TextOwner, redirects);
        rewind.Finish();
        log.Add($"Vehicle names: {labels.Count} labels ({string.Join(", ", labels.Values)}) added to {redirects.Count} of {languages.Count} languages' global text.");
        return log;
    }
}
