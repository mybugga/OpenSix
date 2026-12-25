using System.Buffers.Binary;
using System.Text;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Adds ped models to GTA VI beside the stock ones (no ped is renamed or replaced), in a copy of packs.rpf edited in
/// place. Archive tables are signed, so no entry can be added; two metadata files that already exist grow a record
/// each instead, which is all the game needs to build the new ped from a donor's assets:
/// <list type="bullet">
/// <item><c>packs/base/data/metapeds.psin</c>: a copy of the donor's 0x180-byte row is appended. Its <c>+0x0</c> is the
/// Murmur64 of the new name (the model hash scripts and CREATE_PED use), <c>+0xC</c> the joaat of the new name, and
/// <c>+0x8</c> the joaat of the ped whose assets it uses (its <c>.zkit</c> kit file, skeleton and parts): the donor.
/// With <c>+0x8</c> set to the new name the model registers and loads but is never built (tested 2026-12-09). The bytes
/// come from the end of the last name section of the file's LSNS chunk (section 0x209, which the game leaves unused:
/// zeroing it loads), so the file keeps its size: 0x1CC0 bytes there make room for 19 added peds.</item>
/// <item><c>packs/base/data/kitped_definitions.psin</c>: an open-addressing hash map (4096 slots of 24 bytes; bucket =
/// joaat % 4096, linear probing) of ped joaat to outfit list gets the new name, sharing the donor's outfit list.</item>
/// </list>
/// Both files are written with <see cref="Rpf9Archive.EditInPlace"/>, which keeps every compressed chunk's place and
/// length. kitped_definitions' checksum sits in its last compressed chunk; rather than rewrite that chunk, padding
/// bytes of its first outfit records (bytes 25 to 27 of each, between a bool and a float) are set so the PSO checksum
/// comes out unchanged.
/// </summary>
public static class Gta6AddonPeds
{
    public const string MetapedsPath = "packs/base/data/metapeds";
    public const string KitpedPath = "packs/base/data/kitped_definitions";
    const int OutfitScaleAt = 28;
    const int RowSize = 0x180;
    const uint ChecksumSeed = 0x3FAC7125;

    /// <summary>Adds <paramref name="name"/> to the packs.rpf at <paramref name="packsPath"/> (a copy under mods), using the assets of <paramref name="donor"/>.</summary>
    /// <param name="owner">The ped whose kit (and so whose outfits' parts) the new one uses: the donor by default; the new
    /// ped itself when it brings its own kit (an addon model, see Rpf9Addition).</param>
    public static IReadOnlyList<string> AddPed(string packsPath, Rpf9Keys keys, string name, string donor, string? owner = null)
    {
        name = name.ToLowerInvariant();
        donor = donor.ToLowerInvariant();
        if (name.Length == 0 || name == donor)
            throw new ArgumentException("Give a new model name different from the donor's.");
        var log = new List<string>();
        Rpf9Entry metapedsEntry, kitpedEntry;
        byte[] metapeds, kitped;
        using (var archive = Rpf9Archive.Open(packsPath, keys))
        {
            metapedsEntry = Find(archive, MetapedsPath);
            kitpedEntry = Find(archive, KitpedPath);
            metapeds = archive.Extract(metapedsEntry);
            kitped = archive.Extract(kitpedEntry);
        }
        var newMetapeds = AddMetapedsRow(metapeds, name, donor, log, owner);
        // A model with its own kit gets its outfit list (and its place in the map) from a whole new kitped_definitions
        // (OwnOutfits, redirected), so this one stays as it is: any name works, wherever its map slot falls.
        bool ownKit = owner != null && owner.Equals(name, StringComparison.OrdinalIgnoreCase);
        var newKitped = ownKit ? kitped : AddKitpedEntry(kitped, name, donor, log);
        // kitped_definitions first: whether a name's map slot can be rewritten depends on how tightly its chunk is
        // packed, and when it can't, nothing has been written yet.
        if (!ownKit)
        {
            try
            {
                Rpf9Archive.EditInPlace(packsPath, keys, [new Rpf9EntryEdit([kitpedEntry.Index], Rpf9Replacement.FromBytes(newKitped))]);
            }
            catch (InvalidOperationException e) when (e.Message.Contains("does not compress"))
            {
                throw new InvalidOperationException(
                    $"{name}'s place in kitped_definitions falls in a part of the file that can't be rewritten in place; nothing was changed. " +
                    "Pick a slightly different name (another suffix puts it elsewhere).", e);
            }
        }
        Rpf9Archive.EditInPlace(packsPath, keys, [new Rpf9EntryEdit([metapedsEntry.Index], Rpf9Replacement.FromBytes(newMetapeds))]);
        using (var archive = Rpf9Archive.Open(packsPath, keys))
        {
            if (!archive.Extract(archive.Entries[metapedsEntry.Index]).AsSpan().SequenceEqual(newMetapeds)
                || !archive.Extract(archive.Entries[kitpedEntry.Index]).AsSpan().SequenceEqual(newKitped))
                throw new InvalidDataException("The archive does not read back as written.");
        }
        log.Add($"Added {name} (model hash 0x{Rpf9Names.Hash(name):X16}) using {donor}'s assets.");
        return log;
    }

