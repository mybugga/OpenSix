using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>Where a ped part's base colour came from (see <see cref="Gta6PedMaterials"/>).</summary>
public enum Gta6BaseColourSource
{
    /// <summary>The shader's own <c>DiffuseTex</c> (eyes).</summary>
    Diffuse,
    /// <summary>The <c>Albedo</c> texture a character kit gives the part (faces, baked garments).</summary>
    KitAlbedo,
    /// <summary>Composed from the garment preset's tile tints, per material id (most clothing).</summary>
    Garment,
    /// <summary>The average colour the texture sets record for an albedo that is composed at run time (bare skin).</summary>
    AverageColour,
    /// <summary>A groom's strand colours from the hair colour databases (hair, beards, brows, lashes).</summary>
    HairColour,
}

/// <summary>A ped part's base colour as the model viewer draws it, with where it came from.</summary>
public sealed record Gta6PartColour(Texture Texture, Gta6BaseColourSource Source);

/// <summary>
/// The colours of GTA VI ped parts. Part shaders sample no diffuse texture of their own (except the eyes'): the colour is
/// given at run time by the character kits (<c>packs/base/data/character_kits_streamed.psin</c>), whose states name a part's
/// <c>Albedo</c>, <c>Normal</c> and <c>Material</c> textures, and, for clothing, by a garment preset
/// (<c>data/pedgarmentpresets_v2.psin</c>) that gives each of the eight material ids of the part's <c>MaterialId</c> texture a
/// tile preset with four <c>TileTint</c> colours. Many albedos are placeholders or are composed at run time (skin), so this
/// takes, per shader: the shader's <c>DiffuseTex</c>; else a kit albedo that decodes and is not a placeholder; else the
/// garment colours per material id, faded towards the third tint by the red channel of the part's <c>SpecularTex</c> and
/// shaded by its normal map; else the average colour the texture sets record for the kit albedo. The composition is an
/// approximation of the game's shader, which is not decoded. Groom parts (hair, beards, brows, lashes) take the strand
/// colours of a hair colour preset (<see cref="Gta6HairColours"/>): the one the outfit's groom colour kits give their
/// category, else the groom kit's own.
/// </summary>
public sealed class Gta6PedMaterials
{
    // Shader texture parameters (joaat of the name).
    static readonly uint DiffuseTex = GtaHash.Joaat("DiffuseTex");
    static readonly uint SpecularTex = GtaHash.Joaat("SpecularTex");
    static readonly uint BumpTex = GtaHash.Joaat("BumpTex");
    static readonly uint MaterialId = GtaHash.Joaat("MaterialID");

    // Character kit members (identifiers hash case-sensitively; unnamed ones by their hash).
    const uint KitHash = 0x65121749, KitParent = 0x080EEC39, StateDrawables = 0xE7CB9E1B, DrawableName = 0x41ACF8EB, KitProperties = 0x12F85293;
    static readonly uint States = GtaHash.JoaatCaseSensitive("States");
    static readonly uint Albedo = GtaHash.JoaatCaseSensitive("Albedo");
    static readonly uint Normal = GtaHash.JoaatCaseSensitive("Normal");
    static readonly uint Material = GtaHash.JoaatCaseSensitive("Material");
    static readonly uint GarmentPreset = GtaHash.JoaatCaseSensitive("GarmentPreset");
    // A state's overrides: {key; value} where the value is a texture or, for this structure, another drawable.
    const uint StateOverrides = 0xB70A22C1, OverrideValue = 0x7DEBA6F8, DrawableOverride = 0x3D780B74;
    // Kit properties that name the head a body-part kit is for (the base head mesh is shaped into it by a facial rig).
    static readonly uint[] HeadProperties = [0x4BFD27DD, 0x1C114E61];
    // Groom kits: kitType "groom", a hair colour preset of their own (0x3938F375); groom colour kits (no drawable) give
    // pairs of {category, hair colour preset} (0xB28C2B3F) to the grooms an outfit wears.
    static readonly uint Category = GtaHash.JoaatCaseSensitive("Category");
    static readonly uint[] KitTypeKeys = [GtaHash.Joaat("kitType"), GtaHash.JoaatCaseSensitive("kitType")];
    static readonly uint GroomType = GtaHash.Joaat("groom");
    const uint GroomColourProperty = 0x3938F375, GroomColourKitProperty = 0xB28C2B3F;
    static readonly uint LashesCategory = GtaHash.Joaat("lashes");
    // Used when no kit gives a groom a colour.
    static readonly uint DefaultHairColour = GtaHash.Joaat("Brown_Dark_000"), DefaultLashColour = GtaHash.Joaat("Eyelashes_Brown_Dark_000");

