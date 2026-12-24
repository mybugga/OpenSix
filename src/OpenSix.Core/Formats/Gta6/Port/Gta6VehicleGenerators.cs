using System.Buffers.Binary;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// The common metadata's spawn generators (items of type <see cref="Gta6VehicleInfo.PresetType"/>) that hang shared parts
/// from a vehicle's bones: mudflaps, aerials, search lights, tow straps, hood catches, seats, steering wheels. An addon has its
/// donor's bones, not the donor's body, so those hovered behind the Peterbilt and over the yacht's deck (2026-12-24).
/// </summary>
/// <remarks>
/// A vehicle's own generators include common ones by name (<see cref="Gta6VehicleMetadata.IncludesMember"/>). One bringing
/// nothing but hanging parts goes from the list. One bringing more (plates, rims, tyres, colours: 0x39DFDDBA has aerials,
/// steering wheels and the plates' frames) can't be changed, the game's own vehicles use it: the addon gets a copy of its own
/// without the hanging parts, as 163 of the game's 327 vehicles have generators of their own including others. Generators also
/// name others elsewhere, most of all a slot those that follow from what was chosen for it (47B64A77: fr36's right seat from
/// its left one): there every such name becomes a copy's, as other lists may count the places.
/// </remarks>
static class Gta6VehicleGenerators
{
    /// <summary>What a slot's option names that brings nothing: joaat("null"), in 386 slots of the common generators.</summary>
    public static readonly uint NoMod = GtaHash.Joaat("null");

    static readonly uint SlotsMember = GtaHash.Joaat("slots"), OptionsMember = GtaHash.Joaat("options"), ModMember = GtaHash.Joaat("mod");
    const int NameAt = 8;

    /// <summary>The vehicle's file without the parts <paramref name="hanging"/> its generators include (see the remarks).</summary>
    public static (byte[] Data, ulong Flags) Trim(byte[] data, ulong flags, string name, Gta6VehicleMetadata.Gta6CommonMods common, IReadOnlySet<uint> hanging, List<string>? log)
    {
        var pso = Gta6Pso.LoadResource(data, flags);
        if (pso.Struct(Gta6VehicleInfo.PresetType)?.Members.FirstOrDefault(m => m.NameHash == Gta6VehicleMetadata.IncludesMember) is not { } includes)
            return (data, flags);
        data = (byte[])data.Clone();
        var copier = new Copier(pso, common, hanging, name);
        int removed = 0, replaced = 0, named = 0;
        foreach (var (_, block, offset) in Gta6VehicleInfo.RootItems(pso).Where(i => i.Type == Gta6VehicleInfo.PresetType))
        {
            long header = pso.Blocks[block - 1].Offset + offset + includes.Offset;
            var (count, pointer) = Gta6VehicleInfo.ArrayHeader(data, header, includes.Type);
            if (count == 0 || pso.Resolve(pointer) is not { } at)
                continue;
            var list = data.AsSpan(pso.Blocks[at.Block - 1].Offset + at.Offset, checked((int)count * 4));
            var names = new uint[count];
            for (int i = 0; i < count; i++)
                names[i] = BinaryPrimitives.ReadUInt32LittleEndian(list[(i * 4)..]);
            var kept = new List<uint>();
            foreach (uint generator in names)
            {
                uint? own = copier.Own(generator, log);
                if (own == null)
                    removed++;
                else
                    kept.Add(own.Value);
                if (own != null && own != generator)
                    replaced++;
            }
            for (int i = 0; i < count; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(list[(i * 4)..], i < kept.Count ? kept[i] : 0);
            Gta6VehicleInfo.SetArrayCount(data, header, includes.Type, (uint)kept.Count);
        }
        foreach (var field in Names(Gta6Pso.LoadResource(data, flags)))
        {
            var at = data.AsSpan(pso.Blocks[field.Block - 1].Offset + field.At);
            uint generator = BinaryPrimitives.ReadUInt32LittleEndian(at);
            if (copier.Own(generator, log, place: true) is not uint own || own == generator)
                continue;
            BinaryPrimitives.WriteUInt32LittleEndian(at, own);
            named++;
        }
        if (removed + replaced + named > 0)
            log?.Add($"{name}: shared parts hanging from the donor's bones: {removed} includes of common spawn generators taken out ({Listed(copier.Gone)}), " +
                $"{replaced} and {named} other names of them now name a copy of its own without them ({Listed(copier.Copies.Keys)}).");
        return copier.Copies.Count == 0 ? (data, flags) : copier.AddTo(data, flags);

        static string Listed(IEnumerable<uint> generators) => string.Join(" ", generators.Order().Select(g => g.ToString("X8"))) is { Length: > 0 } text ? text : "none";
    }

    /// <summary>
    /// The common metadata's mods a vehicle's configs and spawn generators can bring, through every generator they name.
    /// </summary>
    public static HashSet<uint> Spawned(byte[] data, ulong flags, Gta6VehicleMetadata.Gta6CommonMods common)
    {
        var pso = Gta6Pso.LoadResource(data, flags);
        var mods = new HashSet<uint>();
        var seen = new HashSet<uint>();
        var left = new Stack<uint>(Names(pso).Select(f => BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(f.Block)[f.At..])));
        while (left.TryPop(out uint name))
        {
            if (common.SlotOf.ContainsKey(name))
                mods.Add(name);
            if (!common.Generators.TryGetValue(name, out var generator) || !seen.Add(name))
                continue;
            foreach (uint next in generator.Options.SelectMany(o => o).Concat(generator.Includes).Concat(generator.Named))
                left.Push(next);
        }
        return mods;
    }

