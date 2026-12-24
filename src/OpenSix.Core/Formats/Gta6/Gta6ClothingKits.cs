using System.Buffers.Binary;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>A state of a part kit: its name (<c>base</c>, tucked, rolled ...) and the part drawable and colour texture it names.</summary>
/// <param name="CutAway">The drawable worn in its place where another garment covers it (<c>_cull_00</c>), in the same textures; zero when it has none.</param>
/// <param name="Masked">Whether it names body masks, which mark the skin the garment covers (<see cref="Gta6BodyMasks"/>).</param>
/// <param name="Layer">The layer it is worn on (joaat of <c>layer_1</c>, the upper body, to <c>layer_100</c>, jackets): what it hides of others is listed per layer.</param>
public readonly record struct Gta6WearableState(uint Name, ulong Drawable, ulong Albedo, ulong CutAway = 0, bool Masked = false, uint Layer = 0);

/// <summary>A part kit of the shared kit library: something any ped can wear.</summary>
/// <param name="Parent">The kit it takes what it doesn't give from; zero for a kit that stands on its own.</param>
/// <param name="PedTypes">The bodies it is made for (joaat of <c>male</c>, <c>female</c> ...).</param>
public sealed record Gta6Wearable(uint Kit, uint Parent, uint Category, IReadOnlyList<Gta6WearableState> States, IReadOnlyList<uint> PedTypes, int Block, int Offset)
{
    /// <summary>The part its base state (or its first) names; zero when it leaves that to its parent.</summary>
    public ulong Drawable => States.Count == 0 ? 0 : States.FirstOrDefault(s => s.Name == Gta6CharacterKits.BaseState, States[0]).Drawable;

    /// <summary>Whether it shows its textures as they are: no garment preset, no named colouring, and white as its tint.</summary>
    public bool Untinted { get; init; }
}

/// <summary>What a kit wears: a part and its textures (path hashes).</summary>
/// <param name="Under">The part worn in its place under other clothes; zero when it is the same one.</param>
/// <param name="Masks">For a new garment, the kit whose body masks it takes over (<see cref="Gta6ClothingKits.MasksOf"/>); zero for none.</param>
/// <param name="OverUnderwear">For a garment that covers it, the kit whose list of hidden underwear it takes over (<see cref="Gta6ClothingKits.HidesUnderwear"/>); zero for none.</param>
/// <param name="CoversHead">For a thing worn on the head, the pieces of the head it covers: only of those it hides what its model does. Null leaves the model's list.</param>
public readonly record struct Gta6WearableLook(ulong Part, ulong Albedo, ulong Normal, ulong Material, ulong Under = 0, uint Masks = 0, uint OverUnderwear = 0,
    IReadOnlyCollection<int>? CoversHead = null)
{
    internal ulong CutAway => Under != 0 ? Under : Part;
}

/// <summary>
/// The shared kit library (<c>packs/base/data/character_kits_streamed.psin</c>) with clothes added or changed. A kit there
/// is wearable by any ped, where a kit of a ped's own <c>.zkit</c> loads only while a ped of that model exists. The library
/// holds its part kits in one array in no order (the game indexes them by hash as it loads them), so a new kit goes at its
/// end: a deep copy of a kit of the same sort (its category and properties say where it is worn and what it goes with)
/// under its own hash, each of its states naming the new part.
/// </summary>
public static class Gta6ClothingKits
{
    /// <summary>The shared kit library's path in <c>packs.rpf</c>.</summary>
    public const string LibraryPath = "packs/base/data/character_kits_streamed";

    const uint PartLibraries = 0x05269A03, LibraryKits = 0x593BC9C3, KitHash = 0x65121749, ParentKit = 0x080EEC39, KitStates = 0xEBACF18C,
        KitCategory = 0xB53667BE, KitProperties = 0x12F85293, StateName = 0x3EADDCD7, StateModel = 0xE7CB9E1B, StateLayer = 0x1D52BC91,
        HiddenPieces = 0x35FF19D7, HiddenPiecesByLevel = 0x3B7601DE,
        ModelOverrides = 0xB70A22C1, DrawableOverride = 0x3D780B74, OverrideValue = 0x7DEBA6F8,
        KitGarmentPreset = 0xE13EBAF8, KitColouring = 0x5ECF9331,
        ModelDrawable = 0x41ACF8EB, ModelAlbedo = 0xEAD733FC, ModelNormal = 0xD689B17F, ModelMaterial = 0x9D1000D8;
    // The kit's red, green and blue.
    static readonly uint[] KitTint = [0xC4D75D79, 0xF4FB3DEC, 0xAB5D2A85];
    static readonly uint PedType = GtaHash.Joaat("pedType"), SunTanMask = GtaHash.Joaat("suntanmask"), HairCullMask = GtaHash.Joaat("haircullmask"),
        Female = GtaHash.Joaat("female"), Underwear = GtaHash.Joaat("layer_25"), Head = GtaHash.Joaat("layer_0");

