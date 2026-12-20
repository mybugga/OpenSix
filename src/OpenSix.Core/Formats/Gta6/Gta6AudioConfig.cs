using System.Buffers.Binary;
using System.Text;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>A wave bank to register: its name in its pack (no extension), its file size and its AWC header size.</summary>
internal sealed record Gta6ResidentBank(string Name, uint FileSize, uint HeaderSize);

/// <summary>
/// Registers addon wave banks in the type-26 AudioConfig module (config/audioconfig_common). The game loads a resident
/// bank only through a WaveSlot named <c>Pack.Bank</c> that names the bank's hash (<c>joaat("Pack/bank")</c>), listed in
/// <c>WaveSlotsList</c>, with the bank's row in <c>BankSizes</c>. A bank file added to the pack's archive without these
/// is never loaded, and sounds that reference it stay silent.
/// </summary>
internal static class Gta6AudioConfig
{
    const uint AudioConfigType = 26;
    const byte WaveSlotKind = 0x08;
    const int WaveSlotSize = 44;
    const int BankRowSize = 24;
    // After the name index: four-byte relocation lists 1, 2 and 3, the eight-byte link list 4 and relocation list 5.
    static readonly int[] ListWidths = [8, 4, 4, 4, 8, 4];
    static readonly int[] RelocationLists = [1, 2, 3, 5];

    /// <summary>
    /// Adds a WaveSlot, a WaveSlotsList entry and a BankSizes row for each bank of <paramref name="pack"/> (e.g.
    /// Core.Resident), and the slot names to the module's name table. The rows go directly after the pack's last stock
    /// row, in the given order, which is the order of the banks' entries in the pack's archive. Each slot and row copies
    /// the category fields of <paramref name="donor"/>, a stock bank of the same pack.
    /// </summary>
    internal static (byte[] Config, byte[] Names) RegisterBanks(byte[] config, byte[] names, string pack, string donor,
        IReadOnlyList<Gta6ResidentBank> banks)
    {
        if (banks.Count == 0)
            throw new ArgumentException("Give at least one bank to register.", nameof(banks));
        var rel = new Rel(config);
        var objects = rel.Index.ToDictionary(entry => entry.Hash, entry => entry.Offset);
        uint ObjectAt(string name) => objects.TryGetValue(GtaHash.Joaat(name), out uint at) ? at
            : throw new InvalidDataException($"The AudioConfig module has no '{name}' object.");
        uint donorSlot = ObjectAt($"{pack}.{donor}");
        if (rel.Payload[(int)donorSlot] != WaveSlotKind)
            throw new InvalidDataException($"'{pack}.{donor}' is not a WaveSlot.");
        uint donorBank = Word(rel.Payload, donorSlot + 20);
        if (donorBank != GtaHash.Joaat($"{pack}/{donor}"))
            throw new InvalidDataException($"The WaveSlot '{pack}.{donor}' does not load the bank '{pack}/{donor}'.");

        uint sizes = ObjectAt("BankSizes"), slotList = ObjectAt("WaveSlotsList");
        var rows = Enumerable.Range(0, (int)Word(rel.Payload, sizes + 8))
            .Select(row => Word(rel.Payload, sizes + 12 + (uint)(row * BankRowSize))).ToList();
        var slotNames = Enumerable.Range(0, (int)Word(rel.Payload, slotList + 8))
            .Select(slot => Word(rel.Payload, slotList + 12 + (uint)(slot * 4))).ToList();
        // The pack's stock banks: the banks its own WaveSlots load, all of which have rows.
        var packBanks = slotNames.Where(objects.ContainsKey).Select(slot => objects[slot])
            .Where(at => rel.Payload[(int)at] == WaveSlotKind && NameAt(names, at, rel.Payload).StartsWith(pack + ".", StringComparison.OrdinalIgnoreCase))
            .Select(at => Word(rel.Payload, at + 20)).ToHashSet();
        int lastRow = rows.FindLastIndex(packBanks.Contains);
        int donorRow = rows.IndexOf(donorBank);
        if (lastRow < 0 || donorRow < 0)
            throw new InvalidDataException($"BankSizes has no rows for {pack}.");
        byte[] donorRowBytes = rel.Payload.AsSpan((int)(sizes + 12 + donorRow * BankRowSize), BankRowSize).ToArray();
        byte[] donorSlotBytes = rel.Payload.AsSpan((int)donorSlot, WaveSlotSize).ToArray();

        var nameTable = new List<byte>(names);
        if (nameTable.Count == 0 || nameTable[^1] != 0)
            throw new InvalidDataException("The AudioConfig name table does not end with a NUL.");
        var newRows = new List<byte>();
        var newSlots = new List<(uint Name, byte[] Bytes)>();
        foreach (var bank in banks)
        {
            if (string.IsNullOrWhiteSpace(bank.Name) || bank.Name.Any(c => c is '/' or '.' or '\\'))
                throw new InvalidDataException($"'{bank.Name}' is not a bank name (give it without pack or extension).");
            string slotName = $"{pack}.{SlotCase(bank.Name)}";
            uint bankHash = GtaHash.Joaat($"{pack}/{bank.Name}"), slotHash = GtaHash.Joaat(slotName);
            if (rows.Contains(bankHash) || newSlots.Any(slot => slot.Name == slotHash) || objects.ContainsKey(slotHash))
                throw new InvalidDataException($"The bank '{pack}/{bank.Name}' is already registered.");
            uint header = Align(bank.HeaderSize, 0x800);
            if (bank.FileSize == 0 || header > Align(bank.FileSize, 0x800))
                throw new InvalidDataException($"The bank '{bank.Name}' has an invalid size.");

            byte[] row = (byte[])donorRowBytes.Clone();
            Put(row, 0, bankHash);
            Put(row, 4, bank.FileSize);
            Put(row, 8, bank.FileSize); // The whole bank is loaded into its slot.
            Put(row, 12, header);
            newRows.AddRange(row);

            uint nameAt = (uint)nameTable.Count;
            if (nameAt > 0xFFFFFF)
                throw new InvalidDataException("The AudioConfig name table is full.");
            nameTable.AddRange(Encoding.ASCII.GetBytes(slotName));
            nameTable.Add(0);
            byte[] slot = (byte[])donorSlotBytes.Clone();
            slot[1] = (byte)nameAt;
            slot[2] = (byte)(nameAt >> 8);
            slot[3] = (byte)(nameAt >> 16);
            Put(slot, 12, header);
            Put(slot, 16, bank.FileSize);
            Put(slot, 20, bankHash);
            Put(slot, 28, bank.FileSize);
            newSlots.Add((slotHash, slot));
        }

        // Grow the two lists in place (later objects and relocations move), then append the slots.
        uint Current(string name) => rel.Index.Single(entry => entry.Hash == GtaHash.Joaat(name)).Offset;
        rel.Insert(Current("BankSizes") + 12 + (uint)((lastRow + 1) * BankRowSize), [.. newRows]);
        Put(rel.Payload, Current("BankSizes") + 8, (uint)(rows.Count + banks.Count));
        rel.Insert(Current("WaveSlotsList") + 12 + (uint)(slotNames.Count * 4), [.. newSlots.SelectMany(slot => BitConverter.GetBytes(slot.Name))]);
        Put(rel.Payload, Current("WaveSlotsList") + 8, (uint)(slotNames.Count + banks.Count));
        foreach (var (name, bytes) in newSlots)
            rel.Index.Add((name, rel.Append(bytes)));
        return (rel.Write(), [.. nameTable]);
    }

