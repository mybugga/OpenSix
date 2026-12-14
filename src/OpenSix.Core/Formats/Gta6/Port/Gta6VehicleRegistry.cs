using System.Buffers.Binary;
using System.Text;
using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// A vehicle class's registry (<c>vehicles_&lt;class&gt;.psin</c> in levels.rpf's <c>vehicles_&lt;class&gt;.rpf</c>): one
/// vehicle record (<see cref="VehicleType"/>: wheel sizes) per vehicle and one fragment archetype
/// (<see cref="ArchetypeType"/>: its body entries, bounds and light table) per body and part. An addon vehicle gets copies
/// of its donor's under its own name, with its own body entry names (<c>&lt;name&gt;_hi</c>, <c>_mid</c>, <c>&lt;name&gt;</c>).
/// </summary>
/// <remarks>
/// PSO data pointers are block-relative (<c>offset &lt;&lt; 20 | block</c>, bit 63 a flag) and blocks follow one another, each
/// padded to 16 bytes, so a block grows by inserting at its end: later blocks move in the file, nothing pointing into them
/// changes. The copies share the donor's other arrays (light rows and map, wheels, ...).
/// </remarks>
public static class Gta6VehicleRegistry
{
    public const uint VehicleType = 0x06B510A2, ArchetypeType = 0x35113883, LodSetType = 0xA73568B2;
    const int NameAt = 0x08, LodSetAt = 0x18, LodNamesAt = 0x08, RootListAt = 0x28;

    public static string EntryPath(string vehicleClass) => $"vehicles_{vehicleClass}.psin";