    // Garment presets: the tile presets (materials) and the surface presets (a material per id, with overrides).
    static readonly uint TilePresets = GtaHash.JoaatCaseSensitive("TilePresets");
    static readonly uint SurfacePresets = GtaHash.JoaatCaseSensitive("SurfacePresets");
    const uint ColourParameters = 0xFC24D9C5, SurfaceSlots = 0x4A1EBC36, ParameterSlot = 0xAADEB53E;
    static readonly uint ParameterName = GtaHash.JoaatCaseSensitive("Name");
    static readonly uint ParameterValue = GtaHash.JoaatCaseSensitive("Value");
    static readonly uint ParameterIndex = GtaHash.JoaatCaseSensitive("Index");
    static readonly uint TileTint = GtaHash.Joaat("TileTint");

    // Texture sets (compound textures): each entry's average colour, 0xAABBGGRR.
    const uint AverageColourMember = 0x8E9261BB;

    const int SlotCount = 8, TintCount = 4;
    const string PresetsPath = "data/pedgarmentpresets_v2", KitsPath = "packs/base/data/character_kits_streamed";
    static readonly string[] TextureSets = ["cs_af", "cs_gl", "cs_mr", "cs_sz", "feet", "hair", "hand", "head_fb", "head_fo", "head_fr", "head_mb",
        "head_mo", "head_mr", "misc_ag", "misc_ho", "misc_pz", "player", "zz"];

    readonly record struct KitState(uint Kit, ulong Albedo, ulong Normal, ulong Material);
    sealed record Kit(uint Hash, uint Parent, uint Preset, List<ulong> Drawables)
    {
        public uint Category { get; init; }
        public bool Groom { get; init; }
        /// <summary>A groom kit's own hair colour preset.</summary>
        public uint HairColour { get; init; }
        /// <summary>A groom colour kit's {category, hair colour preset} pairs.</summary>
        public List<(uint Category, uint Preset)> GroomColours { get; } = [];
    }

    readonly Dictionary<ulong, List<KitState>> states = [];
    readonly Dictionary<uint, Kit> kits = [];
    readonly Dictionary<uint, List<uint>> children = [];
    readonly Dictionary<uint, uint[]> tilePresets = [];
    readonly Dictionary<uint, (uint[] Slots, Dictionary<(int Slot, int Tint), uint> Overrides)> surfacePresets = [];
    readonly Dictionary<ulong, uint> averageColours = [];
    Gta6HairColours? hairColours;

    /// <summary>The number of character kits read.</summary>
    public int KitCount => kits.Count;
    /// <summary>The number of garment (surface) presets read.</summary>
    public int GarmentPresetCount => surfacePresets.Count;
    /// <summary>The hair colour databases, when they were read.</summary>
    public Gta6HairColours? HairColours => hairColours;

    Gta6PedMaterials()
    {
    }

    /// <summary>
    /// Reads the character kits and texture sets from a GTA VI game folder's <c>packs.rpf</c> and the garment presets from
    /// its <c>data.rpf</c>. Missing files leave the parts they would colour untouched.
    /// </summary>
    public static Gta6PedMaterials Load(string gameFolder, Rpf9Keys keys)
    {
        var materials = new Gta6PedMaterials();
        using (var packs = Rpf9Archive.Open(Path.Combine(gameFolder, "packs.rpf"), keys))
        {
            if (ReadFile(packs, KitsPath) is { } kitFile)
                materials.ReadKits(kitFile);
            foreach (string set in TextureSets)
                if (ReadFile(packs, $"packs/base/compound_textures/character_textures_{set}") is { } textureSet)
                    materials.ReadAverageColours(textureSet);
            if (ReadBytes(packs, Gta6HairColours.ColourDatabasePath) is { } hairColourData &&
                ReadBytes(packs, Gta6HairColours.PresetDatabasePath) is { } hairPresetData)
                try
                {
                    materials.hairColours = Gta6HairColours.Read(hairColourData, hairPresetData);
                }
                catch (Exception error) when (error is InvalidDataException or System.Xml.XmlException)
                {
                    // Grooms stay uncoloured.
                }
        }
        string data = Path.Combine(gameFolder, "data.rpf");
        if (File.Exists(data))
        {
            using var archive = Rpf9Archive.Open(data, keys);
            if (ReadFile(archive, PresetsPath) is { } presets)
                materials.ReadGarmentPresets(presets);
        }
        return materials;
    }

