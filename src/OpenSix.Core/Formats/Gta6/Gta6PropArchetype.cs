using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>What a new model's archetype says of it. A movable one falls and is pushed; others stay where they are put.</summary>
sealed record Gta6PropModel(string Name, Vector3 Minimum, Vector3 Maximum, float DrawDistance, bool Movable = false);

/// <summary>Clones base prop archetypes out of a stock CMapTypes resource.</summary>
static class Gta6PropArchetype
{
    const uint MapTypes = 0xD98BB561, BaseArchetype = 0x82D6FC83;
    const uint Archetypes = 0x018A3B1B, Name = 0xE6E17F14, AssetName = 0x9A77C7C5;
    const uint Name64 = 0x8BFB6095, DrawableAssetName = 0x99D56B7B, FragmentAssetName = 0xD76AC020;
    const uint PhysicsDictionary = 0xD3C717FC, Guid = 0x9A7B6E6D, Id = 0x1B60404D;
    const uint Extensions = 0xF17E7F28;
    // Named like the drawable in every stock prop read; likely the texture dictionary.
    const uint TextureDictionary = 0x66D9CB52;
    // The game's movable props have this bit in both flags fields and nearly all this kind; its fixed ones have neither.
    const uint MovableFlag = 0x20000, FlagsCopy = 0xC067A638, Mobility = 0x07D164A8, MovableKind = 3;
    static readonly uint Flags = GtaHash.JoaatCaseSensitive("flags");
    static readonly uint DrawDistance = GtaHash.JoaatCaseSensitive("lodDist"), TextureDistance = GtaHash.JoaatCaseSensitive("hdTextureDist"),
        BoxMinimum = GtaHash.JoaatCaseSensitive("bbMin"), BoxMaximum = GtaHash.JoaatCaseSensitive("bbMax"),
        SphereCentre = GtaHash.JoaatCaseSensitive("bsCentre"), SphereRadius = GtaHash.JoaatCaseSensitive("bsRadius");

    internal static Gta6Pso Load(byte[] data, ulong flags)
    {
        var pso = Gta6Pso.LoadResource(data, flags);
        if (pso.Blocks[pso.RootIndex - 1].TypeHash != MapTypes)
            throw new InvalidDataException("The .ztyp resource must have a CMapTypes root.");
        return pso;
    }

    /// <summary>Extends a stock dictionary already loaded by the game with one independently named base archetype.</summary>
    internal static (byte[] Data, ulong Flags) Append(byte[] data, ulong flags, string donor, string name) => Append(data, flags, donor, [(name, null)]);

    /// <summary>Extends a stock dictionary with an archetype for each of <paramref name="models"/>, a drawable with its own bounds.</summary>
    internal static (byte[] Data, ulong Flags) Append(byte[] data, ulong flags, string donor, IReadOnlyList<Gta6PropModel> models) =>
        Append(data, flags, donor, [.. models.Select(model => (model.Name, (Gta6PropModel?)model))]);

