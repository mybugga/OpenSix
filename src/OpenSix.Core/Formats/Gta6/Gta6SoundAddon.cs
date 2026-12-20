using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

internal sealed record Gta6SoundEvent(string Event, string? SoundSet);

/// <summary>Checks native Sounds REL data and lists addon modules in the stock audio startup chunk list.</summary>
internal static class Gta6SoundAddon
{
    const uint SoundsType = 166;
    const byte SoundSetKind = 0x31;
    const int SoundSetRowSize = 12;
    internal const string ChunkList = "config/chunklist.txt";

    // The name index (list 0) is followed by five counted lists of 4-, 4-, 4-, 8- and 4-byte items. Lists 1, 2, 3 and 5
    // hold ascending file offsets of words the loader relocates (list 1 is empty in Sounds modules), list 4 the
    // {name joaat, kind} links a row's sound ID indexes. In every stock SoundSet row the sound ID (+4) is in list 5 and
    // the reference word (+8) in list 3, even when that word is 0xFFFFFFFF. List 2 holds the bank fields of simple sounds,
    // which the game resolves through the bank name table (the second post-payload table).
    static readonly int[] ListWidths = [8, 4, 4, 4, 8, 4];
    static readonly int[] RelocationLists = [2, 3, 5];
    const int BankList = 2, ReferenceList = 3, SoundIdList = 5;
    const uint LinkKind = 2;

    // A record is its kind, a flags byte and the header fields the flags select; flag bit 3 is the category joaat. A
    // simple sound (kind 0x0C: header, bank joaat, wave joaat) that a SoundSet row names directly plays only with a
    // category, as all such stock rows have; most stock rows name a wrapper (kind 6: header, child sound ID, reference).
    const byte SimpleSoundKind = 0x0C, CategoryFlag = 0x08;
    // The header of a stock frontend wrapper (the one behind the HUD's confirm blip), its category last.
    static ReadOnlySpan<byte> WrapperHeader => [0x06, 0x0B, 0x00, 0x04, 0x04, 0xBC, 0x02];
    const int WrapperChild = 11;

    /// <summary>The order the game looks names up in: 256 buckets by the joaat's low byte, ascending inside a bucket.</summary>
    static ulong IndexKey(uint hash) => (ulong)(hash & 0xFF) << 32 | hash;

    internal static string ModuleName(string path)
    {
        const string folder = "config/";
        const string extension = ".dat166.rel";
        if (!path.StartsWith(folder, StringComparison.Ordinal) || !path.EndsWith(extension, StringComparison.Ordinal))
            throw new InvalidDataException("A Sounds module needs an archive path of the form config/<name>.dat166.rel.");
        string name = path[folder.Length..^extension.Length];
        if (name.Length == 0 || name.Any(c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '_'))
            throw new InvalidDataException("Use lower-case letters, digits or underscores in a Sounds module name.");
        return name;
    }