    /// <summary>Reads kits, garment presets and texture sets from PSO files (for tests and loose files).</summary>
    internal static Gta6PedMaterials Read(Gta6Pso? kitFile, Gta6Pso? presets, IEnumerable<Gta6Pso> textureSets, Gta6HairColours? hairColours = null)
    {
        var materials = new Gta6PedMaterials { hairColours = hairColours };
        if (kitFile != null)
            materials.ReadKits(kitFile);
        if (presets != null)
            materials.ReadGarmentPresets(presets);
        foreach (var set in textureSets)
            materials.ReadAverageColours(set);
        return materials;
    }

    // Archive entries are hashed without their extension.
    static Gta6Pso? ReadFile(Rpf9Archive archive, string path)
    {
        ulong hash = Rpf9Names.Hash(path);
        var entry = archive.Entries.FirstOrDefault(candidate => candidate.NameHash == hash && !candidate.IsArchive && !candidate.IsResource);
        if (entry == null)
            return null;
        byte[] data = archive.Extract(entry);
        return Gta6Pso.IsGta6Pso(data) ? Gta6Pso.Load(data) : null;
    }

    static byte[]? ReadBytes(Rpf9Archive archive, string path)
    {
        ulong hash = Rpf9Names.Hash(path);
        return archive.Entries.FirstOrDefault(candidate => candidate.NameHash == hash && !candidate.IsArchive && !candidate.IsResource) is { } entry
            ? archive.Extract(entry) : null;
    }

    // ------------------------------------------------------------------ reading

    void ReadKits(Gta6Pso file)
    {
        var headKits = new List<(ulong Head, uint Kit)>();
        Visit(Gta6PsoNode.Root(file), 0, node =>
        {
            if (!node.Has(KitHash))
                return false;
            uint hash = node.Field(KitHash).UInt32;
            var properties = node.Field(KitProperties).Items()
                .Select(property => (Key: property.Key.UInt32, Values: property.Value.Items().Select(value => value.UInt32).ToArray())).ToArray();
            var kit = new Kit(hash, node.Field(KitParent).UInt32, node.Field(GarmentPreset).UInt32, [])
            {
                Category = node.Field(Category).UInt32,
                Groom = properties.Any(property => KitTypeKeys.Contains(property.Key) && property.Values.Contains(GroomType)),
                HairColour = properties.FirstOrDefault(property => property.Key == GroomColourProperty).Values?.FirstOrDefault() ?? 0,
            };
            foreach (var (_, values) in properties.Where(property => property.Key == GroomColourKitProperty))
                for (int i = 0; i + 1 < values.Length; i += 2)
                    kit.GroomColours.Add((values[i], values[i + 1]));
            foreach (var state in node.Field(States).Items())
            {
                var set = state.Field(StateDrawables);
                ulong drawable = NameKey(set.Field(DrawableName));
                if (drawable == 0)
                    continue;
                var kitState = new KitState(hash, set.Field(Albedo).UInt64, set.Field(Normal).UInt64, set.Field(Material).UInt64);
                kit.Drawables.Add(drawable);
                AddState(drawable, kitState);
                // The state's overrides may swap in another drawable (the garment cut away under another one,
                // "_cull_00"), which wears the same textures.
                foreach (var change in set.Field(StateOverrides).Items())
                    if (change.Value.Structure?.Hash == DrawableOverride && NameKey(change.Value.Field(OverrideValue)) is ulong alternate and not 0)
                    {
                        kit.Drawables.Add(alternate);
                        AddState(alternate, kitState);
                    }
            }
            foreach (var property in node.Field(KitProperties).Items())
                if (HeadProperties.Contains(property.Key.UInt32))
                    foreach (var value in property.Value.Items())
                        if (NameKey(value) is ulong head and not 0)
                            headKits.Add((head, hash));
            if (hash != 0 && kits.TryAdd(hash, kit) && kit.Parent != 0)
            {
                if (!children.TryGetValue(kit.Parent, out var list))
                    children[kit.Parent] = list = [];
                list.Add(hash);
            }
            return true;
        });
        // A head named by a kit's properties wears that kit's textures, after any of its own.
        foreach (var (head, kitHash) in headKits)
            if (kits.TryGetValue(kitHash, out var kit))
                foreach (ulong drawable in kit.Drawables.Distinct())
                    if (states.TryGetValue(drawable, out var list))
                        foreach (var state in list.Where(state => state.Kit == kitHash).ToArray())
                            AddState(head, state);
    }