    static (byte[] Data, ulong Flags) Append(byte[] data, ulong flags, string donor, IReadOnlyList<(string Name, Gta6PropModel? Model)> additions)
    {
        var archetypes = new Dictionary(data, flags);
        var pso = archetypes.Pso;
        var baseType = archetypes.BaseType;
        foreach (var (name, _) in additions)
            if (archetypes.Contains(name))
                throw new InvalidDataException($"The stock dictionary already contains '{name}' or a colliding archetype.");
        int donorIndex = archetypes.Find(donor);
        if (donorIndex < 0)
            throw new InvalidDataException($"The .ztyp template has no supported base archetype named '{donor}'.");
        ulong donorPointer = archetypes.Pointer(donorIndex);
        var (block, offset) = archetypes.Place(donorIndex);
        // Each record on the type's alignment, so one block grows once by all of them.
        int stride = (baseType.Size + baseType.Alignment - 1) / baseType.Alignment * baseType.Alignment;
        var records = new byte[stride * additions.Count];
        for (int i = 0; i < additions.Count; i++)
        {
            var record = records.AsSpan(i * stride, baseType.Size);
            pso.Block(block).Slice(offset, baseType.Size).CopyTo(record);
            Rename(baseType, record, donor, additions[i].Name);
            if (additions[i].Model is { } model)
                Describe(baseType, record, model);
        }

        var grown = Gta6Pso.AppendToResourceBlock(data, flags, block, records, baseType.Alignment);
        byte[] pointers = [.. archetypes.Pointers, .. new byte[additions.Count * sizeof(ulong)]];
        for (int i = 0; i < additions.Count; i++)
            BinaryPrimitives.WriteUInt64LittleEndian(pointers.AsSpan((archetypes.Count + i) * sizeof(ulong)),
                (donorPointer & (1UL << 63)) | ((ulong)(grown.At + i * stride) << 20) | (uint)block);
        var result = Gta6Pso.AppendToResourceBlock(grown.Data, grown.Flags, archetypes.ListBlock, pointers, sizeof(ulong));
        var updated = Load(result.Data, result.Flags);
        var header = result.Data.AsSpan(updated.Blocks[updated.RootIndex - 1].Offset + archetypes.ArrayOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(header, (archetypes.ListPointer & (1UL << 63)) | ((ulong)result.At << 20) | (uint)archetypes.ListBlock);
        BinaryPrimitives.WriteUInt16LittleEndian(header[8..], (ushort)(archetypes.Count + additions.Count));
        BinaryPrimitives.WriteUInt16LittleEndian(header[10..], (ushort)(archetypes.Count + additions.Count));
        return OneChunk(result.Data, result.Flags);
    }

    // The system section filled up to one memory chunk (a multiple of 64 KB), which the entry's chunk list always has room for.
    static (byte[] Data, ulong Flags) OneChunk(byte[] data, ulong flags)
    {
        const int Chunk = 0x10000, SizeMask = 0x0FFF_FFF0;
        int size = (int)(flags & SizeMask), filled = (size + Chunk - 1) / Chunk * Chunk;
        if (Rpf9Archive.ResourceChunks(size).Count <= 1)
            return (data, flags);
        var output = new byte[data.Length + filled - size];
        data.AsSpan(0, size).CopyTo(output);
        data.AsSpan(size).CopyTo(output.AsSpan(filled));
        output[new Gta6Resource(data, flags).PointerAt(0x08) + 8] = 1;
        return (output, (flags & ~(ulong)SizeMask) | (uint)filled);
    }

    /// <summary>The names of a dictionary's archetypes, whatever their types: joaat and path hashes, 0 for one an archetype hasn't.</summary>
    internal static (uint Name, ulong LongName)[] Names(byte[] data, ulong flags) => new Dictionary(data, flags).Names;

    // The archetype list of a dictionary and its base archetypes.
    sealed class Dictionary
    {
        readonly List<(Gta6PsoStruct? Type, int Block, int Offset, uint Name, ulong LongName)> items = [];

        public Gta6Pso Pso { get; }
        /// <summary>The layout of a plain archetype; a dictionary with only other types has none.</summary>
        public Gta6PsoStruct BaseType => Pso.Struct(BaseArchetype) ?? throw new InvalidDataException("The dictionary has no base archetype layout.");
        public int ArrayOffset { get; }
        public ulong ListPointer { get; }
        public int ListBlock { get; }
        public byte[] Pointers { get; }
        public int Count => items.Count;

        public Dictionary(byte[] data, ulong flags)
        {
            Pso = Load(data, flags);
            var mapType = Pso.Struct(MapTypes) ?? throw new InvalidDataException("The dictionary has no CMapTypes layout.");
            ArrayOffset = Offset(mapType, Archetypes, Gta6PsoType.AtArray);
            var header = Pso.Block(Pso.RootIndex).Slice(ArrayOffset, 16);
            int count = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
            ListPointer = BinaryPrimitives.ReadUInt64LittleEndian(header);
            Pointers = [];
            if (count == 0)
                return;
            if (count == ushort.MaxValue || Pso.Resolve(ListPointer) is not { } list)
                throw new InvalidDataException("The stock archetype array cannot be extended.");
            ListBlock = list.Block;
            Pointers = Pso.Block(list.Block).Slice(list.Offset, count * sizeof(ulong)).ToArray();
            for (int index = 0; index < count; index++)
            {
                if (Pso.Resolve(Pointer(index)) is not { } target || Pso.Struct(Pso.Blocks[target.Block - 1].TypeHash) is not { } type)
                {
                    items.Add((null, 0, 0, 0, 0));
                    continue;
                }
                var record = Pso.Block(target.Block).Slice(target.Offset, type.Size);
                var shortName = type.Members.FirstOrDefault(member => member.NameHash == Name && member.Type == Gta6PsoType.StringHash);
                var longName = type.Members.FirstOrDefault(member => member.NameHash == Name64 && member.Type == Gta6PsoType.NamespacedHash64);
                items.Add((type, target.Block, target.Offset,
                    shortName == null ? 0 : BinaryPrimitives.ReadUInt32LittleEndian(record[shortName.Offset..]),
                    longName == null ? 0 : BinaryPrimitives.ReadUInt64LittleEndian(record[longName.Offset..])));
            }
        }

        public ulong Pointer(int index) => BinaryPrimitives.ReadUInt64LittleEndian(Pointers.AsSpan(index * sizeof(ulong)));
        public (int Block, int Offset) Place(int index) => (items[index].Block, items[index].Offset);
        public bool Contains(string name) => items.Any(item => item.Type != null && (item.Name == GtaHash.Joaat(name) || item.LongName == Rpf9Names.Hash(name)));
        public (uint Name, ulong LongName)[] Names => [.. items.Where(item => item.Type != null).Select(item => (item.Name, item.LongName))];
        public int Find(string name) => items.FindIndex(item => item.Type?.Hash == BaseArchetype && item.Name == GtaHash.Joaat(name) && item.LongName == Rpf9Names.Hash(name));
    }

    // Makes a copy of the donor's record an archetype of its own.
    static void Rename(Gta6PsoStruct type, Span<byte> record, string donor, string name)
    {
        uint hash = GtaHash.Joaat(name);
        ulong hash64 = Rpf9Names.Hash(name);
        foreach (var member in type.Members)
        {
            // An addon owns its archetype. Do not share the stock object's owned extension objects.
            if (member.NameHash == Extensions && member.Type == Gta6PsoType.AtArray)
                record.Slice(member.Offset, 16).Clear();
            else if ((member.Type is Gta6PsoType.Pointer or Gta6PsoType.OwnedPointer or Gta6PsoType.AtArray) &&
                BinaryPrimitives.ReadUInt64LittleEndian(record[member.Offset..]) != 0)
                throw new InvalidDataException($"'{donor}' references extended archetype data. Choose a base donor without extensions.");
        }
        BinaryPrimitives.WriteUInt32LittleEndian(record[Offset(type, Name, Gta6PsoType.StringHash)..], hash);
        BinaryPrimitives.WriteUInt32LittleEndian(record[Offset(type, AssetName, Gta6PsoType.StringHash)..], hash);
        BinaryPrimitives.WriteUInt64LittleEndian(record[Offset(type, Name64, Gta6PsoType.NamespacedHash64)..], hash64);
        // Fragments and drawables resolve through different fields. Preserve the donor's asset kind.
        bool hasFragment = false;
        foreach (var binding in type.Members.Where(member =>
            (member.NameHash is DrawableAssetName or FragmentAssetName) && member.Type == Gta6PsoType.NamespacedHash64))
        {
            var field = record[binding.Offset..];
            if (BinaryPrimitives.ReadUInt64LittleEndian(field) == 0)
                continue;
            BinaryPrimitives.WriteUInt64LittleEndian(field, hash64);
            hasFragment |= binding.NameHash == FragmentAssetName;
        }
        var physics = type.Members.FirstOrDefault(member =>
            member.NameHash == PhysicsDictionary && member.Type == Gta6PsoType.StringHash);
        if (hasFragment && physics != null)
        {
            var field = record[physics.Offset..];
            if (BinaryPrimitives.ReadUInt32LittleEndian(field) == GtaHash.Joaat(donor))
                BinaryPrimitives.WriteUInt32LittleEndian(field, hash);
        }
        var guid = type.Members.FirstOrDefault(member => member.NameHash == Guid && member.Type == Gta6PsoType.U64);
        if (guid != null)
        {
            var field = record[guid.Offset..];
            ulong donorGuid = BinaryPrimitives.ReadUInt64LittleEndian(field);
            if (donorGuid != 0)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(field, hash64);
                var id = type.Members.FirstOrDefault(member => member.NameHash == Id && member.Type == Gta6PsoType.UInt64Id);
                if (id != null && BinaryPrimitives.ReadUInt64LittleEndian(record[id.Offset..]) == donorGuid)
                    BinaryPrimitives.WriteUInt64LittleEndian(record[id.Offset..], hash64);
            }
        }
    }

