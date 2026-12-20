using System.Buffers.Binary;
using System.Text;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public class Gta6AudioConfigTests
{
    const uint Relocated = 0x5EED1234;

    [Fact]
    public void RegistersResidentBankAfterThePacksRowsAndMovesLaterObjects()
    {
        var (config, names) = AudioConfig();
        var (registered, table) = Gta6AudioConfig.RegisterBanks(config, names, "Core.Resident", "alarms",
            [new("o6_test", 5000, 0x260)]);

        uint bank = GtaHash.Joaat("Core.Resident/o6_test"), slot = GtaHash.Joaat("Core.Resident.O6_Test");
        Assert.Equal(new[] { GtaHash.Joaat("Core.Props/door"), GtaHash.Joaat("Core.Resident/alarms"), bank, GtaHash.Joaat("Core.Score/stem") },
            Gta6AudioConfig.BankRows(registered));
        Assert.Equal(new[] { GtaHash.Joaat("Core.Props.Door"), GtaHash.Joaat("Core.Resident.Alarms"), slot },
            Gta6AudioConfig.SlotList(registered));
        Assert.Equal((bank, 5000u, 0x800u), Gta6AudioConfig.WaveSlots(registered)[slot]);
        Assert.True(table.AsSpan().EndsWith("Core.Resident.O6_Test\0"u8));
        Assert.True(table.AsSpan().StartsWith(names));

        // The trailing object moved by one bank row and one slot entry, and its relocation with it.
        var (relocation, index) = Tail(registered);
        Assert.Equal(Relocated, BinaryPrimitives.ReadUInt32LittleEndian(registered.AsSpan((int)relocation)));
        Assert.Equal(index.OrderBy(hash => (hash & 0xFF, hash)), index);

        Assert.Throws<InvalidDataException>(() => Gta6AudioConfig.RegisterBanks(registered, table, "Core.Resident", "alarms",
            [new("o6_test", 5000, 0x260)]));
        Assert.Throws<InvalidDataException>(() => Gta6AudioConfig.RegisterBanks(config, names, "Core.Resident", "missing",
            [new("o6_other", 5000, 0x260)]));
    }

    /// <summary>The first list-1 relocation and the index hashes of a type-26 REL.</summary>
    static (uint Relocation, List<uint> Index) Tail(byte[] data)
    {
        int at = 8 + (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        for (int table = 0; table < 2; table++)
            at += 4 + (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));
        int count = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));
        var index = Enumerable.Range(0, count).Select(entry => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at + 4 + 8 * entry))).ToList();
        at += 4 + 8 * count;
        return (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at + 4)), index);
    }

    /// <summary>
    /// A small AudioConfig: a Core.Props slot, the Core.Resident.Alarms slot, BankSizes with a row each for Core.Props,
    /// Core.Resident and Core.Score, WaveSlotsList, and a trailing object holding a relocated word (list 1).
    /// </summary>
    static (byte[] Config, byte[] Names) AudioConfig()
    {
        var names = new MemoryStream();
        uint Name(string text)
        {
            uint at = (uint)names.Length;
            names.Write(Encoding.ASCII.GetBytes(text + "\0"));
            return at;
        }
        using var payload = new MemoryStream();
        using var output = new BinaryWriter(payload);
        var index = new List<(uint Hash, uint At)>();
        void Begin(string name, byte kind)
        {
            index.Add((GtaHash.Joaat(name), (uint)payload.Length));
            output.Write(kind | Name(name) << 8);
            output.Write(0xAAAAAAAAu);
        }
        void Slot(string name, string bank, uint size, uint category)
        {
            Begin(name, 0x08);
            foreach (uint word in new[] { 0u, 0x800u, size, GtaHash.Joaat(bank), 0u, size, category, 0u, 0u })
                output.Write(word);
        }
        output.Write(0x045A88EAu);
        Slot("Core.Props.Door", "Core.Props/door", 1000, 0x1111);
        Slot("Core.Resident.Alarms", "Core.Resident/alarms", 2000, 0x2222);
        Begin("BankSizes", 0x1B);
        output.Write(3u);
        foreach (var (bank, size, code) in new[] { ("Core.Props/door", 1000u, 2u), ("Core.Resident/alarms", 2000u, 4u), ("Core.Score/stem", 3000u, 1u) })
            foreach (uint word in new[] { GtaHash.Joaat(bank), size, size, 0x800u, 0x3333u, code })
                output.Write(word);
        Begin("WaveSlotsList", 0x09);
        output.Write(2u);
        output.Write(GtaHash.Joaat("Core.Props.Door"));
        output.Write(GtaHash.Joaat("Core.Resident.Alarms"));
        Begin("Trailing", 0x10);
        uint relocated = (uint)payload.Length + 8;
        output.Write(Relocated);
        output.Flush();

        using var file = new MemoryStream();
        using var rel = new BinaryWriter(file);
        rel.Write(26u);
        rel.Write((uint)payload.Length);
        rel.Write(payload.ToArray());
        rel.Write(4u); rel.Write(0u); rel.Write(4u); rel.Write(0u);
        rel.Write(index.Count);
        foreach (var (hash, at) in index.OrderBy(entry => (entry.Hash & 0xFF, entry.Hash)))
        {
            rel.Write(hash);
            rel.Write(at);
        }
        rel.Write(1u); rel.Write(relocated); // List 1.
        rel.Write(0u); rel.Write(0u);         // Lists 2 and 3.
        rel.Write(1u); rel.Write(0xC0FFEEu); rel.Write(16u); // List 4: one link.
        rel.Write(0u);                        // List 5.
        return (file.ToArray(), names.ToArray());
    }
}