    void AddState(ulong drawable, KitState state)
    {
        if (!states.TryGetValue(drawable, out var list))
            states[drawable] = list = [];
        if (!list.Contains(state))
            list.Add(state);
    }

    // Names are kept as strings, as their 64-bit path hash (MurmurHash3, as archive paths) or as their joaat. They are
    // looked up by the path hash, or the joaat marked with the top bit.
    static ulong NameKey(Gta6PsoNode node) => node.Text is { } text ? (text.Length == 0 ? 0 : Rpf9Names.Hash(text))
        : node.IsWide ? node.UInt64 : JoaatKey(node.UInt32);

    static ulong JoaatKey(uint hash) => hash == 0 ? 0 : 1UL << 63 | hash;

    List<KitState> StatesOf(string part)
    {
        var result = new List<KitState>();
        foreach (ulong key in (ulong[])[Rpf9Names.Hash(part), JoaatKey(GtaHash.Joaat(part))])
            if (states.TryGetValue(key, out var list))
                result.AddRange(list.Where(state => !result.Contains(state)));
        return result;
    }

    // Walks every structure, stopping where the handler took one.
    static void Visit(Gta6PsoNode node, int depth, Func<Gta6PsoNode, bool> handle)
    {
        if (!node.Exists || depth > 32)
            return;
        if (node.Structure != null)
        {
            if (handle(node))
                return;
            foreach (var (_, value) in node.Members())
                Visit(value, depth + 1, handle);
            return;
        }
        // Map entries are pair structures, so their keys and values are visited as members.
        foreach (var item in node.Items())
            Visit(item, depth + 1, handle);
    }

    void ReadGarmentPresets(Gta6Pso file)
    {
        var root = Gta6PsoNode.Root(file);
        foreach (var entry in root.Field(TilePresets).Items())
        {
            var tints = new uint[TintCount];
            foreach (var (slot, tint, colour) in Colours(entry.Value))
                if (slot == 255 && tint < TintCount)
                    tints[tint] = colour;
            tilePresets[entry.Key.UInt32] = tints;
        }
        foreach (var entry in root.Field(SurfacePresets).Items())
        {
            uint[] slots = [.. entry.Value.Field(SurfaceSlots).Items().Select(slot => slot.UInt32)];
            var overrides = new Dictionary<(int, int), uint>();
            foreach (var (slot, tint, colour) in Colours(entry.Value))
                if (tint < TintCount)
                    overrides[(slot, tint)] = colour;
            surfacePresets[entry.Key.UInt32] = (slots, overrides);
        }
    }

    // The TileTint colour parameters of a preset: {Name, Value, Index (which tint), slot (255 = every slot)}.
    static IEnumerable<(int Slot, int Tint, uint Colour)> Colours(Gta6PsoNode preset)
    {
        foreach (var parameter in preset.Field(ColourParameters).Items())
            if (parameter.Field(ParameterName).UInt32 == TileTint)
                yield return ((int)parameter.Field(ParameterSlot).UInt32, (int)parameter.Field(ParameterIndex).UInt32, parameter.Field(ParameterValue).UInt32);
    }

    void ReadAverageColours(Gta6Pso file)
    {
        foreach (var (_, member) in Gta6PsoNode.Root(file).Members())
            foreach (var entry in member.Items())
                if (entry.Value.Field(AverageColourMember).UInt32 is uint colour and not 0)
                    averageColours.TryAdd(entry.Key.UInt64, colour);
    }

    // ------------------------------------------------------------------ colours

    /// <summary>The kit albedo, normal and material texture hashes for a part, its own kits' first.</summary>
    public IReadOnlyList<(ulong Albedo, ulong Normal, ulong Material)> KitTextures(string part) =>
        [.. StatesOf(part).Select(state => (state.Albedo, state.Normal, state.Material))];