    /// <summary>The registry with records for each (name, donor); a name already registered is left as it is.</summary>
    public static byte[] AddVehicles(byte[] original, IReadOnlyList<(string Name, string Donor)> vehicles, List<string>? log = null)
    {
        var pso = Gta6Pso.Load(original);
        if (pso.ChecksumValid != true)
            throw new InvalidDataException("The vehicle registry's checksum does not match.");
        int vehicleBlock = BlockOf(pso, VehicleType), archetypeBlock = BlockOf(pso, ArchetypeType), lodBlock = BlockOf(pso, LodSetType);
        int vehicleSize = pso.Structs[VehicleType].Size, archetypeSize = pso.Structs[ArchetypeType].Size, lodSize = pso.Structs[LodSetType].Size;
        var root = pso.Blocks[pso.RootIndex - 1];
        ulong rootList = U64(original, root.Offset + RootListAt + 8);
        int rootListBlock = Block(rootList);
        uint rootCount = U32(original, root.Offset + RootListAt);

        long At(ulong pointer) => pso.Blocks[Block(pointer) - 1].Offset + Offset(pointer);
        int Find(int block, int size, ulong name)
        {
            var b = pso.Blocks[block - 1];
            for (int i = 0; i < b.Length / size; i++)
                if (U64(original, b.Offset + i * size + NameAt) == name)
                    return b.Offset + i * size;
            return -1;
        }

        var growth = new Dictionary<int, List<byte>>();
        List<byte> Grow(int block) => growth.TryGetValue(block, out var bytes) ? bytes : growth[block] = [];
        ulong Place(int block, ReadOnlySpan<byte> bytes, int alignment, ulong flag)
        {
            var list = Grow(block);
            int length = pso.Blocks[block - 1].Length;
            while ((length + list.Count) % alignment != 0)
                list.Add(0);
            ulong pointer = (ulong)(length + list.Count) << 20 | (uint)block | flag;
            list.AddRange(bytes.ToArray());
            return pointer;
        }

        var rootAdditions = new List<ulong>();
        int added = 0;
        foreach (var (rawName, rawDonor) in vehicles)
        {
            string name = rawName.ToLowerInvariant(), donor = rawDonor.ToLowerInvariant();
            if (Find(archetypeBlock, archetypeSize, Rpf9Names.Hash(name)) >= 0)
            {
                log?.Add($"{name} is already in the registry.");
                continue;
            }
            int donorVehicle = Find(vehicleBlock, vehicleSize, Rpf9Names.Hash(donor));
            int donorArchetype = Find(archetypeBlock, archetypeSize, Rpf9Names.Hash(donor));
            if (donorVehicle < 0 || donorArchetype < 0)
                throw new InvalidOperationException($"{donor} has no vehicle record and archetype in this registry.");

            // Body entry names: the donor's with the donor's name swapped for the addon's.
            ulong donorLod = U64(original, donorArchetype + LodSetAt);
            long lodAt = At(donorLod);
            uint lodCount = U32(original, lodAt + LodNamesAt);
            ulong donorNames = U64(original, lodAt + LodNamesAt + 8);
            var entryNames = DonorEntryNames(donor, lodCount, U64s(original, At(donorNames), (int)lodCount));
            var names = new byte[lodCount * 8];
            for (int i = 0; i < lodCount; i++)
                BinaryPrimitives.WriteUInt64LittleEndian(names.AsSpan(i * 8), Rpf9Names.Hash(name + entryNames[i]));
            ulong namesPointer = Place(Block(donorNames), names, 8, donorNames & Flag);

            var lod = original.AsSpan((int)lodAt, lodSize).ToArray();
            BinaryPrimitives.WriteUInt64LittleEndian(lod.AsSpan(LodNamesAt + 8), namesPointer);
            ulong lodPointer = Place(lodBlock, lod, 8, donorLod & Flag);

            var archetype = original.AsSpan(donorArchetype, archetypeSize).ToArray();
            BinaryPrimitives.WriteUInt64LittleEndian(archetype.AsSpan(NameAt), Rpf9Names.Hash(name));
            BinaryPrimitives.WriteUInt64LittleEndian(archetype.AsSpan(LodSetAt), lodPointer);
            var vehicle = original.AsSpan(donorVehicle, vehicleSize).ToArray();
            BinaryPrimitives.WriteUInt64LittleEndian(vehicle.AsSpan(NameAt), Rpf9Names.Hash(name));

            ulong flag = U64(original, At(rootList)) & Flag;
            rootAdditions.Add(Place(vehicleBlock, vehicle, pso.Structs[VehicleType].Alignment, flag));
            rootAdditions.Add(Place(archetypeBlock, archetype, pso.Structs[ArchetypeType].Alignment, flag));
            log?.Add($"{name}: vehicle record and archetype copied from {donor}, body entries {string.Join(", ", entryNames.Select(e => name + e))}.");
            added++;
        }
        if (added == 0)
            return original;

        // The root's list grows in place only when it ends its block (it does in the game's registries).
        var list = pso.Blocks[rootListBlock - 1];
        if (Offset(rootList) + rootCount * 8 != list.Length || growth.ContainsKey(rootListBlock))
            throw new InvalidDataException("The registry's root list does not end its block.");
        var listBytes = new byte[rootAdditions.Count * 8];
        for (int i = 0; i < rootAdditions.Count; i++)
            BinaryPrimitives.WriteUInt64LittleEndian(listBytes.AsSpan(i * 8), rootAdditions[i]);
        Grow(rootListBlock).AddRange(listBytes);

        var data = GrowBlocks(original, pso, growth);
        var rebuilt = Gta6Pso.Load(data);
        var newRoot = rebuilt.Blocks[rebuilt.RootIndex - 1];
        uint newCount = checked(rootCount + (uint)rootAdditions.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(newRoot.Offset + RootListAt), newCount);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(newRoot.Offset + RootListAt + 4), newCount);
        Gta6Pso.UpdateChecksum(data);
        Verify(data, vehicles.Select(v => v.Name.ToLowerInvariant()).ToList(), original.Length);
        log?.Add($"Registry: {added} vehicle(s) added, {original.Length:N0} -> {data.Length:N0} bytes.");
        return data;
    }

    // The donor's body entry names as suffixes after its name ("_hi", "_mid", ""), matched by hash.
    static string[] DonorEntryNames(string donor, uint count, ulong[] hashes)
    {
        string[] candidates = ["", "_hi", "_mid", "_lo", "_vlo"];
        return [.. hashes.Select(hash => candidates.FirstOrDefault(suffix => Rpf9Names.Hash(donor + suffix) == hash)
            ?? throw new InvalidDataException($"{donor}'s archetype names a body entry other than {donor}{string.Join("/", candidates)}."))];
    }

    // PSIN rebuilt with the growth appended to each block (each block padded to 16 as before); the chunks after it as they were.
    internal static byte[] GrowBlocks(byte[] original, Gta6Pso pso, Dictionary<int, List<byte>> growth)
    {
        if (Encoding.ASCII.GetString(original, 0, 4) != "PSIN")
            throw new InvalidDataException("The registry does not start with PSIN.");
        int psinEnd = (int)BinaryPrimitives.ReadUInt32BigEndian(original.AsSpan(4));
        int tableEnd = pso.Blocks[0].Offset;
        var output = new List<byte>(original.Length + growth.Values.Sum(g => g.Count + 16));
        output.AddRange(original.AsSpan(0, tableEnd).ToArray());
        for (int b = 1; b <= pso.Blocks.Count; b++)
        {
            var block = pso.Blocks[b - 1];
            output.AddRange(original.AsSpan(block.Offset, block.Length).ToArray());
            int length = block.Length;
            if (growth.TryGetValue(b, out var more))
            {
                output.AddRange(more);
                length += more.Count;
                var entry = output.GetRange(8 + (b - 1) * 16, 16).ToArray();
                BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(4), checked((uint)length));
                for (int i = 0; i < 16; i++)
                    output[8 + (b - 1) * 16 + i] = entry[i];
            }
            // Padding to the next block as the original has it (zeros).
            while (output.Count % 16 != 0)
                output.Add(0);
        }
        int pad = psinEnd - (pso.Blocks[^1].Offset + pso.Blocks[^1].Length + 15 & ~15);
        if (pad < 0 || pad >= 16)
            throw new InvalidDataException("The registry's PSIN does not end after its last block.");
        output.AddRange(new byte[pad]);
        var data = output.ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), checked((uint)data.Length));
        return [.. data, .. original.AsSpan(psinEnd)];
    }

    static void Verify(byte[] data, IReadOnlyList<string> names, int originalLength)
    {
        var pso = Gta6Pso.Load(data);
        if (pso.ChecksumValid != true)
            throw new InvalidDataException("The edited registry's checksum does not verify.");
        var root = pso.Blocks[pso.RootIndex - 1];
        uint count = U32(data, root.Offset + RootListAt);
        ulong list = U64(data, root.Offset + RootListAt + 8);
        var listBlock = pso.Blocks[Block(list) - 1];
        if (Offset(list) + count * 8 != listBlock.Length)
            throw new InvalidDataException("The edited registry's root list does not fit its block.");
        var listed = new HashSet<(uint, ulong)>();
        for (int i = 0; i < count; i++)
        {
            ulong pointer = U64(data, listBlock.Offset + Offset(list) + i * 8);
            var block = pso.Blocks[Block(pointer) - 1];
            listed.Add((block.TypeHash, U64(data, block.Offset + Offset(pointer) + NameAt)));
        }
        foreach (string name in names)
            if (!listed.Contains((VehicleType, Rpf9Names.Hash(name))) || !listed.Contains((ArchetypeType, Rpf9Names.Hash(name))))
                throw new InvalidDataException($"{name}'s records are not listed in the edited registry.");
        if (data.Length <= originalLength)
            throw new InvalidDataException("The edited registry did not grow.");
    }

    static int BlockOf(Gta6Pso pso, uint type)
    {
        int found = -1;
        for (int i = 0; i < pso.Blocks.Count; i++)
            if (pso.Blocks[i].TypeHash == type)
                found = found < 0 ? i + 1 : throw new InvalidDataException($"The registry has more than one block of 0x{type:X8}.");
        return found > 0 ? found : throw new InvalidDataException($"The registry has no block of 0x{type:X8}.");
    }

    const ulong Flag = 1UL << 63;
    static int Block(ulong pointer) => (int)(pointer & 0xFFFFF);
    static long Offset(ulong pointer) => (long)(pointer >> 20 & 0x7FF_FFFF_FFFF);
    static ulong U64(byte[] data, long at) => BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan((int)at));
    static uint U32(byte[] data, long at) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)at));
    static ulong[] U64s(byte[] data, long at, int count) => [.. Enumerable.Range(0, count).Select(i => U64(data, at + i * 8))];
}
