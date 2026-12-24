using System.IO.Compression;
using System.Xml.Linq;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

/// <summary>The addons' items in the story mode's list of unlocks.</summary>
public class Gta6ItemUnlocksTests
{
    static string Story => Path.Combine(Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "", Gta6ItemCatalog.Archive);

    sealed class Gta6DataFactAttribute : FactAttribute
    {
        public Gta6DataFactAttribute()
        {
            if (!File.Exists(Story) || !File.Exists(Rpf9Keys.DefaultFile))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    /// <summary>The game's own list, and its awards.</summary>
    internal static readonly Lazy<byte[]> List = new(() => Gta6ItemMaps.Extract(Story, Rpf9Keys.Load(Rpf9Keys.DefaultFile), Gta6ItemUnlocks.ListPath));
    internal static readonly Lazy<byte[]> Awards = new(() => Gta6ItemMaps.Extract(Story, Rpf9Keys.Load(Rpf9Keys.DefaultFile), Gta6ItemUnlocks.AwardsNestedPath, Gta6ItemUnlocks.AwardsPath));

    // The items of the Contender's two specs, both in the first award.
    const uint Contender = 0xC79273DF, Contender2 = 0x2349A0CF;

    /// <summary>A file of the item database in an archive of its own, as the story pack holds it.</summary>
    internal static Rpf9ArchiveTests.Payload Nested(ulong id, string nestedPath, string path, byte[] data)
    {
        var deflated = new MemoryStream();
        using (var deflate = new DeflateStream(deflated, CompressionLevel.Fastest, leaveOpen: true))
            deflate.Write(data);
        // (The tables hold the hashes of paths without their extensions. The record flag 0x10000, above the 40 bits of the
        // data's place, marks a file stored as one raw deflate stream.)
        byte[] nested = Rpf9ArchiveTests.BuildArchive(2, id, new Rpf9ArchiveTests.Payload(deflated.ToArray(), data.Length, 0x10000, Path.ChangeExtension(path, null)));
        return new(nested, nested.Length, 0, Path.ChangeExtension(nestedPath, null));
    }

    /// <summary>The two files as the story pack holds them: the list in the pack itself, with a list of its chunks.</summary>
    internal static Rpf9ArchiveTests.Payload[] Stored(ulong awardsId)
    {
        var (chain, chunks) = Gta6AddonParts.FileChain(List.Value);
        return
        [
            new(chain, List.Value.Length, Path: Path.ChangeExtension(Gta6ItemUnlocks.ListPath, null), Chunks: chunks),
            Nested(awardsId, Gta6ItemUnlocks.AwardsNestedPath, Gta6ItemUnlocks.AwardsPath, Awards.Value),
        ];
    }

    [Gta6DataFact]
    public void TheListHoldsEveryItemOfTheGame()
    {
        uint[] keys = Gta6ItemUnlocks.Keys(List.Value);
        Assert.Equal(keys.Distinct().Order(), keys);
        Assert.Empty(Gta6ItemCatalog.Keys(Gta6ItemCatalog.Extract(Story, Rpf9Keys.Load(Rpf9Keys.DefaultFile))).Except(keys));
        Assert.Contains(Contender, Gta6ItemUnlocks.AwardedKeys(Awards.Value));
    }

    [Gta6DataFact]
    public void AnAddonIsUnlockedWhereItsDonorIsAndNowhereElse()
    {
        uint car = GtaHash.Joaat("testcar"), other = GtaHash.Joaat("testcar2"), locked = GtaHash.Joaat("testcar3");
        uint lockedDonor = Gta6ItemUnlocks.Keys(List.Value).Except(Gta6ItemUnlocks.AwardedKeys(Awards.Value)).First();
        var (list, awards, left) = Gta6ItemUnlocks.AddItems(List.Value, Awards.Value, [new(Contender, car), new(lockedDonor, locked), new(Contender2, other)]);

        // One whose donor no award has is in neither file: in the list alone, a save would hold it as locked for good.
        Assert.Equal(locked, Assert.Single(left).Key);
        Assert.Equal(Gta6ItemUnlocks.Keys(List.Value).Append(car).Append(other).Order(), Gta6ItemUnlocks.Keys(list));
        Assert.Equal(Gta6ItemUnlocks.AwardedKeys(Awards.Value).Append(car).Append(other).Order(), Gta6ItemUnlocks.AwardedKeys(awards).Order());

        // The awards: everything as it was, but for a copy of the donor's row in each award that has it.
        var before = Written(Awards.Value);
        var after = Written(awards);
        Assert.Equal(before.Select(award => award.Award), after.Select(award => award.Award));
        foreach (var (old, own) in before.Zip(after))
        {
            var donors = old.Rows.Where(row => row.Key is Contender or Contender2);
            Assert.Equal(old.Rows.Concat(donors.Select(row => (Key: row.Key == Contender ? car : other, row.Flags))).OrderBy(row => row.Key), own.Rows);
        }
        Assert.Equal(2, after.Sum(award => award.Rows.Count) - before.Sum(award => award.Rows.Count));
        // No two rows share a list of flags.
        var pointers = after.SelectMany(award => award.Pointers).Where(pointer => pointer != 0).ToList();
        Assert.Equal(pointers.Count, pointers.Distinct().Count());
    }

    [Gta6DataFact]
    public void OnlyTheListsOwnBlockAndCountChange()
    {
        byte[] edited = Gta6ItemUnlocks.AddItems(List.Value, Awards.Value, [new(Contender, 1), new(Contender2, 2)]).List;
        var (before, after) = (Gta6Pso.Load(List.Value), Gta6Pso.Load(edited));
        Assert.True(after.ChecksumValid);
        Assert.Equal(before.Blocks.Select(block => block.TypeHash), after.Blocks.Select(block => block.TypeHash));
        Assert.Equal([0, 2 * sizeof(uint)], after.Blocks.Zip(before.Blocks, (own, stock) => own.Length - stock.Length));
        Assert.Equal([16, 18], Enumerable.Range(0, before.Block(1).Length).Where(i => before.Block(1)[i] != after.Block(1)[i]));
    }

    [Gta6DataFact]
    public void NothingToUnlockChangesNothing()
    {
        var (list, awards, left) = Gta6ItemUnlocks.AddItems(List.Value, Awards.Value, [new(1, 2)]);
        Assert.Same(List.Value, list);
        Assert.Same(Awards.Value, awards);
        Assert.Single(left);
        Assert.Throws<InvalidOperationException>(() => Gta6ItemUnlocks.AddItems(List.Value, Awards.Value, [new(Contender, Contender2)]));
    }

    // Each award's rows as the file's XML has them: the key and the flags; and where their flags are.
    static List<(string Award, List<(uint Key, string Flags)> Rows, List<ulong> Pointers)> Written(byte[] file)
    {
        var pso = Gta6Pso.Load(file);
        Assert.True(pso.ChecksumValid);
        var rows = pso.Blocks[Enumerable.Range(0, pso.Blocks.Count).First(i => pso.Blocks[i].TypeHash == 0x283BC1D8)];
        var pointers = file.AsSpan(rows.Offset, rows.Length).ToArray().Chunk(24).Select(row => BitConverter.ToUInt64(row, 8)).ToList();
        var awards = Named(XDocument.Load(new MemoryStream(Gta6PsoXml.Write(pso, new Gta6PsoNames(null, null)).Xml)), "awards").Single().Elements();
        return [.. awards.Select((award, i) =>
        {
            var list = award.Descendants("UNK_MEMBER_0xD7010B19").ToList();
            var items = list.SelectMany(e => e.Elements())
                .Select(row => (Convert.ToUInt32(Named(row, "key").First().Value, 16), Named(row, "flags").Single().ToString())).ToList();
            list.ForEach(e => e.RemoveAll());
            return (award.ToString(), items, i == 0 ? pointers : []);
        })];

        // (The names list may not be there.)
        static IEnumerable<XElement> Named(XContainer parent, string name) =>
            parent.Descendants().Where(e => e.Name.LocalName == name || e.Name.LocalName == $"UNK_MEMBER_0x{GtaHash.Joaat(name):X8}");
    }
}