    /// <summary>
    /// The four tile tints (0xAABBGGRR) of each of the eight material ids a garment preset gives a part: the preset of the
    /// kit an outfit dresses the ped in (<paramref name="outfitKit"/>, a variant of the part's kit) or of its parents, else
    /// of the first kit wearing the part, or a kit varying it, that has one (unless <paramref name="othersToo"/> is false);
    /// null when none has.
    /// </summary>
    public uint[][]? GarmentTints(string part, uint outfitKit = 0, bool othersToo = true)
    {
        foreach (uint worn in Lineage(outfitKit))
            if (kits.TryGetValue(worn, out var kit) && kit.Preset != 0 && surfacePresets.TryGetValue(kit.Preset, out var wornPreset))
                return Tints(wornPreset.Slots, wornPreset.Overrides);
        if (!othersToo)
            return null;
        var list = StatesOf(part);
        var queue = new Queue<(uint Kit, int Depth)>(list.Select(state => (state.Kit, 0)).Distinct());
        var seen = new HashSet<uint>();
        while (queue.Count > 0)
        {
            var (hash, depth) = queue.Dequeue();
            if (!seen.Add(hash) || !kits.TryGetValue(hash, out var kit))
                continue;
            if (kit.Preset != 0 && surfacePresets.TryGetValue(kit.Preset, out var preset))
                return Tints(preset.Slots, preset.Overrides);
            if (depth < 4 && children.TryGetValue(hash, out var variants))
                foreach (uint variant in variants)
                    queue.Enqueue((variant, depth + 1));
        }
        return null;
    }

    uint[][] Tints(uint[] slots, Dictionary<(int Slot, int Tint), uint> overrides)
    {
        var result = new uint[SlotCount][];
        for (int slot = 0; slot < SlotCount; slot++)
        {
            var tints = slot < slots.Length && tilePresets.TryGetValue(slots[slot], out var preset) ? (uint[])preset.Clone() : new uint[TintCount];
            // An override with no alpha leaves the tile preset's tint.
            for (int tint = 0; tint < TintCount; tint++)
                if ((overrides.TryGetValue((slot, tint), out uint colour) || overrides.TryGetValue((255, tint), out colour)) && colour >> 24 != 0)
                    tints[tint] = colour;
            result[slot] = tints;
        }
        return result;
    }

    /// <summary>
    /// The base colour of one of a ped part's shaders, decoded or composed for the viewer with mips no larger than
    /// <paramref name="maxSize"/>; null when nothing gives the part a colour. <paramref name="outfitKit"/> is the kit an
    /// outfit wears the part through, whose garment preset is used first; <paramref name="outfitKits"/>, every kit the
    /// outfit wears, gives groom parts the colours of its groom colour kits.
    /// </summary>
    public Gta6PartColour? BaseColour(Gta6Drawable part, int shaderIndex, Gta6TextureDatabase database, int maxSize = 512, uint outfitKit = 0,
        IEnumerable<uint>? outfitKits = null)
    {
        if (shaderIndex < 0 || shaderIndex >= part.Shaders.Count)
            return null;
        var shader = part.Shaders[shaderIndex];
        string name = $"{part.Name}_basecolour{(shaderIndex == 0 ? "" : $"_{shaderIndex}")}";
        // A groom's placeholder shader names textures of the face or none; its strands take the hair colours.
        if (HairColour(part.Name, outfitKit, outfitKits) is { } hair)
            return new(HairTexture(name, hair), Gta6BaseColourSource.HairColour);
        if (Slot(shader, DiffuseTex) is ulong diffuse && Decode(database, diffuse, maxSize) is { } own && !own.IsPlaceholder)
            return new(own.ToTexture(name), Gta6BaseColourSource.Diffuse);
        var kitStates = StatesOf(part.Name);
        bool garment = Slot(shader, SpecularTex) is not null || Slot(shader, MaterialId) is not null;
        // The outfit's own kit line decides first: its state's albedo when it is a real one, else its garment preset.
        var worn = Lineage(outfitKit);
        if (worn.Count > 0)
        {
            foreach (var state in kitStates.Where(state => worn.Contains(state.Kit)).OrderBy(state => worn.IndexOf(state.Kit)))
                if (KitAlbedo(state) is { } wornAlbedo)
                    return wornAlbedo;
            if (garment && GarmentTints(part.Name, outfitKit, othersToo: false) is { } wornTints)
                return Garment(wornTints);
        }
        foreach (var state in kitStates)
            if (KitAlbedo(state) is { } albedo)
                return albedo;
        if (garment && GarmentTints(part.Name, outfitKit) is { } tints)
            return Garment(tints);
        var bump = Slot(shader, BumpTex) is ulong bumpHash ? Decode(database, bumpHash, maxSize) : null;
        foreach (var state in kitStates)
            if (averageColours.TryGetValue(state.Albedo, out uint colour))
                return new(Flat(name, colour, bump), Gta6BaseColourSource.AverageColour);
        return null;

        Gta6PartColour? KitAlbedo(KitState state) =>
            state.Albedo != 0 && Decode(database, state.Albedo, maxSize) is { IsPlaceholder: false } albedo
                ? new(albedo.ToTexture(name), Gta6BaseColourSource.KitAlbedo) : null;

        Gta6PartColour Garment(uint[][] tints)
        {
            var specular = Slot(shader, SpecularTex) is ulong specularHash ? Decode(database, specularHash, maxSize) : null;
            var ids = Slot(shader, MaterialId) is ulong idHash ? Decode(database, idHash, maxSize) : null;
            var normals = Slot(shader, BumpTex) is ulong normalHash ? Decode(database, normalHash, maxSize) : null;
            return new(ComposeGarment(name, tints, ids, specular, normals), Gta6BaseColourSource.Garment);
        }
    }

