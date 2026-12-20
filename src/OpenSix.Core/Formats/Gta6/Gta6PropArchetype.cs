using System.Buffers.Binary;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>Clones a base prop archetype out of a stock CMapTypes resource.</summary>
static class Gta6PropArchetype
{
    const uint MapTypes = 0xD98BB561, BaseArchetype = 0x82D6FC83;
    const uint Archetypes = 0x018A3B1B, Name = 0xE6E17F14, AssetName = 0x9A77C7C5;
    const uint Name64 = 0x8BFB6095, DrawableAssetName = 0x99D56B7B, FragmentAssetName = 0xD76AC020;
    const uint PhysicsDictionary = 0xD3C717FC, Guid = 0x9A7B6E6D, Id = 0x1B60404D;
    const uint Extensions = 0xF17E7F28;

    internal static Gta6Pso Load(byte[] data, ulong flags)
    {
        var pso = Gta6Pso.LoadResource(data, flags);
        if (pso.Blocks[pso.RootIndex - 1].TypeHash != MapTypes)
            throw new InvalidDataException("The .ztyp resource must have a CMapTypes root.");
        return pso;
    }

    /// <summary>Extends a stock dictionary already loaded by the game with one independently named base archetype.</summary>
    internal static (byte[] Data, ulong Flags) Append(byte[] data, ulong flags, string donor, string name)
    {
        var pso = Load(data, flags);
        var mapType = pso.Struct(MapTypes) ?? throw new InvalidDataException("The dictionary has no CMapTypes layout.");
        var baseType = pso.Struct(BaseArchetype) ?? throw new InvalidDataException("The dictionary has no base archetype layout.");
        int arrayOffset = Offset(mapType, Archetypes, Gta6PsoType.AtArray);
        int name32 = Offset(baseType, Name, Gta6PsoType.StringHash);
        int name64 = Offset(baseType, Name64, Gta6PsoType.NamespacedHash64);
        var header = pso.Block(pso.RootIndex).Slice(arrayOffset, 16);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
        ulong listPointer = BinaryPrimitives.ReadUInt64LittleEndian(header);
        if (count == 0 || count == ushort.MaxValue || pso.Resolve(listPointer) is not { } list)
            throw new InvalidDataException("The stock archetype array cannot be extended.");
        var pointers = pso.Block(list.Block).Slice(list.Offset, count * sizeof(ulong));
        uint hash = GtaHash.Joaat(name), donorHash = GtaHash.Joaat(donor);
        ulong hash64 = Rpf9Names.Hash(name), donorHash64 = Rpf9Names.Hash(donor);
        ulong donorPointer = 0;
        for (int index = 0; index < count; index++)
        {
            ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(pointers[(index * sizeof(ulong))..]);
            if (pso.Resolve(pointer) is not { } target || pso.Struct(pso.Blocks[target.Block - 1].TypeHash) is not { } itemType)
                continue;
            var record = pso.Block(target.Block).Slice(target.Offset, itemType.Size);
            var shortName = itemType.Members.FirstOrDefault(member => member.NameHash == Name && member.Type == Gta6PsoType.StringHash);
            var longName = itemType.Members.FirstOrDefault(member => member.NameHash == Name64 && member.Type == Gta6PsoType.NamespacedHash64);
            uint current32 = shortName == null ? 0 : BinaryPrimitives.ReadUInt32LittleEndian(record[shortName.Offset..]);
            ulong current64 = longName == null ? 0 : BinaryPrimitives.ReadUInt64LittleEndian(record[longName.Offset..]);
            if ((shortName != null && current32 == hash) || (longName != null && current64 == hash64))
                throw new InvalidDataException($"The stock dictionary already contains '{name}' or a colliding archetype.");
            if (itemType.Hash == BaseArchetype && current32 == donorHash && current64 == donorHash64)
                donorPointer = pointer;
        }
        if (pso.Resolve(donorPointer) is not { } donorRecord)
            throw new InvalidDataException($"The .ztyp template has no supported base archetype named '{donor}'.");

        byte[] appendedRecord = pso.Block(donorRecord.Block).Slice(donorRecord.Offset, baseType.Size).ToArray();
        foreach (var member in baseType.Members)
        {
            // An addon owns its archetype. Do not share the stock object's owned extension objects.
            if (member.NameHash == Extensions && member.Type == Gta6PsoType.AtArray)
                appendedRecord.AsSpan(member.Offset, 16).Clear();
            else if ((member.Type is Gta6PsoType.Pointer or Gta6PsoType.OwnedPointer or Gta6PsoType.AtArray) &&
                BinaryPrimitives.ReadUInt64LittleEndian(appendedRecord.AsSpan(member.Offset)) != 0)
                throw new InvalidDataException($"'{donor}' references extended archetype data. Choose a base donor without extensions.");
        }
        BinaryPrimitives.WriteUInt32LittleEndian(appendedRecord.AsSpan(name32), hash);
        BinaryPrimitives.WriteUInt32LittleEndian(appendedRecord.AsSpan(Offset(baseType, AssetName, Gta6PsoType.StringHash)), hash);
        BinaryPrimitives.WriteUInt64LittleEndian(appendedRecord.AsSpan(name64), hash64);
        // Fragments and drawables resolve through different fields. Preserve the donor's asset kind.
        bool hasFragment = false;
        foreach (var binding in baseType.Members.Where(member =>
            (member.NameHash is DrawableAssetName or FragmentAssetName) && member.Type == Gta6PsoType.NamespacedHash64))
        {
            var field = appendedRecord.AsSpan(binding.Offset);
            if (BinaryPrimitives.ReadUInt64LittleEndian(field) == 0)
                continue;
            BinaryPrimitives.WriteUInt64LittleEndian(field, hash64);
            hasFragment |= binding.NameHash == FragmentAssetName;
        }
        var physics = baseType.Members.FirstOrDefault(member =>
            member.NameHash == PhysicsDictionary && member.Type == Gta6PsoType.StringHash);
        if (hasFragment && physics != null)
        {
            var field = appendedRecord.AsSpan(physics.Offset);
            if (BinaryPrimitives.ReadUInt32LittleEndian(field) == donorHash)
                BinaryPrimitives.WriteUInt32LittleEndian(field, hash);
        }
        var guid = baseType.Members.FirstOrDefault(member => member.NameHash == Guid && member.Type == Gta6PsoType.U64);
        if (guid != null)
        {
            var field = appendedRecord.AsSpan(guid.Offset);
            ulong donorGuid = BinaryPrimitives.ReadUInt64LittleEndian(field);
            if (donorGuid != 0)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(field, hash64);
                var id = baseType.Members.FirstOrDefault(member => member.NameHash == Id && member.Type == Gta6PsoType.UInt64Id);
                if (id != null && BinaryPrimitives.ReadUInt64LittleEndian(appendedRecord.AsSpan(id.Offset)) == donorGuid)
                    BinaryPrimitives.WriteUInt64LittleEndian(appendedRecord.AsSpan(id.Offset), hash64);
            }
        }

