using System.Buffers.Binary;
using System.Text;
using OpenSix.Core.Archives.Rpf7;

namespace OpenSix.Core.Tests;

public class Rpf7EditorTests
{
    static string TempPath(string name = "test.rpf") =>
        Path.Combine(Directory.CreateTempSubdirectory("opensix-edit-").FullName, name);

    static byte[] Text(string s, int repeat = 1) => Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat(s, repeat)));

    static byte[] ReadBack(string archivePath, string inner)
    {
        using var location = Rpf7Path.Open(Path.Combine(archivePath, inner), keys: null);
        return location.Archive.Extract((Rpf7File)location.Entry);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FolderDropKeepsDescendantsAndUsesTheSelectedRootMode(bool includeDroppedFolders)
    {
        var path = TempPath();
        var source = Path.Combine(Path.GetDirectoryName(path)!, "outer");
        Directory.CreateDirectory(Path.Combine(source, "nested", "empty"));
        File.WriteAllText(Path.Combine(source, "nested", "payload.txt"), "contents");

        using (var editor = Rpf7Editor.Create(path))
            Assert.True(editor.AddFromDisk(editor.Root, [source], includeDroppedFolders: includeDroppedFolders) > 0);

        using var archive = Rpf7Archive.Open(path, keys: null);
        string prefix = includeDroppedFolders ? "outer/" : "";
        Assert.IsType<Rpf7Directory>(archive.Find(prefix + "nested/empty"));
        Assert.Equal(Text("contents"), archive.ReadBinary(Assert.IsType<Rpf7BinaryFile>(archive.Find(prefix + "nested/payload.txt"))));
        Assert.Null(archive.Find(includeDroppedFolders ? "nested" : "outer"));
    }

    [Fact]
    public void AlternateDropOmitsAnEmptyDroppedFolderAndKeepsMixedRelativePaths()
    {
        var path = TempPath();
        var source = Path.GetDirectoryName(path)!;
        var outer = Directory.CreateDirectory(Path.Combine(source, "outer")).FullName;
        var empty = Directory.CreateDirectory(Path.Combine(source, "empty")).FullName;
        var sibling = Path.Combine(source, "sibling.txt");
        File.WriteAllText(Path.Combine(outer, "inner.txt"), "inner");
        File.WriteAllText(sibling, "sibling");

        using (var editor = Rpf7Editor.Create(path))
            Assert.Equal(3, editor.AddFromDisk(editor.Root, [outer, empty, sibling], includeDroppedFolders: false));

        using var archive = Rpf7Archive.Open(path, keys: null);
        Assert.Null(archive.Find("empty"));
        Assert.IsType<Rpf7BinaryFile>(archive.Find("outer/inner.txt"));
        Assert.IsType<Rpf7BinaryFile>(archive.Find("sibling.txt"));
    }

    [Fact]
    public void NewArchiveIsTheEmpty512ByteImage()
    {
        var path = TempPath();
        Rpf7Editor.Create(path).Dispose();
        var bytes = File.ReadAllBytes(path);
        Assert.Equal(512, bytes.Length);
        Assert.Equal(Convert.FromHexString("374650520100000010000000" + "4F50454E"), bytes[..16]);
        Assert.Equal(Convert.FromHexString("0000000000FFFF7F0100000000000000"), bytes[16..32]);
        Assert.All(bytes[32..], b => Assert.Equal(0, b));
    }

    [Fact]
    public void EntryAndNameOrderMatchTheSpec()
    {
        // root{ b.txt, A/{x.dat}, a.txt, z/{} }: entries ordinal and mixed, names folders-first pre-order.
        var path = TempPath();
        using (var editor = Rpf7Editor.Create(path))
        {
            editor.AddFile("b.txt", Text("b"));
            editor.AddFile("A\\x.dat", Text("x"));
            editor.AddFile("a.txt", Text("a"));
            editor.CreateFolder("z");
        }
        var bytes = File.ReadAllBytes(path);
        Assert.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)));
        ushort NameOffset(int entry) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(16 + entry * 16));
        // Entry order: root, A, a.txt, b.txt, z, x.dat.
        Assert.Equal(new ushort[] { 0, 1, 11, 17, 9, 3 }, Enumerable.Range(0, 6).Select(NameOffset).ToArray());
        Assert.Equal(32u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8)) & 0x0FFFFFFF);

        using var archive = Rpf7Archive.Open(path, keys: null);
        Assert.Equal(["A", "a.txt", "b.txt", "z"], archive.Root.Children.Select(c => c.Name));
        Assert.Equal(Text("x"), archive.ReadBinary((Rpf7BinaryFile)archive.Find("A/x.dat")!));
    }

    [Fact]
    public void CompressionFollowsTheRules()
    {
        var path = TempPath();
        using (var editor = Rpf7Editor.Create(path))
        {
            editor.AddFile("big.txt", Text("hello world ", 100));
            editor.AddFile("small.txt", Text("tiny"));
            editor.AddFile("sound.awc", Text("audio data ", 100));
        }
        using var archive = Rpf7Archive.Open(path, keys: null);
        Assert.True(((Rpf7BinaryFile)archive.Find("big.txt")!).IsCompressed);
        Assert.False(((Rpf7BinaryFile)archive.Find("small.txt")!).IsCompressed); // under 60 bytes
        Assert.False(((Rpf7BinaryFile)archive.Find("sound.awc")!).IsCompressed); // excluded extension
        Assert.Equal(Text("hello world ", 100), archive.ReadBinary((Rpf7BinaryFile)archive.Find("big.txt")!));
    }

    [Fact]
    public void ResourcesAreStoredAsResources()
    {
        var path = TempPath();
        var resource = new byte[64];
        Encoding.ASCII.GetBytes("RSC7").CopyTo(resource, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(resource.AsSpan(4), 13);
        BinaryPrimitives.WriteUInt32LittleEndian(resource.AsSpan(8), 0x00020000);
        BinaryPrimitives.WriteUInt32LittleEndian(resource.AsSpan(12), 0xD0000000);
        using (var editor = Rpf7Editor.Create(path))
        {
            editor.AddFile("tex.ytd", resource);
            editor.AddFile("notres.dat", resource); // not *.y*: stored as a binary file
        }
        using var archive = Rpf7Archive.Open(path, keys: null);
        var r = Assert.IsType<Rpf7ResourceFile>(archive.Find("tex.ytd"));
        Assert.Equal(13, r.Version);
        Assert.Equal(resource, archive.ReadResource(r));
        using var opened = archive.OpenFile(r);
        opened.Seek(8, SeekOrigin.Begin);
        byte[] headerAndPayload = new byte[resource.Length - 8];
        opened.ReadExactly(headerAndPayload);
        Assert.Equal(resource[8..], headerAndPayload);
        Assert.IsType<Rpf7BinaryFile>(archive.Find("notres.dat"));
    }

    [Fact]
    public void ReplaceDeleteAndRename()
    {
        var path = TempPath();
        using (var editor = Rpf7Editor.Create(path))
        {
            editor.AddFile("a.txt", Text("first "));
            editor.AddFile("b.txt", Text("second "));
            var a = (Rpf7FileItem)editor.Find("a.txt")!;
            editor.ReplaceFile(a, Text("grown a lot bigger ", 200)); // no longer fits: moves to the end
            editor.Delete([editor.Find("b.txt")!]);
            Assert.True(editor.Rename(editor.Find("a.txt")!, "c.txt"));
            Assert.False(editor.Rename(editor.Find("c.txt")!, "C.TXT")); // same hash as itself: refused
        }
        Assert.Equal(Text("grown a lot bigger ", 200), ReadBack(path, "c.txt"));
        using var archive = Rpf7Archive.Open(path, keys: null);
        Assert.Equal(["c.txt"], archive.Root.Children.Select(c => c.Name));
        Assert.Equal(0, archive.Length % 512);
    }

    [Fact]
    public void RenamingAnOpaqueArchiveEntryKeepsItsBytes()
    {
        var path = TempPath();
        var payload = Text("A file with an archive extension");
        using (var editor = Rpf7Editor.Create(path))
        {
            var item = editor.AddFile("opaque.rpf", payload);
            Assert.True(editor.Rename(item!, "renamed.rpf"));
        }

        using var archive = Rpf7Archive.Open(path, keys: null);
        Assert.Null(archive.Find("opaque.rpf"));
        var renamed = Assert.IsType<Rpf7BinaryFile>(archive.Find("renamed.rpf"));
        Assert.Equal(payload, archive.ReadStored(renamed));
    }

    [Fact]
    public void TableGrowthMovesTheFirstFile()
    {
        var path = TempPath();
        using (var editor = Rpf7Editor.Create(path))
        {
            editor.AddFile("first.bin", Text("payload ", 40));
            for (int i = 0; i < 60; i++)
                editor.AddFile($"folder{i:D2}\\file_with_a_longish_name_{i:D2}.dat", Text($"data {i} ", 10));
        }
        Assert.Equal(Text("payload ", 40), ReadBack(path, "first.bin"));
        Assert.Equal(Text("data 59 ", 10), ReadBack(path, "folder59\\file_with_a_longish_name_59.dat"));
    }

    [Fact]
    public void NestedArchivesGrowInsideTheirParent()
    {
        var path = TempPath();
        using (var editor = Rpf7Editor.Create(path))
        {
            var inner = editor.CreateNestedArchive("x64\\inner.rpf");
            editor.AddFile("after.txt", Text("I come after the nested archive ", 5));
            using (var nested = editor.OpenNested(inner))
            {
                nested.AddFile("deep\\big.dat", Text("nested content ", 400));
                nested.AddFile("small.txt", Text("ok"));
            }
        }
        Assert.Equal(Text("nested content ", 400), ReadBack(path, "x64\\inner.rpf\\deep\\big.dat"));
        Assert.Equal(Text("ok"), ReadBack(path, "x64\\inner.rpf\\small.txt"));
        Assert.Equal(Text("I come after the nested archive ", 5), ReadBack(path, "after.txt"));
    }

    [Fact]
    public void DefragmentRemovesHolesAndKeepsContent()
    {
        var path = TempPath();
        using (var editor = Rpf7Editor.Create(path))
        {
            for (int i = 0; i < 10; i++)
                editor.AddFile($"f{i}.bin", new byte[5000 + i]);
            editor.Delete(Enumerable.Range(0, 9).Select(i => editor.Find($"f{i}.bin")!).ToList());
            editor.AddFile("dir\\g.txt", Text("still here ", 30));
        }
        long before = new FileInfo(path).Length;
        using (var editor = Rpf7Editor.Open(path, keys: null))
            editor.Defragment(Path.Combine(Path.GetDirectoryName(path)!, "rebuild"));
        Assert.True(new FileInfo(path).Length < before);
        Assert.Equal(new byte[5009], ReadBack(path, "f9.bin"));
        Assert.Equal(Text("still here ", 30), ReadBack(path, "dir\\g.txt"));
    }

    [Fact]
    public void AddFromDiskKeepsFolderStructure()
    {
        var source = Directory.CreateTempSubdirectory("opensix-src-").FullName;
        Directory.CreateDirectory(Path.Combine(source, "mod", "textures"));
        File.WriteAllBytes(Path.Combine(source, "mod", "readme.txt"), Text("read me "));
        File.WriteAllBytes(Path.Combine(source, "mod", "textures", "a.dds"), Text("dds", 50));
        var path = TempPath();
        using (var editor = Rpf7Editor.Create(path))
            Assert.True(editor.AddFromDisk(editor.Root, [Path.Combine(source, "mod")]) > 0);
        Assert.Equal(Text("dds", 50), ReadBack(path, "mod\\textures\\a.dds"));
        Assert.Equal(Text("read me "), ReadBack(path, "mod\\readme.txt"));
    }
}
