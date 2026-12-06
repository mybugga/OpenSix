using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using OpenSix.Core.Archives;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public sealed class Rpf7ConsoleArchiveTests : IDisposable
{
    readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("opensix-console-rpf7-");
    static readonly byte[] TestKey = SHA256.HashData("synthetic console key"u8);
    static readonly byte[] Text = "Console archive payload\r\n"u8.ToArray();
    static readonly byte[] CompressedText = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("Compressed payload. ", 200)));
    // Generated with Windows MakeCab, LZX with a 64 KiB window, and reframed as XMem.
    static readonly byte[] XboxPackedText = Convert.FromHexString(
        "FF0FA000545B80808D001002FA00000000320000300E33D0B1E34D50D0116EA4850F70FFFF405800000000000886008A21" +
        "F3F7FBDC95EF00100000000000008819FF3E3E9B16F97BCD4F7F3A39C7C5517731AF2AFFAAAA00A80000000000");
    static readonly byte[] XboxPackedResource = Convert.FromHexString(
        "FF0400003A5B80808D0010024000000000000020000F228CF7FFC3FBFF00820000000000003103560EF77D5EDF00200000" +
        "000000001020F77D52DFD2EB00400000000000");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadsPlayStation3ArchivesWithStoredNestedDeflateAndResourceEntries(bool encrypted)
    {
        string path = WriteFixture(BuildOuter(xbox: false, encrypted));
        if (encrypted)
            Assert.Contains("PlayStation 3 AES key", Assert.Throws<InvalidOperationException>(() => Rpf7Archive.Open(path, null)).Message);
        using var archive = Rpf7Archive.Open(path, null, TestKey);
        Assert.Equal(Rpf7Platform.PlayStation3, archive.Platform);
        Assert.Equal(encrypted ? Rpf7Encryption.Aes : Rpf7Encryption.Open, archive.Encryption);
        var file = Assert.IsType<Rpf7BinaryFile>(archive.Find("data/notes.txt"));
        Assert.Equal(Text, archive.ReadBinary(file));
        Assert.Equal(1u, file.BlockOffset);

        var packed = Assert.IsType<Rpf7BinaryFile>(archive.Find("data/packed.dat"));
        Assert.Equal(encrypted, packed.IsEncrypted);
        Assert.Equal(CompressedText, archive.Extract(packed));

        var resource = Assert.IsType<Rpf7ResourceFile>(archive.Find("data/model.cdr"));
        Assert.Equal(0x25, resource.Version);
        byte[] extracted = archive.Extract(resource);
        Assert.Equal("7CSR"u8.ToArray(), extracted[..4]);
        Assert.Equal(0x25u, BinaryPrimitives.ReadUInt32BigEndian(extracted.AsSpan(4)));
        Assert.Equal(0x20000001u, BinaryPrimitives.ReadUInt32BigEndian(extracted.AsSpan(8)));
        Assert.Equal(0x50000002u, BinaryPrimitives.ReadUInt32BigEndian(extracted.AsSpan(12)));
        Assert.Equal("console resource body"u8.ToArray(), extracted[16..]);

        using var nested = archive.OpenNested(Assert.IsType<Rpf7BinaryFile>(archive.Find("nested.rpf")));
        Assert.Equal(archive.Platform, nested.Platform);
        Assert.Equal(Text, nested.Extract(Assert.IsType<Rpf7BinaryFile>(nested.Find("inside.txt"))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExtractsStoredAndXMemXbox360Entries(bool encrypted)
    {
        string path = WriteFixture(BuildOuter(xbox: true, encrypted));
        if (encrypted)
            Assert.Contains("Xbox 360 AES key", Assert.Throws<InvalidOperationException>(() => Rpf7Archive.Open(path, null)).Message);
        using var archive = Rpf7Archive.Open(path, null, TestKey);
        Assert.Equal(Rpf7Platform.Xbox360, archive.Platform);
        Assert.Equal(Text, archive.Extract(Assert.IsType<Rpf7BinaryFile>(archive.Find("data/notes.txt"))));
        var packed = Assert.IsType<Rpf7BinaryFile>(archive.Find("data/packed.dat"));
        Assert.Equal(encrypted, packed.IsEncrypted);
        Assert.Equal(CompressedText, archive.Extract(packed));

        var resourceEntry = Assert.IsType<Rpf7ResourceFile>(archive.Find("data/model.cdr"));
        byte[] extracted = archive.Extract(resourceEntry);
        Assert.Equal("7CSR"u8.ToArray(), extracted[..4]);
        Assert.Equal(XboxPackedResource, extracted[16..]);
        var resource = Rsc7Resource.LoadXbox360(extracted);
        Assert.Equal(0x25, resource.Version);
        Assert.All(resource.Virtual, value => Assert.Equal((byte)'S', value));
        Assert.All(resource.Physical, value => Assert.Equal((byte)'G', value));
        Assert.Equal(512, resource.Virtual.Length);
        Assert.Equal(512, resource.Physical.Length);
    }

    [Theory]
    [InlineData(false, "gtav_ps3_aes_key.dat")]
    [InlineData(true, "gtav_xbox360_aes_key.dat")]
    public void SearchesEncryptedConsolePathsAndReopensTheNestedResult(bool xbox, string keyName)
    {
        string path = WriteFixture(BuildOuter(xbox, encrypted: true));
        var results = new List<SearchHit>();
        var failures = new List<Exception>();
        void Scan() => ArchiveSearch.RunRpf7(path, SearchArea.Everywhere, ArchiveSearch.CreateMatcher("inside.txt"),
            file => Rpf7Archive.OpenWithConsoleKeys(file, null, folder.FullName), results.Add, null, CancellationToken.None,
            (_, error) => failures.Add(error));

        Scan();
        Assert.Empty(results);
        Assert.Contains(keyName, Assert.IsType<InvalidOperationException>(Assert.Single(failures)).Message);

        string keyPath = Path.Combine(folder.FullName, keyName);
        File.WriteAllBytes(keyPath, TestKey[..^1]);
        failures.Clear();
        Scan();
        Assert.Empty(results);
        Assert.Contains("32 bytes", Assert.IsType<InvalidDataException>(Assert.Single(failures)).Message);

        File.WriteAllBytes(keyPath, TestKey);
        failures.Clear();
        Scan();
        Assert.Empty(failures);
        var hit = Assert.Single(results);
        Assert.True(hit.InArchive && hit.InConsoleRpf7);
        Assert.EndsWith("fixture.rpf\\nested.rpf\\inside.txt", hit.FullPath);
        using var location = Rpf7Path.OpenWithConsoleKeys(hit.FullPath, null, folder.FullName);
        Assert.Equal(Text, location.Archive.Extract(Assert.IsType<Rpf7BinaryFile>(location.Entry)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AudioSearchFindsNamesAndHashesInEncryptedNestedConsoleArchives(bool xbox)
    {
        const string name = "console_help_voice";
        uint namedTrack = GtaHash.AwcStreamId(name);
        const uint unknown = 0x00123456;
        var bank = new byte[24];
        "TADA"u8.CopyTo(bank);
        BinaryPrimitives.WriteUInt32BigEndian(bank.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32BigEndian(bank.AsSpan(8), 2);
        BinaryPrimitives.WriteUInt32BigEndian(bank.AsSpan(12), (uint)bank.Length);
        BinaryPrimitives.WriteUInt32BigEndian(bank.AsSpan(16), namedTrack);
        BinaryPrimitives.WriteUInt32BigEndian(bank.AsSpan(20), unknown);
        var nameTable = Encoding.Latin1.GetBytes(name + "\0");

        var inner = new byte[2048];
        WriteToc(inner, xbox, encrypted: true, ["", "bank.awc", "names.nametable", "broken.awc"],
        [
            (0x7FFFFF00, 1, 3), (1U << 8, (uint)bank.Length, 0),
            (2U << 8, (uint)nameTable.Length, 0), (3U << 8, 3, 0),
        ]);
        bank.CopyTo(inner, 512);
        nameTable.CopyTo(inner, 1024);
        var outer = new byte[512 + inner.Length];
        WriteToc(outer, xbox, encrypted: true, ["", "nested.rpf"], [(0x7FFFFF00, 1, 1), (1U << 8, (uint)inner.Length, 0)]);
        inner.CopyTo(outer, 512);
        string path = WriteFixture(outer);
        File.WriteAllBytes(Path.Combine(folder.FullName, xbox ? "gtav_xbox360_aes_key.dat" : "gtav_ps3_aes_key.dat"), TestKey);

        var results = new List<SearchHit>();
        var skipped = new List<string>();
        var matchesName = ArchiveSearch.CreateMatcher("console_*");
        ArchiveSearch.RunRpf7AudioTracks(path, SearchArea.Everywhere,
            value => matchesName(value) || value == "0x00123456",
            file => Rpf7Archive.OpenWithConsoleKeys(file, null, folder.FullName), null, results.Add, null, CancellationToken.None, [],
            (file, _) => skipped.Add(file));

        var result = Assert.Single(results);
        Assert.True(result.InArchive && result.InConsoleRpf7);
        Assert.Equal(Path.Combine(path, "nested.rpf", "bank.awc"), result.FullPath);
        Assert.Equal(new[] { new AudioSearchTrack(namedTrack, name), new AudioSearchTrack(unknown, "0x00123456") }, result.AudioTracks);
        Assert.Equal(Path.Combine(path, "nested.rpf", "broken.awc"), Assert.Single(skipped));
        using var location = Rpf7Path.OpenWithConsoleKeys(result.FullPath, null, folder.FullName);
        Assert.Equal(bank, location.Archive.Extract(Assert.IsType<Rpf7BinaryFile>(location.Entry)));
    }

    [Theory]
    [InlineData(false, "gtav_ps3_aes_key.dat")]
    [InlineData(true, "gtav_xbox360_aes_key.dat")]
    public void UsesSelectedNativeGameKeyAndFallsBackToThePlatformFile(bool xbox, string platformKey)
    {
        string path = WriteFixture(BuildOuter(xbox, encrypted: true));
        string nativeKey = Path.Combine(folder.FullName, "encryption_key.bin");
        string nestedPath = Path.Combine(path, "nested.rpf", "inside.txt");
        File.WriteAllBytes(Path.Combine(folder.FullName, platformKey), new byte[3]);
        File.WriteAllBytes(nativeKey, TestKey);
        ReadNested();

        File.Delete(nativeKey);
        File.WriteAllBytes(Path.Combine(folder.FullName, platformKey), TestKey);
        ReadNested();

        void ReadNested()
        {
            using var archive = Rpf7Path.OpenWithConsoleKeys(nestedPath, null, folder.FullName, nativeKey);
            Assert.Equal(Text, archive.Archive.Extract(Assert.IsType<Rpf7BinaryFile>(archive.Entry)));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RefusesToEditBigEndianArchives(bool readOnly)
    {
        byte[] bytes = BuildOuter(xbox: false, encrypted: false);
        string path = WriteFixture(bytes);
        var attributes = File.GetAttributes(path);
        if (readOnly)
            File.SetAttributes(path, attributes | FileAttributes.ReadOnly);
        try
        {
            Assert.Contains("console RPF7", Assert.Throws<InvalidOperationException>(() => Rpf7Editor.Open(path, null)).Message);
            Assert.Equal(bytes, File.ReadAllBytes(path));
            Assert.Equal(readOnly, (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0);
        }
        finally
        {
            if (readOnly)
                File.SetAttributes(path, attributes);
        }
    }

    [Fact]
    public void RejectsConsoleEntriesOutsideTheDataArea()
    {
        byte[] bytes = BuildOuter(xbox: false, encrypted: false);
        // Move the stored file row to block 0; the TOC must not become an extractable payload.
        bytes.AsSpan(16 + 3 * 16 + 1, 2).Clear();
        bytes[16 + 3 * 16 + 3] = 0;
        string path = WriteFixture(bytes);
        Assert.Contains("outside", Assert.Throws<InvalidDataException>(() => Rpf7Archive.Open(path, null)).Message);
    }

    static byte[] BuildOuter(bool xbox, bool encrypted)
    {
        var inner = new byte[1024];
        WriteToc(inner, xbox, encrypted, ["", "inside.txt"],
        [
            (0x7FFFFF00, 1, 1), (1U << 8, (uint)Text.Length, 0),
        ]);
        Text.CopyTo(inner, 512);

        byte[] packed = xbox ? (byte[])XboxPackedText.Clone() : Deflate(CompressedText);
        if (encrypted)
            Encrypt(packed);
        ReadOnlySpan<byte> resourcePayload = xbox ? XboxPackedResource : "console resource body"u8;
        var resource = new byte[16 + resourcePayload.Length];
        resourcePayload.CopyTo(resource.AsSpan(16));
        var result = new byte[4 * 512 + inner.Length];
        WriteToc(result, xbox, encrypted, ["", "data", "nested.rpf", "notes.txt", "packed.dat", "model.cdr"],
        [
            (0x7FFFFF00, 1, 2), (0x7FFFFF06, 3, 3), (4U << 8, (uint)inner.Length, 0),
            (1U << 8, (uint)Text.Length, 0), (2U << 8 | ((uint)packed.Length >> 16), (uint)CompressedText.Length, encrypted ? 2U : 0),
            (0x80000300, xbox ? 0x28000000u : 0x20000001u, xbox ? 0x58000000u : 0x50000002u),
        ], [0, 0, 0, 0, packed.Length, resource.Length]);
        Text.CopyTo(result, 512);
        packed.CopyTo(result, 2 * 512);
        resource.CopyTo(result, 3 * 512);
        inner.CopyTo(result, 4 * 512);
        return result;
    }

    static void WriteToc(byte[] output, bool xbox, bool encrypted, string[] names, (uint Upper, uint A, uint B)[] entries,
        int[]? payloadSizes = null)
    {
        "RPF7"u8.CopyTo(output);
        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(4), (uint)entries.Length);
        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(12), encrypted ? (xbox ? 0x0FFFFFF7U : 0x0FFFFFF8U) : 0x4E45504FU);
        int namesAt = 16 + entries.Length * 16;
        int nextName = namesAt;
        for (int i = 0; i < entries.Length; i++)
        {
            var row = output.AsSpan(16 + i * 16, 16);
            var (upper, third, fourth) = entries[i];
            ulong packed = (ulong)upper << 32 | (ulong)(payloadSizes?[i] ?? 0) << 16 | (uint)(nextName - namesAt) / 2;
            BinaryPrimitives.WriteUInt64BigEndian(row, packed);
            BinaryPrimitives.WriteUInt32BigEndian(row[8..], third);
            BinaryPrimitives.WriteUInt32BigEndian(row[12..], fourth);
            nextName += Encoding.ASCII.GetBytes(names[i], output.AsSpan(nextName)) + 1;
            if (i < entries.Length - 1)
                nextName = (nextName + 1) & ~1;
        }
        uint namesWord = (uint)(nextName - namesAt) | (1u << 28) | (xbox ? 1u << 31 : 0);
        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(8), namesWord);
        if (encrypted)
            Encrypt(output.AsSpan(16, ((nextName + 15) & ~15) - 16));
    }

    static void Encrypt(Span<byte> data)
    {
        using var aes = Aes.Create();
        aes.Key = TestKey;
        var blocks = data[..(data.Length & ~15)];
        aes.EncryptEcb(blocks, blocks, PaddingMode.None);
    }

    static byte[] Deflate(byte[] contents)
    {
        using var output = new MemoryStream();
        using (var compressor = new DeflateStream(output, CompressionMode.Compress, leaveOpen: true))
            compressor.Write(contents);
        return output.ToArray();
    }

    string WriteFixture(byte[] content)
    {
        string path = Path.Combine(folder.FullName, "fixture.rpf");
        File.WriteAllBytes(path, content);
        return path;
    }

    public void Dispose() => folder.Delete(recursive: true);
}
