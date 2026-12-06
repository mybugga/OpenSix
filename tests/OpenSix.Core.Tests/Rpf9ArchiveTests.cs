using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public class Rpf9ArchiveTests
{
    // Synthetic cipher material: identity input S-boxes and T-tables that move whole bytes, so with zero round keys every
    // schedule is a byte permutation, and each schedule's output S-boxes add its own constant. Nothing of the game's.
    static readonly Lazy<Rpf9Keys> Synthetic = new(() =>
    {
        int[] shifts = [24, 16, 8, 0, 24, 16, 8, 0, 24, 16, 8, 0, 24, 16, 8, 0];
        foreach (var (table, shift) in new[] { (10, 8), (13, 16), (0, 24), (7, 0), (1, 16), (14, 8), (4, 24), (11, 0),
                     (5, 16), (2, 8), (8, 24), (15, 0), (9, 16), (6, 8), (12, 24), (3, 0) })
            shifts[table] = shift;
        var tables = new byte[Rpf9Keys.TablesLength];
        for (int box = 0; box < 16; box++)
            for (int x = 0; x < 256; x++)
            {
                tables[box * 256 + x] = (byte)x;
                BinaryPrimitives.WriteUInt32LittleEndian(tables.AsSpan(0x1000 + box * 0x400 + x * 4), (uint)x << shifts[box]);
            }
        var schedules = new byte[Rpf9Keys.SchedulesLength];
        for (int key = 0; key < Rpf9Keys.ScheduleCount; key++)
        {
            var schedule = schedules.AsSpan(key * Rpf9Keys.ScheduleLength, Rpf9Keys.ScheduleLength);
            schedule[0] = 0x8E;
            schedule[1] = 0x9B;
            schedule[2] = 0x3B;
            schedule[3] = 0x4E;
            for (int i = 0; i < 16 * 256; i++)
                schedule[4 + 0xF0 + i] = (byte)((i & 0xFF) ^ (0x11 * key + 0x5A));
        }
        return Rpf9Keys.CreateUnverified(tables, schedules);
    });

    /// <summary>Encrypts with a synthetic schedule by inverting its byte permutation, learned from unit blocks.</summary>
    static void EncryptCbc(Span<byte> data, int schedule)
    {
        var cipher = Synthetic.Value.Cipher(schedule);
        var zero = new byte[16];
        var baseline = new byte[16];
        cipher.DecryptBlock(zero, baseline);
        var source = new int[16];
        var unit = new byte[16];
        var output = new byte[16];
        for (int j = 0; j < 16; j++)
        {
            Array.Clear(unit);
            unit[j] = 0xFF;
            cipher.DecryptBlock(unit, output);
            int i = Enumerable.Range(0, 16).Single(index => output[index] != baseline[index]);
            source[i] = j;
        }
        Span<byte> previous = stackalloc byte[16];
        Span<byte> plain = stackalloc byte[16];
        Rpf9CipherIv.CopyTo(previous);
        for (int pos = 0; pos + 16 <= data.Length; pos += 16)
        {
            var block = data.Slice(pos, 16);
            for (int i = 0; i < 16; i++)
                plain[i] = (byte)(block[i] ^ previous[i]);
            for (int i = 0; i < 16; i++)
                block[source[i]] = (byte)(plain[i] ^ baseline[i]);
            block.CopyTo(previous);
        }
    }

    static ReadOnlySpan<byte> Rpf9CipherIv => Convert.FromHexString("C17AAD4C53D60EFAD601D6AEBA5FC60E");

    sealed record Payload(byte[] Stored, long DeclaredSize, uint Flags = 0xFF00, string? Path = null);

    // The 8-byte column name hashes the game's tables use for the file records and the path hashes beside them.
    static ReadOnlySpan<byte> FileColumnHash => [0x89, 0x09, 0xC5, 0xF2, 0xFA, 0x0D, 0xF7, 0x33];
    static ReadOnlySpan<byte> NameColumnHash => [0x1F, 0xF1, 0x74, 0xCE, 0x2D, 0xB7, 0xBC, 0x73];

    /// <summary>Builds an archive as the game lays them out: header, encrypted table, then 16-byte aligned payloads.</summary>
    static byte[] BuildArchive(int schedule, params Payload[] payloads)
    {
        const int tablePrefix = 0x170;
        // Long tables push the payloads back, in 1 KB steps.
        int payloadStart = Math.Max(0x400, (Rpf9Header.Size + tablePrefix + payloads.Length * 32 + 0x3FF) & ~0x3FF);
        var random = new Random(schedule);
        var offsets = new List<long>();
        long end = payloadStart;
        foreach (var payload in payloads)
        {
            offsets.Add(end);
            end = (end + payload.Stored.Length + 0x7FF) & ~0x7FFL;
        }
        var archive = new byte[end];
        var header = archive.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(header, Rpf9Archive.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(header[0x04..], (uint)payloadStart);
        BinaryPrimitives.WriteUInt32LittleEndian(header[0x08..], (uint)payloadStart - 0x20);
        BinaryPrimitives.WriteUInt64LittleEndian(header[0x10..], 0x1122334455667788);
        BinaryPrimitives.WriteUInt32LittleEndian(header[0x18..], 0x47A00);
        BinaryPrimitives.WriteUInt32LittleEndian(header[0x1C..], 0x150);
        BinaryPrimitives.WriteUInt16LittleEndian(header[0x20..], 6);
        BinaryPrimitives.WriteUInt16LittleEndian(header[0x22..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(header[0x24..], (uint)payloads.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(header[0x28..], 0xDA72573E);
        BinaryPrimitives.WriteUInt32LittleEndian(header[0x2C..], 0x90F02);
        BinaryPrimitives.WriteUInt32LittleEndian(header[0x30..], 0x10);

        var table = archive.AsSpan(Rpf9Header.Size, payloadStart - Rpf9Header.Size);
        random.NextBytes(table[..tablePrefix]);
        for (int i = 0; i < payloads.Length; i++)
        {
            var record = table.Slice(tablePrefix + i * 24, 24);
            BinaryPrimitives.WriteUInt32LittleEndian(record, (uint)(offsets[i] / 16));
            BinaryPrimitives.WriteUInt32LittleEndian(record[4..], payloads[i].Flags);
            BinaryPrimitives.WriteUInt32LittleEndian(record[8..], (uint)((payloads[i].Stored.Length + 15) / 16));
            BinaryPrimitives.WriteUInt32LittleEndian(record[16..], (uint)payloads[i].DeclaredSize);
            payloads[i].Stored.CopyTo(archive, offsets[i]);
        }
        // The column of name hashes that follows the records in the game's tables.
        int nameColumn = tablePrefix + payloads.Length * 24;
        if (payloads.Any(payload => payload.Path != null))
        {
            // Describe the file and name columns in the prefix, so the reader finds the path hashes beside the records.
            static void Describe(Span<byte> table, int at, ReadOnlySpan<byte> hash, int offset, ushort recordSize, int count)
            {
                hash.CopyTo(table[at..]);
                BinaryPrimitives.WriteUInt32LittleEndian(table[(at + 8)..], (uint)count);
                BinaryPrimitives.WriteUInt32LittleEndian(table[(at + 12)..], (uint)offset);
                BinaryPrimitives.WriteUInt16LittleEndian(table[(at + 16)..], recordSize);
                BinaryPrimitives.WriteUInt16LittleEndian(table[(at + 18)..], 0);
            }
            Describe(table, 0x10, FileColumnHash, tablePrefix, 24, payloads.Length);
            Describe(table, 0x28, NameColumnHash, nameColumn, 8, payloads.Length);
            for (int i = 0; i < payloads.Length; i++)
                BinaryPrimitives.WriteUInt64LittleEndian(table[(nameColumn + i * 8)..],
                    payloads[i].Path is { } path ? Rpf9Names.Hash(path) : 0);
        }
        else
            random.NextBytes(table[nameColumn..][..(payloads.Length * 8)]);
        EncryptCbc(table, schedule);
        return archive;
    }

    /// <summary>A chain of zlib streams of at most 64 KB each, every one starting on a 16-byte boundary.</summary>
    static byte[] ZlibChain(byte[] data)
    {
        var output = new MemoryStream();
        for (int at = 0; at < data.Length; at += 0x10000)
        {
            using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
                zlib.Write(data, at, Math.Min(0x10000, data.Length - at));
            while (output.Length % 16 != 0)
                output.WriteByte(0);
        }
        return output.ToArray();
    }

    static byte[] Compressible(int length, int seed)
    {
        var random = new Random(seed);
        var data = new byte[length];
        for (int i = 0; i < data.Length; i++)
            data[i] = (byte)(i % 97 < 60 ? random.Next(4) : 'a' + i % 13);
        return data;
    }

    [Fact]
    public void OpensSyntheticArchiveWithTheScheduleThatDecryptsItsTable()
    {
        byte[] xml = Encoding.ASCII.GetBytes("<?xml version=\"1.0\"?><CDataFileMgr__ContentsOfDataFileXml />");
        byte[] text = Encoding.ASCII.GetBytes("plain text\r\nsecond line\r\n");
        byte[] large = Compressible(150_000, 1);
        byte[] opaque = [0xB8, 0x1E, 0xB1, 0xB7, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];
        byte[] nested = BuildArchive(2, new Payload(text, text.Length, 0));
        byte[] bytes = BuildArchive(6,
            new Payload(xml, xml.Length),
            new Payload(ZlibChain(large), large.Length),
            new Payload(opaque, 4000),
            new Payload(nested, nested.Length, 0));

        using var archive = Rpf9Archive.Open(new MemoryStream(bytes), "synthetic.rpf", Synthetic.Value);

        Assert.Equal(6, archive.KeySchedule);
        Assert.Equal(4u, archive.Header.EntryCount);
        Assert.Equal(10, archive.Header.EntryStride);
        Assert.Equal("00000400.xml", archive.Entries[0].Path);
        Assert.Equal(["xml", "bin", "bin", "rpf"], archive.Entries.Select(entry => Path.GetExtension(entry.Path)[1..]));
        Assert.All(archive.Entries, entry => Assert.Equal($"{entry.Offset:x8}", Path.GetFileNameWithoutExtension(entry.Path)));
        Assert.Equal(xml, archive.Extract(archive.Entries[0]));

        var compressed = archive.Entries[1];
        Assert.Equal(Rpf9Compression.Zlib, compressed.Compression);
        Assert.Equal(large.Length, compressed.Size);
        Assert.Equal(large, archive.Extract(compressed));
        using (var stream = archive.OpenFile(compressed))
        {
            var copy = new MemoryStream();
            stream.CopyTo(copy);
            Assert.Equal(large, copy.ToArray());
        }

        // Data that the table says expands but is not zlib is read as it is stored, as forge9 does.
        Assert.Equal(Rpf9Compression.Unknown, archive.Entries[2].Compression);
        Assert.Equal(opaque, archive.Extract(archive.Entries[2]));

        var nestedEntry = archive.Entries[3];
        Assert.True(nestedEntry.IsArchive);
        using var inner = archive.OpenNested(nestedEntry);
        Assert.Equal(2, inner.KeySchedule);
        var innerEntry = Assert.Single(inner.Entries);
        Assert.Equal("00000400.txt", innerEntry.Path);
        using var innerStream = inner.OpenFile(innerEntry);
        Assert.Equal(text.Length, innerStream.Length);
        var innerBytes = new byte[text.Length];
        innerStream.ReadExactly(innerBytes);
        Assert.Equal(text, innerBytes);
    }

    [Fact]
    public void ResolvesRealPathsFromTheNameColumn()
    {
        byte[] xml = Encoding.ASCII.GetBytes("<?xml version=\"1.0\"?><CWeather />");
        byte[] opaque = [0xB8, 0x1E, 0xB1, 0xB7, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];
        byte[] nested = BuildArchive(2, new Payload(Encoding.ASCII.GetBytes("hi\r\n"), 4, 0));
        byte[] bytes = BuildArchive(6,
            new Payload(xml, xml.Length, Path: "data/levels/americas/weather.xml"),
            new Payload(opaque, 4000, Path: "props/signs/am_sign"),
            new Payload(nested, nested.Length, 0, Path: "dlc/patch/stream"),
            new Payload(opaque, 4000)); // no path in the list: keeps its offset name

        // The reader sees the name hashes even without a list, but only shows the offset names.
        using (var bare = Rpf9Archive.Open(new MemoryStream(bytes), "weather.rpf", Synthetic.Value))
        {
            Assert.All(bare.Entries, entry => Assert.False(entry.IsNamed));
            Assert.All(bare.Entries, entry => Assert.NotNull(entry.NameHash));
            Assert.Equal(Rpf9Names.Hash("data/levels/americas/weather.xml"), bare.Entries[0].NameHash);
            Assert.All(bare.Entries, entry => Assert.Equal($"{entry.Offset:x8}", Path.GetFileNameWithoutExtension(entry.Path)));
        }

        var names = new Rpf9Names();
        names.Add("data/levels/americas/weather.xml");
        names.Add("props/signs/am_sign");
        names.Add("DLC/Patch/Stream"); // stored lower case with forward slashes
        using var archive = Rpf9Archive.Open(new MemoryStream(bytes), "weather.rpf", Synthetic.Value, names);

        Assert.True(archive.Entries[0].IsNamed);
        Assert.Equal("data/levels/americas/weather.xml", archive.Entries[0].Path);
        Assert.True(archive.Entries[1].IsNamed);
        Assert.Equal("props/signs/am_sign", archive.Entries[1].Path); // a "bin" file keeps its name without an extension
        var archiveEntry = archive.Entries[2];
        Assert.True(archiveEntry.IsNamed);
        Assert.True(archiveEntry.IsArchive);
        Assert.Equal("dlc/patch/stream.rpf", archiveEntry.Path); // ".rpf" is added to nested archives
        Assert.False(archive.Entries[3].IsNamed);
        Assert.Equal($"{archive.Entries[3].Offset:x8}.bin", archive.Entries[3].Path);

        using var inner = archive.OpenNested(archiveEntry);
        Assert.Single(inner.Entries);
    }

    [Fact]
    public void NamesAnArchiveAsItIsOpened()
    {
        // A meta file naming one entry, an entry named after a file the list knows from elsewhere, and a numbered part.
        byte[] meta = Encoding.ASCII.GetBytes("<?xml version=\"1.0\"?><CMapData><name>platform:/levels/americas/props/am_sign_01</name></CMapData>");
        byte[] opaque = [0xB8, 0x1E, 0xB1, 0xB7, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];
        byte[] bytes = BuildArchive(6,
            new Payload(meta, meta.Length, Path: "data/signs.xml"),
            new Payload(opaque, 4000, Path: "levels/americas/props/am_sign_01"),
            new Payload(opaque, 4000, Path: "levels/americas/props/am_fence"),
            new Payload(opaque, 4000, Path: "levels/americas/props/am_sign_02"),
            new Payload(opaque, 4000));

        var names = new Rpf9Names();
        names.Add("data/signs.xml");
        names.Add("elsewhere/am_fence.zdr");
        using var archive = Rpf9Archive.Open(new MemoryStream(bytes), "props.rpf", Synthetic.Value, names);
        Assert.Equal(1, archive.Entries.Count(entry => entry.IsNamed));
        Assert.False(archive.ApplyNewNames());

        int found = Rpf9ArchiveNamer.Name(archive, names);

        Assert.Equal(3, found);
        Assert.True(archive.ApplyNewNames());
        Assert.Equal("levels/americas/props/am_sign_01", archive.Entries[1].Path); // from the meta file's string
        Assert.Equal("levels/americas/props/am_fence", archive.Entries[2].Path); // a name known elsewhere, in this folder
        Assert.Equal("levels/americas/props/am_sign_02", archive.Entries[3].Path); // counted on from a name found
        Assert.False(archive.Entries[4].IsNamed);
        Assert.Equal(0, Rpf9ArchiveNamer.Name(archive, names));
    }

    [Fact]
    public void NamesNavmeshTilesByTheirGridCell()
    {
        byte[] opaque = [0xB8, 0x1E, 0xB1, 0xB7, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];
        byte[] bytes = BuildArchive(6, new Payload(opaque, 4000, Path: "navmesh[162][334]"), new Payload(opaque, 4000, Path: "navmesh[7][980]"));
        var names = new Rpf9Names();
        using var archive = Rpf9Archive.Open(new MemoryStream(bytes), "navmeshes0.rpf", Synthetic.Value, names);
        foreach (var entry in archive.Entries)
            entry.DetectedExtension = "znv";

        Assert.Equal(2, Rpf9ArchiveNamer.Name(archive, names));
        Assert.True(names.Contains(Rpf9Names.Hash("navmesh[162][334]")));
        Assert.True(names.Contains(Rpf9Names.Hash("navmesh[7][980]")));
    }

    /// <summary>An archive of resources of one type at the given paths, opened with <paramref name="names"/>.</summary>
    static Rpf9Archive TypedArchive(string archiveName, string type, Rpf9Names names, params string[] paths)
    {
        byte[] opaque = [0xB8, 0x1E, 0xB1, 0xB7, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];
        byte[] bytes = BuildArchive(6, [.. paths.Select(path => new Payload(opaque, 4000, Path: path))]);
        var archive = Rpf9Archive.Open(new MemoryStream(bytes), archiveName, Synthetic.Value, names);
        foreach (var entry in archive.Entries)
            entry.DetectedExtension = type;
        return archive;
    }

    [Fact]
    public void NamesPedPartVariantsAndLods()
    {
        var names = new Rpf9Names();
        names.Add("head_mr1_afr_000_m_full");
        using var archive = TypedArchive("metapeds_head_mr.rpf", "zdd", names,
            "head_mr1_afr_000_m_full", "head_mr1_afr_000_m_full+hi", "head_mr1_afr_000_m_full+lo",
            "head_mr1_afr_000_m_full_lod", "head_mr1_afr_000_m_full_lod2", "head_mr1_afr_000_m_full_lod3", "head_mr1_afr_000_m_nope");

        Assert.Equal(5, Rpf9ArchiveNamer.Name(archive, names));
        Assert.True(names.Contains(Rpf9Names.Hash("head_mr1_afr_000_m_full+hi")));
        Assert.True(names.Contains(Rpf9Names.Hash("head_mr1_afr_000_m_full_lod3")));
        Assert.False(names.Contains(Rpf9Names.Hash("head_mr1_afr_000_m_nope")));
    }

    [Fact]
    public void NamesSecondaryMotionAfterTheDrawableItMoves()
    {
        // The hair drawable is in another archive; its secondary motion is split into pieces, each with LODs.
        var names = new Rpf9Names();
        names.Add("hairbob_fr1_000_wavy_l06_non_sr_n_full");
        using var archive = TypedArchive("characters_secondary_motion.rpf", "zsm", names,
            "hairbob_fr1_000_wavy_l06_non_sr_n_base", "hairbob_fr1_000_wavy_l06_non_sr_n_base_lod1",
            "hairbob_fr1_000_wavy_l06_non_sr_n_top_lod3", "hairbob_fr1_000_wavy_l06_non_sr_n_main2");

        Assert.Equal(4, Rpf9ArchiveNamer.Name(archive, names));
        Assert.True(archive.ApplyNewNames());
        Assert.Equal("hairbob_fr1_000_wavy_l06_non_sr_n_top_lod3.zsm", archive.Entries[2].Path);
    }

    [Fact]
    public void NamesMapBoundsAfterTheAreaOfTheirArchive()
    {
        // A merged area's bounds are numbered from 0 within each section, with high-detail copies under "hi@".
        var names = new Rpf9Names();
        using (var merged = TypedArchive("lo_fts_merged.rpf", "zbn", names, "lo_fts_01_0", "lo_fts_01_1", "lo_fts_01_10", "hi@lo_fts_01_0",
            "lo_fts_02b_3", "lo_fts_02b", "lo_fts_99_x"))
        {
            // Section 02b is found as an entry of its own first; then its bounds are counted.
            Assert.Equal(6, Rpf9ArchiveNamer.Name(merged, names));
            Assert.False(names.Contains(Rpf9Names.Hash("lo_fts_99_x")));
        }

        // A terrain tile's archive holds bounds named after the tile; counting stops 40 numbers past the last found.
        using var tile = TypedArchive("n13_w07.rpf", "zbn", names, "n13_w07_0", "n13_w07_39", "n13_w07_79", "n13_w07_127", "hi@n13_w07_12");
        Assert.Equal(4, Rpf9ArchiveNamer.Name(tile, names));
        Assert.False(names.Contains(Rpf9Names.Hash("n13_w07_127")));
    }

    [Fact]
    public void NamesMapPlacementsAfterTheSectionsOfTheirArea()
    {
        var names = new Rpf9Names();
        using var archive = TypedArchive("tw10_metadata.rpf", "zmap", names, "tw10_01", "tw10_01b", "tw10_01_generic",
            "tw10_01_instances_0", "tw10_01_instances_1", "tw10_01_instances_med_hd_0", "tw10_01b_strm_0", "tw10_01b_long_2",
            "tw10_metadata", "tw10_01_other");

        Assert.Equal(9, Rpf9ArchiveNamer.Name(archive, names));
        Assert.False(names.Contains(Rpf9Names.Hash("tw10_01_other")));

        // The archives of a terrain block hold the placements of each of its tiles, maps and bounds of one name.
        using var block = TypedArchive("n13_w05_n14_w06_instance_placement.rpf", "zmap", names, "n13_w05_n14_w06_placement",
            "n14_w06_placement_instances_0", "n14_w06_placement_instances_med_3", "n13_w05_placement_instances_long_lod_0");
        block.Entries[1].DetectedExtension = "zbn";
        Assert.Equal(4, Rpf9ArchiveNamer.Name(block, names));
        Assert.Equal(["n13_w05", "n13_w06", "n14_w05", "n14_w06"], Rpf9NameRules.TerrainTiles("n13_w05_n14_w06"));
        Assert.Empty(Rpf9NameRules.TerrainTiles("tw10"));
        Assert.Equal("n13_w05_n16_w08", Rpf9NameRules.AreaName("levels/americas/map/terrain/n13_w05_n16_w08_instance_placement.rpf"));
        Assert.Equal("nb", Rpf9NameRules.AreaName("nb_merged.rpf"));
    }

    [Fact]
    public void CountsOnFromUnpaddedNumbers()
    {
        var names = new Rpf9Names();
        names.Add("core_7");
        var paths = Enumerable.Range(0, 13).Select(n => $"core_{n}").Append("core_0100").Append("int_hse_1_gfa_b0").ToArray();
        using var archive = TypedArchive("gesture.rpf", "zascd", names, paths);

        Assert.Equal(12, Rpf9ArchiveNamer.Name(archive, names)); // core_0 to core_12 but 7, which was known
        Assert.False(names.Contains(Rpf9Names.Hash("core_0100"))); // padded numbers are swept, not counted

        // Every number is tried until 40 in a row name nothing.
        Assert.Equal("a/b_", Rpf9NameRules.TrailingNumberRoot("a/b_3.zbn"));
        Assert.Null(Rpf9NameRules.TrailingNumberRoot("a/b_03"));
        Assert.Null(Rpf9NameRules.TrailingNumberRoot("a/b_x"));
        var tried = new List<string>();
        Rpf9NameRules.CountOn("a/b_", path => { tried.Add(Encoding.ASCII.GetString(path)); return false; }, _ => false);
        Assert.Equal(Enumerable.Range(0, Rpf9NameRules.CountGap).Select(n => $"a/b_{n}"), tried);
    }

    [Fact]
    public void CountsTheLetteredSeriesANameIsIn()
    {
        // An interior's minimap tiles are lettered by floor and numbered within it.
        var names = new Rpf9Names();
        names.Add("int_grg_3_gfa_bespoke_b21");
        using var archive = TypedArchive("minimap_maps_bvh.rpf", "zbdr", names, "int_grg_3_gfa_bespoke_b21", "int_grg_3_gfa_bespoke_b0",
            "int_grg_3_gfa_bespoke_a0", "int_grg_3_gfa_bespoke_a1", "int_grg_3_gfa_bespoke_p12", "int_grg_3_gfa_bespoke_x");

        Assert.Equal(4, Rpf9ArchiveNamer.Name(archive, names));
        Assert.False(names.Contains(Rpf9Names.Hash("int_grg_3_gfa_bespoke_x")));
        Assert.Equal("int_grg_3_gfa_bespoke_", Rpf9NameRules.LetterSeriesRoot("int_grg_3_gfa_bespoke_b21"));
        Assert.Null(Rpf9NameRules.LetterSeriesRoot("int_grg_3_gfa_bespoke21"));
    }

    [Fact]
    public void KeepsWhetherASavedNameListIsPartial()
    {
        string file = Path.Combine(Path.GetTempPath(), $"opensix-names-{Guid.NewGuid():N}.txt");
        try
        {
            var names = new Rpf9Names { IsPartial = true };
            names.Add("data/version.txt");
            names.Save(file);
            var loaded = Rpf9Names.Load(file);
            Assert.True(loaded.IsPartial);
            Assert.Equal(Rpf9Names.Version, Rpf9Names.SavedVersion(file));
            Assert.True(loaded.Contains(Rpf9Names.Hash("data/version.txt")));

            loaded.IsPartial = false;
            loaded.Save(file);
            Assert.False(Rpf9Names.Load(file).IsPartial);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void LoadsAListAsAddingEachLineDoes()
    {
        // Lines written by hand: mixed case, backslashes, leading slashes, a duplicate and a non-ASCII letter.
        string[] lines = ["Data\\Version.txt", "/levels/americas/props", "data/version.txt", "", "# comment", "/", "audio/Café.awc",
            .. Enumerable.Range(0, 70_000).Select(i => $"anim/clip_{i}.zcd")];
        string file = Path.Combine(Path.GetTempPath(), $"opensix-names-{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllLines(file, lines);
            var expected = new Rpf9Names();
            foreach (string line in lines.Where(line => line.Length > 0 && line[0] != '#'))
                expected.Add(line);
            var progress = new List<double>();
            var loaded = Rpf9Names.Load(file, new SynchronousProgress(progress.Add));

            Assert.Equal(expected.Count, loaded.Count);
            Assert.Equal(expected.Paths.Order(StringComparer.Ordinal), loaded.Paths.Order(StringComparer.Ordinal));
            Assert.Equal(expected.AddedSince(0), loaded.AddedSince(0));
            Assert.Equal(1, progress[^1]);
        }
        finally
        {
            File.Delete(file);
        }
    }

    sealed class SynchronousProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value)
        {
            lock (this)
                report(value);
        }
    }

    [Fact]
    public void RecognizesTheEntriesOfALongTableReadFromDisk()
    {
        // Long tables are recognized in parallel, from a file through a second handle; the result is the same.
        byte[] xml = Encoding.ASCII.GetBytes("<?xml version=\"1.0\"?><x/>");
        byte[] text = Encoding.ASCII.GetBytes("plain text\r\n");
        byte[] large = Compressible(5_000, 3);
        byte[] compressed = ZlibChain(large);
        byte[] opaque = [0xB8, 0x1E, 0xB1, 0xB7, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];
        var payloads = Enumerable.Range(0, 400).Select(i => (i % 4) switch
        {
            0 => new Payload(xml, xml.Length),
            1 => new Payload(text, text.Length),
            2 => new Payload(compressed, large.Length),
            _ => new Payload(opaque, 4000),
        }).ToArray();
        string file = Path.Combine(Path.GetTempPath(), $"opensix-rpf9-{Guid.NewGuid():N}.rpf");
        try
        {
            File.WriteAllBytes(file, BuildArchive(4, payloads));
            using var archive = Rpf9Archive.Open(file, Synthetic.Value);

            Assert.Equal(400, archive.Entries.Count);
            Assert.All(archive.Entries, entry =>
            {
                var (extension, compression) = (entry.Index % 4) switch
                {
                    0 => ("xml", Rpf9Compression.None),
                    1 => ("txt", Rpf9Compression.None),
                    2 => ("bin", Rpf9Compression.Zlib),
                    _ => ("bin", Rpf9Compression.Unknown),
                };
                Assert.Equal(extension, entry.DetectedExtension);
                Assert.Equal(compression, entry.Compression);
                Assert.Equal($"{entry.Offset:x8}.{extension}", entry.Path);
            });
            Assert.Equal(large, archive.Extract(archive.Entries[2]));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void DecryptsLongTablesInParallelRunsAsInOneChain()
    {
        var cipher = Synthetic.Value.Cipher(3);
        var data = Compressible(1_000_003, 7);
        var chained = data.ToArray();
        cipher.DecryptCbc(chained.AsSpan());
        cipher.DecryptCbc(data);
        Assert.Equal(chained, data);
    }

    [Fact]
    public void HashesPathsTheWayTheTablesDo()
    {
        // Normalization: '\' becomes '/', letters lower case, leading slashes dropped; the extension is part of the path.
        Assert.Equal(Rpf9Names.Hash("data/version.txt"), Rpf9Names.Hash("\\DATA\\Version.txt"));
        Assert.Equal(Rpf9Names.Hash("data/version.txt"), Rpf9Names.Hash("/data/version.txt"));
        Assert.NotEqual(Rpf9Names.Hash("data/version"), Rpf9Names.Hash("data/version.txt"));
        // MurmurHash3 x64 128-bit, first half, seed 0 — cross-checked against a reference implementation.
        Assert.Equal(0ul, Murmur3.Hash64(ReadOnlySpan<byte>.Empty));
        Assert.Equal(KnownMurmur, Murmur3.Hash64(Encoding.ASCII.GetBytes("data/levels/americas/weather.xml")));
        Assert.Equal(KnownMurmur, Rpf9Names.Hash("data/levels/americas/weather.xml"));

        var names = new Rpf9Names();
        Assert.True(names.Add("Data\\Version.txt"));
        Assert.False(names.Add("data/version.txt")); // same hash, already present
        Assert.Equal("data/version.txt", names.Find(Rpf9Names.Hash("data/version.txt")));
        Assert.False(names.Contains(KnownMurmur)); // weather.xml was never added
    }

    const ulong KnownMurmur = 0xD6A66C3B46CEA0DF;

    [Fact]
    public void SalvagesAnEmptyListingWhenNoScheduleDecryptsAndNothingIsRecoverable()
    {
        byte[] bytes = BuildArchive(3, new Payload(new byte[32], 32));
        // Corrupt the encrypted records so no schedule yields valid entries; the zero payload has nothing to recover.
        for (int i = 0x40 + 0x170; i < 0x40 + 0x170 + 24; i++)
            bytes[i] ^= 0x5A;
        using var archive = Rpf9Archive.Open(new MemoryStream(bytes), "bad.rpf", Synthetic.Value);
        Assert.True(archive.IsSalvaged);
        Assert.Equal(-1, archive.KeySchedule);
        Assert.Empty(archive.Entries);
    }

    [Fact]
    public void SalvagesZlibFilesFromTheDataRegionWhenNoScheduleDecrypts()
    {
        byte[] large = Compressible(150_000, 7);
        byte[] small = Compressible(900, 8);
        byte[] bytes = BuildArchive(5,
            new Payload(ZlibChain(large), large.Length),
            new Payload(ZlibChain(small), small.Length));
        // Corrupt both encrypted records so no schedule decrypts the table, forcing the data-region scan.
        for (int i = 0x40 + 0x170; i < 0x40 + 0x170 + 48; i++)
            bytes[i] ^= 0x3C;

        using var archive = Rpf9Archive.Open(new MemoryStream(bytes), "salvaged.rpf", Synthetic.Value);

        Assert.True(archive.IsSalvaged);
        Assert.Equal(-1, archive.KeySchedule);
        Assert.Equal(2, archive.Entries.Count);
        Assert.All(archive.Entries, entry => Assert.Equal(Rpf9Compression.Zlib, entry.Compression));
        Assert.Equal(large.Length, archive.Entries[0].Size);
        Assert.Equal(large, archive.Extract(archive.Entries[0]));
        Assert.Equal(small, archive.Extract(archive.Entries[1]));
        // Named by offset, as forge9 does, since the table that held the names could not be read.
        Assert.Equal("00000400", Path.GetFileNameWithoutExtension(archive.Entries[0].Path));
    }

    [Fact]
    public void FindsRecordsOnlyWhereEveryOneLiesInThePayload()
    {
        var table = new byte[0x200];
        new Random(5).NextBytes(table);
        void Write(int at, uint units, uint stored, uint size)
        {
            Array.Clear(table, at, 24);
            BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(at), units);
            BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(at + 4), 0xFF00);
            BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(at + 8), stored);
            BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(at + 16), size);
        }
        // appdata0.rpf's two entries: one before the second's offset, the second ending at the trailer.
        Write(0x88, 0x36, 0x1F, 0x3D0);
        Write(0xA0, 0x100, 0x127, 0x4BC0);
        var entries = Rpf9Archive.FindRecords(table, 2, 0x360, 0x2270)!;
        Assert.Equal([(0x360L, 0x1F0L, 0x3D0L), (0x1000L, 0x1270L, 0x4BC0L)],
            entries.Select(entry => (entry.Offset, entry.StoredSize, entry.DeclaredSize)));
        Assert.Null(Rpf9Archive.FindRecords(table, 2, 0x360, 0x2260));
        Assert.Null(Rpf9Archive.FindRecords(table, 3, 0x360, 0x2270));
    }

    [Fact]
    public void ReadsResourceRecordsBesideOrInsteadOfFileRecords()
    {
        // Many nested archives describe their files with 20-byte resource records (column 4B1B2D23FB0A18BA): page flags,
        // stored size / 16, offset / 16 and a kind. They decrypt with the usual schedules; only the layout differs.
        byte[] table = [];
        void Describe(int at, string hash, uint count, uint offset, ushort recordSize)
        {
            Convert.FromHexString(hash).CopyTo(table, at);
            BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(at + 8), count);
            BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(at + 12), offset);
            BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(at + 16), recordSize);
            BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(at + 20), 0);
        }
        void Resource(int at, ulong flags, uint stored, uint units, uint kind)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(table.AsSpan(at), flags);
            BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(at + 8), stored);
            BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(at + 12), units);
            BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(at + 16), kind);
        }
        // The game's tables start their column descriptions at 0x170. After them comes an index list (a byte per entry
        // and column here) and then, 8-byte aligned, the column data.
        const int descriptions = 0x170;

        table = new byte[0x300];
        new Random(7).NextBytes(table);
        Describe(descriptions, "1FF174CE2DB7BC73", 2, 0, 8);
        Describe(descriptions + 24, "4B1B2D23FB0A18BA", 2, 16, 20);
        int columnData = (descriptions + 48 + 2 * 2 + 7) & ~7;
        BinaryPrimitives.WriteUInt64LittleEndian(table.AsSpan(columnData), 0x1111);
        BinaryPrimitives.WriteUInt64LittleEndian(table.AsSpan(columnData + 8), 0x2222);
        // Sizes from data.rpf's nested archives: 0x3270 + 0x5820 and 0x2020 + 0xB6F0 inflated bytes.
        Resource(columnData + 16, 0x00005821_0000327B, 0x220, 0x200, 4);
        Resource(columnData + 36, 0x0000B6F1_0000202B, 0x14E, 0x500, 4);

        var entries = Rpf9Archive.FindRecords(table, 2, 0x400, 0x8000)!;
        // The entry covers the zlib chain after the 16 zero bytes each resource's data begins with.
        Assert.Equal([(0x2010L, 0x21F0L, 0x8A90L), (0x5010L, 0x14D0L, 0xD710L)],
            entries.Select(entry => (entry.Offset, entry.StoredSize, entry.DeclaredSize)));
        Assert.All(entries, entry => Assert.True(entry.IsResource));
        Assert.Equal([0x1111UL, 0x2222UL], entries.Select(entry => entry.NameHash!.Value));
        // A resource that would run past the data region is not a valid record.
        Assert.Null(Rpf9Archive.FindRecords(table, 2, 0x400, 0x6000));

        // Mixed tables list the file records first, then the resource records, in the order of the name column.
        table = new byte[0x300];
        new Random(8).NextBytes(table);
        Describe(descriptions, "8909C5F2FA0DF733", 1, 0, 24);
        Describe(descriptions + 24, "1FF174CE2DB7BC73", 3, 24, 8);
        Describe(descriptions + 48, "4B1B2D23FB0A18BA", 2, 48, 20);
        columnData = (descriptions + 72 + 3 * 3 + 7) & ~7;
        Array.Clear(table, columnData, 24);
        BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(columnData), 0x40);
        BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(columnData + 8), 0x10);
        BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(columnData + 16), 0x100);
        for (int i = 0; i < 3; i++)
            BinaryPrimitives.WriteUInt64LittleEndian(table.AsSpan(columnData + 24 + i * 8), 0xA0UL + (ulong)i);
        Resource(columnData + 48, 0x00005821_0000327B, 0x220, 0x200, 4);
        Resource(columnData + 68, 0x0000B6F1_0000202B, 0x14E, 0x500, 4);
        var mixed = Rpf9Archive.FindRecords(table, 3, 0x400, 0x8000)!;
        Assert.Equal([0x400L, 0x2010L, 0x5010L], mixed.Select(entry => entry.Offset));
        Assert.Equal([false, true, true], mixed.Select(entry => entry.IsResource));
        Assert.Equal([0, 1, 2], mixed.Select(entry => entry.Index));
        Assert.Equal([0xA0UL, 0xA1UL, 0xA2UL], mixed.Select(entry => entry.NameHash!.Value));
    }

    [Fact]
    public void KeyFilesMustMatchTheGameFingerprints()
    {
        string folder = Directory.CreateTempSubdirectory("opensix-rpf9-").FullName;
        try
        {
            string tables = Path.Combine(folder, "tables.bin");
            string keys = Path.Combine(folder, "keys.bin");
            File.WriteAllBytes(tables, new byte[Rpf9Keys.TablesLength]);
            File.WriteAllBytes(keys, new byte[Rpf9Keys.SchedulesLength]);
            Assert.Contains("GTA VI", Assert.Throws<InvalidDataException>(() => Rpf9Keys.Import(tables, keys)).Message);
            File.WriteAllBytes(keys, new byte[100]);
            Assert.Throws<InvalidDataException>(() => Rpf9Keys.Import(tables, keys));
            Assert.False(Rpf9Keys.TryLoad(tables, out _));
            Assert.Null(Rpf9Keys.FindInExecutable(tables));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("<?xml version", "xml")]
    [InlineData("9FPR\0\0\0\0", "rpf")]
    [InlineData("PSIN\0\0\0\0", "psin")]
    [InlineData("<CVehicleModelInfo", "xml")]
    [InlineData("vehicles = 12\r\n", "txt")]
    [InlineData("ab\0\u0001xyz", "bin")]
    [InlineData("ab", "bin")]
    public void RecognizesPayloadTypes(string head, string extension) =>
        Assert.Equal(extension, Rpf9Archive.Extension(Encoding.Latin1.GetBytes(head)));

    [Fact]
    public void InflatesOnlyThePrefixAskedFor()
    {
        // A resource's names are in its system section, the start of its data: reading it must not inflate the rest.
        byte[] data = Compressible(0x30000, 9);
        byte[] chain = ZlibChain(data);
        OpenSix.Core.Archives.ArchivePayloadRead read = (offset, buffer) => chain.AsSpan((int)offset, buffer.Length).CopyTo(buffer);
        foreach (int count in new[] { 1, 0x10000, 0x18000, 0x30000 })
            Assert.Equal(data.AsSpan(0, count).ToArray(), Rpf9Zlib.DecodePrefix(read, 0, chain.Length, data.Length, count));
        // Asking for more than the chain holds gives what there is.
        Assert.Equal(data, Rpf9Zlib.DecodePrefix(read, 0, chain.Length, data.Length, 0x40000));
    }

    [Fact]
    public void ReadsChunksTheGameStoredUncompressed()
    {
        // A chain chunk that is not zlib was stored as it is: 64 KB of the output, or the rest, 16-byte aligned. The
        // textures.rpf entry at 0xB6CA000 is five zlib chunks and then 638,284 such bytes.
        byte[] data = Compressible(0x10000 + 0x9000, 4);
        var random = new Random(3);
        random.NextBytes(data.AsSpan(0x10000));
        byte[] head = ZlibChain(data[..0x10000]);
        var chain = new byte[head.Length + 0x9000];
        head.CopyTo(chain, 0);
        data.AsSpan(0x10000).CopyTo(chain.AsSpan(head.Length));
        OpenSix.Core.Archives.ArchivePayloadRead read = (offset, buffer) => chain.AsSpan((int)offset, buffer.Length).CopyTo(buffer);
        var output = new MemoryStream();
        Assert.True(Rpf9Zlib.Decode(read, 0, chain.Length, data.Length, output));
        Assert.Equal(data, output.ToArray());
        Assert.Equal(data[..0x10010], Rpf9Zlib.DecodePrefix(read, 0, chain.Length, data.Length, 0x10010));
        // A stored chunk that would run past the stored bytes is not one.
        Assert.False(Rpf9Zlib.Decode(read, 0, chain.Length, data.Length + 0x10000, new MemoryStream()));
    }

    [Fact]
    public void EncryptsTheRangesTheCryptRowNames()
    {
        // A first block, then 0x400 encrypted bytes in every 0x2000, then a last block (the script archives' shape,
        // scaled down); the ranges are clipped to what is read.
        var encryption = Rpf9PayloadEncryption.Create(Rpf9PayloadEncryption.FirstKeyId, new byte[16], 0x400, 0x400, 0x1C00, 0x100);
        Assert.Equal([(0L, 0x400L), (0x400L, 0x800L), (0x2400L, 0x2800L), (0x4400L, 0x4800L), (0x5F00L, 0x6000L)],
            encryption.Ranges(0x6000, 0, 0x6000));
        Assert.Equal([(0x2500L, 0x2800L), (0x4400L, 0x4410L)], encryption.Ranges(0x6000, 0x2500, 0x4410));
        // A payload shorter than the head is encrypted throughout.
        Assert.Equal([(0L, 0x300L)], encryption.Ranges(0x300, 0, 0x300));
    }

    // Resource kinds are RAGE's resource type IDs, named as the game's executable names them; the names resolved for
    // them agree (ambient@scenarios@... clip dictionaries are 67, *_metadata archetypes 74, ocean_control_maps textures 5,
    // *_batchlod batch drawables 15).
    [Theory]
    [InlineData(2u, "zdr")]
    [InlineData(5u, "ztd")]
    [InlineData(15u, "zbdr")]
    [InlineData(67u, "zcd")]
    [InlineData(73u, "zmap")]
    [InlineData(74u, "ztyp")]
    [InlineData(89u, "zscript")]
    [InlineData(111u, "zldbmt")]
    [InlineData(115u, "zcov")]
    [InlineData(116u, "ext74")]
    public void NamesResourcesByTheirTypeId(uint kind, string extension) =>
        Assert.Equal(extension, Rpf9Archive.ResourceExtension(kind));

    // The real game. Keys come from OpenSix's key file (or OPENSIX_GTA6_KEYS), or are found in the dump's executable.
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    static string Gta6KeysFile => Environment.GetEnvironmentVariable("OPENSIX_GTA6_KEYS") ?? Rpf9Keys.DefaultFile;

    static readonly Lazy<Rpf9Keys?> RealKeys = new(() =>
    {
        string executable = Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName);
        if (Rpf9Keys.TryLoad(Gta6KeysFile, out var keys) && (keys!.HasPayloadKeys || !File.Exists(executable)))
            return keys;
        return File.Exists(executable) ? Rpf9Keys.FindInExecutable(executable) : keys;
    });

    sealed class Gta6GameFactAttribute : FactAttribute
    {
        public Gta6GameFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "common.rpf")) ||
                (!File.Exists(Gta6KeysFile) && !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))))
                Skip = "The GTA VI Xbox Series files and their keys are not available.";
        }
    }

    sealed class Gta6ExecutableFactAttribute : FactAttribute
    {
        public Gta6ExecutableFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series executable is not available.";
        }
    }

    static Rpf9Archive OpenReal(string name) =>
        Rpf9Archive.Open(Path.Combine(Gta6Folder, name), RealKeys.Value ?? throw new InvalidOperationException("No GTA VI keys."));

    [Gta6ExecutableFact]
    public void FindsTheKeysInTheGameExecutable()
    {
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName));
        Assert.NotNull(keys);
        // Both ciphers' material: the payload cipher's tables and eight schedules are found with the table cipher's.
        Assert.True(keys.HasPayloadKeys);
        string file = Path.Combine(Directory.CreateTempSubdirectory("opensix-rpf9-").FullName, "gta6-keys.bin");
        try
        {
            keys.Save(file);
            Assert.True(Rpf9Keys.TryLoad(file, out var loaded));
            Assert.True(loaded!.HasPayloadKeys);
            using var archive = Rpf9Archive.Open(Path.Combine(Gta6Folder, "appdata0.rpf"), loaded!);
            Assert.Equal(2, archive.Entries.Count);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(file)!, recursive: true);
        }
    }

    [Gta6GameFact]
    public void ListsAndReadsTheTopLevelArchives()
    {
        foreach (var (name, count, schedule) in new[]
                 {
                     ("appdata0.rpf", 2, 4), ("script.rpf", 2, 4), ("common.rpf", 418, 8),
                     // data.rpf's 699 entries are 698 file records and one resource record.
                     ("textures.rpf", 22, 6), ("data.rpf", 699, 1),
                 })
        {
            using var archive = OpenReal(name);
            Assert.Equal(count, archive.Entries.Count);
            Assert.Equal(schedule, archive.KeySchedule);
            Assert.All(archive.Entries, entry => Assert.True(entry.Offset + entry.StoredSize <= archive.Length, entry.Path));
            Assert.Equal(archive.Entries.Count, archive.Entries.Select(entry => entry.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            // Read the smallest entries fully. A compressed one inflates to its declared size, unless it turns out to
            // continue in the unidentified compression and is given as stored.
            foreach (var entry in archive.Entries.Where(entry => !entry.IsArchive).OrderBy(entry => entry.Size).Take(12))
            {
                long length = archive.Extract(entry).LongLength;
                Assert.Equal(entry.Size, length);
            }
        }
        using (var textures = OpenReal("textures.rpf"))
        {
            // Five zlib chunks, then chunks stored uncompressed: the whole entry reads.
            var mixed = textures.Entries.Single(entry => entry.Offset == 0xB6CA000);
            Assert.Equal(Rpf9Compression.Zlib, mixed.Compression);
            Assert.Equal(965_964, textures.Extract(mixed).LongLength);
            Assert.Equal(Rpf9Compression.Zlib, mixed.Compression);
        }
    }

    [Gta6GameFact]
    public void InflatesEveryCompressedEntryOfCommon()
    {
        using var archive = OpenReal("common.rpf");
        // 268 plain and 149 partly encrypted; the other entry is stored.
        var compressed = archive.Entries.Where(entry => entry.Compression == Rpf9Compression.Zlib).ToList();
        Assert.Equal(417, compressed.Count);
        foreach (var entry in compressed)
        {
            using var stream = archive.OpenFile(entry);
            Assert.Equal(entry.Size, stream.Length);
        }
        var xml = archive.Entries.First(entry => entry.Path.EndsWith(".xml", StringComparison.Ordinal));
        Assert.StartsWith("<?xml", Encoding.UTF8.GetString(archive.Extract(xml)).TrimStart('﻿'));
    }

    // common.rpf's 149 entries that once looked like a second codec are zlib chains partly encrypted with the payload
    // cipher, as its crypt column says; they decrypt and inflate to exactly their declared size.
    [Gta6GameFact]
    public void DecryptsThePartlyEncryptedEntriesOfCommon()
    {
        using var archive = OpenReal("common.rpf");
        var encrypted = archive.Entries.Where(entry => entry.IsEncrypted).ToList();
        Assert.Equal(149, encrypted.Count);
        Assert.DoesNotContain(archive.Entries, entry => entry.Compression == Rpf9Compression.Unknown);
        Assert.All(encrypted, entry => Assert.Equal(Rpf9Compression.Zlib, entry.Compression));
        foreach (var entry in encrypted)
            Assert.Equal(entry.Size, archive.Extract(entry).LongLength);
        Assert.Contains(encrypted, entry => Encoding.UTF8.GetString(archive.Extract(entry)).TrimStart('\uFEFF').StartsWith("<?xml"));
    }

    [Gta6GameFact]
    public void DecryptsTheCompiledScriptsAndSettings()
    {
        // data.rpf's data/settings (entry 537) is a PSO file once decrypted.
        using (var data = OpenReal("data.rpf"))
        {
            var settings = data.Entries[537];
            Assert.True(settings.IsEncrypted);
            byte[] content = data.Extract(settings);
            Assert.Equal(16_408, content.Length);
            Assert.Equal("PSIN"u8.ToArray(), content[..4]);
        }
        // The story's compiled scripts (zscript, resource type 89) decrypt and inflate to their page-flag sizes.
        using var pack = Rpf9Archive.Open(Path.Combine(Gta6Folder, "pack", "story000", "story000_script.rpf"),
            RealKeys.Value ?? throw new InvalidOperationException("No GTA VI keys."));
        int scripts = 0;
        void Visit(Rpf9Archive archive)
        {
            foreach (var entry in archive.Entries)
            {
                if (entry.IsResource && entry.Flags == 89)
                {
                    scripts++;
                    Assert.True(entry.IsEncrypted);
                    Assert.Equal("zscript", entry.DetectedExtension);
                    if (scripts % 40 == 1)
                        Assert.Equal(entry.Size, archive.Extract(entry).LongLength);
                }
                else if (entry.IsArchive)
                {
                    using var nested = archive.OpenNested(entry);
                    Visit(nested);
                }
            }
        }
        Visit(pack);
        Assert.Equal(745, scripts);
    }

    [Gta6GameFact]
    public void OpensNestedArchives()
    {
        using var script = OpenReal("script.rpf");
        Assert.All(script.Entries, entry => Assert.True(entry.IsArchive));
        foreach (var entry in script.Entries)
        {
            using var nested = script.OpenNested(entry);
            Assert.NotEmpty(nested.Entries);
            var first = nested.Entries.Where(item => !item.IsArchive).MinBy(item => item.Size)!;
            Assert.Equal(first.Size, nested.Extract(first).LongLength);
        }
        using var data = OpenReal("data.rpf");
        var inner = data.Entries.First(entry => entry.IsArchive);
        using var dataNested = data.OpenNested(inner);
        Assert.NotEmpty(dataNested.Entries);
    }

    [Gta6GameFact]
    public void ReadsTheResourceRecordsOfNestedArchives()
    {
        // Most nested archives list their files as 20-byte resource records rather than 24-byte file records. They were
        // once taken for tables no key decrypts and salvaged; they decrypt with the usual schedules. Bounded to the
        // smaller nested archives of data.rpf so the test stays quick.
        using var data = OpenReal("data.rpf");
        var nested = data.Entries.Where(entry => entry.IsArchive).OrderBy(entry => entry.Size).Take(60).ToList();
        Assert.NotEmpty(nested);

        int withResources = 0;
        foreach (var entry in nested)
        {
            using var inner = data.OpenNested(entry);
            Assert.False(inner.IsSalvaged, inner.Name);
            Assert.True(inner.KeySchedule >= 0);
            Assert.True(inner.Entries.Count <= inner.Header.EntryCount);
            var resources = inner.Entries.Where(item => item.IsResource).ToList();
            if (resources.Count == 0)
                continue;
            withResources++;
            // A resource's page flags give its inflated size exactly, and its zlib chain follows 16 zero bytes.
            Assert.All(resources, item => Assert.Equal(Rpf9Archive.ResourceExtension(item.Flags), item.DetectedExtension));
            var smallest = resources.MinBy(item => item.StoredSize)!;
            Assert.Equal(Rpf9Compression.Zlib, smallest.Compression);
            Assert.Equal(smallest.Size, inner.Extract(smallest).LongLength);
        }
        Assert.True(withResources > 0, "expected nested archives with resource records");
    }

    [Gta6GameFact]
    public void ListsTheLargestArchivesWithoutReadingThem()
    {
        long before = GC.GetTotalMemory(forceFullCollection: true);
        using var levels = OpenReal("levels.rpf");
        Assert.True(levels.Length > 70L << 30);
        Assert.Equal(2078, levels.Entries.Count);
        Assert.Equal(1, levels.KeySchedule);
        // Offsets past 64 GB need the fifth byte of the record's offset.
        Assert.Contains(levels.Entries, entry => entry.Offset > 64L << 30);
        // Measured after a collection: other tests running alongside leave garbage that would otherwise count here.
        Assert.True(GC.GetTotalMemory(forceFullCollection: true) - before < 64 * 1024 * 1024);

        // audio.rpf is an older version whose records hold sizes past 4 GB.
        using var audio = OpenReal("audio.rpf");
        Assert.Equal(103, audio.Entries.Count);
        Assert.Contains(audio.Entries, entry => entry.Size > uint.MaxValue);
        Assert.All(audio.Entries, entry => Assert.True(entry.Offset + entry.StoredSize <= audio.Length));
    }

    [Gta6GameFact]
    public void ResolvesRealArchivePathsBuiltFromTheGameFiles()
    {
        var keys = RealKeys.Value ?? throw new InvalidOperationException("No GTA VI keys.");
        var names = Rpf9NameBuilder.Build(Gta6Folder, keys);
        // The paths are found only from the install: a large, coherent set proves the scheme end to end. Most come from
        // the names resources hold of the entries they use (340,426 on the dump).
        Assert.True(names.Count > 300_000, $"only {names.Count} paths were found");
        // Known RAGE paths resolve, which could not happen by chance for a 64-bit hash with the wrong scheme.
        Assert.Contains("data/levels/americas/weather.xml", names.Paths);
        Assert.Contains("data/camera/cam_core", names.Paths);

        // Opening with the list gives entries their real paths; the table keeps only the hashes.
        using var bare = OpenReal("common.rpf");
        Assert.All(bare.Entries, entry => Assert.False(entry.IsNamed));
        Assert.All(bare.Entries, entry => Assert.NotNull(entry.NameHash));

        using var common = Rpf9Archive.Open(Path.Combine(Gta6Folder, "common.rpf"), keys, names);
        int named = common.Entries.Count(entry => entry.IsNamed);
        Assert.True(named > common.Entries.Count / 3, $"named only {named} of {common.Entries.Count}");
        Assert.All(common.Entries.Where(entry => entry.IsNamed), entry =>
        {
            Assert.True(names.Contains(entry.NameHash!.Value));
            // A real name, not the payload-offset fallback.
            Assert.NotEqual($"{entry.Offset:x8}", Path.GetFileNameWithoutExtension(entry.Path));
        });

        // levels.rpf is almost entirely named: its paths are the map's, which appear across the meta files.
        using var levels = Rpf9Archive.Open(Path.Combine(Gta6Folder, "levels.rpf"), keys, names);
        Assert.True(levels.Entries.Count(entry => entry.IsNamed) > levels.Entries.Count / 2);
    }
}
