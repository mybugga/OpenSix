using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using OpenSix.Core.Archives;
using OpenSix.Core.Archives.Rpf8;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public class Rpf8SearchTests
{
    [Fact]
    public void SearchesNestedArchivesAndExtractsTheResultPaths()
    {
        var root = Directory.CreateTempSubdirectory("opensix-rpf8-search-");
        try
        {
            byte[] first = "first"u8.ToArray();
            byte[] second = "second"u8.ToArray();
            byte[] nested = BuildArchive(("data/first.txt", first), ("data/second.txt", second));
            string archive = Path.Combine(root.FullName, "outer.rpf");
            File.WriteAllBytes(archive, BuildArchive(("packs/inner.rpf", nested)));
            string damaged = Path.Combine(root.FullName, "damaged.rpf");
            File.WriteAllBytes(damaged, [1, 2, 3]);
            List<SearchHit> hits = [];
            List<string> skipped = [];
            Rpf8Archive Open(string path) => Rpf8Archive.Open(path);

            ArchiveSearch.RunRpf8(root.FullName, SearchArea.Everywhere, ArchiveSearch.CreateMatcher("*"), Open,
                hits.Add, onProgress: null, CancellationToken.None, (path, _) => skipped.Add(path));

            string inner = Path.Combine(archive, "packs", "inner.rpf");
            string data = Path.Combine(inner, "data");
            Assert.Equal([damaged], skipped);
            Assert.Contains(hits, hit => hit.FullPath == damaged && !hit.InArchive);
            var folder = Assert.Single(hits, hit => hit.FullPath == data);
            Assert.True(folder.IsFolder && folder.InArchive);
            var archiveHit = Assert.Single(hits, hit => hit.FullPath == inner);
            Assert.True(archiveHit.InArchive && !archiveHit.IsFolder);
            Assert.Equal(nested, Rpf8Path.Extract(archiveHit.FullPath, Open));
            var file = Assert.Single(hits, hit => hit.Name == "first.txt");
            Assert.Equal(Path.Combine(data, "first.txt"), file.FullPath);
            Assert.Equal(first, Rpf8Path.Extract(file.FullPath, Open));
            Assert.Equal(second, Rpf8Path.Extract(Path.Combine(data, "SECOND.TXT"), Open));

            hits.Clear();
            ArchiveSearch.RunRpf8(archive, SearchArea.Everywhere, ArchiveSearch.CreateMatcher("first.txt"), Open,
                hits.Add, onProgress: null, CancellationToken.None);
            Assert.Equal(file, Assert.Single(hits));
            using var location = Rpf8Path.Open(Path.Combine(archive, "PACKS", "INNER.RPF", "DATA"), Open);
            Assert.Equal("inner.rpf", location.Archive.Name);
            Assert.Equal("data", location.RelativePath);
            Assert.Null(location.Entry);
            using var archiveLocation = Rpf8Path.Open(inner, Open);
            Assert.Equal(2, archiveLocation.Archive.Entries.Count);
            Assert.Empty(archiveLocation.RelativePath);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void ImportedArchiveListsPersistScopedNamesAndPreserveExistingNames()
    {
        var root = Directory.CreateTempSubdirectory("opensix-rpf8-names-");
        try
        {
            string outer = Path.Combine(root.FullName, "outer.rpf");
            string unlisted = Path.Combine(root.FullName, "other.rpf");
            byte[] asset = [10, 20, 30];
            byte[] inner = BuildArchive(("data/asset.bin", asset), ("data/reference.bin", [42]));
            BinaryPrimitives.WriteInt32LittleEndian(inner.AsSpan(8), 0);
            byte[] outerData = BuildArchive(("packs/inner.rpf", inner));
            BinaryPrimitives.WriteInt32LittleEndian(outerData.AsSpan(8), 0);
            File.WriteAllBytes(outer, outerData);
            File.WriteAllBytes(unlisted, inner);

            string outerList = Path.Combine(root.FullName, "outer.txt");
            string innerList = Path.Combine(root.FullName, "inner.RPF.txt");
            string referenceList = Path.Combine(root.FullName, "reference.txt");
            string cache = Path.Combine(root.FullName, "imported.txt");
            File.WriteAllText(outerList, "packs/inner\n../unsafe\n");
            File.WriteAllText(innerList, "data\\asset.bin\n");
            File.WriteAllText(referenceList, "data/reference.bin\n");
            Assert.Equal(2, Rpf8Names.ImportArchiveLists([outerList, innerList], cache).Added);
            Assert.Equal(0, Rpf8Names.ImportArchiveLists([outerList], cache).Added);

            var names = Rpf8Names.Combine(Rpf8Names.Load(referenceList), Rpf8Names.Load(cache));
            Rpf8Archive Open(string path) => Rpf8Archive.Open(path, names: names);
            using (var other = Open(unlisted))
            {
                Assert.DoesNotContain(other.Entries, entry => entry.Path == "data/asset.bin");
                Assert.Contains(other.Entries, entry => entry.Path == "data/reference.bin");
            }
            List<SearchHit> hits = [];
            ArchiveSearch.RunRpf8(root.FullName, SearchArea.Everywhere, ArchiveSearch.CreateMatcher("asset.bin"),
                Open, hits.Add, onProgress: null, CancellationToken.None);
            var hit = Assert.Single(hits);
            Assert.Equal(Path.Combine(outer, "packs", "inner.rpf", "data", "asset.bin"), hit.FullPath);
            Assert.Equal(asset, Rpf8Path.Extract(hit.FullPath, Open));

            byte[] persisted = File.ReadAllBytes(cache);
            File.WriteAllBytes(innerList, [0xFF, 0x80]);
            Assert.Throws<InvalidDataException>(() => Rpf8Names.ImportArchiveLists([innerList], cache));
            Assert.Equal(persisted, File.ReadAllBytes(cache));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void SingleArchiveSearchContinuesPastAnUnsupportedNestedPayload()
    {
        var root = Directory.CreateTempSubdirectory("opensix-rpf8-partial-");
        try
        {
            byte[] inner = BuildArchive(("lost.txt", [1]));
            byte[] outer = BuildArchive(("blocked.rpf", inner), ("present.txt", [2]));
            var row = outer.AsSpan(Rpf8Archive.TableOffset, Rpf8Archive.EntrySize);
            ulong storage = BinaryPrimitives.ReadUInt64LittleEndian(row[8..]);
            BinaryPrimitives.WriteUInt64LittleEndian(row[8..], storage | (3UL << 59));
            string archive = Path.Combine(root.FullName, "outer.rpf");
            File.WriteAllBytes(archive, outer);
            List<SearchHit> hits = [];
            var errors = new List<(string Path, Exception Error)>();

            ArchiveSearch.RunRpf8(archive, SearchArea.Everywhere, ArchiveSearch.CreateMatcher("*.txt"),
                path => Rpf8Archive.Open(path), hits.Add, onProgress: null, CancellationToken.None,
                (path, error) => errors.Add((path, error)));

            Assert.Equal("present.txt", Assert.Single(hits).Name);
            var skipped = Assert.Single(errors);
            Assert.Equal(Path.Combine(archive, "blocked.rpf"), skipped.Path);
            Assert.IsType<InvalidDataException>(skipped.Error);
            Assert.Contains("Unsupported RPF8 compression 3", skipped.Error.Message);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void ExactHashSearchAndOldAliasesResolveNamedFilesAcrossNestedArchives()
    {
        var root = Directory.CreateTempSubdirectory("opensix-rpf8-hash-search-");
        try
        {
            byte[] payload = [10, 20, 30];
            byte[] nested = BuildArchive(("data/asset.txt", payload));
            byte[] outer = BuildArchive(("packs/inner.rpf", nested), ("packs/inner.ydr", [1]));
            uint sharedHash = GtaHash.Joaat("packs/inner");
            var second = outer.AsSpan(Rpf8Archive.TableOffset + Rpf8Archive.EntrySize, Rpf8Archive.EntrySize);
            BinaryPrimitives.WriteUInt32LittleEndian(second, sharedHash);
            second[6] = 2;
            string archive = Path.Combine(root.FullName, "outer.rpf");
            File.WriteAllBytes(archive, outer);
            string nestedPath = Path.Combine(archive, "packs", "inner.rpf");
            string oldNestedPath = Path.Combine(archive, $"0x{sharedHash:X8}.rpf");
            string assetHash = $"0x{GtaHash.Joaat("data/asset.txt"):X8}";
            Rpf8Archive Open(string path) => Rpf8Archive.Open(path);

            var hit = Assert.Single(Search(assetHash + ".BIN"));
            Assert.Equal("asset.txt", hit.Name);
            Assert.Equal(Path.Combine(nestedPath, "data", "asset.txt"), hit.FullPath);
            Assert.Equal(payload, Rpf8Path.Extract(hit.FullPath, Open));
            Assert.Equal(payload, Rpf8Path.Extract(Path.Combine(oldNestedPath, assetHash + ".bin"), Open));
            Assert.Equal(nested, Rpf8Path.Extract(oldNestedPath, Open));
            Assert.Equal(2, Search($"0x{sharedHash:X8}").Count);
            Assert.Equal("inner.rpf", Assert.Single(Search($"0x{sharedHash:X8}.rpf")).Name);
            Assert.Empty(Search("*.bin"));
            Assert.Throws<InvalidDataException>(() => Rpf8Path.Extract(Path.Combine(archive, $"0x{sharedHash:X8}"), Open));
            Assert.Throws<FileNotFoundException>(() => Rpf8Path.Extract(Path.Combine(oldNestedPath, assetHash + ".ydr"), Open));

            List<SearchHit> Search(string query)
            {
                List<SearchHit> hits = [];
                ArchiveSearch.RunRpf8(archive, SearchArea.Everywhere, ArchiveSearch.CreateMatcher(query), Open,
                    hits.Add, onProgress: null, CancellationToken.None, hashQuery: query);
                return hits;
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void StreamsNestedFilesAndRebuildsTheResourceHeaderAcrossSeekBoundaries()
    {
        var root = Directory.CreateTempSubdirectory("opensix-rpf8-stream-");
        try
        {
            byte[] resource = Enumerable.Range(0, 304).Select(value => (byte)value).ToArray();
            byte[] inner = BuildArchive(("asset.bin", resource), ("plain.bin", [4, 8, 15, 16, 23, 42]));
            var row = inner.AsSpan(Rpf8Archive.TableOffset, Rpf8Archive.EntrySize);
            row[4] = 0x10;
            row[5] = 0x19;
            row[7] = 3; // Resource with a signature.
            ulong storage = BinaryPrimitives.ReadUInt64LittleEndian(row[8..]);
            BinaryPrimitives.WriteUInt64LittleEndian(row[8..], storage | (1UL << 59));
            BinaryPrimitives.WriteUInt64LittleEndian(row[16..], 0x00000005_00000023UL);
            string archive = Path.Combine(root.FullName, "outer.rpf");
            File.WriteAllBytes(archive, BuildArchive(("inner.rpf", inner)));

            Rpf8Archive? opened = null;
            Rpf8Archive Open(string path) => opened = Rpf8Archive.Open(path);
            string resourcePath = Path.Combine(archive, "inner.rpf", "asset.bin");
            using (var file = Rpf8Path.OpenFile(resourcePath, Open, out bool isResource))
            {
                Assert.True(isResource);
                Assert.Equal(resource.Length, file.Length);
                byte[] header = new byte[16];
                file.ReadExactly(header);
                Assert.Equal("RSC8"u8.ToArray(), header[..4]);
                Assert.Equal(0x101A8035u, BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)));
                Assert.Equal(0x00000005_00000023UL, BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(8)));
                byte[] across = new byte[12];
                Assert.Equal(12L, file.Seek(12, SeekOrigin.Begin));
                file.ReadExactly(across);
                Assert.Equal(header[12..].Concat(resource[16..24]), across);
                Assert.Equal(resource.Length - 1, file.Seek(-1, SeekOrigin.End));
                Assert.Equal(resource[^1], file.ReadByte());
                Assert.Equal(-1, file.ReadByte());
                file.Position = 0;
                using var copy = new MemoryStream();
                file.CopyTo(copy);
                Assert.Equal(header.Concat(resource[16..]), copy.ToArray());
            }
            Assert.NotNull(opened);
            Assert.Throws<ObjectDisposedException>(() => opened.OpenNested(opened.Entries[0]));

            using var plain = Rpf8Path.OpenFile(Path.Combine(archive, "inner.rpf", "plain.bin"), Open, out bool plainIsResource);
            Assert.False(plainIsResource);
            Assert.Equal(6, plain.Length);
            Assert.Equal(4, plain.ReadByte());
            plain.Seek(5, SeekOrigin.Begin);
            Assert.Equal(42, plain.ReadByte());
            Assert.Equal(-1, plain.ReadByte());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void BatchReusesTheCurrentArchiveAndRecoversFromMissingResults()
    {
        var root = Directory.CreateTempSubdirectory("opensix-rpf8-batch-");
        try
        {
            string first = Path.Combine(root.FullName, "first.rpf");
            string second = Path.Combine(root.FullName, "second.rpf");
            byte[] nested = BuildArchive(("data/a.bin", [10]), ("data/b.bin", [20]));
            File.WriteAllBytes(first, BuildArchive(("parent/child.rpf", nested), ("c.bin", [30])));
            File.WriteAllBytes(second, BuildArchive(("d.bin", [40])));
            var opened = new List<Rpf8Archive>();
            using var batch = new Rpf8ReadBatch(path =>
            {
                var archive = Rpf8Archive.Open(path);
                opened.Add(archive);
                return archive;
            });

            string firstChild = Path.Combine(first, "parent", "child.rpf");
            string secondResult = Path.Combine(second, "d.bin");
            string data = Path.Combine(firstChild, "data");
            var fromFirstDirectoryRead = batch.ReadFolder(data, (archive, relative) =>
            {
                Assert.Equal("data", relative);
                Assert.Equal(2, archive.Entries.Count);
                Assert.Throws<InvalidOperationException>(() => batch.OpenFile(secondResult, out _));
                return archive;
            });
            using (var content = batch.OpenFile(Path.Combine(data, "a.bin"), out bool isResource))
            {
                Assert.False(isResource);
                Assert.Equal(10, content.ReadByte());
                Assert.Throws<InvalidOperationException>(() => batch.OpenFile(secondResult, out _));
            }

            Assert.Throws<FileNotFoundException>(() => batch.OpenFile(Path.Combine(data, "missing.bin"), out _));
            Assert.Throws<DirectoryNotFoundException>(() => batch.ReadFolder(Path.Combine(data, "a.bin"), (archive, _) => archive));
            using (var content = batch.OpenFile(Path.Combine(data, "b.bin"), out _))
                Assert.Equal(20, content.ReadByte());
            Assert.Same(fromFirstDirectoryRead, batch.ReadFolder(data, (archive, _) => archive));
            using (var content = batch.OpenFile(Path.Combine(first, "c.bin"), out _))
                Assert.Equal(30, content.ReadByte());
            var firstOpen = Assert.Single(opened);

            using (var content = batch.OpenFile(secondResult, out _))
                Assert.Equal(40, content.ReadByte());
            Assert.Equal(2, opened.Count);
            Assert.Throws<ObjectDisposedException>(() => firstOpen.Extract(firstOpen.Entries[0]));

            batch.Dispose();
            Assert.Throws<ObjectDisposedException>(() => batch.OpenFile(secondResult, out _));
            Assert.Throws<ObjectDisposedException>(() => opened[1].Extract(opened[1].Entries[0]));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void LargeDeflatedFilesRemainSeekableAndReadOnly()
    {
        using var compressed = new MemoryStream();
        byte[] zeros = new byte[64 * 1024];
        using (var deflate = new DeflateStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            deflate.WriteByte(0xA1);
            for (int size = 0; size < Rpf8Archive.FileBackedDecodeThreshold; size += zeros.Length)
                deflate.Write(zeros);
            deflate.WriteByte(0xB2);
        }
        long length = Rpf8Archive.FileBackedDecodeThreshold + 2L;
        byte[] rpf = BuildArchive(("asset.bin", compressed.ToArray()));
        Span<byte> row = rpf.AsSpan(Rpf8Archive.TableOffset, Rpf8Archive.EntrySize);
        BinaryPrimitives.WriteUInt64LittleEndian(row[8..], BinaryPrimitives.ReadUInt64LittleEndian(row[8..]) | (1UL << 59));
        BinaryPrimitives.WriteInt64LittleEndian(row[16..], length);
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, rpf);
            Stream file;
            using (var archive = Rpf8Archive.Open(path))
                file = archive.OpenFile(Assert.Single(archive.Entries));

            using (file)
            {
                Assert.False(file.CanWrite);
                Assert.Equal(length, file.Length);
                Assert.Equal(0xA1, file.ReadByte());
                Assert.Equal(length - 2, file.Seek(-2, SeekOrigin.End));
                Assert.Equal(0, file.ReadByte());
                Assert.Equal(0xB2, file.ReadByte());
                Assert.Equal(-1, file.ReadByte());
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    internal static byte[] BuildArchive(params (string Path, byte[] Content)[] files)
    {
        static int Align(int bytes) => (bytes + 15) & ~15;
        byte[] names = Encoding.UTF8.GetBytes(string.Join('\0', files.Select(file => file.Path)) + '\0');
        int dataStart = Align(Rpf8Archive.TableOffset + files.Length * Rpf8Archive.EntrySize);
        var bytes = new byte[dataStart + files.Sum(file => Align(file.Content.Length)) + names.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, Rpf8Archive.Magic);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), files.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), names.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(12), Rpf8Archive.NoKey);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(14), 'y');
        int next = dataStart;
        for (int i = 0; i < files.Length; i++)
        {
            var (path, content) = files[i];
            bool archive = Rpf8Archive.IsArchiveName(path);
            Span<byte> entry = bytes.AsSpan(Rpf8Archive.TableOffset + i * Rpf8Archive.EntrySize, Rpf8Archive.EntrySize);
            BinaryPrimitives.WriteUInt32LittleEndian(entry, GtaHash.Joaat(archive ? path[..^4] : path));
            entry[5] = 0xFF;
            entry[6] = archive ? (byte)0 : (byte)0xFF;
            int stored = Align(content.Length);
            BinaryPrimitives.WriteUInt64LittleEndian(entry[8..], ((ulong)next / 16 << 28) | (ulong)stored / 16);
            BinaryPrimitives.WriteInt64LittleEndian(entry[16..], content.Length);
            content.CopyTo(bytes, next);
            next += stored;
        }
        names.CopyTo(bytes, next);
        return bytes;
    }
}