        var grown = Gta6Pso.AppendToResourceBlock(data, flags, donorRecord.Block, appendedRecord, baseType.Alignment);
        byte[] appendedPointers = new byte[(count + 1) * sizeof(ulong)];
        pointers.CopyTo(appendedPointers);
        BinaryPrimitives.WriteUInt64LittleEndian(appendedPointers.AsSpan(pointers.Length),
            (donorPointer & (1UL << 63)) | ((ulong)grown.At << 20) | (uint)donorRecord.Block);
        var result = Gta6Pso.AppendToResourceBlock(grown.Data, grown.Flags, list.Block, appendedPointers, sizeof(ulong));
        var updated = Load(result.Data, result.Flags);
        var updatedHeader = result.Data.AsSpan(updated.Blocks[updated.RootIndex - 1].Offset + arrayOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(updatedHeader,
            (listPointer & (1UL << 63)) | ((ulong)result.At << 20) | (uint)list.Block);
        BinaryPrimitives.WriteUInt16LittleEndian(updatedHeader[8..], (ushort)(count + 1));
        BinaryPrimitives.WriteUInt16LittleEndian(updatedHeader[10..], (ushort)(count + 1));
        return (result.Data, result.Flags);
    }

    static int Offset(Gta6PsoStruct type, uint name, Gta6PsoType kind) =>
        type.Members.Single(member => member.NameHash == name && member.Type == kind).Offset;
}