    static Rpf9Entry Find(Rpf9Archive archive, string path) =>
        archive.Entries.FirstOrDefault(entry => entry.NameHash == Rpf9Names.Hash(path))
            ?? throw new InvalidDataException($"{archive.Name} has no {path}.");

    /// <summary>metapeds.psin with a row for <paramref name="name"/> appended, a copy of <paramref name="donor"/>'s.</summary>
    public static byte[] AddMetapedsRow(byte[] original, string name, string donor, List<string>? log = null, string? owner = null)
    {
        var pso = Gta6Pso.Load(original);
        if (pso.ChecksumValid != true || pso.Blocks.Count != 2 || pso.RootIndex != 1 || pso.Blocks[1].Length % RowSize != 0)
            throw new InvalidDataException("metapeds.psin is not laid out the way OpenSix expects (2 blocks of 0x180-byte rows): this game build may differ from the one OpenSix knows.");
        var rows = pso.Blocks[1];
        int rowCount = rows.Length / RowSize, psinLength = ReadBe(original, 4);
        int rootAt = pso.Blocks[0].Offset;
        if (psinLength != rows.Offset + rows.Length || BinaryPrimitives.ReadUInt16LittleEndian(original.AsSpan(rootAt + 8)) != rowCount)
            throw new InvalidDataException("metapeds.psin's rows are not where expected.");
        int Row(ulong hash) => Enumerable.Range(0, rowCount).FirstOrDefault(i =>
            BinaryPrimitives.ReadUInt64LittleEndian(original.AsSpan(rows.Offset + i * RowSize)) == hash, -1);
        if (Row(Rpf9Names.Hash(name)) >= 0)
            throw new InvalidOperationException($"{name} is already a ped model.");
        int donorRow = Row(Rpf9Names.Hash(donor));
        if (donorRow < 0)
            throw new InvalidOperationException($"{donor} is not a ped model.");

        // The LSNS chunk's last name section gives up 0x180 bytes: everything after the rows up to that section's end
        // moves down by a row, and the section (now shorter) is zeroed.
        int lsns = Chunk(original, "LSNS"u8), lsnsLength = ReadBe(original, lsns + 4);
        int sections = (int)BinaryPrimitives.ReadUInt32LittleEndian(original.AsSpan(lsns + 8));
        int lastEntry = lsns + 12 + (sections - 1) * 8;
        int lastLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(original.AsSpan(lastEntry + 4));
        int dataEnd = lsns + 12 + 8 * sections;
        for (int i = 0; i < sections; i++)
            dataEnd += (int)BinaryPrimitives.ReadUInt32LittleEndian(original.AsSpan(lsns + 16 + i * 8));
        if (lastLength < RowSize || dataEnd > lsns + lsnsLength)
            throw new InvalidOperationException("metapeds.psin has no room left for another ped (its last name section is used up).");

        var row = original.AsSpan(rows.Offset + donorRow * RowSize, RowSize).ToArray();
        BinaryPrimitives.WriteUInt64LittleEndian(row, Rpf9Names.Hash(name));
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(8), GtaHash.Joaat(owner ?? donor));
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(12), GtaHash.Joaat(name));

        var data = new byte[original.Length];
        original.AsSpan(0, psinLength).CopyTo(data);
        row.CopyTo(data.AsSpan(psinLength));
        original.AsSpan(psinLength, dataEnd - RowSize - psinLength).CopyTo(data.AsSpan(psinLength + RowSize));
        original.AsSpan(dataEnd).CopyTo(data.AsSpan(dataEnd));
        data.AsSpan(dataEnd - (lastLength - RowSize), lastLength - RowSize).Clear();
        WriteBe(data, 4, psinLength + RowSize);
        WriteBe(data, lsns + RowSize + 4, lsnsLength - RowSize);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(lastEntry + RowSize + 4), (uint)(lastLength - RowSize));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8 + 16 * 1 + 4), (uint)(rows.Length + RowSize));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(rootAt + 8), checked((ushort)(rowCount + 1)));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(rootAt + 10), checked((ushort)(rowCount + 1)));
        WriteChecksum(data);

        var check = Gta6Pso.Load(data);
        if (check.ChecksumValid != true || !check.Block(2)[..rows.Length].SequenceEqual(pso.Block(2)) || !check.Block(2)[rows.Length..].SequenceEqual(row))
            throw new InvalidDataException("The new metapeds.psin did not verify.");
        log?.Add($"metapeds: row {rowCount} added ({(lastLength - RowSize) / RowSize} more peds fit).");
        return data;
    }

    /// <summary>
    /// metapeds.psin with a row for each of <paramref name="peds"/> that has none (a copy of its donor's, the ped its own
    /// asset owner) and every one of them owning itself. A row takes room from the last name section while there is some
    /// (the file keeps its size); after that the rows block grows by a row (it is PSIN's last block; the name and checksum
    /// chunks after it move down). The name section alone held about a dozen new peds (2026-12-13).
    /// </summary>
    public static byte[] AddMetapedsRows(byte[] original, IEnumerable<(string Name, string Donor)> peds, List<string>? log = null)
    {
        var data = original;
        foreach (var (rawName, rawDonor) in peds)
        {
            string name = rawName.ToLowerInvariant(), donor = rawDonor.ToLowerInvariant();
            try
            {
                data = AddMetapedsRow(data, name, donor, log, owner: name);
            }
            catch (InvalidOperationException error) when (error.Message.Contains("already a ped model", StringComparison.Ordinal))
            {
                data = RecopyMetapedsRow(data, name, donor, log) ?? data;
            }
            catch (InvalidOperationException error) when (error.Message.Contains("no room left", StringComparison.Ordinal))
            {
                data = GrowMetapedsRow(data, name, donor, log, owner: name);
            }
        }
        return data;
    }

    // An existing row made again from the donor's, owned by itself (a model reinstalled on another donor takes the new one's
    // size and assets: the row is the donor's); null when it already is. The file keeps its size.
    static byte[]? RecopyMetapedsRow(byte[] original, string name, string donor, List<string>? log)
    {
        var pso = Gta6Pso.Load(original);
        if (pso.ChecksumValid != true || pso.Blocks.Count != 2 || pso.Blocks[1].Length % RowSize != 0)
            throw new InvalidDataException("metapeds.psin is not laid out the way OpenSix expects (2 blocks of 0x180-byte rows): this game build may differ from the one OpenSix knows.");
        var rows = pso.Blocks[1];
        if (RowOf(original, rows, name) is not (>= 0 and var at))
            throw new InvalidOperationException($"{name} is not a ped model.");
        if (RowOf(original, rows, donor) is not (>= 0 and var donorRow))
            throw new InvalidOperationException($"{donor} is not a ped model.");
        var row = original.AsSpan(donorRow, RowSize).ToArray();
        BinaryPrimitives.WriteUInt64LittleEndian(row, Rpf9Names.Hash(name));
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(8), GtaHash.Joaat(name));
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(12), GtaHash.Joaat(name));
        if (original.AsSpan(at, RowSize).SequenceEqual(row))
            return null;
        var data = (byte[])original.Clone();
        row.CopyTo(data, at);
        Gta6Pso.UpdateChecksum(data);
        if (Gta6Pso.Load(data).ChecksumValid != true)
            throw new InvalidDataException("The edited metapeds.psin did not verify.");
        log?.Add($"metapeds: {name}'s row made again from {donor}'s.");
        return data;
    }

    // A row appended to metapeds.psin by growing the file (see AddMetapedsRows).
    static byte[] GrowMetapedsRow(byte[] original, string name, string donor, List<string>? log, string owner)
    {
        var pso = Gta6Pso.Load(original);
        if (pso.ChecksumValid != true || pso.Blocks.Count != 2 || pso.RootIndex != 1 || pso.Blocks[1].Length % RowSize != 0)
            throw new InvalidDataException("metapeds.psin is not laid out the way OpenSix expects (2 blocks of 0x180-byte rows): this game build may differ from the one OpenSix knows.");
        var rows = pso.Blocks[1];
        int rowCount = rows.Length / RowSize, rootAt = pso.Blocks[0].Offset;
        if (BinaryPrimitives.ReadUInt16LittleEndian(original.AsSpan(rootAt + 8)) != rowCount)
            throw new InvalidDataException("metapeds.psin's rows are not where expected.");
        if (RowOf(original, rows, donor) is not (>= 0 and var donorRow))
            throw new InvalidOperationException($"{donor} is not a ped model.");
        var row = original.AsSpan(donorRow, RowSize).ToArray();
        BinaryPrimitives.WriteUInt64LittleEndian(row, Rpf9Names.Hash(name));
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(8), GtaHash.Joaat(owner));
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(12), GtaHash.Joaat(name));
        var data = Gta6Pso.SpliceBlock(original, 2, rows.Length, 0, row);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(rootAt + 8), checked((ushort)(rowCount + 1)));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(rootAt + 10), checked((ushort)(rowCount + 1)));
        Gta6Pso.UpdateChecksum(data);
        var check = Gta6Pso.Load(data);
        if (check.ChecksumValid != true || !check.Block(2)[..rows.Length].SequenceEqual(pso.Block(2)) || !check.Block(2)[rows.Length..].SequenceEqual(row))
            throw new InvalidDataException("The grown metapeds.psin did not verify.");
        log?.Add($"metapeds: row {rowCount} added (the file grew by a row).");
        return data;
    }

    /// <summary>
    /// How big the game makes a ped model next to the standard body that parts and clips are made for: +0x13C of its row (Jason 1.027, Lucia
    /// 0.942, as measured in the game). 1 without a row. Most people of the street have a 1 there too, but the game gives each another size.
    /// </summary>
    public static float SizeOf(byte[] metapeds, string name)
    {
        const int SizeAt = 0x13C;
        var pso = Gta6Pso.Load(metapeds);
        return pso.Blocks.Count == 2 && pso.Blocks[1].Length % RowSize == 0 && RowOf(metapeds, pso.Blocks[1], name) is >= 0 and var row &&
            BinaryPrimitives.ReadSingleLittleEndian(metapeds.AsSpan(row + SizeAt)) is > 0.5f and < 2 and var size ? size : 1;
    }

    // Where the row of a ped model begins in metapeds.psin; -1 when it has none.
    static int RowOf(byte[] metapeds, Gta6PsoBlock rows, string name)
    {
        ulong hash = Rpf9Names.Hash(name);
        for (int at = rows.Offset; at < rows.Offset + rows.Length; at += RowSize)
            if (BinaryPrimitives.ReadUInt64LittleEndian(metapeds.AsSpan(at)) == hash)
                return at;
        return -1;
    }

    /// <summary>
    /// metapeds.psin with the asset owner (+0x8) of <paramref name="name"/>'s row set to <paramref name="owner"/>; null when it is
    /// already. The row must exist.
    /// </summary>
    public static byte[]? SetMetapedsOwner(byte[] original, string name, string owner)
    {
        var pso = Gta6Pso.Load(original);
        if (pso.ChecksumValid != true || pso.Blocks.Count != 2 || pso.Blocks[1].Length % RowSize != 0)
            throw new InvalidDataException("metapeds.psin is not laid out the way OpenSix expects (2 blocks of 0x180-byte rows): this game build may differ from the one OpenSix knows.");
        if (RowOf(original, pso.Blocks[1], name) is not (>= 0 and var at))
            throw new InvalidOperationException($"{name} is not a ped model.");
        if (BinaryPrimitives.ReadUInt32LittleEndian(original.AsSpan(at + 8)) == GtaHash.Joaat(owner))
            return null;
        var data = (byte[])original.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at + 8), GtaHash.Joaat(owner));
        WriteChecksum(data);
        if (Gta6Pso.Load(data).ChecksumValid != true)
            throw new InvalidDataException("The edited metapeds.psin did not verify.");
        return data;
    }

    /// <summary>kitped_definitions.psin with <paramref name="name"/> mapped to <paramref name="donor"/>'s outfit list, its checksum unchanged.</summary>
    public static byte[] AddKitpedEntry(byte[] original, string name, string donor, List<string>? log = null)
    {
        var pso = Gta6Pso.Load(original);
        if (pso.ChecksumValid != true || pso.Blocks.Count < 3 || pso.RootIndex != 2 || pso.Blocks[0].Length % 24 != 0)
            throw new InvalidDataException("kitped_definitions.psin is not laid out as expected.");
        var data = (byte[])original.Clone();
        int slots = pso.Blocks[0].Offset, root = pso.Blocks[1].Offset, items = pso.Blocks[2].Offset;
        uint buckets = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(root)), count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(root + 4));
        if (buckets * 24 != pso.Blocks[0].Length || count >= buckets - 1)
            throw new InvalidDataException("kitped_definitions.psin's map is not as expected.");
        int Probe(uint key)
        {
            for (uint i = 0; i < buckets; i++)
            {
                int slot = (int)((key + i) % buckets);
                uint at = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(slots + slot * 24));
                if (at == key) return slot;
                if (at == 0) return -1 - slot;
            }
            return int.MinValue;
        }
        uint key = GtaHash.Joaat(name);
        int donorSlot = Probe(GtaHash.Joaat(donor));
        if (donorSlot < 0)
            throw new InvalidOperationException($"{donor} has no outfits in kitped_definitions.");
        int found = Probe(key);
        if (found >= 0)
        {
            log?.Add($"kitped_definitions: {name} already has outfits.");
            return data;
        }
        int slot = -1 - found;
        data.AsSpan(slots + donorSlot * 24, 24).CopyTo(data.AsSpan(slots + slot * 24));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(slots + slot * 24), key);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(root + 4), count + 1);

        // Padding bytes 25..27 of the first outfit records (after every change, in the same compressed chunk) make the
        // checksum come out as before, so the chunk holding it is left alone.
        int[] free = [.. Enumerable.Range(0, 3).SelectMany(record => new[] { items + record * 32 + 25, items + record * 32 + 26, items + record * 32 + 27 })];
        KeepChecksum(data, original, free);
        var check = Gta6Pso.Load(data);
        if (check.ChecksumValid != true || Gta6CharacterKits.PedOutfitsOf(check, name).Count == 0)
            throw new InvalidDataException("The new kitped_definitions.psin did not verify.");
        log?.Add($"kitped_definitions: {name} put in slot {slot} (bucket {key % buckets}), sharing {donor}'s outfits.");
        return data;
    }

    /// <summary>
    /// kitped_definitions.psin rewritten whole (for a redirect: it grows) with each model's own outfit list: a copy of its
    /// template's default outfit record (the one outfit a port dresses), appended to the last block, with the outfit kits renamed as in <c>Kits</c> (the model's
    /// own kit defines them under new hashes: the game caches built outfits by kit hash, so a model sharing its
    /// template's kit hashes would dress the template, or be dressed by it).
    /// </summary>
    public static byte[] OwnOutfits(byte[] original, IReadOnlyList<(string Name, string Template, IReadOnlyDictionary<uint, uint> Kits, float Scale)> models)
    {
        var pso = Gta6Pso.Load(original);
        if (pso.ChecksumValid != true || pso.Blocks.Count < 3 || pso.RootIndex != 2 || pso.Blocks[0].Length % 24 != 0)
            throw new InvalidDataException("kitped_definitions.psin is not laid out as expected.");
        int slots = pso.Blocks[0].Offset, root = pso.Blocks[1].Offset;
        uint buckets = BinaryPrimitives.ReadUInt32LittleEndian(original.AsSpan(root));
        var last = pso.Blocks[^1];
        int lastIndex = pso.Blocks.Count;
        int Probe(byte[] data, uint key)
        {
            for (uint i = 0; i < buckets; i++)
            {
                int slot = (int)((key + i) % buckets);
                uint at = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(slots + slot * 24));
                if (at == key) return slot;
                if (at == 0) return -1 - slot;
            }
            return int.MinValue;
        }
        var added = new List<byte>();
        var newSlots = new List<(uint Key, uint Count, ulong Pointer)>();
        foreach (var (name, template, kits, scale) in models)
        {
            int from = Probe(original, GtaHash.Joaat(template));
            if (from < 0)
                throw new InvalidOperationException($"{template} has no outfits in kitped_definitions.");
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(original.AsSpan(slots + from * 24 + 8));
            ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(original.AsSpan(slots + from * 24 + 16));
            var (block, offset) = pso.Resolve(pointer) ?? throw new InvalidDataException($"{template}'s outfit list is empty.");
            if (pso.Blocks[block - 1].TypeHash != last.TypeHash)
                throw new InvalidDataException("kitped_definitions.psin's outfit records are not where expected.");
            var records = original.AsSpan(pso.Blocks[block - 1].Offset + offset, checked((int)count * 32)).ToArray();
            // Only the template's default outfit: a port replaces that outfit's parts, and the game dresses a ped in any of
            // its outfits at random, so the others came out as the template (cs_mandy's 9: her own clothes, a second head,
            // no arms or legs where the default's bare skin was hidden, 2026-12-14).
            if (count > 1 && DefaultRecord(pso, template, records) is >= 0 and var only)
            {
                records = records.AsSpan(only * 32, 32).ToArray();
                count = 1;
            }
            for (int at = 0; at + 4 <= records.Length; at += 4)
                if (kits.TryGetValue(BinaryPrimitives.ReadUInt32LittleEndian(records.AsSpan(at)), out uint renamed))
                    BinaryPrimitives.WriteUInt32LittleEndian(records.AsSpan(at), renamed);
            // Each outfit at the model's own size (normally 1): the template's outfit scale (+28 of the 32-byte record, member
            // Scale) made the model that much bigger or smaller (ex_dtchdt_m_00's 1.11 made every model 11% too big, 2026-12-13).
            for (int at = 0; at + 32 <= records.Length; at += 32)
                BinaryPrimitives.WriteSingleLittleEndian(records.AsSpan(at + OutfitScaleAt), scale > 0 ? scale : 1f);
            ulong own = (ulong)(last.Length + added.Count) << 20 | (uint)lastIndex | pointer & 1UL << 63;
            added.AddRange(records);
            newSlots.Add((GtaHash.Joaat(name), count, own));
        }

        // The records go after the last block's (which ends PSIN): PSIN, the block and CHKS's size grow by them.
        int psinEnd = (int)BinaryPrimitives.ReadUInt32BigEndian(original.AsSpan(4));
        int insertAt = last.Offset + last.Length;
        if (Encoding.ASCII.GetString(original, 0, 4) != "PSIN" || (insertAt + 15 & ~15) != psinEnd)
            throw new InvalidDataException("kitped_definitions.psin's last block does not end PSIN.");
        int grown = (insertAt + added.Count + 15 & ~15) - psinEnd;
        var data = new byte[original.Length + grown];
        original.AsSpan(0, insertAt).CopyTo(data);
        added.CopyTo(data, insertAt);
        original.AsSpan(psinEnd).CopyTo(data.AsSpan(psinEnd + grown));
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), (uint)(psinEnd + grown));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8 + (lastIndex - 1) * 16 + 4), (uint)(last.Length + added.Count));
        uint used = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(root + 4));
        foreach (var (key, count, pointer) in newSlots)
        {
            int slot = Probe(data, key);
            if (slot == int.MinValue)
                throw new InvalidOperationException("kitped_definitions.psin's map is full.");
            if (slot < 0)
            {
                slot = -1 - slot;
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(slots + slot * 24), key);
                used++;
            }
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(slots + slot * 24 + 4), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(slots + slot * 24 + 8), count);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(slots + slot * 24 + 12), count);
            BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(slots + slot * 24 + 16), pointer);
        }
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(root + 4), used);
        Gta6Pso.UpdateChecksum(data);
        var check = Gta6Pso.Load(data);
        if (check.ChecksumValid != true)
            throw new InvalidDataException("The rewritten kitped_definitions.psin did not verify.");
        foreach (var (name, _, kits, _) in models)
            if (Gta6CharacterKits.PedOutfitsOf(check, name) is not { Count: > 0 } outfits || outfits.Any(o => kits.Count > 0 && !kits.Values.Contains(o.Outfit)))
                throw new InvalidDataException($"{name}'s outfits did not come out as written.");
        return data;
    }

    // Which of a template's 32-byte outfit records is its default outfit (the one holding the default's name and kit
    // hashes), or -1.
    static int DefaultRecord(Gta6Pso pso, string template, byte[] records)
    {
        if (Gta6CharacterKits.PedOutfitsOf(pso, template) is not [var first, ..])
            return -1;
        for (int record = 0; record * 32 + 32 <= records.Length; record++)
        {
            var words = records.AsSpan(record * 32, 32);
            bool name = false, kit = false;
            for (int at = 0; at + 4 <= words.Length; at += 4)
            {
                uint value = BinaryPrimitives.ReadUInt32LittleEndian(words[at..]);
                name |= value == first.Name;
                kit |= value == first.Outfit;
            }
            if (name && kit)
                return record;
        }
        return -1;
    }

    // --- The PSO checksum: one-at-a-time over the signed bytes (CHKS's own value read as zero) from a seed. ---

    static uint Step(uint h, byte b)
    {
        h += (uint)(sbyte)b;
        h += h << 10;
        return h ^ (h >> 6);
    }

    static uint Unstep(uint h, byte b)
    {
        uint x = h;
        for (int i = 0; i < 6; i++) x = h ^ (x >> 6);                 // undo h ^= h >> 6
        x *= 0xC00FFC01u;                                             // undo h += h << 10 (1025⁻¹ mod 2³²)
        return x - (uint)(sbyte)b;
    }

    static uint Run(byte[] data, int from, int to, uint h, int chks)
    {
        for (int i = from; i < to; i++)
            h = Step(h, i >= chks + 8 && i < chks + 16 ? (byte)0 : data[i]);
        return h;
    }

    static void WriteChecksum(byte[] data)
    {
        int chks = Chunk(data, "CHKS"u8);
        uint c = Run(data, 0, data.Length, ChecksumSeed, chks);
        c += c << 3; c ^= c >> 11; c += c << 15;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(chks + 12), c);
    }

    /// <summary>
    /// Sets the <paramref name="free"/> bytes (six or more, after every byte <paramref name="data"/> changed) so the
    /// running checksum state after them equals the original's, which leaves the checksum unchanged. Meet in the middle:
    /// every value of the first three free bytes forward, every value of the last three backward.
    /// </summary>
    internal static void KeepChecksum(byte[] data, byte[] original, int[] free)
    {
        int chks = Chunk(data, "CHKS"u8);
        Array.Sort(free);
        int last = free[^1];
        for (int i = last + 1; i < data.Length; i++)
            if (data[i] != original[i])
                throw new InvalidOperationException("The checksum can only be kept with free bytes after every change.");
        int[] head = free[..3], tail = free[^3..];
        uint before = Run(data, 0, head[0], ChecksumSeed, chks);
        uint target = Run(original, 0, last + 1, ChecksumSeed, chks);

        // Forward: the state just before the tail's first byte for each value of the head bytes (the bytes between are fixed).
        const int N = 1 << 24;
        var states = new uint[N];
        var values = new int[N];
        for (int v = 0; v < N; v++)
        {
            data[head[0]] = (byte)v; data[head[1]] = (byte)(v >> 8); data[head[2]] = (byte)(v >> 16);
            states[v] = Run(data, head[0], tail[0], before, chks);
            values[v] = v;
        }
        Array.Sort(states, values);
        // Backward: undo the tail (its fixed bytes between the free ones included) from the target state.
        for (int v = 0; v < N; v++)
        {
            data[tail[0]] = (byte)v; data[tail[1]] = (byte)(v >> 8); data[tail[2]] = (byte)(v >> 16);
            uint h = target;
            for (int i = last; i >= tail[0]; i--)
                h = Unstep(h, i >= chks + 8 && i < chks + 16 ? (byte)0 : data[i]);
            int match = Array.BinarySearch(states, h);
            if (match < 0) continue;
            int found = values[match];
            data[head[0]] = (byte)found; data[head[1]] = (byte)(found >> 8); data[head[2]] = (byte)(found >> 16);
            if (Run(data, 0, last + 1, ChecksumSeed, chks) != target)
                throw new InvalidOperationException("The checksum could not be kept.");
            for (int i = 0; i < free.Length; i++)
                if (Array.IndexOf(head, free[i]) < 0 && Array.IndexOf(tail, free[i]) < 0 && data[free[i]] != original[free[i]])
                    throw new InvalidOperationException("Unused free bytes changed.");
            return;
        }
        throw new InvalidOperationException("No free bytes keep the checksum.");
    }

    static int Chunk(byte[] data, ReadOnlySpan<byte> tag)
    {
        for (int i = 0; i + 8 <= data.Length;)
        {
            if (data.AsSpan(i, 4).SequenceEqual(tag)) return i;
            int size = ReadBe(data, i + 4);
            if (size < 8) break;
            i += size;
        }
        throw new InvalidDataException($"No {System.Text.Encoding.ASCII.GetString(tag)} chunk.");
    }

    static int ReadBe(byte[] data, int at) => BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(at));
    static void WriteBe(byte[] data, int at, int value) => BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(at), value);
}