    // Where a library's structures keep what is read and written here.
    sealed class Layout
    {
        public Gta6Pso Pso { get; }
        public Gta6PsoStruct Kit { get; }
        public Gta6PsoStruct State { get; }
        public int KitsAt { get; }
        public int KitsBlock { get; }
        public int KitsStart { get; }
        public int Count { get; }
        public int Hash { get; }
        public int Parent { get; }
        public int States { get; }
        public int Category { get; }
        public int Properties { get; }
        public int Preset { get; }
        public int Colouring { get; }
        public IReadOnlyList<int> Tint { get; }
        public int Name { get; }
        public int Layer { get; }
        public IReadOnlyList<Gta6PsoMember> Hidden { get; }
        public int Drawable { get; }
        public int Albedo { get; }
        public int Normal { get; }
        public int Material { get; }
        public int Overrides { get; }
        public int Override { get; }

        public Layout(Gta6Pso pso)
        {
            Pso = pso;
            var root = pso.Struct(pso.Blocks[pso.RootIndex - 1].TypeHash)!;
            var libraries = Member(root, PartLibraries);
            KitsAt = libraries.Offset + Member(pso.Struct(Gta6Pso.Element(libraries).Extra)!, LibraryKits).Offset;
            var header = pso.Block(pso.RootIndex)[KitsAt..];
            Count = (int)BinaryPrimitives.ReadUInt32LittleEndian(header);
            var target = pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(header[8..])) ?? throw new InvalidDataException("The kit library has no part kits.");
            (KitsBlock, KitsStart) = (target.Block, target.Offset);
            Kit = pso.Struct(pso.Blocks[KitsBlock - 1].TypeHash)!;
            (Hash, Parent, States, Category, Properties) = (Member(Kit, KitHash).Offset, Member(Kit, ParentKit).Offset, Member(Kit, KitStates).Offset,
                Member(Kit, KitCategory).Offset, Member(Kit, KitProperties).Offset);
            (Preset, Colouring, Tint) = (Member(Kit, KitGarmentPreset).Offset, Member(Kit, KitColouring).Offset, [.. KitTint.Select(colour => Member(Kit, colour).Offset)]);
            State = pso.Struct(Gta6Pso.Element(Member(Kit, KitStates)).Extra)!;
            Name = Member(State, StateName).Offset;
            Layer = Member(State, StateLayer).Offset;
            Hidden = [Member(State, HiddenPieces), Member(State, HiddenPiecesByLevel)];
            var model = Member(State, StateModel);
            var type = pso.Struct(model.Extra)!;
            (Drawable, Albedo, Normal, Material) = (model.Offset + Member(type, ModelDrawable).Offset, model.Offset + Member(type, ModelAlbedo).Offset,
                model.Offset + Member(type, ModelNormal).Offset, model.Offset + Member(type, ModelMaterial).Offset);
            Overrides = model.Offset + Member(type, ModelOverrides).Offset;
            Override = Member(pso.Struct(DrawableOverride)!, OverrideValue).Offset;
        }

