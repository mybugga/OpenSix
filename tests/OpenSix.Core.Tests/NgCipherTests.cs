using System.Buffers.Binary;
using System.Text;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Crypto;

namespace OpenSix.Core.Tests;

public class NgCipherTests
{
    [Fact]
    public void EncryptIsTheInverseOfDecrypt()
    {
        var random = new Random(1234);
        var tables = TestKeys.SyntheticTables(random);
        var key = new byte[GtaVKeys.NgKeyLength];
        random.NextBytes(key);
        var plain = new byte[16 * 40 + 7]; // the trailing partial block stays as it is
        random.NextBytes(plain);

        var data = (byte[])plain.Clone();
        NgCipher.Encrypt(data, key, tables);
        Assert.NotEqual(plain, data);
        Assert.Equal(plain[^7..], data[^7..]);
        NgCipher.Decrypt(data, key, tables);
        Assert.Equal(plain, data);

        // And the other way round: decrypting first, then encrypting, restores the input too.
        NgCipher.Decrypt(data, key, tables);
        NgCipher.Encrypt(data, key, tables);
        Assert.Equal(plain, data);
    }

    static byte[] Text(string s, int repeat = 1) => Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat(s, repeat)));

    [Theory]
    [InlineData(Rpf7TocMode.Ng, Rpf7Encryption.Ng)]
    [InlineData(Rpf7TocMode.Open, Rpf7Encryption.Open)]
    public void RenameNestedNgArchiveOnlyRewritesItsEncryption(Rpf7TocMode mode, Rpf7Encryption expected)
    {
        var keys = TestKeys.Synthetic;
        var path = Path.Combine(Directory.CreateTempSubdirectory("opensix-ng-").FullName, "dlc.rpf");
        using (var editor = Rpf7Editor.Create(path, keys, Rpf7TocMode.Ng))
        {
            editor.AddFile("common\\data\\content.xml", Text("<content/> ", 50));
            var inner = editor.CreateNestedArchive("x64\\inner.rpf");
            using (var nested = editor.OpenNested(inner))
                nested.AddFile("a.txt", Text("nested ", 30));
            editor.AddFile("after.bin", Text("after ", 200));
        }

        byte[] original;
        using (var beforeRename = Rpf7Archive.Open(path, keys))
            original = beforeRename.ReadStored(Assert.IsType<Rpf7BinaryFile>(beforeRename.Find("x64/inner.rpf")));
        using (var editor = Rpf7Editor.Open(path, keys, mode))
            Assert.True(editor.Rename(editor.Find("x64\\inner.rpf")!, "renamed.rpf"));

        using var archive = Rpf7Archive.Open(path, keys);
        Assert.Equal(expected, archive.Encryption);
        Assert.Equal(Text("<content/> ", 50), archive.ReadBinary((Rpf7BinaryFile)archive.Find("common/data/content.xml")!));
        Assert.Equal(Text("after ", 200), archive.ReadBinary((Rpf7BinaryFile)archive.Find("after.bin")!));
        Assert.Null(archive.Find("x64/inner.rpf"));

        var nestedEntry = Assert.IsType<Rpf7BinaryFile>(archive.Find("x64/renamed.rpf"));
        var updated = archive.ReadStored(nestedEntry);
        Assert.Equal(original.Length, updated.Length);
        Assert.Equal((uint)expected, BinaryPrimitives.ReadUInt32LittleEndian(updated.AsSpan(12)));
        int tableLength = checked((int)(16 * BinaryPrimitives.ReadUInt32LittleEndian(original.AsSpan(4))
            + (BinaryPrimitives.ReadUInt32LittleEndian(original.AsSpan(8)) & 0x0FFFFFFF)));
        NgCipher.Decrypt(original.AsSpan(16, tableLength), keys.GetNgKey("inner.rpf", nestedEntry.UncompressedSize), keys.NgDecryptTables);
        if (mode == Rpf7TocMode.Ng)
            NgCipher.Decrypt(updated.AsSpan(16, tableLength), keys.GetNgKey("renamed.rpf", nestedEntry.UncompressedSize), keys.NgDecryptTables);
        // Use only the name-derived keys. This also compares all payload, table and padding bytes.
        updated.AsSpan(12, 4).CopyTo(original.AsSpan(12, 4));
        Assert.Equal(original, updated);
        using var nestedArchive = archive.OpenNested(nestedEntry);
        Assert.Equal(Text("nested ", 30), nestedArchive.ReadBinary((Rpf7BinaryFile)nestedArchive.Find("a.txt")!));
    }

    [Fact]
    public void RenameNestedNgArchiveWithoutKeysLeavesOriginalEntryUntouched()
    {
        var folder = Directory.CreateTempSubdirectory("opensix-ng-").FullName;
        var path = Path.Combine(folder, "parent.rpf");
        var child = Path.Combine(folder, "child.rpf");
        using (var editor = Rpf7Editor.Create(child, TestKeys.Synthetic, Rpf7TocMode.Ng))
            editor.AddFile("readme.txt", Text("hello"));
        using (var editor = Rpf7Editor.Create(path))
            editor.AddFile("child.rpf", File.ReadAllBytes(child));

        var original = File.ReadAllBytes(path);
        using (var editor = Rpf7Editor.Open(path, keys: null))
        {
            var item = Assert.IsType<Rpf7FileItem>(editor.Find("child.rpf"));
            Assert.Throws<InvalidOperationException>(() => editor.Rename(item, "renamed.rpf"));
            Assert.Same(item, editor.Find("child.rpf"));
            Assert.Null(editor.Find("renamed.rpf"));
        }
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public void OpenArchivesAreEncryptedForTheGame()
    {
        // An archive written the OpenIV way (plain tables, nested too) gets NG tables; its data stays as it was.
        var keys = TestKeys.Synthetic;
        var path = Path.Combine(Directory.CreateTempSubdirectory("opensix-ng-").FullName, "x64e.rpf");
        using (var editor = Rpf7Editor.Create(path))
        {
            editor.AddFile("data\\a.meta", Text("<a/> ", 40));
            var inner = editor.CreateNestedArchive("levels\\inner.rpf");
            using (var nested = editor.OpenNested(inner))
                nested.AddFile("b.txt", Text("bee ", 50));
        }
        using (var editor = Rpf7Editor.Open(path, keys, Rpf7TocMode.Ng))
            Assert.Equal(2, editor.EncryptOpenTables());
        using (var editor = Rpf7Editor.Open(path, keys, Rpf7TocMode.Ng))
            Assert.Equal(0, editor.EncryptOpenTables()); // nothing left to do

        using var archive = Rpf7Archive.Open(path, keys);
        Assert.Equal(Rpf7Encryption.Ng, archive.Encryption);
        Assert.Equal(Text("<a/> ", 40), archive.ReadBinary((Rpf7BinaryFile)archive.Find("data/a.meta")!));
        using var inner2 = archive.OpenNested((Rpf7BinaryFile)archive.Find("levels/inner.rpf")!);
        Assert.Equal(Rpf7Encryption.Ng, inner2.Encryption);
        Assert.Equal(Text("bee ", 50), inner2.ReadBinary((Rpf7BinaryFile)inner2.Find("b.txt")!));
    }

    [Fact]
    public void RenamedNgArchivesStillOpen()
    {
        // The table key depends on the file name; a copy under another name is found by trying every key.
        var keys = TestKeys.Synthetic;
        var folder = Directory.CreateTempSubdirectory("opensix-ng-").FullName;
        var original = Path.Combine(folder, "dlc.rpf");
        using (var editor = Rpf7Editor.Create(original, keys, Rpf7TocMode.Ng))
            editor.AddFile("readme.txt", Text("hello "));
        var copy = Path.Combine(folder, "copy.rpf");
        File.Copy(original, copy);
        using var archive = Rpf7Archive.Open(copy, keys);
        Assert.Equal(Text("hello "), archive.ReadBinary((Rpf7BinaryFile)archive.Find("readme.txt")!));
    }
}