    /// <summary>The banks a WaveSlot of the AudioConfig module loads, for checks.</summary>
    internal static IReadOnlyDictionary<uint, (uint Bank, uint FileSize, uint HeaderSize)> WaveSlots(byte[] config)
    {
        var rel = new Rel(config);
        return rel.Index.Where(entry => rel.Payload[(int)entry.Offset] == WaveSlotKind).ToDictionary(entry => entry.Hash,
            entry => (Word(rel.Payload, entry.Offset + 20), Word(rel.Payload, entry.Offset + 16), Word(rel.Payload, entry.Offset + 12)));
    }

    /// <summary>The BankSizes rows' bank hashes, in order.</summary>
    internal static IReadOnlyList<uint> BankRows(byte[] config)
    {
        var rel = new Rel(config);
        uint sizes = rel.Index.Single(entry => entry.Hash == GtaHash.Joaat("BankSizes")).Offset;
        return Enumerable.Range(0, (int)Word(rel.Payload, sizes + 8))
            .Select(row => Word(rel.Payload, sizes + 12 + (uint)(row * BankRowSize))).ToArray();
    }

    /// <summary>The WaveSlotsList entries, in order.</summary>
    internal static IReadOnlyList<uint> SlotList(byte[] config)
    {
        var rel = new Rel(config);
        uint list = rel.Index.Single(entry => entry.Hash == GtaHash.Joaat("WaveSlotsList")).Offset;
        return Enumerable.Range(0, (int)Word(rel.Payload, list + 8)).Select(slot => Word(rel.Payload, list + 12 + (uint)(slot * 4))).ToArray();
    }

    /// <summary>The AWC header size (ADAT offset 12) of a bank file.</summary>
    internal static uint AwcHeaderSize(ReadOnlySpan<byte> awc)
    {
        if (awc.Length < 16 || BinaryPrimitives.ReadUInt32LittleEndian(awc) != 0x54414441)
            throw new InvalidDataException("Expected an AWC bank (ADAT).");
        return BinaryPrimitives.ReadUInt32LittleEndian(awc[12..]);
    }

    /// <summary>Stock slot names capitalise each underscore-separated word (Core.Resident.Zip_Ties).</summary>
    static string SlotCase(string bank) => string.Join('_', bank.Split('_').Select(word => word.Length == 0 ? word
        : char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant()));