    /// <summary>
    /// Checks an addon Sounds module against its stock template and the declared events. With <paramref name="keys"/>,
    /// it also checks that every bank its simple sounds name is in its bank name table.
    /// </summary>
    internal static IReadOnlyList<string> Validate(byte[] template, byte[] data, IReadOnlyList<Gta6SoundEvent> events,
        HashSet<uint> stockDefinitions, HashSet<uint> registered, Gta6SoundKeys? keys = null)
    {
        var stock = new SoundsRel(template);
        var addon = new SoundsRel(data);
        if (stock.Version != addon.Version)
            throw new InvalidDataException("The Sounds REL version must match the stock module.");
        var disorder = GameOrderProblems(addon);
        if (disorder.Count != 0)
            throw new InvalidDataException("The addon Sounds module is not in the order the game looks names up in ("
                + string.Join("; ", disorder) + "). Fix it with 'opensix gta6 sound-rel-order <input> <output>'.");
        int bare = BareRows(addon).Count;
        if (bare != 0)
            throw new InvalidDataException($"{bare} sound set row(s) name a simple sound without a category, which the game "
                + "plays silently. Fix it with 'opensix gta6 sound-rel-fix <input> <output> --game <game>'.");
        if (keys != null && MissingBanks(data, keys) is { Count: > 0 } missing)
            throw new InvalidDataException("The addon Sounds module's simple sounds name banks missing from its bank name table ("
                + string.Join(", ", missing.Select(bank => $"0x{bank:X8}")) + "). Add them with 'opensix gta6 sound-rel-fix "
                + "<input> <output> --game <game> --banks <Pack>\\<bank>'.");
        var stockHashes = stock.Entries.Select(entry => entry.Hash).ToHashSet();
        var definitions = addon.Entries.Select(entry => entry.Hash).Distinct().ToArray();
        if (definitions.Any(name => stockHashes.Contains(name) || stockDefinitions.Contains(name)))
            throw new InvalidDataException("The addon Sounds module defines a hash already in a stock Sounds module.");
        if (definitions.Any(registered.Contains))
            throw new InvalidDataException("Two addon Sounds modules define the same hash.");
        var labels = new List<string>();
        var declared = new HashSet<(uint SoundSet, uint Event)>();
        var byHash = addon.Entries.ToLookup(entry => entry.Hash);
        foreach (var item in events)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.Event))
                throw new InvalidDataException("An audio event declaration needs its Event name.");
            uint sound = GtaHash.Joaat(item.Event);
            uint soundSet = string.IsNullOrWhiteSpace(item.SoundSet) ? 0 : GtaHash.Joaat(item.SoundSet);
            if (!declared.Add((soundSet, sound)))
                throw new InvalidDataException($"The event '{item.Event}' is declared twice in the same sound set.");
            if (soundSet == 0 ? !byHash.Contains(sound) : !byHash[soundSet].Any(entry => addon.HasSoundSetEvent(entry.Offset, sound)))
                throw new InvalidDataException($"The native Sounds module does not define '{item.Event}' in the requested scope.");
            labels.Add(soundSet == 0 ? item.Event : $"{item.SoundSet}/{item.Event}");
        }
        registered.UnionWith(definitions);
        return labels;
    }

    internal static IEnumerable<uint> Definitions(byte[] data) => new SoundsRel(data).Entries.Select(entry => entry.Hash);

    internal static IEnumerable<string> RegisteredSounds(byte[] list) => ReadChunkList(list)
        .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Select(line => line.Split(':')).Where(parts => parts.Length == 3 && parts[2] == "Sounds").Select(parts => parts[1]);

    internal static byte[] Register(byte[] original, IEnumerable<string> modules)
    {
        string stock = ReadChunkList(original);
        var present = stock.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(':')).Where(parts => parts.Length == 3).Select(parts => parts[1])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        string newline = stock.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var output = new StringBuilder(stock);
        if (!stock.EndsWith('\n'))
            output.Append(newline);
        foreach (string module in modules)
        {
            if (!present.Add(module))
                throw new InvalidDataException($"The Sounds module '{module}' is already registered in this audio chunk list.");
            output.Append("BaseCommon:").Append(module).Append(":Sounds").Append(newline);
        }
        return Encoding.ASCII.GetBytes(output.ToString());
    }

    /// <summary>What keeps the game from finding names in a Sounds REL, or nothing for a file in stock order.</summary>
    internal static IReadOnlyList<string> GameOrderProblems(byte[] data) => GameOrderProblems(new SoundsRel(data));

    static List<string> GameOrderProblems(SoundsRel rel)
    {
        var problems = new List<string>();
        int index = CountDescents(rel.Entries.Select(entry => IndexKey(entry.Hash)));
        if (index != 0)
            problems.Add($"name index out of bucket order at {index} of {rel.Entries.Length} entries");
        var sets = SoundSets(rel);
        int rows = sets.Count(set => CountDescents(Enumerable.Range(0, set.Rows).Select(row => (ulong)rel.EventAt(set.Offset, row))) != 0);
        if (rows != 0)
            problems.Add($"{rows} sound set(s) with rows out of event order");
        if (rel.Lists == null)
            return problems;
        foreach (int list in RelocationLists)
            if (CountDescents(rel.Fixups(list).Select(word => (ulong)word)) != 0)
                problems.Add($"relocation list {list} not ascending");
        var soundIds = rel.Fixups(SoundIdList).ToHashSet();
        var references = rel.Fixups(ReferenceList).ToHashSet();
        int unlinked = sets.Sum(set => Enumerable.Range(0, set.Rows).Count(row =>
        {
            uint at = (uint)(set.Offset + 7 + row * SoundSetRowSize);
            return !soundIds.Contains(at + 4) || !references.Contains(at + 8);
        }));
        if (unlinked != 0)
            problems.Add($"{unlinked} sound set row(s) without the sound ID and reference relocations stock rows have");
        return problems;
    }

    /// <summary>
    /// Puts a Sounds REL in the order the game looks names up in: the name index in low-byte buckets, each SoundSet's rows
    /// by event joaat (moving every relocation inside a row with it), each row with the sound ID and reference relocations
    /// stock rows have, and the relocation lists ascending. Records, offsets and tables keep their bytes.
    /// </summary>
    internal static byte[] RestoreGameOrder(byte[] data)
    {
        var rel = new SoundsRel(data);
        if (rel.Lists == null)
            throw new InvalidDataException("The Sounds REL ends after its name index; expected its five fixup lists.");
        byte[] output = data.AsSpan(0, rel.TablesEnd).ToArray();
        var fixups = RelocationLists.ToDictionary(list => list, list => rel.Fixups(list).ToHashSet());
        foreach (var set in SoundSets(rel))
        {
            int start = set.Offset + 7, end = start + set.Rows * SoundSetRowSize;
            var moved = RelocationLists.ToDictionary(list => list,
                list => fixups[list].Where(word => word >= start && word < end).ToArray());
            foreach (int list in RelocationLists)
                fixups[list].ExceptWith(moved[list]);
            var order = Enumerable.Range(0, set.Rows).OrderBy(row => rel.EventAt(set.Offset, row)).ToArray();
            for (int to = 0; to < order.Length; to++)
            {
                int from = order[to], source = start + from * SoundSetRowSize, target = start + to * SoundSetRowSize;
                data.AsSpan(source, SoundSetRowSize).CopyTo(output.AsSpan(target));
                foreach (int list in RelocationLists)
                    foreach (uint word in moved[list].Where(word => word >= source && word < source + SoundSetRowSize))
                        fixups[list].Add((uint)(word - source + target));
                fixups[SoundIdList].Add((uint)target + 4);
                fixups[ReferenceList].Add((uint)target + 8);
            }
        }
        var index = rel.Entries.OrderBy(entry => IndexKey(entry.Hash)).ToArray();
        using var stream = new MemoryStream();
        stream.Write(output);
        using var writer = new BinaryWriter(stream);
        writer.Write(index.Length);
        foreach (var entry in index)
        {
            writer.Write(entry.Hash);
            writer.Write(entry.Offset - 8);
        }
        for (int list = 1; list < ListWidths.Length; list++)
        {
            if (fixups.TryGetValue(list, out var words))
            {
                writer.Write(words.Count);
                foreach (uint word in words.Order())
                    writer.Write(word);
            }
            else
            {
                writer.Write(rel.Lists[list].Length / ListWidths[list]);
                writer.Write(rel.Lists[list]);
            }
        }
        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>The joaat the game gives a bank name such as <c>Core.Resident\hud</c>: separators fold to '/' first.</summary>
    internal static uint BankHash(string name) => GtaHash.Joaat(name.Replace('\\', '/'));

    /// <summary>The bank names of a Sounds REL's bank name table, decrypted with whichever game key fits.</summary>
    internal static IReadOnlyList<string> BankNames(byte[] data, Gta6SoundKeys keys) => ReadBankNames(new SoundsRel(data), keys).Names;

    /// <summary>The banks the REL's simple sounds name (relocation list 2) that its bank name table lacks.</summary>
    internal static IReadOnlyList<uint> MissingBanks(byte[] data, Gta6SoundKeys keys)
    {
        var rel = new SoundsRel(data);
        var listed = ReadBankNames(rel, keys).Names.Select(BankHash).ToHashSet();
        return BankFields(rel).Where(bank => !listed.Contains(bank)).Order().ToArray();
    }

    /// <summary>The SoundSet rows (file offsets) that name a simple sound without a category.</summary>
    internal static int BareRowCount(byte[] data) => BareRows(new SoundsRel(data)).Count;

    /// <summary>
    /// Makes a Sounds REL's addon sounds playable: adds the given banks (<c>Pack\bank</c>) that its simple sounds name to
    /// its bank name table, puts each SoundSet row that names a simple sound without a category behind a wrapper with
    /// <paramref name="category"/>, and restores the game's lookup order. Refuses a REL whose sounds would still name an
    /// unlisted bank. <paramref name="module"/> picks the key for an empty bank name table.
    /// </summary>
    internal static byte[] Complete(byte[] data, string module, IReadOnlyList<string> banks, Gta6SoundKeys keys, string category,
        List<string> log)
    {
        var rel = new SoundsRel(data);
        if (rel.Lists == null)
            throw new InvalidDataException("The Sounds REL ends after its name index; expected its five fixup lists.");
        var (names, key) = ReadBankNames(rel, keys);
        key ??= keys.For(module);
        var listed = names.Select(BankHash).ToHashSet();
        var fields = BankFields(rel).ToHashSet();
        foreach (string bank in banks)
        {
            uint hash = BankHash(bank);
            if (listed.Contains(hash))
                log.Add($"{bank} is already in the bank name table.");
            else if (!fields.Contains(hash))
                throw new InvalidDataException($"No simple sound in the REL names the bank '{bank}'.");
            else
            {
                names.Add(bank);
                listed.Add(hash);
                log.Add($"Added {bank} to the bank name table.");
            }
        }
        var unlisted = fields.Where(bank => !listed.Contains(bank)).Order().ToArray();
        if (unlisted.Length != 0)
            throw new InvalidDataException("Simple sounds name banks missing from the bank name table (" + string.Join(", ",
                unlisted.Select(bank => $"0x{bank:X8}")) + "). Give each as --banks <Pack>\\<bank>, for example Core.Resident\\my_bank.");

        var payload = new List<byte>(rel.Slice(0, rel.PayloadEnd).ToArray());
        var index = rel.Entries.ToList();
        var links = new List<byte>(rel.Lists[4]);
        var fixups = RelocationLists.ToDictionary(list => list, list => rel.Fixups(list));
        var defined = index.Select(entry => entry.Hash).ToHashSet();
        uint categoryHash = GtaHash.Joaat(category);
        var bare = BareRows(rel);
        foreach (int row in bare)
        {
            uint wrapper = GtaHash.Joaat($"o6_category_{rel.At(row):x8}_{rel.At(row + 4):x8}");
            if (!defined.Add(wrapper))
                throw new InvalidDataException($"The wrapper name 0x{wrapper:X8} is already defined in the REL.");
            int at = payload.Count;
            payload.AddRange(WrapperHeader);
            payload.AddRange(BitConverter.GetBytes(categoryHash));
            payload.AddRange(BitConverter.GetBytes(rel.At(row + 4)));
            payload.AddRange(Enumerable.Repeat((byte)0xFF, 8));
            index.Add(new(wrapper, at));
            fixups[SoundIdList].Add((uint)(at + WrapperChild));
            fixups[ReferenceList].Add((uint)(at + WrapperChild + 4));
            uint link = (uint)(links.Count / 8);
            links.AddRange(BitConverter.GetBytes(wrapper));
            links.AddRange(BitConverter.GetBytes(LinkKind));
            BinaryPrimitives.WriteUInt32LittleEndian(CollectionsMarshal.AsSpan(payload)[(row + 4)..], link);
        }
        if (bare.Count != 0)
            log.Add($"Put {bare.Count} sound set row(s) behind a wrapper with the category '{category}'.");
        BinaryPrimitives.WriteUInt32LittleEndian(CollectionsMarshal.AsSpan(payload)[4..], (uint)(payload.Count - 8));

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(payload.ToArray());
        writer.Write(rel.Slice(rel.PayloadEnd, rel.BankNamesAt - rel.PayloadEnd));
        byte[] table = WriteBankNames(names, key);
        writer.Write(table.Length);
        writer.Write(table);
        writer.Write(index.Count);
        foreach (var entry in index)
        {
            writer.Write(entry.Hash);
            writer.Write(entry.Offset - 8);
        }
        for (int list = 1; list < ListWidths.Length; list++)
        {
            byte[] items = list == 4 ? [.. links] : fixups.TryGetValue(list, out var words)
                ? [.. words.SelectMany(BitConverter.GetBytes)] : rel.Lists[list];
            writer.Write(items.Length / ListWidths[list]);
            writer.Write(items);
        }
        writer.Flush();
        return RestoreGameOrder(stream.ToArray());
    }

    /// <summary>The bank joaats in simple sounds' bank fields, which relocation list 2 lists.</summary>
    static HashSet<uint> BankFields(SoundsRel rel) => rel.Lists == null ? [] : rel.Fixups(BankList).Select(at => rel.At((int)at)).ToHashSet();

    static List<int> BareRows(SoundsRel rel)
    {
        var rows = new List<int>();
        if (rel.Lists == null)
            return rows;
        var records = rel.Entries.GroupBy(entry => entry.Hash).ToDictionary(group => group.Key, group => group.First().Offset);
        foreach (var set in SoundSets(rel))
            for (int row = 0, at = set.Offset + 7; row < set.Rows; row++, at += SoundSetRowSize)
                if (rel.Link(rel.At(at + 4)) is uint name && records.TryGetValue(name, out int record)
                    && rel.ByteAt(record) == SimpleSoundKind && (rel.ByteAt(record + 1) & CategoryFlag) == 0)
                    rows.Add(at);
        return rows;
    }

    /// <summary>
    /// The bank name table: a count, then XXTEA-encrypted {count offsets from the strings' start, NUL-terminated names,
    /// NUL padding to four bytes}. Gives the names and the key that fits (null for an empty table).
    /// </summary>
    static (List<string> Names, byte[]? Key) ReadBankNames(SoundsRel rel, Gta6SoundKeys keys)
    {
        int length = (int)rel.At(rel.BankNamesAt);
        uint count = rel.At(rel.BankNamesAt + 4);
        var encrypted = rel.Slice(rel.BankNamesAt + 8, length - 4);
        if (count == 0 && encrypted.IsEmpty)
            return ([], null);
        foreach (byte[] key in new[] { keys.Common, keys.Other })
        {
            byte[] plain = encrypted.ToArray();
            Crypto.Xxtea.Decrypt(plain, key);
            if (ParseBankNames(plain, count) is { } names)
                return (names, key);
        }
        throw new InvalidDataException("The Sounds REL's bank name table does not decrypt with the game's keys.");
    }

    static List<string>? ParseBankNames(byte[] plain, uint count)
    {
        if (count > plain.Length / 4)
            return null;
        int strings = (int)count * 4;
        var names = new List<string>((int)count);
        int previous = -1;
        for (int i = 0; i < count; i++)
        {
            int at = (int)BinaryPrimitives.ReadUInt32LittleEndian(plain.AsSpan(i * 4));
            if (at <= previous || at >= plain.Length - strings)
                return null;
            int end = plain.AsSpan(strings + at).IndexOf((byte)0);
            if (end <= 0 || plain.AsSpan(strings + at, end).ContainsAnyExceptInRange((byte)0x20, (byte)0x7E))
                return null;
            names.Add(Encoding.ASCII.GetString(plain, strings + at, end));
            previous = at;
        }
        return names;
    }

    static byte[] WriteBankNames(List<string> names, byte[] key)
    {
        if (names.Count == 0)
            return new byte[4];
        var strings = new List<byte>();
        var offsets = new List<byte>();
        foreach (string name in names)
        {
            offsets.AddRange(BitConverter.GetBytes(strings.Count));
            strings.AddRange(Encoding.ASCII.GetBytes(name));
            strings.Add(0);
        }
        strings.AddRange(new byte[(4 - strings.Count % 4) % 4]);
        byte[] plain = [.. offsets, .. strings];
        Crypto.Xxtea.Encrypt(plain, key);
        return [.. BitConverter.GetBytes(names.Count), .. plain];
    }

    /// <summary>The distinct SoundSet records the name index points at.</summary>
    static List<(int Offset, int Rows)> SoundSets(SoundsRel rel) => rel.Entries.Select(entry => entry.Offset).Distinct()
        .Select(offset => (Offset: offset, Rows: rel.SoundSetRows(offset))).Where(set => set.Rows >= 0).ToList();

    static int CountDescents(IEnumerable<ulong> keys)
    {
        int descents = 0;
        ulong? previous = null;
        foreach (ulong key in keys)
        {
            if (key < previous)
                descents++;
            previous = key;
        }
        return descents;
    }

    static string ReadChunkList(byte[] data)
    {
        if (data.Length == 0 || data.Any(c => c is > 126 or < 32 && c is not (13 or 10 or 9)))
            throw new InvalidDataException("The stock audio chunk list is not an ASCII text file.");
        return Encoding.ASCII.GetString(data);
    }

    readonly record struct IndexEntry(uint Hash, int Offset);

    sealed class SoundsRel
    {
        readonly byte[] data;
        readonly int dataEnd;
        public uint Version { get; }
        public IndexEntry[] Entries { get; }
        /// <summary>Where the two post-payload tables end and the name index's count starts.</summary>
        public int TablesEnd { get; }
        /// <summary>The payload's end: the payload length word counts from file offset 8.</summary>
        public int PayloadEnd => dataEnd;
        /// <summary>Where the second post-payload table, the bank name table, starts (at its length word).</summary>
        public int BankNamesAt { get; private set; }
        /// <summary>The five counted lists after the index (lists 1 to 5), or null for a file that ends after its index.</summary>
        public byte[][]? Lists { get; }

        public SoundsRel(byte[] data)
        {
            this.data = data;
            if (data.Length < 12 || Word(0) != SoundsType || Word(4) < 4 || Word(4) > data.Length - 8)
                throw new InvalidDataException("Expected a native GTA VI type-166 Sounds REL file.");
            dataEnd = 8 + (int)Word(4);
            Version = Word(8);
            // The payload is followed by two length-prefixed tables, then the {name joaat, offset from payload start} index.
            BankNamesAt = SkipTable(dataEnd);
            int at = TablesEnd = SkipTable(BankNamesAt);
            uint count = Word(at);
            at += 4;
            if (count > (data.Length - at) / 8)
                throw new InvalidDataException("The Sounds REL index extends beyond the input.");
            Entries = new IndexEntry[count];
            for (int index = 0; index < Entries.Length; index++, at += 8)
            {
                uint offset = Word(at + 4);
                if (offset >= dataEnd - 8)
                    throw new InvalidDataException("A Sounds REL index offset is outside the payload.");
                Entries[index] = new(Word(at), 8 + (int)offset);
            }
            if (at == data.Length)
                return;
            Lists = new byte[ListWidths.Length][];
            for (int list = 1; list < ListWidths.Length; list++)
            {
                uint items = Word(at);
                at += 4;
                if (items > (data.Length - at) / ListWidths[list])
                    throw new InvalidDataException("A Sounds REL fixup list extends beyond the input.");
                Lists[list] = data.AsSpan(at, (int)items * ListWidths[list]).ToArray();
                at += Lists[list].Length;
            }
            if (at != data.Length)
                throw new InvalidDataException("The Sounds REL has data after its fixup lists.");
        }

        /// <summary>The file offsets in a relocation list (2, 3 or 5).</summary>
        public List<uint> Fixups(int list)
        {
            var words = new List<uint>(Lists![list].Length / 4);
            for (int at = 0; at < Lists[list].Length; at += 4)
                words.Add(BinaryPrimitives.ReadUInt32LittleEndian(Lists[list].AsSpan(at)));
            return words;
        }

        /// <summary>The row count of the SoundSet at a file offset, or -1 when another record kind starts there.</summary>
        public int SoundSetRows(int offset)
        {
            // SoundSet = kind byte, 4 bytes of header, u16 count, followed by {event joaat, sound ID, flags}.
            if (offset > dataEnd - 7 || data[offset] != SoundSetKind)
                return -1;
            int count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + 5));
            if (count > (dataEnd - offset - 7) / SoundSetRowSize)
                throw new InvalidDataException("A Sounds REL sound set extends beyond the payload.");
            return count;
        }

        public bool HasSoundSetEvent(int offset, uint key)
        {
            int count = SoundSetRows(offset);
            for (int index = 0, at = offset + 7; index < count; index++, at += SoundSetRowSize)
                if (Word(at) == key)
                    return true;
            return false;
        }

        public uint EventAt(int offset, int row) => Word(offset + 7 + row * SoundSetRowSize);

        public uint At(int offset) => Word(offset);

        public byte ByteAt(int offset) => data[offset];

        public ReadOnlySpan<byte> Slice(int start, int length) => data.AsSpan(start, length);

        /// <summary>The {name joaat, kind} link a sound ID indexes (list 4).</summary>
        public uint? Link(uint soundId) => Lists == null || soundId >= Lists[4].Length / 8 ? null
            : BinaryPrimitives.ReadUInt32LittleEndian(Lists[4].AsSpan((int)soundId * 8));

        int SkipTable(int at)
        {
            uint length = Word(at);
            if (length < 4 || length > data.Length - at - 4)
                throw new InvalidDataException("A Sounds REL table extends beyond the input.");
            return at + 4 + (int)length;
        }

        uint Word(int offset)
        {
            if (offset < 0 || offset > data.Length - 4)
                throw new InvalidDataException("The Sounds REL data is truncated.");
            return BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
        }
    }
}