        static Gta6PsoMember Member(Gta6PsoStruct type, uint name) => type.Members.FirstOrDefault(m => m.NameHash == name)
            ?? throw new InvalidDataException($"This kit library's structure 0x{type.Hash:X8} has no member 0x{name:X8}.");
    }

    /// <summary>Every part kit of the library, in file order.</summary>
    public static IReadOnlyList<Gta6Wearable> Read(Gta6Pso pso)
    {
        var layout = new Layout(pso);
        var data = new Gta6PsoGrowth(pso);
        var kits = new List<Gta6Wearable>(layout.Count);
        var block = pso.Block(layout.KitsBlock);
        for (int i = 0; i < layout.Count; i++)
        {
            int at = layout.KitsStart + i * layout.Kit.Size;
            var kit = block.Slice(at, layout.Kit.Size);
            var states = new List<Gta6WearableState>();
            if (States(layout, kit) is var (statesBlock, statesAt, count))
                for (int s = 0; s < count; s++)
                {
                    var state = pso.Block(statesBlock).Slice(statesAt + s * layout.State.Size, layout.State.Size);
                    ulong cutAway = CutAways(layout, state, data).Select(at => U64(data.Read(at, layout.Override, 8), 0)).FirstOrDefault();
                    bool masked = OverridesOf(layout, state, data).Any(o => IsMask(o.Key));
                    states.Add(new Gta6WearableState(U32(state, layout.Name), U64(state, layout.Drawable), U64(state, layout.Albedo), cutAway, masked, U32(state, layout.Layer)));
                }
            kits.Add(new Gta6Wearable(U32(kit, layout.Hash), U32(kit, layout.Parent), U32(kit, layout.Category), states, PedTypes(layout, kit), layout.KitsBlock, at) { Untinted = IsUntinted(layout, kit) });
        }
        return kits;
    }

    /// <summary>
    /// The kit a new garment is modelled on, of those whose base state wears <paramref name="part"/>: one that stands on its
    /// own if there is one; null when none wears the part.
    /// </summary>
    public static Gta6Wearable? DonorOf(IReadOnlyList<Gta6Wearable> kits, ulong part) =>
        kits.Where(k => k.Drawable == part).MinBy(k => k.Parent == 0 ? 0 : 1);

    /// <summary>
    /// The kit that names the body masks of <paramref name="part"/>, zero when none does. Kits that stand on their own name
    /// none (of the T-shirts peds wear, nine in ten take some from a kit in between), and one that does leaves things to
    /// its parent (the copy for under other clothes in some states), so it is no model for a new garment by itself.
    /// </summary>
    public static uint MasksOf(IReadOnlyList<Gta6Wearable> kits, ulong part) =>
        kits.FirstOrDefault(k => k.Drawable == part && k.States.Any(s => s.Masked && s.Drawable == part))?.Kit ?? 0;

    /// <summary>
    /// The kit of women's clothes that hides of the underwear (<c>layer_25</c>) what most of the game's closed tops do, zero
    /// when none hides any. An open shirt doesn't, for it to show there; a closed top modelled on one has it come through.
    /// </summary>
    public static uint HidesUnderwear(Gta6Pso pso, IReadOnlyList<Gta6Wearable> kits) => kits
        .Where(k => k.Parent == 0 && k.States.Count > 0 && k.PedTypes.Contains(Female))
        .Select(k => (k.Kit, Pieces: HiddenBy(pso, k).FirstOrDefault(l => l.Layer == Underwear).Pieces))
        .Where(k => k.Pieces != null && k.Pieces.Any(b => b != 0))
        .GroupBy(k => Convert.ToHexString(k.Pieces)).OrderByDescending(same => same.Count()).ThenBy(same => same.Key, StringComparer.Ordinal)
        .FirstOrDefault()?.First().Kit ?? 0;

    /// <summary>
    /// A copy of the library with new kits, each modelled on one of its own (<c>Donor</c>): the same category, properties,
    /// states, body masks and parent, but wearing <c>Look</c> in every state.
    /// </summary>
    public static byte[] Add(byte[] file, IReadOnlyList<(uint Kit, uint Donor, Gta6WearableLook Look)> kits)
    {
        if (kits.Count == 0)
            return file;
        var pso = Gta6Pso.Load(file);
        var layout = new Layout(pso);
        if (layout.KitsStart + layout.Count * layout.Kit.Size != pso.Blocks[layout.KitsBlock - 1].Length)
            throw new NotSupportedException("The kit library's part kits don't end their block, so none can be added after them.");
        var known = Read(pso).ToDictionary(k => k.Kit);
        var growth = new Gta6PsoGrowth(pso, newBlocks: true);
        var added = new HashSet<uint>();
        foreach (var (hash, donorHash, look) in kits)
        {
            if (known.ContainsKey(hash) || !added.Add(hash))
                throw new InvalidDataException($"The kit library already has a kit 0x{hash:X8}.");
            if (!known.TryGetValue(donorHash, out var donor))
                throw new InvalidDataException($"The kit library has no kit 0x{donorHash:X8} to model a new one on.");
            if (donor.States.Count == 0)
                throw new InvalidDataException($"Kit 0x{donorHash:X8} names no part, so a new one can't be modelled on it.");
            var kit = growth.DeepCopy(donor.Block, donor.Offset, layout.Kit.Hash);
            BinaryPrimitives.WriteUInt32LittleEndian(kit.AsSpan(layout.Hash), hash);
            Untint(layout, kit);
            ulong states = U64(kit, layout.States + 8);
            var masks = look.Masks != 0 ? MaskPairs(layout, known[look.Masks], growth) : null;
            for (int s = 0; s < donor.States.Count; s++)
            {
                int at = s * layout.State.Size;
                var state = growth.Read(states, at, layout.State.Size);
                Dress(layout, state, look, whole: true);
                if (masks is var (pairs, like))
                    PutMasks(layout, state, pairs, like, growth);
                if (look.OverUnderwear != 0)
                    PutHidden(layout, state, known[look.OverUnderwear], Underwear, growth);
                if (look.CoversHead != null)
                    ShowHead(layout, state, look.CoversHead, growth);
                growth.Write(states, at, state);
                foreach (ulong cutAway in CutAways(layout, state, growth))
                    growth.Write(cutAway, layout.Override, BitConverter.GetBytes(look.CutAway));
            }
            growth.Append(layout.KitsBlock, kit);
        }
        var grown = growth.Apply(file);
        var after = Gta6Pso.Load(grown);
        var root = after.Blocks[after.RootIndex - 1];
        foreach (int count in (int[])[0, 4])
            BinaryPrimitives.WriteUInt32LittleEndian(grown.AsSpan(root.Offset + layout.KitsAt + count), (uint)(layout.Count + kits.Count));
        return Checked(grown);
    }

    /// <summary>
    /// A copy of the library in which the clothes that wear <paramref name="part"/> wear something else: every kit whose
    /// base state names it and the colour variants that take it from one of those. The looks are dealt out over them in
    /// order, so each colour of the old garment is one of the new one's, and none keeps the old one's tint. Gives the kits
    /// changed.
    /// </summary>
    /// <param name="donor">
    /// The kit the new garment is modelled on: its layer and what it hides of the layers below take the old garment's place,
    /// which would leave the calves unhidden under trousers worn in place of shorts. Zero keeps the old garment's.
    /// </param>
    public static (byte[] File, IReadOnlyList<uint> Kits) Replace(byte[] file, ulong part, IReadOnlyList<Gta6WearableLook> looks, uint donor = 0)
    {
        var pso = Gta6Pso.Load(file);
        var layout = new Layout(pso);
        var kits = Read(pso);
        var targets = Wearing(kits, part);
        if (targets.Count == 0)
            throw new InvalidDataException($"No shared kit wears the part 0x{part:X16}, so it can't be replaced.");
        var data = new Gta6PsoGrowth(pso, newBlocks: true);
        var output = (byte[])file.Clone();
        var model = donor != 0 ? kits.First(k => k.Kit == donor) : null;
        var places = targets.Select((kit, i) => (kit.Kit, i)).ToDictionary(k => k.Kit, k => k.i);
        for (int i = 0; i < targets.Count; i++)
        {
            var look = looks[i % looks.Count];
            var kit = output.AsSpan(pso.Blocks[targets[i].Block - 1].Offset + targets[i].Offset, layout.Kit.Size);
            Untint(layout, kit);
            if (States(layout, kit) is not var (block, at, count))
            {
                int from = i;
                while (targets[from].States.Count == 0)
                    from = places[targets[from].Parent];
                PutColour(layout, kit, targets[from], look, looks[from % looks.Count], data);
                continue;
            }
            for (int s = 0; s < count; s++)
            {
                var state = output.AsSpan(pso.Blocks[block - 1].Offset + at + s * layout.State.Size, layout.State.Size);
                Dress(layout, state, look, whole: false);
                bool layered = targets[i].States[s].Drawable != 0 || targets[i].States[s].Layer != 0;
                if (model != null && layered)
                    PutLayer(layout, state, model, targets[i].States[s].Name, data);
                if (look.OverUnderwear != 0 && layered)
                    PutHidden(layout, state, kits.First(k => k.Kit == look.OverUnderwear), Underwear, data);
                if (look.CoversHead != null)
                    ShowHead(layout, state, look.CoversHead, data);
                foreach (ulong cutAway in CutAways(layout, state, data))
                {
                    var target = pso.Resolve(cutAway)!.Value;
                    BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan(pso.Blocks[target.Block - 1].Offset + target.Offset + layout.Override), look.CutAway);
                }
            }
        }
        return (Checked(data.Apply(output)), [.. targets.Select(k => k.Kit)]);
    }

    /// <summary>
    /// What a kit hides in its first state: per layer, a set of 256 bits, of which bit n hides the mesh piece numbered n + 1
    /// (the red channel of the second vertex colour, the same on all of a triangle).
    /// </summary>
    public static IReadOnlyList<(uint Layer, byte[] Pieces)> HiddenBy(Gta6Pso pso, Gta6Wearable kit)
    {
        var layout = new Layout(pso);
        if (States(layout, pso.Block(kit.Block).Slice(kit.Offset, layout.Kit.Size)) is not var (block, at, _))
            return [];
        var map = pso.Block(block).Slice(at + layout.Hidden[0].Offset, pso.SizeOf(layout.Hidden[0]));
        int count = BinaryPrimitives.ReadUInt16LittleEndian(map[16..]);
        if (count == 0 || pso.Resolve(U64(map, 8)) is not { } target)
            return [];
        var pair = pso.Struct(pso.Blocks[target.Block - 1].TypeHash)!;
        var (key, value) = (pair.Members[0], pair.Members[1]);
        var found = new List<(uint, byte[])>();
        for (int i = 0; i < count; i++)
        {
            var bytes = pso.Block(target.Block).Slice(target.Offset + i * pair.Size, pair.Size);
            found.Add((U32(bytes, key.Offset), bytes.Slice(value.Offset, pso.SizeOf(value)).ToArray()));
        }
        return found;
    }

    // Gives a state the layer of a kit and copies of its lists of hidden pieces: those of its state of the same name, or of its base state.
    static void PutLayer(Layout layout, Span<byte> state, Gta6Wearable model, uint name, Gta6PsoGrowth data)
    {
        if (States(layout, layout.Pso.Block(model.Block).Slice(model.Offset, layout.Kit.Size)) is not var (block, at, _))
            return;
        var names = model.States.Select(s => s.Name).ToList();
        int index = names.IndexOf(name) is >= 0 and var same ? same : Math.Max(0, names.IndexOf(Gta6CharacterKits.BaseState));
        var from = layout.Pso.Block(block).Slice(at + index * layout.State.Size, layout.State.Size);
        from.Slice(layout.Layer, 4).CopyTo(state[layout.Layer..]);
        foreach (var member in layout.Hidden)
            data.DeepCopy(member, from[member.Offset..]).CopyTo(state[member.Offset..]);
    }

    /// <summary>The kits that wear a part: those naming it, and their descendants that name no part of another garment.</summary>
    public static IReadOnlyList<Gta6Wearable> Wearing(IReadOnlyList<Gta6Wearable> kits, ulong part)
    {
        var naming = kits.Where(k => k.Drawable == part).ToList();
        var parts = naming.SelectMany(k => k.States).Select(s => s.Drawable).Where(d => d != 0).ToHashSet();
        var found = naming.Select(k => k.Kit).ToHashSet();
        var children = kits.ToLookup(k => k.Parent);
        var open = new Queue<uint>(found);
        while (open.TryDequeue(out uint parent))
            foreach (var child in children[parent])
                if (child.States.All(s => s.Drawable == 0 || parts.Contains(s.Drawable)) && found.Add(child.Kit))
                    open.Enqueue(child.Kit);
        return [.. kits.Where(k => found.Contains(k.Kit))];
    }

    // A state's part and textures. In a colour variant (`whole` false) that names no part only its colours and what it gives
    // itself: the rest is its parent's.
    // The layer stays the donor's: a garment's lists hide pieces of the layers under its own, and on the body's (layer_1, once
    // taken for a plain colour preset and written here) it would hide its own layer.
    static void Dress(Layout layout, Span<byte> state, Gta6WearableLook look, bool whole)
    {
        whole |= U64(state, layout.Drawable) != 0;
        void Put(Span<byte> bytes, int at, ulong value)
        {
            if (whole || at == layout.Albedo || U64(bytes, at) != 0)
                BinaryPrimitives.WriteUInt64LittleEndian(bytes[at..], value);
        }
        Put(state, layout.Drawable, look.Part);
        Put(state, layout.Albedo, look.Albedo);
        Put(state, layout.Normal, look.Normal);
        Put(state, layout.Material, look.Material);
    }

    // Has a kit show its textures as they are. The game's garments share plain textures that a kit colours, by a garment preset
    // or by a tint and a name of its own; on ours, black and 0xA7C8D8E0 turned a white shirt and a red backpack black
    // (2026-12-23), while white and none, as most garments that stand on their own have, show the texture. Which of the two
    // does it was not tried apart.
    static void Untint(Layout layout, Span<byte> kit)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(kit[layout.Preset..], 0);
        BinaryPrimitives.WriteUInt32LittleEndian(kit[layout.Colouring..], 0);
        foreach (int colour in layout.Tint)
            kit[colour] = 0xFF;
    }

    static bool IsUntinted(Layout layout, ReadOnlySpan<byte> kit)
    {
        foreach (int colour in layout.Tint)
            if (kit[colour] != 0xFF)
                return false;
        return U32(kit, layout.Preset) == 0 && U32(kit, layout.Colouring) == 0;
    }

    // Gives a colour variant without states, which was told from its parent by its tint alone, the textures of a look: states
    // named as those it takes the rest from and naming nothing else, as the game's own variants with a texture have.
    static void PutColour(Layout layout, Span<byte> kit, Gta6Wearable parent, Gta6WearableLook look, Gta6WearableLook parents, Gta6PsoGrowth data)
    {
        if (look.Albedo == parents.Albedo && look.Normal == parents.Normal)
            return;
        var states = new byte[parent.States.Count * layout.State.Size];
        for (int s = 0; s < parent.States.Count; s++)
        {
            var state = states.AsSpan(s * layout.State.Size, layout.State.Size);
            BinaryPrimitives.WriteUInt32LittleEndian(state[layout.Name..], parent.States[s].Name);
            BinaryPrimitives.WriteUInt64LittleEndian(state[layout.Albedo..], look.Albedo);
            if (look.Normal != parents.Normal)
                BinaryPrimitives.WriteUInt64LittleEndian(state[layout.Normal..], look.Normal);
            // Empty maps are marked as sorted.
            state[layout.Overrides] = 1;
            foreach (var map in layout.State.Members.Where(member => member.Type == Gta6PsoType.BinaryMap))
                state[map.Offset] = 1;
        }
        ulong theirs = U64(layout.Pso.Block(parent.Block).Slice(parent.Offset, layout.Kit.Size), layout.States + 8);
        BinaryPrimitives.WriteUInt32LittleEndian(kit[layout.States..], (uint)parent.States.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(kit[(layout.States + 4)..], (uint)parent.States.Count);
        BinaryPrimitives.WriteUInt64LittleEndian(kit[(layout.States + 8)..], data.AppendLike(theirs, states));
    }

    // Pointers to a state's overrides that swap its drawable for another: the same garment with the parts left out that other
    // clothes cover. The game wears it with nothing over it too: a replaced T-shirt whose kits still named the old one's was
    // seen as the old shirt, open at the back and waist, in the new one's textures (2026-12-21). A new garment's
    // copy for under other clothes is worn there, or its one part.
    static List<ulong> CutAways(Layout layout, ReadOnlySpan<byte> state, Gta6PsoGrowth data) =>
        [.. OverridesOf(layout, state, data).Where(o => data.TypeOf(o.Value) == DrawableOverride).Select(o => o.Value)];

    // The override pairs (key and pointer) of the masks a kit's garment has in the state that wears it, and the pointer to them.
    static (List<byte[]> Pairs, ulong Like)? MaskPairs(Layout layout, Gta6Wearable kit, Gta6PsoGrowth data)
    {
        if (States(layout, layout.Pso.Block(kit.Block).Slice(kit.Offset, layout.Kit.Size)) is not var (block, at, _))
            return null;
        int index = kit.States.ToList().FindIndex(s => s.Masked && s.Drawable == kit.Drawable);
        if (index < 0)
            return null;
        var state = layout.Pso.Block(block).Slice(at + index * layout.State.Size, layout.State.Size);
        ulong pairs = U64(state, layout.Overrides + 8);
        int size = layout.Pso.Struct(TypeOf(layout, pairs))!.Size;
        return ([.. Enumerable.Range(0, BinaryPrimitives.ReadUInt16LittleEndian(state[(layout.Overrides + 16)..])).Select(i => data.Read(pairs, i * size, size))
            .Where(pair => IsMask(PairKey(layout, pairs, pair)))], pairs);
    }

    static bool IsMask(uint key) => key == SunTanMask || key == HairCullMask;

    static uint PairKey(Layout layout, ulong pairs, byte[] pair) => U32(pair, layout.Pso.Struct(TypeOf(layout, pairs))!.Members[0].Offset);

    // Gives a state masks: its overrides with copies of these in place of its own.
    static void PutMasks(Layout layout, Span<byte> state, List<byte[]> masks, ulong like, Gta6PsoGrowth data)
    {
        var type = layout.Pso.Struct(TypeOf(layout, like))!;
        int count = BinaryPrimitives.ReadUInt16LittleEndian(state[(layout.Overrides + 16)..]);
        ulong own = U64(state, layout.Overrides + 8);
        var pairs = Enumerable.Range(0, own == 0 ? 0 : count).Select(i => data.Read(own, i * type.Size, type.Size)).Where(pair => !IsMask(PairKey(layout, like, pair))).ToList();
        foreach (var mask in masks)
        {
            var pair = (byte[])mask.Clone();
            BinaryPrimitives.WriteUInt64LittleEndian(pair.AsSpan(type.Members[1].Offset), data.Copy(U64(pair, type.Members[1].Offset)));
            pairs.Add(pair);
        }
        PutPairs(layout, state, layout.Overrides, pairs, like, data);
    }

    // Has a state hide of a layer what a kit does in its first, unless it already hides something of that layer.
    static void PutHidden(Layout layout, Span<byte> state, Gta6Wearable like, uint layer, Gta6PsoGrowth data)
    {
        if (States(layout, layout.Pso.Block(like.Block).Slice(like.Offset, layout.Kit.Size)) is not var (block, at, _))
            return;
        var from = layout.Pso.Block(block).Slice(at, layout.State.Size);
        foreach (var member in layout.Hidden)
        {
            ulong theirs = U64(from, member.Offset + 8);
            if (layout.Pso.Resolve(theirs) is not { } target)
                continue;
            var type = layout.Pso.Struct(TypeOf(layout, theirs))!;
            int index = Pairs(from).FindIndex(pair => PairKey(layout, theirs, pair) == layer);
            var own = Pairs(state);
            if (index < 0 || own.Any(pair => PairKey(layout, theirs, pair) == layer))
                continue;
            own.Add(data.DeepCopy(target.Block, target.Offset + index * type.Size, type.Hash));
            PutPairs(layout, state, member.Offset, own, theirs, data);

            List<byte[]> Pairs(ReadOnlySpan<byte> bytes)
            {
                ulong pairs = U64(bytes, member.Offset + 8);
                int count = pairs == 0 ? 0 : BinaryPrimitives.ReadUInt16LittleEndian(bytes[(member.Offset + 16)..]);
                return [.. Enumerable.Range(0, count).Select(i => data.Read(pairs, i * type.Size, type.Size))];
            }
        }
    }

    // Has a state hide no piece of the head but those covered: a half mask modelled on a full one left the eyes in an empty face (2026-12-23).
    static void ShowHead(Layout layout, Span<byte> state, IReadOnlyCollection<int> covered, Gta6PsoGrowth data)
    {
        var member = layout.Hidden[0];
        ulong pointer = U64(state, member.Offset + 8);
        int count = pointer == 0 ? 0 : BinaryPrimitives.ReadUInt16LittleEndian(state[(member.Offset + 16)..]);
        if (count == 0)
            return;
        var type = layout.Pso.Struct(data.TypeOf(pointer))!;
        var pairs = Enumerable.Range(0, count).Select(i => data.Read(pointer, i * type.Size, type.Size)).ToList();
        int head = pairs.FindIndex(pair => U32(pair, type.Members[0].Offset) == Head);
        if (head < 0)
            return;
        var pieces = pairs[head].AsSpan(type.Members[1].Offset, layout.Pso.SizeOf(type.Members[1]));
        bool changed = false;
        for (int bit = 0; bit < pieces.Length * 8; bit++)
            if ((pieces[bit / 8] >> bit % 8 & 1) != 0 && !covered.Contains(bit + 1))
            {
                pieces[bit / 8] &= (byte)~(1 << bit % 8);
                changed = true;
            }
        if (!changed)
            return;
        if (pieces.IndexOfAnyExcept((byte)0) < 0)
            pairs.RemoveAt(head);
        if (pairs.Count > 0)
            PutPairs(layout, state, member.Offset, pairs, pointer, data);
        else
            state.Slice(member.Offset + 8, 16).Clear();
    }

    // Gives a map of a state these pairs in place of its own, in the order of their keys, as the game looks them up.
    static void PutPairs(Layout layout, Span<byte> state, int map, List<byte[]> pairs, ulong like, Gta6PsoGrowth data)
    {
        byte[] sorted = [.. pairs.OrderBy(pair => PairKey(layout, like, pair)).SelectMany(pair => pair)];
        BinaryPrimitives.WriteUInt64LittleEndian(state[(map + 8)..], data.AppendLike(like, sorted));
        BinaryPrimitives.WriteUInt16LittleEndian(state[(map + 16)..], (ushort)pairs.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(state[(map + 18)..], (ushort)pairs.Count);
    }

    static uint TypeOf(Layout layout, ulong pointer) => layout.Pso.Blocks[(int)(pointer & 0xFFFFF) - 1].TypeHash;

    // A state's overrides: their keys and pointers to their values.
    static List<(uint Key, ulong Value)> OverridesOf(Layout layout, ReadOnlySpan<byte> state, Gta6PsoGrowth data)
    {
        var found = new List<(uint, ulong)>();
        int count = BinaryPrimitives.ReadUInt16LittleEndian(state[(layout.Overrides + 16)..]);
        ulong pairs = U64(state, layout.Overrides + 8);
        if (count == 0 || pairs == 0)
            return found;
        var pair = layout.Pso.Struct(data.TypeOf(pairs))!;
        for (int i = 0; i < count; i++)
        {
            ulong value = U64(data.Read(pairs, i * pair.Size + pair.Members[1].Offset, 8), 0);
            if (value != 0)
                found.Add((U32(data.Read(pairs, i * pair.Size + pair.Members[0].Offset, 4), 0), value));
        }
        return found;
    }

    static byte[] Checked(byte[] file)
    {
        Gta6Pso.UpdateChecksum(file);
        if (Gta6Pso.Load(file).ChecksumValid != true)
            throw new InvalidDataException("The kit library's checksum does not verify after the change.");
        return file;
    }

    static (int Block, int Offset, int Count)? States(Layout layout, ReadOnlySpan<byte> kit)
    {
        int count = (int)U32(kit, layout.States);
        return count > 0 && layout.Pso.Resolve(U64(kit, layout.States + 8)) is { } target ? (target.Block, target.Offset, count) : null;
    }

    // The values of the kit's pedType property: a map of key to an array of hashes.
    static IReadOnlyList<uint> PedTypes(Layout layout, ReadOnlySpan<byte> kit)
    {
        var pso = layout.Pso;
        int count = BinaryPrimitives.ReadUInt16LittleEndian(kit[(layout.Properties + 16)..]);
        if (count == 0 || pso.Resolve(U64(kit, layout.Properties + 8)) is not { } target)
            return [];
        var pair = pso.Struct(pso.Blocks[target.Block - 1].TypeHash)!;
        var (key, value) = (pair.Members[0], pair.Members[1]);
        for (int i = 0; i < count; i++)
        {
            var bytes = pso.Block(target.Block).Slice(target.Offset + i * pair.Size, pair.Size);
            if (U32(bytes, key.Offset) != PedType)
                continue;
            int values = (int)U32(bytes, value.Offset);
            if (values == 0 || pso.Resolve(U64(bytes, value.Offset + 8)) is not { } list)
                return [];
            var result = new uint[values];
            for (int v = 0; v < values; v++)
                result[v] = U32(pso.Block(list.Block), list.Offset + v * 4);
            return result;
        }
        return [];
    }

    static uint U32(ReadOnlySpan<byte> bytes, int at) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[at..]);

    static ulong U64(ReadOnlySpan<byte> bytes, int at) => BinaryPrimitives.ReadUInt64LittleEndian(bytes[at..]);
}