    // The names a file's configs and spawn generators hold, their slots and options among them.
    static IEnumerable<Gta6PsoField> Names(Gta6Pso pso)
    {
        var owners = new HashSet<uint> { Gta6VehicleInfo.ConfigType, Gta6VehicleInfo.PresetType };
        if (pso.Struct(Gta6VehicleInfo.PresetType)?.Members.FirstOrDefault(m => m.NameHash == SlotsMember) is { } slots && pso.Struct(Gta6Pso.Element(slots).Extra) is { } slot)
        {
            owners.Add(slot.Hash);
            if (slot.Members.FirstOrDefault(m => m.NameHash == OptionsMember) is { } options)
                owners.Add(Gta6Pso.Element(options).Extra);
        }
        return Gta6PsoFields.Of(pso).Where(f => f.Type is Gta6PsoType.StringHash or Gta6PsoType.PartialStringHash && owners.Contains(f.Member.Owner.Hash));
    }

    // Copies items of the common metadata, with all their arrays, into the addon's file.
    sealed class Copier(Gta6Pso target, Gta6VehicleMetadata.Gta6CommonMods common, IReadOnlySet<uint> hanging, string name)
    {
        readonly Gta6Pso source = common.Source;
        readonly Gta6PsoStruct info = common.Source.Struct(Gta6VehicleInfo.PresetType)!;
        readonly HashSet<uint> brings = Bringing(common, hanging);
        readonly SortedDictionary<int, (int Start, int Alignment, List<byte> Bytes)> added = [];
        readonly List<(int Block, int Offset)> items = [];
        readonly HashSet<uint> failed = [];
        readonly HashSet<uint> taken = [.. Gta6VehicleInfo.ItemNames(target).Where(i => !i.Wide).Select(i => (uint)i.Name)];

        /// <summary>The generators copied: the common one's name to the copy's.</summary>
        public Dictionary<uint, uint> Copies { get; } = [];
        /// <summary>Those that brought nothing else.</summary>
        public HashSet<uint> Gone { get; } = [];

        /// <summary>
        /// What a name of <paramref name="generator"/> becomes: itself, the name of a copy, or null when nothing would be left of
        /// it (not where its <paramref name="place"/> in a list counts: a copy, too).
        /// </summary>
        public uint? Own(uint generator, List<string>? log, bool place = false)
        {
            if (failed.Contains(generator) || !brings.Contains(generator))
                return generator;
            if (Copies.TryGetValue(generator, out uint copy))
                return copy;
            if (!place && OnlyHangs(generator, []))
            {
                Gone.Add(generator);
                return null;
            }
            try
            {
                return Copy(generator, log);
            }
            catch (NotSupportedException e)
            {
                failed.Add(generator);
                log?.Add($"{name}: spawn generator {generator:X8} stays the common one, with its shared parts: {e.Message}");
                return generator;
            }
        }