    // The model's bounds and distances, and its own name for its collision and textures.
    static void Describe(Gta6PsoStruct type, Span<byte> record, Gta6PropModel model)
    {
        var centre = (model.Minimum + model.Maximum) / 2;
        float radius = Vector3.Distance(model.Minimum, model.Maximum) / 2;
        void Vector(Span<byte> data, uint name, Vector3 value)
        {
            var field = data[type.Members.Single(member => member.NameHash == name).Offset..];
            BinaryPrimitives.WriteSingleLittleEndian(field, value.X);
            BinaryPrimitives.WriteSingleLittleEndian(field[4..], value.Y);
            BinaryPrimitives.WriteSingleLittleEndian(field[8..], value.Z);
        }
        Vector(record, BoxMinimum, model.Minimum);
        Vector(record, BoxMaximum, model.Maximum);
        Vector(record, SphereCentre, centre);
        BinaryPrimitives.WriteSingleLittleEndian(record[Offset(type, SphereRadius, Gta6PsoType.Float)..], radius);
        BinaryPrimitives.WriteSingleLittleEndian(record[Offset(type, DrawDistance, Gta6PsoType.Float)..], model.DrawDistance);
        BinaryPrimitives.WriteSingleLittleEndian(record[Offset(type, TextureDistance, Gta6PsoType.Float)..], model.DrawDistance / 3);
        foreach (var member in type.Members.Where(member => member.NameHash is PhysicsDictionary or TextureDictionary))
            if (member.Type == Gta6PsoType.NamespacedHash64)
                BinaryPrimitives.WriteUInt64LittleEndian(record[member.Offset..], Rpf9Names.Hash(model.Name));
            else
                BinaryPrimitives.WriteUInt32LittleEndian(record[member.Offset..], GtaHash.Joaat(model.Name));
        if (!model.Movable)
            return;
        foreach (var member in type.Members.Where(member => member.NameHash == Flags || member.NameHash == FlagsCopy))
        {
            var field = record[member.Offset..];
            BinaryPrimitives.WriteUInt32LittleEndian(field, BinaryPrimitives.ReadUInt32LittleEndian(field) | MovableFlag);
        }
        BinaryPrimitives.WriteUInt32LittleEndian(record[Offset(type, Mobility, Gta6PsoType.Enum32)..], MovableKind);
    }

    static int Offset(Gta6PsoStruct type, uint name, Gta6PsoType kind) =>
        type.Members.Single(member => member.NameHash == name && member.Type == kind).Offset;
}