    // ------------------------------------------------------------------ hair

    /// <summary>Whether a part is worn through a groom kit (hair, beards, brows, lashes, body hair).</summary>
    public bool IsGroom(string part) => StatesOf(part).Any(state => GroomKit(state.Kit) is not null);

    // The groom kit of a kit's line (itself, its parents, or a variant of it), or null.
    Kit? GroomKit(uint kit)
    {
        foreach (uint hash in Lineage(kit))
            if (kits.TryGetValue(hash, out var found) && found.Groom)
                return found;
        var queue = new Queue<(uint Kit, int Depth)>([(kit, 0)]);
        while (queue.Count > 0)
        {
            var (hash, depth) = queue.Dequeue();
            if (depth > 0 && kits.TryGetValue(hash, out var found) && found.Groom)
                return found;
            if (depth < 3 && children.TryGetValue(hash, out var variants))
                foreach (uint variant in variants)
                    queue.Enqueue((variant, depth + 1));
        }
        return null;
    }

    // A kit's category, from it or its parents.
    uint CategoryOf(uint kit) => Lineage(kit).Select(hash => kits.TryGetValue(hash, out var found) ? found.Category : 0).FirstOrDefault(category => category != 0);

    /// <summary>
    /// The four slot colours (<see cref="Gta6HairColours.Preset"/>) a groom part is drawn in: the preset an outfit's groom
    /// colour kits (<paramref name="outfitKits"/>, every kit the outfit wears) give the part's category, else the one of
    /// the kit wearing it (<paramref name="outfitKit"/>) or its line, else of any kit wearing the part, else dark brown.
    /// Null for parts that are not grooms or when the hair colour databases were not read.
    /// </summary>
    public Gta6HairColour[]? HairColour(string part, uint outfitKit = 0, IEnumerable<uint>? outfitKits = null)
    {
        if (hairColours == null)
            return null;
        var partStates = StatesOf(part);
        var groomKits = partStates.Select(state => state.Kit).Where(kit => GroomKit(kit) is not null).Distinct().ToList();
        if (groomKits.Count == 0)
            return null;
        var worn = Lineage(outfitKit);
        uint category = worn.Select(CategoryOf).FirstOrDefault(found => found != 0);
        if (category == 0)
            category = groomKits.Select(CategoryOf).FirstOrDefault(found => found != 0);
        var candidates = new List<uint>();
        if (category != 0)
            foreach (uint kit in outfitKits ?? [])
                foreach (uint hash in Lineage(kit))
                    if (kits.TryGetValue(hash, out var colourKit))
                        candidates.AddRange(colourKit.GroomColours.Where(pair => pair.Category == category).Select(pair => pair.Preset));
        foreach (uint kit in worn.Concat(groomKits.SelectMany(Lineage)))
            if (kits.TryGetValue(kit, out var found) && found.HairColour != 0)
                candidates.Add(found.HairColour);
        candidates.Add(category == LashesCategory ? DefaultLashColour : DefaultHairColour);
        return candidates.Select(hairColours.Preset).FirstOrDefault(preset => preset != null);
    }