        // The common generators with a hanging part, or naming (at any depth, in a circle or not) one with it.
        static HashSet<uint> Bringing(Gta6VehicleMetadata.Gta6CommonMods common, IReadOnlySet<uint> hanging)
        {
            var namedBy = common.Generators.SelectMany(g => g.Value.Includes.Concat(g.Value.Named).Select(name => (name, g.Key))).ToLookup(n => n.name, n => n.Key);
            var found = common.Generators.Where(g => g.Value.Options.Any(s => s.Any(hanging.Contains))).Select(g => g.Key).ToHashSet();
            var left = new Stack<uint>(found);
            while (left.TryPop(out uint generator))
                foreach (uint by in namedBy[generator].Where(found.Add))
                    left.Push(by);
            return found;
        }

        bool OnlyHangs(uint generator, HashSet<uint> path)
        {
            if (!brings.Contains(generator) || common.Generators[generator] is not { Named.Count: 0 } g || !path.Add(generator))
                return false;
            bool result = g.Options.All(s => s.Any(hanging.Contains) && s.All(m => m == 0 || m == NoMod || hanging.Contains(m))) && g.Includes.All(i => OnlyHangs(i, path));
            path.Remove(generator);
            return result;
        }

        // All or nothing: a generator this one names may name it back (in a circle), so with this one its copies go too.
        uint Copy(uint generator, List<string>? log)
        {
            var before = (Copies: Copies.ToList(), Gone: Gone.ToList(), Taken: taken.ToList(), Items: items.Count, Added: added.ToDictionary(a => a.Key, a => a.Value.Bytes.Count));
            uint fresh = GtaHash.Joaat(Gta6VehicleInfo.OwnName(name, generator));
            while (fresh == 0 || common.Generators.ContainsKey(fresh) || !taken.Add(fresh))
                fresh++;
            Copies[generator] = fresh;
            try
            {
                var (block, offset) = (common.Generators[generator].Block, common.Generators[generator].Offset);
                var bytes = source.Block(block).Slice(offset, info.Size).ToArray();
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(NameAt), fresh);
                Members(bytes, 0, info, log);
                items.Add(Add(info.Hash, bytes, info.Alignment));
                return fresh;
            }
            catch
            {
                Copies.Clear();
                foreach (var (common, copy) in before.Copies)
                    Copies.Add(common, copy);
                Gone.IntersectWith(before.Gone);
                taken.IntersectWith(before.Taken);
                items.RemoveRange(before.Items, items.Count - before.Items);
                foreach (var (block, end) in added.ToList())
                    if (before.Added.TryGetValue(block, out int length))
                        end.Bytes.RemoveRange(length, end.Bytes.Count - length);
                    else
                        added.Remove(block);
                throw;
            }
        }

        // What a copied structure points to, copied after it.
        void Members(byte[] bytes, int at, Gta6PsoStruct type, List<string>? log)
        {
            foreach (var member in type.Members)
                Value(bytes, at + member.Offset, member, log);
        }