    static string NameAt(byte[] names, uint objectAt, byte[] payload)
    {
        int at = payload[(int)objectAt + 1] | payload[(int)objectAt + 2] << 8 | payload[(int)objectAt + 3] << 16;
        int end = at < names.Length ? Array.IndexOf(names, (byte)0, at) : -1;
        return end < 0 ? "" : Encoding.ASCII.GetString(names, at, end - at);
    }

    static uint Align(uint value, uint to) => (value + to - 1) / to * to;
    static uint Word(byte[] data, uint at) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)at));
    static void Put(byte[] data, uint at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan((int)at), value);

    /// <summary>
    /// A type-26 REL taken apart: the payload (offsets here count from the file's start, as the relocation lists do),
    /// the two post-payload tables, the name index and the five lists.
    /// </summary>
    sealed class Rel
    {
        readonly byte[] tables;
        readonly byte[][] lists = new byte[ListWidths.Length][];
        public byte[] Payload;
        public readonly List<(uint Hash, uint Offset)> Index = [];

        public Rel(byte[] data)
        {
            if (data.Length < 12 || BinaryPrimitives.ReadUInt32LittleEndian(data) != AudioConfigType)
                throw new InvalidDataException("Expected a native GTA VI type-26 AudioConfig REL file.");
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
            if (length > data.Length - 8)
                throw new InvalidDataException("The AudioConfig payload extends beyond the input.");
            Payload = data.AsSpan(0, 8 + (int)length).ToArray();
            int at = Payload.Length;
            for (int table = 0; table < 2; table++)
                at += 4 + (int)Read(data, at, 4, data.Length - at - 4);
            tables = data.AsSpan(Payload.Length, at - Payload.Length).ToArray();
            for (int list = 0; list < ListWidths.Length; list++)
            {
                uint count = Read(data, at, ListWidths[list], (data.Length - at - 4) / ListWidths[list]);
                lists[list] = data.AsSpan(at + 4, (int)count * ListWidths[list]).ToArray();
                at += 4 + lists[list].Length;
            }
            if (at != data.Length)
                throw new InvalidDataException("The AudioConfig REL has data after its lists.");
            for (int entry = 0; entry < lists[0].Length; entry += 8)
            {
                uint offset = BinaryPrimitives.ReadUInt32LittleEndian(lists[0].AsSpan(entry + 4));
                if (offset >= length)
                    throw new InvalidDataException("An AudioConfig index offset is outside the payload.");
                Index.Add((BinaryPrimitives.ReadUInt32LittleEndian(lists[0].AsSpan(entry)), 8 + offset));
            }
        }

        static uint Read(byte[] data, int at, int width, long limit)
        {
            if (at < 0 || at > data.Length - 4)
                throw new InvalidDataException("The AudioConfig REL is truncated.");
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));
            if (value > limit)
                throw new InvalidDataException("An AudioConfig table or list extends beyond the input.");
            return value;
        }

        /// <summary>Inserts bytes at a file offset inside the payload: objects and relocations at or after it move.</summary>
        public void Insert(uint at, byte[] bytes)
        {
            if (bytes.Length % 4 != 0 || at < 8 || at > Payload.Length)
                throw new InvalidOperationException("Insertions keep the payload's four-byte alignment.");
            Payload = [.. Payload.AsSpan(0, (int)at), .. bytes, .. Payload.AsSpan((int)at)];
            for (int entry = 0; entry < Index.Count; entry++)
                if (Index[entry].Offset >= at)
                    Index[entry] = (Index[entry].Hash, Index[entry].Offset + (uint)bytes.Length);
            foreach (int list in RelocationLists)
                for (int word = 0; word < lists[list].Length; word += 4)
                {
                    uint position = BinaryPrimitives.ReadUInt32LittleEndian(lists[list].AsSpan(word));
                    if (position >= at)
                        BinaryPrimitives.WriteUInt32LittleEndian(lists[list].AsSpan(word), position + (uint)bytes.Length);
                }
        }

        /// <summary>Appends an object at the payload's end and gives its file offset.</summary>
        public uint Append(byte[] bytes)
        {
            uint at = (uint)Payload.Length;
            Payload = [.. Payload, .. bytes, .. new byte[(4 - bytes.Length % 4) % 4]];
            return at;
        }

        public byte[] Write()
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            BinaryPrimitives.WriteUInt32LittleEndian(Payload.AsSpan(4), (uint)(Payload.Length - 8));
            writer.Write(Payload);
            writer.Write(tables);
            // The game finds names by bucket: the joaat's low byte, then ascending inside a bucket.
            var index = Index.OrderBy(entry => (entry.Hash & 0xFF, entry.Hash)).ToArray();
            writer.Write(index.Length);
            foreach (var (hash, offset) in index)
            {
                writer.Write(hash);
                writer.Write(offset - 8);
            }
            for (int list = 1; list < ListWidths.Length; list++)
            {
                writer.Write(lists[list].Length / ListWidths[list]);
                writer.Write(lists[list]);
            }
            writer.Flush();
            return stream.ToArray();
        }
    }
}
