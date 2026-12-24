using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>Where the hands hold a weapon, in the space of its frame; the second is null when another part has that grip.</summary>
/// <param name="Whole">Whether the weapon is of one part, as a melee weapon is: its frame has the root bone itself.</param>
public readonly record struct Gta6WeaponGrips(Vector3 Primary, Vector3? Secondary, bool Whole = false);

/// <summary>A GTA VI weapon's magazine: its bounding box, and how the bone the hand takes it by is turned in it.</summary>
public readonly record struct Gta6DonorMagazine(Vector3 Minimum, Vector3 Maximum, Quaternion Hand);

/// <summary>A weapon model built for GTA VI: one drawable per level of detail (<see cref="Gta6WeaponModels.Levels"/>).</summary>
/// <param name="Name">The model's name, the GTA V model's (<c>w_pi_pistol44</c>).</param>
/// <param name="Levels">Each level's drawable resource and page flags.</param>
/// <param name="Minimum">The model's bounding box.</param>
/// <param name="AttachBone">The bone it hangs from: for a weapon's model the root's that its donor's frame (<c>WAP_Frame</c>) or
/// receiver hangs from, for its magazine the model's own (<see cref="Gta6WeaponModels.MagazineBone"/>).</param>
public sealed record Gta6WeaponModel(string Name, IReadOnlyList<(byte[] Data, ulong Flags)> Levels, Vector3 Minimum, Vector3 Maximum, uint AttachBone);