        void Value(byte[] bytes, int at, Gta6PsoMember member, List<string>? log)
        {
            switch (member.Type)
            {
                case Gta6PsoType.Struct:
                    Members(bytes, at, source.Struct(member.Extra) ?? throw new NotSupportedException($"structure {member.Extra:X8} is unknown."), log);
                    break;
                case Gta6PsoType.AtArray or Gta6PsoType.AtArrayLarge or Gta6PsoType.AtArray32 or Gta6PsoType.AtArray32Owned:
                    Array(bytes, at, member, log);
                    break;
                case Gta6PsoType.NamespacedHash64 when member.Subtype == 1 && BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(at)) is var key and not 0:
                    BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(at), Rpf9Names.Hash($"{name}/{key:x16}"));
                    break;
                // The slot stays whatever its options: their places are what the slot's other lists give.
                case Gta6PsoType.StringHash or Gta6PsoType.PartialStringHash when member.NameHash == ModMember && hanging.Contains(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at))):
                    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at), NoMod);
                    break;
                case Gta6PsoType.StringHash or Gta6PsoType.PartialStringHash when Own(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at)), log, place: true) is uint own:
                    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at), own);
                    break;
                case Gta6PsoType.Pointer or Gta6PsoType.OwnedPointer or Gta6PsoType.StringPointer or Gta6PsoType.AtString or Gta6PsoType.PointerWithCounter or Gta6PsoType.AtBitset
                    or Gta6PsoType.BinaryMap or Gta6PsoType.OpenHashMap or Gta6PsoType.SwissMap or Gta6PsoType.SmallSet or Gta6PsoType.SwissSet
                    or Gta6PsoType.ArrayMember or Gta6PsoType.AtFixedArray or Gta6PsoType.AtRangeArray:
                    if (bytes.AsSpan(at, source.SizeOf(member)).IndexOfAnyExcept((byte)0) >= 0)
                        throw new NotSupportedException($"its member {member.NameHash:X8} ({member.Type}) can't be copied.");
                    break;
            }
        }

        void Array(byte[] bytes, int at, Gta6PsoMember member, List<string>? log)
        {
            var (count, pointer) = Gta6VehicleInfo.ArrayHeader(bytes, at, member.Type);
            if (count == 0 || source.Resolve(pointer) is not { } from)
            {
                bytes.AsSpan(at, source.SizeOf(member)).Clear();
                return;
            }
            var element = Gta6Pso.Element(member);
            int size = source.SizeOf(element);
            var values = source.Block(from.Block).Slice(from.Offset, checked((int)count * size)).ToArray();
            if (member.NameHash == Gta6VehicleMetadata.IncludesMember && member.Owner.Hash == Gta6VehicleInfo.PresetType)
            {
                values = [.. Enumerable.Range(0, (int)count).Select(i => Own(BinaryPrimitives.ReadUInt32LittleEndian(values.AsSpan(i * 4)), log)).OfType<uint>().SelectMany(BitConverter.GetBytes)];
                count = (uint)values.Length / 4;
                if (count == 0)
                {
                    bytes.AsSpan(at, source.SizeOf(member)).Clear();
                    return;
                }
            }
            else
                for (int i = 0; i < count; i++)
                    Value(values, i * size, element, log);
            var place = Add(source.Blocks[from.Block - 1].TypeHash, values, element.Type == Gta6PsoType.Struct ? source.Struct(element.Extra)!.Alignment : 8);
            Gta6VehicleInfo.SetArray(bytes, at, member.Type, count, place.Block, place.Offset);
        }

        // Bytes for the end of the target's block of a type, and where they will lie.
        (int Block, int Offset) Add(uint type, byte[] bytes, int alignment)
        {
            int block = 1 + Enumerable.Range(0, target.Blocks.Count).FirstOrDefault(b => target.Blocks[b].TypeHash == type, -1);
            if (block == 0)
                throw new NotSupportedException($"the vehicle's file has no block of type {type:X8}.");
            alignment = Math.Max(8, alignment);
            if (!added.TryGetValue(block, out var end))
                added[block] = end = (Align(target.Blocks[block - 1].Length, alignment), alignment, []);
            while ((end.Start + end.Bytes.Count) % alignment != 0)
                end.Bytes.Add(0);
            int offset = end.Start + end.Bytes.Count;
            end.Bytes.AddRange(bytes);
            return (block, offset);
        }

        static int Align(int value, int alignment) => (value + alignment - 1) / alignment * alignment;

        /// <summary>The file with the copies in it, in a root list of its own.</summary>
        public (byte[] Data, ulong Flags) AddTo(byte[] data, ulong flags)
        {
            var root = target.Blocks[target.RootIndex - 1];
            var member = target.Struct(root.TypeHash)!.Members.First(m => m.Type is Gta6PsoType.AtArray32 or Gta6PsoType.AtArray32Owned);
            var (count, pointer) = Gta6VehicleInfo.ArrayHeader(data, root.Offset + member.Offset, member.Type);
            var at = target.Resolve(pointer)!.Value;
            var list = target.Block(at.Block).Slice(at.Offset, checked((int)count * 8)).ToArray();
            ulong owned = BinaryPrimitives.ReadUInt64LittleEndian(list) & 1UL << 63;
            byte[] pointers = [.. list, .. items.SelectMany(i => BitConverter.GetBytes(owned | (ulong)i.Offset << 20 | (uint)i.Block))];
            var place = Add(target.Blocks[at.Block - 1].TypeHash, pointers, 8);
            Gta6VehicleInfo.SetArray(data, root.Offset + member.Offset, member.Type, count + (uint)items.Count, place.Block, place.Offset);
            foreach (var (block, (start, alignment, bytes)) in added)
            {
                (data, flags, int placed) = Gta6Pso.AppendToResourceBlock(data, flags, block, bytes.ToArray(), alignment);
                if (placed != start)
                    throw new InvalidDataException($"{name}: block {block} of the vehicle's file grew at {placed}, not at {start}.");
            }
            if (Gta6VehicleInfo.RootItems(Gta6Pso.LoadResource(data, flags)).Count != count + items.Count)
                throw new InvalidDataException($"{name}: the spawn generators added to the vehicle's file don't read back.");
            return (data, flags);
        }
    }
}