    // A groom's strand texture (see Gta6HairSetup.ToCards for how its cards address it).
    static Texture HairTexture(string name, Gta6HairColour[] slots) =>
        Bake(name, Gta6HairColours.TextureWidth, Gta6HairColours.TextureHeight, Gta6HairColours.Bake(slots));

    // A kit and its parents, the kit first.
    List<uint> Lineage(uint kit)
    {
        var result = new List<uint>();
        for (int depth = 0; kit != 0 && depth < 16 && !result.Contains(kit); depth++)
        {
            result.Add(kit);
            kit = kits.TryGetValue(kit, out var known) ? known.Parent : 0;
        }
        return result;
    }

    static ulong? Slot(Gta6Shader shader, uint parameter) =>
        shader.TextureHashes.TryGetValue(parameter, out ulong hash) && hash != 0 ? hash : null;

    /// <summary>
    /// Gives each part of a ped its base colours: every shader that gets one samples it as its diffuse texture in the
    /// ped's drawables (<see cref="Gta6Ped.Drawables"/>, which share their order with <see cref="Gta6Ped.Sources"/>).
    /// Returns the textures to add to the viewer's lookup. <paramref name="outfit"/>, the parts of the outfit the ped
    /// wears (<see cref="Gta6PedAssembly.OutfitParts(string, Rpf9Keys, string, uint?)"/>), picks the garment
    /// presets that outfit gives them; <paramref name="outfitKits"/>, every kit the outfit wears
    /// (<see cref="Gta6PedAssembly.OutfitPartsAndKits"/>), the colours of its grooms.
    /// </summary>
    public TextureDictionary Apply(Gta6Ped ped, Gta6TextureDatabase database, int maxSize = 512, IEnumerable<Gta6KitPart>? outfit = null,
        IEnumerable<uint>? outfitKits = null) =>
        Apply(ped.Sources, ped.Drawables, database, maxSize, outfit, outfitKits);

    /// <summary>
    /// Gives each part its base colours in the drawable the viewer draws for it (<paramref name="views"/>, one per part:
    /// the part's own model or a copy sharing its shader list). Returns the textures to add to the viewer's lookup.
    /// </summary>
    public TextureDictionary Apply(IReadOnlyList<Gta6Drawable> parts, IReadOnlyList<Drawable> views, Gta6TextureDatabase database,
        int maxSize = 512, IEnumerable<Gta6KitPart>? outfit = null, IEnumerable<uint>? outfitKits = null)
    {
        var allKits = outfitKits?.ToArray();
        var worn = new Dictionary<ulong, uint>();
        foreach (var part in outfit ?? [])
            worn.TryAdd(part.Drawable, part.Kit);
        var dictionary = new TextureDictionary();
        for (int i = 0; i < parts.Count && i < views.Count; i++)
        {
            var view = views[i];
            uint kit = worn.GetValueOrDefault(Rpf9Names.Hash(parts[i].Name));
            for (int s = 0; s < parts[i].Shaders.Count && s < view.Shaders.Count; s++)
            {
                // A diffuse texture the part embeds (a converted part's own) is what the game draws: it stays.
                if (view.Shaders[s].Textures.TryGetValue(DrawableShader.DiffuseSampler, out var diffuse) &&
                    parts[i].Model.EmbeddedTextures?.Textures.Any(texture => string.Equals(texture.Name, diffuse, StringComparison.OrdinalIgnoreCase)) == true)
                    continue;
                if (BaseColour(parts[i], s, database, maxSize, kit, allKits) is not { } colour)
                    continue;
                var original = view.Shaders[s];
                var shader = new DrawableShader { NameHash = original.NameHash, PresetHash = original.PresetHash };
                foreach (var (parameter, texture) in original.Textures)
                    shader.Textures[parameter] = texture;
                shader.Textures[DrawableShader.DiffuseSampler] = colour.Texture.Name;
                view.Shaders[s] = shader;
                if (!dictionary.Textures.Any(texture => string.Equals(texture.Name, colour.Texture.Name, StringComparison.OrdinalIgnoreCase)))
                    dictionary.Textures.Add(colour.Texture);
            }
        }
        return dictionary;
    }

    // ------------------------------------------------------------------ pixels

