using System.Buffers.Binary;
using System.Text;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Crypto;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public class Gta6SoundAddonTests
{
    static readonly byte[] CommonKey = [.. Enumerable.Range(0, 16).Select(i => (byte)i)];
    static readonly byte[] OtherKey = [.. Enumerable.Range(0, 16).Select(i => (byte)(0xF0 - i))];
    static readonly Gta6SoundKeys TestKeys = Gta6SoundKeys.CreateUnverified(CommonKey, OtherKey);

    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6AudioFactAttribute : FactAttribute
    {
        public Gta6AudioFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "audio.rpf")) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    [Fact]
    public void XxteaMatchesTheReferenceAndRoundTrips()
    {
        byte[] words = [.. Enumerable.Range(0, 8).SelectMany(i => BitConverter.GetBytes(i))];
        byte[] data = (byte[])words.Clone();
        Xxtea.Encrypt(data, CommonKey);
        Assert.Equal(Convert.FromHexString("7D554D7E461EB3D746930A13177A41205A7190F0ADBBC513D9A6D49E94BFB955"), data);
        Xxtea.Decrypt(data, CommonKey);
        Assert.Equal(words, data);
        byte[] pair = "OpenSix!"u8.ToArray();
        Xxtea.Encrypt(pair, CommonKey);
        Assert.Equal(Convert.FromHexString("056B46C4BD7A8187"), pair);
    }

    [Fact]
    public void CompletesAddonSoundsWithBankNamesAndCategoryWrappers()
    {
        const string stockBank = @"Core.Resident\hud", addonBank = @"Core.Resident\o6_test";
        byte[] data = SimpleSoundRel("o6_set", "o6_event", "o6_event_simple", addonBank, [stockBank], OtherKey);
        Assert.Equal(1, Gta6SoundAddon.BareRowCount(data));
        Assert.Equal(new[] { Gta6SoundAddon.BankHash(addonBank) }, Gta6SoundAddon.MissingBanks(data, TestKeys));
        byte[] template = SoundSet("stock_set", "stock_event");
        Assert.Contains("without a category", Assert.Throws<InvalidDataException>(() => Gta6SoundAddon.Validate(template, data,
            [new("o6_event", "o6_set")], [], [])).Message);
        Assert.Throws<InvalidDataException>(() => Gta6SoundAddon.Complete(data, "o6_module", [], TestKeys, "frontend_game", []));
        Assert.Throws<InvalidDataException>(() => Gta6SoundAddon.Complete(data, "o6_module", [addonBank, @"Core.Resident\unused"],
            TestKeys, "frontend_game", []));

        var log = new List<string>();
        byte[] completed = Gta6SoundAddon.Complete(data, "o6_module", [addonBank, stockBank], TestKeys, "frontend_game", log);
        Assert.Equal(3, log.Count);
        Assert.Equal(0, Gta6SoundAddon.BareRowCount(completed));
        Assert.Empty(Gta6SoundAddon.MissingBanks(completed, TestKeys));
        Assert.Empty(Gta6SoundAddon.GameOrderProblems(completed));
        Assert.Equal(new[] { stockBank, addonBank }, Gta6SoundAddon.BankNames(completed, TestKeys));
        // The table keeps the key it was encrypted with.
        Assert.Equal(new[] { stockBank, addonBank }, DecryptBankNames(completed, OtherKey));
        Assert.Equal(new[] { "o6_set/o6_event" }, Gta6SoundAddon.Validate(template, completed, [new("o6_event", "o6_set")], [], [], TestKeys));

        // The row now names a kind-6 wrapper with the category, whose child is the simple sound the row named.
        var (records, links) = Layout(completed);
        uint wrapper = links[(int)BitConverter.ToUInt32(completed, records[GtaHash.Joaat("o6_set")] + 7 + 4)];
        int at = records[wrapper];
        Assert.Equal(new byte[] { 0x06, 0x0B, 0x00, 0x04, 0x04, 0xBC, 0x02 }, completed.AsSpan(at, 7).ToArray());
        Assert.Equal(GtaHash.Joaat("frontend_game"), BitConverter.ToUInt32(completed, at + 7));
        Assert.Equal(GtaHash.Joaat("o6_event_simple"), links[(int)BitConverter.ToUInt32(completed, at + 11)]);
        Assert.Equal(completed, Gta6SoundAddon.Complete(completed, "o6_module", [], TestKeys, "frontend_game", []));
    }

    [Fact]
    public void AnEmptyBankNameTableTakesTheModulesKey()
    {
        const string bank = @"Core.Resident\o6_test";
        byte[] data = SimpleSoundRel("o6_set", "o6_event", "o6_event_simple", bank, [], CommonKey);
        byte[] common = Gta6SoundAddon.Complete(data, "o6_sounds_common", [bank], TestKeys, "frontend_game", []);
        byte[] other = Gta6SoundAddon.Complete(data, "o6_sounds", [bank], TestKeys, "frontend_game", []);
        Assert.Equal(new[] { bank }, DecryptBankNames(common, CommonKey));
        Assert.Equal(new[] { bank }, DecryptBankNames(other, OtherKey));
    }

    [Gta6AudioFact]
    public void StockSoundsListEveryBankAndComeBackIdentical()
    {
        string executable = Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName);
        var keys = Rpf9Keys.FindInExecutable(executable)!;
        var soundKeys = Gta6SoundKeys.FindInExecutable(executable)!;
        using var audio = Rpf9Archive.Open(Path.Combine(Gta6Folder, "audio.rpf"), keys);
        using var metadata = audio.OpenNested(audio.Entries.Single(entry => entry.IsArchive && entry.NameHash == Rpf9Names.Hash("core.metadata")));
        byte[] sounds = metadata.Extract(metadata.Entries.Single(entry => entry.Index == 13));
        Assert.Equal(4990, Gta6SoundAddon.BankNames(sounds, soundKeys).Count);
        Assert.Empty(Gta6SoundAddon.MissingBanks(sounds, soundKeys));
        Assert.Equal(0, Gta6SoundAddon.BareRowCount(sounds));
        Assert.Equal(sounds, Gta6SoundAddon.Complete(sounds, "sounds_common", [], soundKeys, "frontend_game", []));
    }
    [Fact]
    public void RegistersNativeSoundModuleAlongsideStockModules()
    {
        byte[] stockList = "BaseCommon:sounds_common:Sounds\r\nBase:sounds:Sounds\r\n"u8.ToArray();
        byte[] updated = Gta6SoundAddon.Register(stockList, ["custom_feedback"]);
        Assert.True(updated.AsSpan().StartsWith(stockList));
        Assert.Equal(new[] { "sounds_common", "sounds", "custom_feedback" }, Gta6SoundAddon.RegisteredSounds(updated));
        Assert.Throws<InvalidDataException>(() => Gta6SoundAddon.Register(updated, ["custom_feedback"]));
        Assert.Equal("custom_feedback", Gta6SoundAddon.ModuleName("config/custom_feedback.dat166.rel"));
        Assert.Throws<InvalidDataException>(() => Gta6SoundAddon.ModuleName("config/custom_feedback.rel"));
    }

    [Fact]
    public void UsesSoundSetScopeAndRejectsStockAndAddonNameCollisions()
    {
        byte[] stock = SoundSet("stock_set", "stock_event");
        byte[] addon = SoundSet("custom_set", "custom_event");
        var stockDefinitions = Gta6SoundAddon.Definitions(stock).ToHashSet();
        var registered = new HashSet<uint>();
        Assert.Throws<InvalidDataException>(() => Gta6SoundAddon.Validate(stock, addon,
            [new("missing", "custom_set")], stockDefinitions, registered));
        Assert.Throws<InvalidDataException>(() => Gta6SoundAddon.Validate(stock, addon,
            [new("custom_event", "stock_set")], stockDefinitions, registered));
        Assert.Equal(new[] { "custom_set/custom_event" }, Gta6SoundAddon.Validate(stock, addon,
            [new("custom_event", "custom_set")], stockDefinitions, registered));
        Assert.Throws<InvalidDataException>(() => Gta6SoundAddon.Validate(stock, addon,
            [new("custom_event", "custom_set")], stockDefinitions, registered));
        Assert.Throws<InvalidDataException>(() => Gta6SoundAddon.Validate(stock, stock,
            [new("stock_event", "stock_set")], stockDefinitions, []));
    }

    [Fact]
    public void RestoresTheGameLookupOrderAndMovesRowRelocations()
    {
        string[] names = ["ordered_set", "other_record", "third_record"];
        string[] events = ["event_a", "event_b", "event_c"];
        byte[] shuffled = OrderTestRel(names, events, out uint[] rowSoundIds);
        Assert.Equal(3, Gta6SoundAddon.GameOrderProblems(shuffled).Count);

        byte[] ordered = Gta6SoundAddon.RestoreGameOrder(shuffled);
        Assert.Empty(Gta6SoundAddon.GameOrderProblems(ordered));
        Assert.Equal(ordered, Gta6SoundAddon.RestoreGameOrder(ordered));
        Assert.Equal(names.Select(name => GtaHash.Joaat(name)).OrderBy(hash => (hash & 0xFF, hash)), Gta6SoundAddon.Definitions(ordered));

        // The set's rows are sorted by event and keep their own sound IDs; records outside the rows keep their bytes.
        const int rows = 8 + 4 + 7;
        var byEvent = events.Select((name, row) => (Event: GtaHash.Joaat(name), SoundId: rowSoundIds[row])).OrderBy(row => row.Event).ToArray();
        for (int row = 0; row < byEvent.Length; row++)
        {
            Assert.Equal(byEvent[row].Event, BitConverter.ToUInt32(ordered, rows + 12 * row));
            Assert.Equal(byEvent[row].SoundId, BitConverter.ToUInt32(ordered, rows + 12 * row + 4));
        }
        Assert.Equal(shuffled.AsSpan(rows + 36, 8 + 8).ToArray(), ordered.AsSpan(rows + 36, 8 + 8).ToArray());
        // One reference relocation was missing from a row, so the file grows by one list word.
        Assert.Equal(shuffled.Length + 4, ordered.Length);

        byte[] stock = SoundSet("stock_set", "stock_event");
        Assert.Throws<InvalidDataException>(() => Gta6SoundAddon.Validate(stock, shuffled, [new("event_a", "ordered_set")],
            Gta6SoundAddon.Definitions(stock).ToHashSet(), []));
        Assert.Equal(new[] { "ordered_set/event_a" }, Gta6SoundAddon.Validate(stock, ordered, [new("event_a", "ordered_set")],
            Gta6SoundAddon.Definitions(stock).ToHashSet(), []));
    }

    /// <summary>
    /// A Sounds REL with every kind of disorder: the index written in descending bucket order, a SoundSet whose rows are in
    /// descending event order and the last row without its reference relocation (list 3).
    /// </summary>
    static byte[] OrderTestRel(string[] names, string[] events, out uint[] rowSoundIds)
    {
        using var bytes = new MemoryStream();
        using var output = new BinaryWriter(bytes);
        const int setAt = 4, rowsAt = setAt + 7, otherAt = rowsAt + 36, thirdAt = otherAt + 4, payload = thirdAt + 4;
        output.Write(166u);
        output.Write((uint)payload);
        output.Write(0x045A88EAu);
        output.Write((byte)0x31);
        output.Write(0xAAAAAAAAu);
        output.Write((ushort)events.Length);
        var rows = events.Select((name, row) => (Event: GtaHash.Joaat(name), SoundId: (uint)row)).OrderByDescending(row => row.Event).ToArray();
        rowSoundIds = events.Select((_, row) => (uint)row).ToArray();
        foreach (var row in rows)
        {
            output.Write(row.Event);
            output.Write(row.SoundId);
            output.Write(uint.MaxValue);
        }
        output.Write(0x00000005u); // Two four-byte records of another kind.
        output.Write(0x00000005u);
        output.Write(4u);
        output.Write(0u);
        output.Write(4u);
        output.Write(0u);
        var index = new[] { (Hash: GtaHash.Joaat(names[0]), At: setAt), (Hash: GtaHash.Joaat(names[1]), At: otherAt), (Hash: GtaHash.Joaat(names[2]), At: thirdAt) }
            .OrderByDescending(entry => (entry.Hash & 0xFF, entry.Hash)).ToArray();
        output.Write(index.Length);
        foreach (var entry in index)
        {
            output.Write(entry.Hash);
            output.Write(entry.At);
        }
        output.Write(0u); // List 1.
        output.Write(1u); // List 2: a relocation in a record outside the set.
        output.Write(8u + otherAt);
        output.Write(2u); // List 3: the last row has no reference relocation.
        output.Write(8u + rowsAt + 8);
        output.Write(8u + rowsAt + 12 + 8);
        output.Write(events.Length); // List 4: the links the sound IDs index.
        foreach (string name in events)
        {
            output.Write(GtaHash.Joaat(name + "_wave"));
            output.Write(2u);
        }
        output.Write(events.Length); // List 5: each row's sound ID.
        for (int row = 0; row < events.Length; row++)
            output.Write(8u + rowsAt + 12 * (uint)row + 4);
        return bytes.ToArray();
    }

    static byte[] SoundSet(string name, string sound)
    {
        using var bytes = new MemoryStream();
        using var output = new BinaryWriter(bytes);
        output.Write(166u);
        output.Write(23u); // Version plus one 19-byte SoundSet.
        output.Write(0x045A88EAu);
        output.Write((byte)0x31);
        output.Write(0xAAAAAAAAu);
        output.Write((ushort)1);
        output.Write(GtaHash.Joaat(sound));
        output.Write(0u);
        output.Write(uint.MaxValue);
        output.Write(4u); // Empty first post-data table.
        output.Write(0u);
        output.Write(4u); // Empty embedded names table.
        output.Write(0u);
        output.Write(1u);
        output.Write(GtaHash.Joaat(name));
        output.Write(4u); // SoundSet offset from the payload start.
        return bytes.ToArray();
    }

    /// <summary>
    /// A Sounds REL with one SoundSet whose one row names a simple sound (kind 0x0C, no category) in <paramref name="bank"/>,
    /// the bank field in relocation list 2, and a bank name table of <paramref name="listed"/> encrypted with <paramref name="key"/>.
    /// </summary>
    static byte[] SimpleSoundRel(string set, string soundEvent, string simple, string bank, string[] listed, byte[] key)
    {
        using var bytes = new MemoryStream();
        using var output = new BinaryWriter(bytes);
        const int setAt = 12, rowAt = setAt + 7, simpleAt = rowAt + 12, end = simpleAt + 17;
        output.Write(166u);
        output.Write((uint)(end - 8));
        output.Write(0x045A88EAu);
        output.Write((byte)0x31);
        output.Write(0xAAAAAAAAu);
        output.Write((ushort)1);
        output.Write(GtaHash.Joaat(soundEvent));
        output.Write(0u);
        output.Write(uint.MaxValue);
        output.Write(new byte[] { 0x0C, 0x05, 0x00, 0x01, 0x33, 0x01 });
        output.Write(Gta6SoundAddon.BankHash(bank));
        output.Write(GtaHash.Joaat(soundEvent + "_wave"));
        output.Write(new byte[3]);
        output.Write(4u); // Empty first post-data table.
        output.Write(0u);
        var offsets = new List<byte>();
        var strings = new List<byte>();
        foreach (string name in listed)
        {
            offsets.AddRange(BitConverter.GetBytes(strings.Count));
            strings.AddRange(Encoding.ASCII.GetBytes(name));
            strings.Add(0);
        }
        strings.AddRange(new byte[(4 - strings.Count % 4) % 4]);
        byte[] table = [.. offsets, .. strings];
        Xxtea.Encrypt(table, key);
        output.Write(4 + table.Length);
        output.Write(listed.Length);
        output.Write(table);
        var index = new[] { (Hash: GtaHash.Joaat(set), At: setAt), (Hash: GtaHash.Joaat(simple), At: simpleAt) }
            .OrderBy(entry => (entry.Hash & 0xFF, entry.Hash)).ToArray();
        output.Write(index.Length);
        foreach (var entry in index)
        {
            output.Write(entry.Hash);
            output.Write(entry.At - 8);
        }
        output.Write(0u); // List 1.
        output.Write(1u); // List 2: the simple sound's bank field.
        output.Write((uint)simpleAt + 6);
        output.Write(1u); // List 3: the row's reference.
        output.Write((uint)rowAt + 8);
        output.Write(1u); // List 4: the link the row's sound ID indexes.
        output.Write(GtaHash.Joaat(simple));
        output.Write(2u);
        output.Write(1u); // List 5: the row's sound ID.
        output.Write((uint)rowAt + 4);
        return bytes.ToArray();
    }

    /// <summary>A REL's records by name (file offsets) and its list-4 link names.</summary>
    static (Dictionary<uint, int> Records, List<uint> Links) Layout(byte[] data)
    {
        int at = 8 + (int)BitConverter.ToUInt32(data, 4);
        for (int table = 0; table < 2; table++)
            at += 4 + (int)BitConverter.ToUInt32(data, at);
        int count = (int)BitConverter.ToUInt32(data, at);
        var records = new Dictionary<uint, int>();
        for (int i = 0; i < count; i++)
            records[BitConverter.ToUInt32(data, at + 4 + i * 8)] = 8 + (int)BitConverter.ToUInt32(data, at + 8 + i * 8);
        at += 4 + count * 8;
        for (int list = 1; list <= 3; list++)
            at += 4 + 4 * (int)BitConverter.ToUInt32(data, at);
        var links = Enumerable.Range(0, (int)BitConverter.ToUInt32(data, at)).Select(i => BitConverter.ToUInt32(data, at + 4 + i * 8)).ToList();
        return (records, links);
    }

    static string[] DecryptBankNames(byte[] data, byte[] key)
    {
        int at = 8 + (int)BitConverter.ToUInt32(data, 4);
        at += 4 + (int)BitConverter.ToUInt32(data, at);
        int length = (int)BitConverter.ToUInt32(data, at), count = (int)BitConverter.ToUInt32(data, at + 4);
        byte[] plain = data.AsSpan(at + 8, length - 4).ToArray();
        Xxtea.Decrypt(plain, key);
        return [.. Enumerable.Range(0, count).Select(i =>
        {
            int start = count * 4 + (int)BinaryPrimitives.ReadUInt32LittleEndian(plain.AsSpan(i * 4));
            return Encoding.ASCII.GetString(plain, start, Array.IndexOf(plain, (byte)0, start) - start);
        })];
    }
}