/// <summary>
/// A GTA V model a weapon is made of: the weapon's own, or that of a part it comes with (its magazine, barrel, stock...), whose
/// bone <paramref name="PartBone"/> hangs from the weapon's <paramref name="Bone"/>.
/// </summary>
/// <param name="Textures">Where its textures are looked up after its own embedded ones, in order.</param>
public sealed record Gta6WeaponPiece(string Name, Drawable Model, IReadOnlyList<TextureDictionary> Textures, string? Bone = null, string? PartBone = null)
{
    /// <summary>The texture its shaders call <paramref name="name"/>; null when the mod doesn't have it.</summary>
    internal Texture? Find(string? name) => name == null ? null : Textures.Prepend(Model.EmbeddedTextures).OfType<TextureDictionary>()
        .SelectMany(dictionary => dictionary.Textures).FirstOrDefault(texture => string.Equals(texture.Name, name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// GTA VI weapon models: drawables of <c>data.rpf/models/weapons.rpf</c>, three files a model (<c>&lt;name&gt;_hi</c> with the
/// first level of detail, <c>_mid</c> with two, <c>&lt;name&gt;</c> with one), found by the Murmur64 of their names, and an
/// archetype each in the archive's <c>weapons.psin</c> (<see cref="ArchetypeType"/>, 0x120 bytes: Murmur64 name +8,
/// fragment flag +0x10, levels +0x18 (a structure whose +0x28 lists the three files' Murmur64 names), bounding box +0x60;
/// a weapon's main model also has a record <see cref="MainModelType"/>: joaat name +8). GTA VI's own weapon parts use the
/// <c>weapon</c> shader, which takes no colour texture (its maps are packed material channels, the colour coming from the
/// material zones), so a GTA V model, which carries its colour in a diffuse texture, is built on a weapon root that uses
/// the STANDARD shader and samples one (<see cref="Template"/>): its geometry replaced by the GTA V model's main
/// materials' and those of the parts it comes with, GTA V keeping a magazine or a barrel as a model of its own
/// (<see cref="Gta6PedPartConverter"/>, rigid to the root bone), and the diffuse embedded, painted with the shader's
/// palette when it has one (<see cref="Painted"/>).
/// </summary>
public static class Gta6WeaponModels
{
    public const string NestedPath = "models/weapons";
    public const string ArchetypeFile = "weapons.psin";
    /// <summary>
    /// The weapon root every ported model is built on: a Hawk &amp; Little revolver's (12 KB, STANDARD shader). Its skeleton
    /// has the grip bone (<c>Wpn_LOC_GripPrimary</c>) a weapon is held by; a model built on the service pistol's root,
    /// which leaves the grip to the frame part, was given but never drawn (2026-12-21).
    /// </summary>
    public const string Template = "w_rv_hawklittle_02";
    public static readonly string[] Levels = ["_hi", "_mid", ""];
    /// <summary>The width of the largest texture atlas a model's materials share, half as high: room for a gun's 2048 texture beside its parts'.</summary>
    const int AtlasSize = 4096;
    /// <summary>
    /// The longest side of a magazine's texture, which is loaded for each new one a hand takes. With a gun's whole 2048 texture
    /// (5.6 MB a level), of which GTA V's micro SMG's magazine shows a corner, a reload's new magazine did not reach the gun in
    /// time (2026-12-22).
    /// </summary>
    const int MagazineTextureSide = 512;
    /// <summary>The longest side of a magazine's texture in its far file, about the share the game's own magazines' far files are of their near ones.</summary>
    const int FarMagazineTextureSide = 128;
    /// <summary>The most triangles of a magazine's second level and of its far file: as many as the game's own have (330 to 1,160, and 140 to 590).</summary>
    const int SecondMagazineTriangles = 800, FarMagazineTriangles = 400;
    /// <summary>The pixels kept around the part of a texture a model shows, for its smaller levels.</summary>
    const int TextureMargin = 8;
    /// <summary>A paint palette: a row of colours a tint, a column a value of the diffuse texture's alpha from the first on.</summary>
    const int PaletteRows = 32, PaletteColumns = 128, PaletteFirstAlpha = 32;
    /// <summary>The GTA V weapon bone the hand holds.</summary>
    const string SourceGrip = "Gun_GripR";
    /// <summary>
    /// From a GTA V weapon's grip bone, which lies behind and beside the grip where the wrist is, to the middle of the grip,
    /// where GTA VI's grip bone lies: the same for every weapon, as the bone is placed by the hand (measured on a pistol, an SMG,
    /// two rifles and a shotgun laid over their donors, and on a bat, whose shaft it gives).
    /// </summary>
    static readonly Vector3 PalmOffset = new(0.052f, 0, 0.026f);
    /// <summary>The sampler a GTA V weapon shader (<c>weapon_normal_spec_palette</c> and the like) takes its paint palette from.</summary>
    static readonly uint PaletteSampler = GtaHash.Joaat("TextureSamplerDiffPal");
    /// <summary>
    /// The GTA VI weapon bone the hand holds (joaat "Wpn_LOC_GripPrimary"): in a pistol's frame, or in the pistol grip or stock
    /// a long gun's receiver holds.
    /// </summary>
    static readonly uint GripBone = GtaHash.Joaat("Wpn_LOC_GripPrimary");
    /// <summary>The GTA VI weapon bone the other hand holds: in a pistol's frame, a melee weapon or an SMG's receiver, or in the handguard of a long gun.</summary>
    static readonly uint SecondGripBone = GtaHash.Joaat("Wpn_LOC_GripSecondary");
    /// <summary>GTA V shaders a part is not brought over in: glowing, see-through or laid over a surface, none of which the template's shows.</summary>
    static readonly HashSet<uint> LeftOutShaders = [.. new[] { "decal", "decal_tnt", "decal_normal_only", "normal_decal", "spec_decal", "normal_spec_decal",
        "emissive", "emissivestrong", "emissivenight", "emissive_alpha", "emissivenight_alpha", "emissivestrong_alpha", "alpha", "normal_alpha", "spec_alpha",
        "normal_spec_alpha", "glass", "glass_normal_spec_reflect", "cutout" }.Select(GtaHash.Joaat)];

    /// <summary>A material of a ported model, with its textures; no diffuse when the mod lacks the weapon's own.</summary>
    internal sealed record Surface(DrawableShader Shader, Texture? Diffuse, Texture? Palette);
    /// <summary>The root bone of a weapon (joaat "Wpn_Root"), which a gun's frame has none of.</summary>
    static readonly uint RootBone = GtaHash.Joaat("Wpn_Root");
    const uint ArchetypeType = 0x98274C5D, MainModelType = 0x1A6146B1;
    const int NameAt = 0x08, LevelsAt = 0x18, AttachBoneAt = 0x30, BoundsAt = 0x60, LevelNamesAt = 0x28, MainNameAt = 0x08;
    /// <summary>The root bone a pistol's frame attaches to (joaat "WAP_Frame"), for a donor whose frame has no archetype.</summary>
    public static readonly uint FrameBone = GtaHash.Joaat("WAP_Frame");
    const string MagazineBoneName = "WAP_Mag";
    /// <summary>The bone of a frame or receiver its magazine hangs from (joaat "WAP_Mag").</summary>
    public static readonly uint MagazineBone = GtaHash.Joaat(MagazineBoneName);
    const string MagazineGripName = "Wpn_LOC_Mag";
    /// <summary>The bone of a magazine the hand takes it by (joaat "Wpn_LOC_Mag").</summary>
    public static readonly uint MagazineGrip = GtaHash.Joaat(MagazineGripName);
    /// <summary>
    /// The template's bones as a magazine's: its root, and the bone the hand takes it by (<c>Wpn_LOC_Mag</c>), which moves in a
    /// reload, in the place of the grip; the others get names nothing looks for, so no hand takes the magazine for a grip.
    /// </summary>
    static readonly (string From, string To, bool Moves)[] MagazineBones =
    [
        ("Wpn_Root", "AAP_Mag", false), ("Wpn_LOC_GripPrimary", MagazineGripName, true), ("Wpn_Anim_GripPrimary", "Wpn_Anim_Mag", true),
        ("Wpn_LOC_GripSecondary", "Wpn_LOC_Follower_01", false), ("Wpn_Anim_GripSecondary", "Wpn_LOC_Follower_02", false),
        ("WAP_Frame", "Mag_Spare", false), ("Wpn_Main", "Mag_Main", false),
    ];

    /// <summary>
    /// The GTA V weapon <paramref name="pieces"/> are of (its own model first, then its parts') as a GTA VI model named
    /// <paramref name="name"/>: the geometry of each one's main kind of material (the shader covering most vertices; decals and
    /// glass are left out), its diffuse texture embedded, on each level of <see cref="Template"/>.
    /// </summary>
    /// <param name="grips">Where the hands hold the model, in the space it is drawn in (the donor's, <see cref="DonorGrips"/>):
    /// the GTA V model is moved so that the middle of its own grip (found from its bone <c>Gun_GripR</c>) lies there, and
    /// the grip bones the template brings, a revolver's, are moved there too. A weapon of one part is held by them.</param>
    /// <param name="magazine">Where its magazine, a model of its own (<see cref="BuildMagazine"/>), hangs in the GTA V weapon's space.</param>
    /// <param name="watch">Told of its steps.</param>
    internal static Gta6WeaponModel Build(string gameFolder, Rpf9Keys keys, IReadOnlyList<Gta6WeaponPiece> pieces, string name, List<string> log, Gta6WeaponGrips? grips = null,
        Vector3? magazine = null, Gta6PortWatch? watch = null)
    {
        var skeleton = pieces[0].Model.Skeleton ?? throw new InvalidDataException($"{name} has no skeleton.");
        var move = Vector3.Zero;
        if (grips?.Primary is { } target && HeldPoint([.. skeleton.Bones.Select(b => (b.Name, b.Global.Translation))]) is { } held)
        {
            move = target - held;
            log.Add($"{name}: its grip ({held}) moved onto the donor's ({target}).");
        }
        return OnTemplate(gameFolder, keys, Gather(pieces, name, log, watch: watch), skeleton, name, move, FrameBone, log, (data, flags) =>
        {
            if (grips is { } places)
                MoveGrips(data, flags, places);
            if (magazine is not { } hangs)
                return;
            // The template's socket for a frame, which a model in the frame's place has no use for.
            Gta6Skeleton.RenameBones(data, flags, ("WAP_Frame", MagazineBoneName, false));
            Gta6Skeleton.MoveBone(data, flags, MagazineBone, hangs + move);
        }, watch: watch);
    }

    /// <summary>
    /// The magazine <paramref name="piece"/> of the GTA V weapon <paramref name="weapon"/> as a GTA VI model named
    /// <paramref name="name"/>, and where it hangs in the weapon's space; null when it has nothing to show. It is drawn as it
    /// lies in the weapon. The hand takes it by its origin, which is put as far under its top as the donor's magazine
    /// <paramref name="donor"/> has it, and as that one is turned: the template's bone is a grip's, a quarter turn from it, by
    /// which the hand took the magazine from beside the gun and drew it out through its top.
    /// </summary>
    internal static (Gta6WeaponModel Model, Vector3 Hangs)? BuildMagazine(string gameFolder, Rpf9Keys keys, Drawable weapon, Gta6WeaponPiece piece, string name,
        Gta6DonorMagazine donor, List<string> log, Gta6PortWatch? watch = null)
    {
        var skeleton = weapon.Skeleton ?? throw new InvalidDataException($"{weapon.Name} has no skeleton.");
        var gathered = Gather([piece], name, log, weapon, watch);
        if (gathered.Surfaces.Count == 0)
            return null;
        var hangs = HangingPoint(BoundsOf(gathered.Source), (donor.Minimum, donor.Maximum));
        var model = OnTemplate(gameFolder, keys, gathered, skeleton, name, -hangs, MagazineBone, log, (data, flags) =>
        {
            MoveGrips(data, flags, new Gta6WeaponGrips(Vector3.Zero, Vector3.Zero, Whole: true));
            Gta6Skeleton.RenameBones(data, flags, MagazineBones);
            Gta6Skeleton.MoveBone(data, flags, MagazineGrip, Vector3.Zero, donor.Hand);
        }, magazine: true, watch);
        log.Add($"{name}: hangs at {hangs} of the weapon.");
        return (model, hangs);
    }

    /// <summary>
    /// Where the origin of a magazine that fills <paramref name="own"/> goes for its top to lie from it as that of
    /// <paramref name="donor"/> does from its own: in the weapon's middle plane.
    /// </summary>
    internal static Vector3 HangingPoint((Vector3 Minimum, Vector3 Maximum) own, (Vector3 Minimum, Vector3 Maximum) donor) =>
        new((own.Minimum.X + own.Maximum.X - donor.Minimum.X - donor.Maximum.X) / 2, 0, own.Maximum.Z - donor.Maximum.Z);

    static (Vector3 Minimum, Vector3 Maximum) BoundsOf(Drawable source)
    {
        var positions = source.Lods[0].SelectMany(g => g.Positions()).ToList();
        return (positions.Aggregate(new Vector3(float.MaxValue), Vector3.Min), positions.Aggregate(new Vector3(float.MinValue), Vector3.Max));
    }

    // The gathered geometry, moved by `move`, with one texture on each level of the template, whose bones `place` then sets.
    // A magazine's texture is no longer than MagazineTextureSide, and it is simpler in the levels seen from afar.
    static Gta6WeaponModel OnTemplate(string gameFolder, Rpf9Keys keys, (Drawable Source, List<Surface> Surfaces) gathered, Skeleton skeleton, string name, Vector3 move,
        uint attachBone, List<string> log, Action<byte[], ulong> place, bool magazine = false, Gta6PortWatch? watch = null)
    {
        int textureSide = magazine ? MagazineTextureSide : int.MaxValue;
        var (source, surfaces) = gathered;
        // More than one material share a texture atlas, as the template has one.
        var diffuse = surfaces[0].Diffuse;
        if (surfaces.Count > 1)
            (source, diffuse) = Atlas(source, surfaces, name);
        else if (diffuse != null && surfaces[0].Palette is { } palette)
        {
            // One that is cut below is compressed there.
            bool cut = Math.Max(diffuse.Width, diffuse.Height) > textureSide;
            diffuse = Imaging.TextureEncoder.Encode(diffuse.Name, diffuse.Width, diffuse.Height, Painted(diffuse, palette),
                cut ? TextureFormat.A8R8G8B8 : TextureFormat.BC7, cut ? 1 : diffuse.Levels);
        }
        if (diffuse != null)
            diffuse = Fitted(source, diffuse, textureSide);
        watch?.Try(name, () => watch.Reached(name, Gta6PortStep.Coloured, [source.Lods[0]], [Gta6PortWatch.Look("", [diffuse ?? Gta6PortWatch.Plain])]));
        if (move != Vector3.Zero)
            watch?.Try(name, () => watch.Reached(name, Gta6PortStep.Placed, [[.. source.Lods[0].Select(geometry => Gta6PortWatch.Placed(geometry, Matrix4x4.CreateTranslation(move)))]]));
        var (minimum, maximum) = BoundsOf(source);
        var (far, farDiffuse) = (source, diffuse);
        if (magazine)
        {
            far = Reduced(source, FarMagazineTriangles);
            if (diffuse != null)
                farDiffuse = Fitted(far, diffuse, FarMagazineTextureSide);
            source.Lods[1].AddRange(Reduced(source, SecondMagazineTriangles).Lods[0]);
        }

        var levels = new List<(byte[], ulong)>();
        var files = new List<Drawable>();
        using var data = Rpf9Archive.Open(Path.Combine(gameFolder, "data.rpf"), keys, Rpf9Names.Shared());
        var nested = data.Entries.FirstOrDefault(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(NestedPath))
            ?? throw new InvalidDataException($"data.rpf has no {NestedPath}.");
        using var archive = data.OpenNested(nested);
        foreach (string level in Levels)
        {
            var entry = archive.Entries.FirstOrDefault(e => e.IsResource && e.NameHash == Rpf9Names.Hash(Template + level))
                ?? throw new InvalidDataException($"{NestedPath} has no {Template}{level}.");
            var template = archive.Extract(entry);
            ulong flags = entry.ResourceFlags!.Value;
            uint kind = entry.Flags & 0xFF;
            var body = Gta6DrawableFile.Load(template, flags, kind).Drawables[0].Skeleton
                ?? throw new InvalidDataException($"{Template}{level} has no skeleton.");
            var (shown, texture) = level.Length == 0 ? (far, farDiffuse) : (source, diffuse);
            var built = Gta6PedPartConverter.Convert(template, flags, kind, shown, skeleton, body, new Gta6PedPartOptions
            {
                Retarget = false, KeepToTemplateRegion = false, FitOverTemplate = false, KeepTemplateBones = true,
                IncludeGeometry = _ => true, Diffuse = texture, Name = name + level,
                Placement = move == Vector3.Zero ? null : Matrix4x4.CreateTranslation(move),
            });
            place(built.Data, built.ResourceFlags);
            var check = Gta6DrawableFile.Load(built.Data, built.ResourceFlags, built.Kind);
            if (check.Issues.Count > 0)
                throw new InvalidDataException($"{name}{level} does not read back: {check.Issues[0]}");
            levels.Add((built.Data, built.ResourceFlags));
            files.Add(check.Drawables[0].Model);
        }
        // A file's last level is its own: a magazine's middle one also has the near one's.
        watch?.Try(name, () => watch.Finished(name, files.Select(file => (file, (IReadOnlyList<DrawableGeometry>)file.Lods.Last(lod => lod.Count > 0)))));
        if (magazine)
            log.Add($"{name}: {string.Join(", ", new[] { source.Lods[0], source.Lods[1], far.Lods[0] }.Select(lod => $"{lod.Sum(g => g.Indices.Length / 3):N0}"))} " +
                $"triangles near, further and far; {string.Join(", ", levels.Select(level => $"{level.Item1.Length:N0}"))} bytes.");
        log.Add($"{name}: {source.Lods[0].Sum(g => g.VertexCount):N0} vertices of {surfaces.Count} material(s), " +
            $"{(diffuse == null ? "no texture" : $"{diffuse.Name} ({diffuse.Width}x{diffuse.Height})")}, built on {Template}.");
        return new Gta6WeaponModel(name, levels, minimum + move, maximum + move, attachBone);
    }

    /// <summary>
    /// The model's own grip bones put where the hands hold it; the second one stays the template's when the donor's frame has
    /// none. The collision of a weapon of one part goes with its grip: left where the template, a revolver, has it, a bat lay
    /// 5 cm outside the fist.
    /// </summary>
    internal static void MoveGrips(byte[] data, ulong flags, Gta6WeaponGrips grips)
    {
        var resource = new Gta6Resource(data, flags);
        var skeleton = Gta6Skeleton.Read(resource, resource.PointerAt(0x18));
        int grip = skeleton.IndexOf(GripBone);
        if (grip < 0)
            throw new InvalidDataException($"{Template} has no grip bone.");
        var shift = grips.Primary - skeleton.ToSkeleton().Bones[grip].Global.Translation;
        Gta6Skeleton.MoveBone(data, flags, GripBone, grips.Primary);
        if (grips.Secondary is { } second)
            Gta6Skeleton.MoveBone(data, flags, SecondGripBone, second);
        if (grips.Whole)
            MoveCollision(data, flags, shift);
    }

    // The drawable's collision (+C8), a composite (type 6 at +10): its box and centres (+20 to +50), and the matrix of each of its
    // parts (+78 and +80, the same table; u16 count +98), whose translation is the fourth row. The parts' own shapes and the
    // search tree (+90) are relative to these; +88 holds the parts' flags.
    static void MoveCollision(byte[] data, ulong flags, Vector3 shift)
    {
        var resource = new Gta6Resource(data, flags);
        long bound = resource.PointerAt(0xC8), matrices = bound < 0 ? -1 : resource.PointerAt(bound + 0x78);
        if (matrices < 0 || resource.U8(bound + 0x10) != 6 || resource.PointerAt(bound + 0x80) != matrices)
            throw new InvalidDataException($"{Template}'s collision is not one of parts.");
        for (int at = 0x20; at <= 0x50; at += 0x10)
            Move(bound + at);
        for (int part = 0; part < resource.U16(bound + 0x98); part++)
            Move(matrices + part * 0x40 + 0x30);

        void Move(long at)
        {
            for (int axis = 0; axis < 3; axis++)
            {
                var value = data.AsSpan(checked((int)at) + axis * 4, 4);
                BinaryPrimitives.WriteSingleLittleEndian(value, BinaryPrimitives.ReadSingleLittleEndian(value) + shift[axis]);
            }
        }
    }

    /// <summary>
    /// The solid surfaces of <paramref name="pieces"/>, and a drawable of their most detailed geometry in the weapon's space, each
    /// drawn with the shader numbered as its surface: of each piece the materials of its main one's kind (a stock or a barrel
    /// often has a texture of its own) that have their texture. Surfaces of the same textures are one.
    /// </summary>
    /// <param name="weapon">The weapon they are of; null when it is the first piece.</param>
    /// <param name="watch">Told of the pieces as they are, and of what is taken of them if that is less.</param>
    internal static (Drawable Source, List<Surface> Surfaces) Gather(IReadOnlyList<Gta6WeaponPiece> pieces, string name, List<string> log, Drawable? weapon = null,
        Gta6PortWatch? watch = null)
    {
        weapon ??= pieces[0].Model;
        watch?.Try(name, () =>
        {
            // Also what is never taken over, so what can't be read of it is no error.
            var whole = pieces.SelectMany(piece => piece.Model.Lods[0].Where(g => g.LayoutMatchesStride() && g.OffsetOf(0) >= 0).Select(g => (Piece: piece, Geometry: g))).ToList();
            watch.Reached(name, Gta6PortStep.Read,
                [[.. whole.Select(part => Gta6PortWatch.Placed(part.Geometry, part.Piece.Model == weapon ? Matrix4x4.Identity : PlacementOf(part.Piece, weapon)))]],
                [Gta6PortWatch.Look("", whole.Select(part => part.Piece.Find(part.Piece.Model.Shaders[part.Geometry.ShaderIndex].DiffuseTexture) ?? Gta6PortWatch.Plain))]);
        });
        var surfaces = new List<Surface>();
        var merged = new Drawable { Name = weapon.Name, BoundsMin = weapon.BoundsMin, BoundsMax = weapon.BoundsMax, Skeleton = weapon.Skeleton };
        foreach (var piece in pieces)
        {
            var model = piece.Model;
            bool part = model != weapon;
            int VerticesOf(DrawableShader shader) => model.Lods[0].Where(g => model.Shaders[g.ShaderIndex] == shader).Sum(g => g.VertexCount);
            var main = model.Shaders.OrderByDescending(VerticesOf).First();
            if (part && LeftOutShaders.Contains(main.NameHash))
            {
                log.Add($"{name}: its part {piece.Name} glows, is see-through or lies over the weapon; it is left out.");
                continue;
            }
            if (piece.Find(main.DiffuseTexture) == null)
            {
                log.Add($"{name}: the colour texture {main.DiffuseTexture} of {piece.Name} is not in the mod; " + (part ? "that part is left out." : "it takes the template's."));
                if (part)
                    continue;
                surfaces.Add(new Surface(main, null, null));
                merged.Shaders.Add(main);
                merged.Lods[0].AddRange(model.Lods[0].Where(g => model.Shaders[g.ShaderIndex] == main).Select(g => Moved(g, 0, Matrix4x4.Identity, part: false)));
                break;
            }
            var placement = part ? PlacementOf(piece, weapon) : Matrix4x4.Identity;
            foreach (var shader in model.Shaders.Where(s => s.PresetHash == main.PresetHash && s.NameHash == main.NameHash && VerticesOf(s) > 0).OrderByDescending(VerticesOf))
            {
                if (piece.Find(shader.DiffuseTexture) is not { } diffuse)
                    continue;
                var palette = piece.Find(shader.Textures.GetValueOrDefault(PaletteSampler));
                if (palette == null && shader.Textures.TryGetValue(PaletteSampler, out var missing))
                    log.Add($"{name}: the paint palette {missing} is not in the mod; its parts stay unpainted.");
                // By their pixels: a variant's textures are named as those of the weapon it varies.
                bool Same(Texture? a, Texture? b) => a == b || (a != null && b != null && a.Format == b.Format && a.Width == b.Width && a.Data.AsSpan().SequenceEqual(b.Data));
                int surface = surfaces.FindIndex(s => Same(s.Diffuse, diffuse) && Same(s.Palette, palette));
                if (surface < 0)
                {
                    surface = surfaces.Count;
                    surfaces.Add(new Surface(shader, diffuse, palette));
                    merged.Shaders.Add(shader);
                }
                merged.Lods[0].AddRange(model.Lods[0].Where(g => model.Shaders[g.ShaderIndex] == shader).Select(g => Moved(g, surface, placement, part)));
            }
        }
        if (surfaces.Count > 0 && Triangles(merged) < pieces.Sum(piece => Triangles(piece.Model)))
            watch?.Try(name, () => watch.Reached(name, Gta6PortStep.Trimmed, [merged.Lods[0]],
                [Gta6PortWatch.Look("", surfaces.Select(surface => surface.Diffuse ?? Gta6PortWatch.Plain))], byShader: true));
        return (merged, surfaces);

        static int Triangles(Drawable model) => model.Lods[0].Sum(g => g.Indices.Length / 3);
    }

    // Where a part's model goes in the weapon's space: its bone on the weapon's (the root's place for one either lacks).
    static Matrix4x4 PlacementOf(Gta6WeaponPiece piece, Drawable weapon)
    {
        var at = piece.Bone is { } bone && weapon.Skeleton?.FindByName(bone) is { } socket ? socket.Global : Matrix4x4.Identity;
        return piece.PartBone is { } own && piece.Model.Skeleton?.FindByName(own) is { } held && Matrix4x4.Invert(held.Global, out var back) ? back * at : at;
    }

    // A copy of `geometry` drawn with shader `shader` and moved by `placement`; a part's all on the weapon's root bone, its
    // own bones not being the weapon's.
    static DrawableGeometry Moved(DrawableGeometry geometry, int shader, Matrix4x4 placement, bool part)
    {
        var vertices = geometry.Vertices.ToArray();
        if (!placement.IsIdentity)
        {
            Move(geometry.Positions(), 0, at => Vector3.Transform(at, placement));
            if (geometry.Normals() is { } normals)
                Move(normals, 3, direction => Vector3.Normalize(Vector3.TransformNormal(direction, placement)));
        }
        return Copy(geometry, shader, vertices, part ? 0 : geometry.RigidBoneIndex, part ? new ushort[256] : geometry.BonePalette);

        // Writes a component's three values as its type holds them (16-bit floats, signed bytes or floats).
        void Move(Vector3[] values, int slot, Func<Vector3, Vector3> moved)
        {
            int offset = geometry.OffsetOf(slot), type = (int)(geometry.ComponentTypes >> (slot * 4) & 0xF);
            for (int v = 0; v < values.Length; v++)
            {
                var at = vertices.AsSpan(v * geometry.Stride + offset);
                var value = moved(values[v]);
                for (int axis = 0; axis < 3; axis++)
                    if (type == 3)
                        BinaryPrimitives.WriteHalfLittleEndian(at[(axis * 2)..], (Half)value[axis]);
                    else if (type is 8 or 10)
                        at[axis] = (byte)(sbyte)Math.Round(Math.Clamp(value[axis], -1, 1) * 127);
                    else
                        BinaryPrimitives.WriteSingleLittleEndian(at[(axis * 4)..], value[axis]);
            }
        }
    }

    static DrawableGeometry Copy(DrawableGeometry geometry, int shader, byte[] vertices, int? rigidBone, ReadOnlyMemory<ushort> palette) => new()
    {
        ShaderIndex = shader, VertexCount = geometry.VertexCount, Stride = geometry.Stride, ComponentFlags = geometry.ComponentFlags,
        ComponentTypes = geometry.ComponentTypes, Vertices = vertices, Indices = geometry.Indices, RigidBoneIndex = rigidBone, BonePalette = palette,
    };

    /// <summary>
    /// Where the hand holds a GTA V weapon with these bones: by the middle of its grip, in its middle plane (y = 0 in both
    /// games; the grip bone is off it, on the palm's side). Null without that bone.
    /// </summary>
    internal static Vector3? HeldPoint(IReadOnlyList<(string Name, Vector3 At)> bones)
    {
        int grip = bones.ToList().FindIndex(b => string.Equals(b.Name, SourceGrip, StringComparison.OrdinalIgnoreCase));
        return grip < 0 ? null : (bones[grip].At + PalmOffset) with { Y = 0 };
    }

    /// <summary>
    /// The colours of <paramref name="diffuse"/> painted with <paramref name="palette"/> as GTA V's weapon shaders do: such a
    /// texture is grey, and its alpha (32 to 159) picks the column of the palette whose colour it is multiplied by, in the
    /// row of the weapon's tint, the first being the one it comes with. Without a palette, the texture's own pixels.
    /// </summary>
    internal static byte[] Painted(Texture diffuse, Texture? palette)
    {
        var pixels = Imaging.BcDecoder.DecodeToBgra(diffuse);
        if (palette == null)
            return pixels;
        var paint = Imaging.BcDecoder.DecodeToBgra(palette);
        // 32 rows of 128 colours; a larger palette holds each colour more than once.
        int row = palette.Height / (PaletteRows * 2) * palette.Width;
        for (int at = 0; at < pixels.Length; at += 4)
        {
            int column = Math.Clamp(pixels[at + 3] - PaletteFirstAlpha, 0, PaletteColumns - 1);
            int colour = (row + (column * 2 + 1) * palette.Width / (PaletteColumns * 2)) * 4;
            for (int channel = 0; channel < 3; channel++)
                pixels[at + channel] = (byte)((pixels[at + channel] * paint[colour + channel] + 127) / 255);
            pixels[at + 3] = 255;
        }
        return pixels;
    }

    /// <summary>
    /// Squares for textures of <paramref name="sides"/> (each its longest side) in an atlas of at most <see cref="AtlasSize"/> by half that:
    /// powers of two, the largest halved until all fit, largest first along a Z-shaped curve, which leaves no gaps.
    /// </summary>
    internal static (int Width, int Height, (int X, int Y, int Side)[] Tiles) Tiles(IReadOnlyList<int> sides)
    {
        var own = sides.Select(side => Math.Min(AtlasSize, (int)BitOperations.RoundUpToPowerOf2((uint)side))).ToArray();
        long Area() => own.Sum(side => (long)side * side);
        while (Area() > (long)AtlasSize * AtlasSize / 2)
            own[Array.LastIndexOf(own, own.Max())] /= 2;
        int size = own.Max();
        while ((long)size * size < Area())
            size *= 2;
        var tiles = new (int X, int Y, int Side)[own.Length];
        long at = 0;
        foreach (int i in Enumerable.Range(0, own.Length).OrderByDescending(i => own[i]))
        {
            int x = 0, y = 0;
            for (int bit = 0; bit < 16; bit++)
            {
                x |= (int)(at >> (bit * 2) & 1) << bit;
                y |= (int)(at >> (bit * 2 + 1) & 1) << bit;
            }
            tiles[i] = (x, y, own[i]);
            at += (long)own[i] * own[i];
        }
        // All in the upper half: no lower one.
        return (size, tiles.Max(tile => tile.Y + tile.Side) <= size / 2 ? size / 2 : size, tiles);
    }

    // `source` drawn with one shader, whose texture is an atlas of its `surfaces` (numbered as its shaders): each geometry's
    // first texture coordinates moved into its surface's tile. Coordinates past 0..1 (a tiled texture) would reach into the next tile.
    static (Drawable Source, Texture Diffuse) Atlas(Drawable source, IReadOnlyList<Surface> surfaces, string name)
    {
        var (width, height, tiles) = Tiles([.. surfaces.Select(s => Math.Max(s.Diffuse!.Width, s.Diffuse.Height))]);
        var atlas = new byte[width * height * 4];
        for (int i = 0; i < surfaces.Count; i++)
        {
            var diffuse = surfaces[i].Diffuse!;
            var pixels = Painted(diffuse, surfaces[i].Palette);
            var (left, top, side) = tiles[i];
            for (int y = 0; y < side; y++)
                for (int x = 0; x < side; x++)
                {
                    int sx = x * diffuse.Width / side, sy = y * diffuse.Height / side;
                    pixels.AsSpan((sy * diffuse.Width + sx) * 4, 4).CopyTo(atlas.AsSpan(((top + y) * width + left + x) * 4));
                }
        }
        // Painted metal is nearly black, where DXT1 and DXT5 have too few shades and show bands.
        var format = surfaces.Any(s => s.Palette != null) ? TextureFormat.BC7
            : surfaces[0].Diffuse!.Format is TextureFormat.DXT1 ? TextureFormat.DXT1 : TextureFormat.DXT5;
        var texture = Imaging.TextureEncoder.Encode(name + "_atlas", width, height, atlas, format, BitOperations.Log2((uint)Math.Max(width, height)) + 1);

        var first = surfaces[0].Shader;
        var shader = new DrawableShader { NameHash = first.NameHash, PresetHash = first.PresetHash };
        shader.Textures[DrawableShader.DiffuseSampler] = texture.Name;
        var merged = new Drawable { Name = source.Name, BoundsMin = source.BoundsMin, BoundsMax = source.BoundsMax, Skeleton = source.Skeleton };
        merged.Shaders.Add(shader);
        foreach (var geometry in source.Lods[0])
        {
            var (left, top, side) = tiles[geometry.ShaderIndex];
            merged.Lods[0].Add(InTile(geometry, new Vector2((float)left / width, (float)top / height), new Vector2((float)side / width, (float)side / height)));
        }
        return (merged, texture);
    }

    /// <summary>
    /// The texture <paramref name="diffuse"/> of <paramref name="source"/>, which has one shader, no longer than
    /// <paramref name="side"/>: a longer one is cut to the part the geometry shows, whose texture coordinates are moved to it,
    /// and halved until it fits. One the geometry repeats is kept whole. One the mod left uncompressed, four times the size, is
    /// compressed.
    /// </summary>
    internal static Texture Fitted(Drawable source, Texture diffuse, int side)
    {
        if (Math.Max(diffuse.Width, diffuse.Height) <= side)
            return diffuse.Format is TextureFormat.DXT1 or TextureFormat.DXT3 or TextureFormat.DXT5 or TextureFormat.ATI1 or TextureFormat.ATI2
                or TextureFormat.BC7 or TextureFormat.BC6H || diffuse.Width % 4 != 0 || diffuse.Height % 4 != 0
                ? diffuse : Imaging.TextureEncoder.Reformat(diffuse, TextureFormat.BC7, diffuse.Levels);
        var geometries = source.Lods[0];
        var shown = geometries.SelectMany(g => g.TexCoords() ?? []).ToList();
        var from = shown.Aggregate(new Vector2(float.MaxValue), Vector2.Min);
        var to = shown.Aggregate(new Vector2(float.MinValue), Vector2.Max);
        var (left, width, across) = Window(from.X, to.X, diffuse.Width);
        var (top, height, down) = Window(from.Y, to.Y, diffuse.Height);

        var pixels = Imaging.BcDecoder.DecodeToBgra(diffuse);
        var part = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            pixels.AsSpan(((top + y) * diffuse.Width + left) * 4, width * 4).CopyTo(part.AsSpan(y * width * 4));
        for (int i = 0; i < geometries.Count; i++)
            geometries[i] = InTile(geometries[i], new Vector2(-(float)(left + across * diffuse.Width) / width, -(float)(top + down * diffuse.Height) / height),
                new Vector2((float)diffuse.Width / width, (float)diffuse.Height / height));

        int halvings = 0;
        while (Math.Max(width, height) >> halvings > side)
            halvings++;
        if (halvings > 0)
            part = Imaging.BcDecoder.DecodeToBgra(Imaging.TextureEncoder.Encode(diffuse.Name, width, height, part, TextureFormat.A8R8G8B8, halvings + 1), halvings);
        (width, height) = (Math.Max(1, width >> halvings), Math.Max(1, height >> halvings));
        return Imaging.TextureEncoder.Encode(diffuse.Name, width, height, part, TextureFormat.BC7, BitOperations.Log2((uint)Math.Max(width, height)) + 1);

        // The pixels of a side `size` long that hold the coordinates `first` to `last`, a power of two, and the repeat of the texture they lie in.
        static (int Start, int Length, int Repeat) Window(float first, float last, int size)
        {
            int repeat = first <= last ? (int)MathF.Floor(first) : 0;
            if (first > last || last - repeat > 1)
                return (0, size, 0);
            int start = Math.Max(0, (int)MathF.Floor((first - repeat) * size) - TextureMargin);
            int end = Math.Min(size, (int)MathF.Ceiling((last - repeat) * size) + TextureMargin);
            int length = Math.Min(size, (int)BitOperations.RoundUpToPowerOf2((uint)(end - start)));
            return (Math.Min(start, size - length), length, repeat);
        }
    }

    /// <summary>
    /// A copy of <paramref name="source"/>, a part with one shader and all on one bone, with at most about
    /// <paramref name="triangles"/> triangles; its texture keeps its place on it.
    /// </summary>
    internal static Drawable Reduced(Drawable source, int triangles)
    {
        var reduced = new Drawable { Name = source.Name, BoundsMin = source.BoundsMin, BoundsMax = source.BoundsMax, Skeleton = source.Skeleton };
        reduced.Shaders.AddRange(source.Shaders);
        var geometries = source.Lods[0];
        if (geometries.Sum(g => g.Indices.Length / 3) <= triangles)
        {
            reduced.Lods[0].AddRange(geometries);
            return reduced;
        }
        var indices = new List<int>();
        int first = 0;
        foreach (var geometry in geometries)
        {
            indices.AddRange(geometry.Indices.Select(index => first + index));
            first += geometry.VertexCount;
        }
        var whole = new Gta6VehiclePart("", source.Name, "", "", "", [.. geometries.SelectMany(g => g.Positions())],
            [.. geometries.SelectMany(g => g.Normals() ?? Enumerable.Repeat(Vector3.UnitZ, g.VertexCount))],
            [.. geometries.SelectMany(g => g.TexCoords() ?? new Vector2[g.VertexCount])], [.. indices]);
        var part = Gta6MeshDecimator.Decimate(whole, triangles, keepSeams: true);

        // Position, normal and texture coordinates, as floats.
        const int Stride = 32;
        var vertices = new byte[part.Positions.Length * Stride];
        for (int v = 0; v < part.Positions.Length; v++)
        {
            WriteVector(vertices, v * Stride, part.Positions[v]);
            WriteVector(vertices, v * Stride + 12, part.Normals[v]);
            BinaryPrimitives.WriteSingleLittleEndian(vertices.AsSpan(v * Stride + 24), part.TexCoords[v].X);
            BinaryPrimitives.WriteSingleLittleEndian(vertices.AsSpan(v * Stride + 28), part.TexCoords[v].Y);
        }
        reduced.Lods[0].Add(new DrawableGeometry
        {
            ShaderIndex = geometries[0].ShaderIndex, VertexCount = part.Positions.Length, Stride = Stride, ComponentFlags = 1 | 1 << 3 | 1 << 6,
            ComponentTypes = 6 | 6 << 12 | 5 << 24, Vertices = vertices, Indices = [.. part.Indices.Select(index => checked((ushort)index))],
            RigidBoneIndex = geometries[0].RigidBoneIndex, BonePalette = geometries[0].BonePalette,
        });
        return reduced;
    }

    // A copy of `geometry` drawn with the first shader, its first texture coordinates scaled into the tile at `corner` of size `size`.
    static DrawableGeometry InTile(DrawableGeometry geometry, Vector2 corner, Vector2 size)
    {
        var vertices = geometry.Vertices.ToArray();
        int offset = geometry.OffsetOf(6);
        bool half = ((geometry.ComponentTypes >> 24) & 0xF) == 1;
        if (offset >= 0 && geometry.TexCoords() is { } coordinates)
            for (int v = 0; v < geometry.VertexCount; v++)
            {
                var at = vertices.AsSpan(v * geometry.Stride + offset);
                var moved = corner + coordinates[v] * size;
                if (half)
                {
                    BinaryPrimitives.WriteHalfLittleEndian(at, (Half)moved.X);
                    BinaryPrimitives.WriteHalfLittleEndian(at[2..], (Half)moved.Y);
                }
                else
                {
                    BinaryPrimitives.WriteSingleLittleEndian(at, moved.X);
                    BinaryPrimitives.WriteSingleLittleEndian(at[4..], moved.Y);
                }
            }
        return Copy(geometry, 0, vertices, geometry.RigidBoneIndex, geometry.BonePalette);
    }

    /// <summary>
    /// Where the hands hold a weapon made of <paramref name="parts"/>, in the space of its frame (where a ported model
    /// goes): the frame's grip bone, or the receiver's socket with the grip bone of the pistol grip or stock it holds there,
    /// and the frame's or receiver's second grip bone, if it has one. Null when the parts can't be read.
    /// </summary>
    public static Gta6WeaponGrips? DonorGrips(string gameFolder, Rpf9Keys keys, Gta6HeldParts parts)
    {
        using var data = Rpf9Archive.Open(Path.Combine(gameFolder, "data.rpf"), keys, Rpf9Names.Shared());
        var nested = data.Entries.FirstOrDefault(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(NestedPath));
        if (nested == null)
            return null;
        using var archive = data.OpenNested(nested);
        var psinEntry = archive.Find(ArchetypeFile);
        if (psinEntry == null)
            return null;
        var pso = Gta6Pso.Load(archive.Extract(psinEntry));
        var frame = Skeleton(archive, pso, parts.Frame);
        Vector3? At(uint bone) => frame != null && frame.IndexOf(bone) is >= 0 and var index ? frame.ToSkeleton().Bones[index].Global.Translation : null;
        var second = At(SecondGripBone);
        if (At(GripBone) is { } grip)
            return new Gta6WeaponGrips(grip, second, frame!.IndexOf(RootBone) == 0);
        if (frame?.Bones.FirstOrDefault(b => b.Id == parts.Socket || (parts.Socket == Gta6WeaponMetadata.GripSocket && b.Id == Gta6WeaponMetadata.OtherGripSocket)) is not { } socket || parts.Grip is not { } gripPart
            || Skeleton(archive, pso, gripPart)?.Bones.FirstOrDefault(b => b.Id == GripBone) is not { } held)
            return null;
        return new Gta6WeaponGrips(socket.Translation + Vector3.Transform(held.Translation, socket.Rotation), second);
    }

    /// <summary>The bone of the weapon's root the part <paramref name="model"/> hangs from, by its archetype in <paramref name="psin"/>.</summary>
    public static uint? AttachBone(byte[] psin, ulong model)
    {
        var pso = Gta6Pso.Load(psin);
        return Gta6WeaponMetadata.Items(pso).FirstOrDefault(item => item.Type == ArchetypeType && U64(pso, item.Block, item.Offset + NameAt) == model)
            is { } archetype ? U32(pso, archetype.Block, archetype.Offset + AttachBoneAt) : null;
    }

    /// <summary>The bounding box of the part <paramref name="model"/>, by its archetype in <paramref name="psin"/>.</summary>
    public static (Vector3 Minimum, Vector3 Maximum)? Bounds(byte[] psin, ulong model)
    {
        var pso = Gta6Pso.Load(psin);
        return Gta6WeaponMetadata.Items(pso).FirstOrDefault(item => item.Type == ArchetypeType && U64(pso, item.Block, item.Offset + NameAt) == model)
            is { } archetype ? (Vector(archetype.Offset + BoundsAt), Vector(archetype.Offset + BoundsAt + 16)) : null;

        Vector3 Vector(int at)
        {
            var value = pso.Block(archetype.Block)[at..];
            return new(BinaryPrimitives.ReadSingleLittleEndian(value), BinaryPrimitives.ReadSingleLittleEndian(value[4..]), BinaryPrimitives.ReadSingleLittleEndian(value[8..]));
        }
    }

    /// <summary>How the bone the hand takes the magazine <paramref name="model"/> by is turned in it, by its archetype in <paramref name="psin"/>; not at all when it has none.</summary>
    public static Quaternion MagazineHand(string gameFolder, Rpf9Keys keys, byte[] psin, ulong model)
    {
        using var data = Rpf9Archive.Open(Path.Combine(gameFolder, "data.rpf"), keys, Rpf9Names.Shared());
        using var archive = data.OpenNested(data.Entries.First(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(NestedPath)));
        return Skeleton(archive, Gta6Pso.Load(psin), model) is { } skeleton && skeleton.IndexOf(MagazineGrip) is >= 0 and var grip
            ? Quaternion.CreateFromRotationMatrix(skeleton.ToSkeleton().Bones[grip].Global) : Quaternion.Identity;
    }

    /// <summary>The game's own <see cref="ArchetypeFile"/>.</summary>
    public static byte[] Archetypes(string gameFolder, Rpf9Keys keys)
    {
        using var data = Rpf9Archive.Open(Path.Combine(gameFolder, "data.rpf"), keys, Rpf9Names.Shared());
        using var weapons = data.OpenNested(data.Entries.First(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(NestedPath)));
        return weapons.Extract(weapons.Find(ArchetypeFile) ?? throw new InvalidDataException($"{NestedPath} has no {ArchetypeFile}."));
    }

    // The skeleton of the first level of the part `model`, by its archetype in weapons.psin.
    static Gta6Skeleton? Skeleton(Rpf9Archive archive, Gta6Pso pso, ulong model)
    {
        var archetype = Gta6WeaponMetadata.Items(pso).FirstOrDefault(item => item.Type == ArchetypeType && U64(pso, item.Block, item.Offset + NameAt) == model);
        if (archetype == null || pso.Resolve(U64(pso, archetype.Block, archetype.Offset + LevelsAt)) is not { } levels)
            return null;
        var names = pso.Struct(pso.Blocks[levels.Block - 1].TypeHash)!.Members.First(member => member.Offset == LevelNamesAt);
        int pointerAt = names.Type is Gta6PsoType.AtArray32 or Gta6PsoType.AtArray32Owned ? 8 : 0;
        if (pso.Resolve(U64(pso, levels.Block, levels.Offset + LevelNamesAt + pointerAt)) is not { } first)
            return null;
        ulong file = U64(pso, first.Block, first.Offset);
        var entry = archive.Entries.FirstOrDefault(e => e.IsResource && e.NameHash == file);
        return entry == null ? null
            : Gta6DrawableFile.Load(archive.Extract(entry), entry.ResourceFlags!.Value, entry.Flags & 0xFF).Drawables.FirstOrDefault()?.Skeleton;
    }

    /// <summary>
    /// <paramref name="psin"/> (the game's weapons.psin) with an archetype for each model, a copy of <see cref="Template"/>'s
    /// with the model's name, files, bounding box and the bone it hangs from (and, unless it is a magazine, its main model record, also copied).
    /// </summary>
    public static byte[] AddArchetypes(byte[] psin, IReadOnlyList<Gta6WeaponModel> models)
    {
        var pso = Gta6Pso.Load(psin);
        if (pso.ChecksumValid != true)
            throw new InvalidDataException("weapons.psin's checksum does not match.");
        var items = Gta6WeaponMetadata.Items(pso);
        var archetype = items.FirstOrDefault(item => item.Type == ArchetypeType && U64(pso, item.Block, item.Offset + NameAt) == Rpf9Names.Hash(Template))
            ?? throw new InvalidDataException($"weapons.psin has no archetype {Template}.");
        var main = items.FirstOrDefault(item => item.Type == MainModelType && U32(pso, item.Block, item.Offset + MainNameAt) == GtaHash.Joaat(Template));
        var levels = pso.Resolve(U64(pso, archetype.Block, archetype.Offset + LevelsAt)) ?? throw new InvalidDataException($"{Template}'s archetype has no levels.");
        var levelsType = pso.Struct(pso.Blocks[levels.Block - 1].TypeHash) ?? throw new InvalidDataException("An archetype's levels have no type.");
        var names = levelsType.Members.First(m => m.Offset == LevelNamesAt);
        // The three files' names: an atArray of 64-bit hashes, of either header layout.
        int namesPointerAt = names.Type is Gta6PsoType.AtArray32 or Gta6PsoType.AtArray32Owned ? 8 : 0;

        var growth = new Gta6PsoGrowth(pso);
        var added = new List<ulong>();
        foreach (var model in models)
        {
            // A copy sharing no array with the template's: the game takes an archetype's arrays as its own when it loads
            // weapons.psin, and a copy sharing the template's crashed it at start (2026-12-21).
            var copy = growth.DeepCopy(archetype.Block, archetype.Offset, ArchetypeType);
            BinaryPrimitives.WriteUInt64LittleEndian(copy.AsSpan(NameAt), Rpf9Names.Hash(model.Name.ToLowerInvariant()));
            ulong ownLevels = BinaryPrimitives.ReadUInt64LittleEndian(copy.AsSpan(LevelsAt));
            ulong ownNames = BinaryPrimitives.ReadUInt64LittleEndian(growth.Read(ownLevels, LevelNamesAt + namesPointerAt, 8));
            for (int i = 0; i < Levels.Length; i++)
            {
                var hash = new byte[8];
                BinaryPrimitives.WriteUInt64LittleEndian(hash, Rpf9Names.Hash((model.Name + Levels[i]).ToLowerInvariant()));
                growth.Write(ownNames, i * 8, hash);
            }
            BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(AttachBoneAt), model.AttachBone);
            WriteVector(copy, BoundsAt, model.Minimum);
            WriteVector(copy, BoundsAt + 16, model.Maximum);
            added.Add(growth.Append(archetype.Block, copy, like: archetype.Pointer));
            // A magazine is no weapon's main model.
            if (main == null || model.AttachBone == MagazineBone)
                continue;
            var mainCopy = pso.Block(main.Block).Slice(main.Offset, pso.Struct(MainModelType)!.Size).ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(mainCopy.AsSpan(MainNameAt), GtaHash.Joaat(model.Name));
            added.Add(growth.Append(main.Block, mainCopy, like: main.Pointer));
        }
        return Gta6WeaponMetadata.AddRootItems(psin, pso, growth, added);
    }

    static void WriteVector(byte[] data, int at, Vector3 value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(at), value.X);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(at + 4), value.Y);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(at + 8), value.Z);
    }

    static ulong U64(Gta6Pso pso, int block, int at) => BinaryPrimitives.ReadUInt64LittleEndian(pso.Block(block)[at..]);

    static uint U32(Gta6Pso pso, int block, int at) => BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(block)[at..]);
}