    sealed record Pixels(byte[] Bgra, int Width, int Height)
    {
        // A flat stand-in: a tiny texture, or one almost entirely black (stamped "DONTDEDUPE" in a corner).
        public bool IsPlaceholder
        {
            get
            {
                if (Width <= 16 && Height <= 16)
                    return true;
                int dark = 0, count = Bgra.Length / 4;
                for (int i = 0; i < Bgra.Length; i += 4)
                    if (Math.Max(Bgra[i], Math.Max(Bgra[i + 1], Bgra[i + 2])) < 10)
                        dark++;
                return dark > count * 0.97;
            }
        }

        public Texture ToTexture(string name) => Bake(name, Width, Height, Bgra);

        // The pixel nearest to texture coordinates (u, v).
        public int At(float u, float v) =>
            (Math.Clamp((int)(v * Height), 0, Height - 1) * Width + Math.Clamp((int)(u * Width), 0, Width - 1)) * 4;
    }

    static Pixels? Decode(Gta6TextureDatabase database, ulong hash, int maxSize)
    {
        if (database.TryRead(hash, $"{hash:X16}", maxSize) is not { } texture)
            return null;
        try
        {
            return new Pixels(BcDecoder.DecodeToBgra(texture), Math.Max(1, texture.Width), Math.Max(1, texture.Height));
        }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    static Texture Bake(string name, int width, int height, byte[] bgra) => new()
    {
        Name = name,
        Width = width,
        Height = height,
        Levels = 1,
        Format = TextureFormat.A8R8G8B8,
        Stride = width * 4,
        Data = bgra,
    };

    // How much a normal map darkens a texel: 1 facing out, less in creases and seams.
    static float Shade(Pixels? bump, float u, float v)
    {
        if (bump == null)
            return 1;
        int at = bump.At(u, v);
        float x = bump.Bgra[at + 2] / 127.5f - 1, y = bump.Bgra[at + 1] / 127.5f - 1;
        float z = MathF.Sqrt(Math.Max(0, 1 - x * x - y * y));
        return 0.6f + 0.4f * z;
    }

    /// <summary>
    /// A garment's colours: each texel takes the tints of its material id (the <c>MaterialId</c> texture's value / 4),
    /// fading from the first tint towards the third by the red channel of <c>SpecularTex</c> (worn and sun-faded areas),
    /// with a fifth of the second and fourth tints mixed in (the weave's cross threads), shaded by the normal map.
    /// </summary>
    static Texture ComposeGarment(string name, uint[][] tints, Pixels? ids, Pixels? specular, Pixels? bump)
    {
        var size = specular ?? ids ?? bump;
        int width = size?.Width ?? 4, height = size?.Height ?? 4;
        var output = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            float v = (y + 0.5f) / height;
            for (int x = 0; x < width; x++)
            {
                float u = (x + 0.5f) / width;
                int slot = ids == null ? 0 : Math.Min(ids.Bgra[ids.At(u, v) + 2] >> 2, SlotCount - 1);
                var set = tints[slot];
                float fade = specular == null ? 0 : specular.Bgra[specular.At(u, v) + 2] / 255f;
                float shade = Shade(bump, u, v);
                int o = (y * width + x) * 4;
                for (int channel = 0; channel < 3; channel++)
                {
                    // Colours are 0xAABBGGRR; the output is BGRA.
                    int shift = (2 - channel) * 8;
                    float warp = Lerp((set[0] >> shift) & 0xFF, (set[2] >> shift) & 0xFF, fade);
                    float weft = Lerp((set[1] >> shift) & 0xFF, (set[3] >> shift) & 0xFF, fade);
                    output[o + channel] = (byte)Math.Clamp(Lerp(warp, weft, 0.2f) * shade, 0, 255);
                }
                output[o + 3] = 255;
            }
        }
        return Bake(name, width, height, output);
    }

    // A single colour (0xAABBGGRR), shaded by the normal map when there is one.
    static Texture Flat(string name, uint colour, Pixels? bump)
    {
        int width = bump?.Width ?? 4, height = bump?.Height ?? 4;
        var output = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                float shade = Shade(bump, (x + 0.5f) / width, (y + 0.5f) / height);
                int o = (y * width + x) * 4;
                output[o] = (byte)(((colour >> 16) & 0xFF) * shade);
                output[o + 1] = (byte)(((colour >> 8) & 0xFF) * shade);
                output[o + 2] = (byte)((colour & 0xFF) * shade);
                output[o + 3] = 255;
            }
        return Bake(name, width, height, output);
    }

    static float Lerp(float a, float b, float t) => a + (b - a) * t;
}
