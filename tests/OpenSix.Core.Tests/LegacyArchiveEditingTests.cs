using System.Buffers.Binary;
using System.Security.Cryptography;
using OpenSix.Core.Archives.Legacy;

namespace OpenSix.Core.Tests;

public sealed class LegacyArchiveEditingTests : IDisposable
{
    readonly DirectoryInfo workspace = Directory.CreateTempSubdirectory("opensix-legacy-edit-test-");
    static readonly byte[] fixtureKey = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();

    [Theory]
    [InlineData(LegacyArchiveFormat.Rpf2)]
    [InlineData(LegacyArchiveFormat.Rpf4)]
    public void EditsNestedArchiveAndRebuildsTheRoot(LegacyArchiveFormat format)
    {
        string root = Path.Combine(workspace.FullName, "parent.rpf");
        LegacyArchiveEditPath.Create(root, format, fixtureKey);
        LegacyArchiveEditPath.Update(root, fixtureKey, null, edit =>
        {
            edit.CreateFolder("data");
            edit.CreateArchive("data/models.img", LegacyArchiveFormat.Img3);
            edit.AddFile("readme.txt", "README"u8.ToArray());
            return true;
        });
        string inner = Path.Combine(root, "data", "models.img");
        byte[] resource = [0x52, 0x53, 0x43, 5, 7, 0, 0, 0, 1, 0, 0, 0xC0, 2, 4, 6];
        LegacyArchiveEditPath.Update(inner, fixtureKey, null, edit =>
        {
            Assert.Throws<InvalidOperationException>(() => edit.CreateFolder("empty"));
            edit.AddFile("folder/model.wdr", resource);
            edit.AddFile("loose.txt", "abc"u8.ToArray());
            edit.Replace("loose.txt", "updated"u8.ToArray());
            edit.Rename("loose.txt", "renamed.txt");
            return true;
        });
        LegacyArchiveEditPath.Rebuild(root, fixtureKey, null);
        Assert.Equal("README"u8.ToArray(), LegacyPath.Extract(Path.Combine(root, "readme.txt"), Open));
        Assert.Equal("updated"u8.ToArray(), LegacyPath.Extract(Path.Combine(inner, "renamed.txt"), Open));
        Assert.Equal(resource, LegacyPath.Extract(Path.Combine(inner, "model.wdr"), Open));
        LegacyArchiveEditPath.Update(inner, fixtureKey, null, edit =>
        {
            edit.Delete("model.wdr");
            return true;
        });
        Assert.Throws<FileNotFoundException>(() => LegacyPath.Extract(Path.Combine(inner, "model.wdr"), Open));

        LegacyArchive Open(string path) => LegacyArchive.Open(path, fixtureKey);
    }

    [Theory]
    [InlineData(LegacyArchiveFormat.Rpf2)]
    [InlineData(LegacyArchiveFormat.Rpf4)]
    public void ReadsASelectedFolderInsideANestedArchive(LegacyArchiveFormat format)
    {
        string root = Path.Combine(workspace.FullName, "parent.rpf");
        LegacyArchiveEditPath.Create(root, format, fixtureKey);
        LegacyArchiveEditPath.Update(root, fixtureKey, null, edit =>
        {
            edit.CreateArchive("inside.rpf", format);
            return true;
        });
        string inner = Path.Combine(root, "inside.rpf");
        LegacyArchiveEditPath.Update(inner, fixtureKey, null, edit =>
        {
            edit.CreateFolder("Level");
            edit.CreateFolder("Level/Empty");
            edit.AddFile("Level/data.txt", "nested contents"u8.ToArray());
            edit.AddFile("unrelated.txt", "outside the folder"u8.ToArray());
            return true;
        });

        string resolved = LegacyPath.ReadFolder(Path.Combine(inner, "level"), Open, (archive, path) =>
        {
            Assert.Equal(format, archive.Format);
            Assert.Contains(archive.Entries, entry => entry.IsDirectory && entry.Path == path + "/Empty");
            var file = Assert.Single(archive.Entries, entry => entry.Path == path + "/data.txt");
            Assert.Equal("nested contents"u8.ToArray(), archive.Extract(file));
            return path;
        });
        Assert.Equal("Level", resolved);
        Assert.Throws<FileNotFoundException>(() => LegacyPath.ReadFolder(Path.Combine(inner, "unrelated.txt"), Open,
            (_, path) => path));

        LegacyArchive Open(string path) => LegacyArchive.Open(path, fixtureKey);
    }

    [Fact]
    public void UsesNativeHashLabelsAndReopensRenamedRpf3Entries()
    {
        string path = Path.Combine(workspace.FullName, "audio.rpf");
        LegacyArchiveEditPath.Create(path, LegacyArchiveFormat.Rpf3);
        IReadOnlyList<LegacyArchiveName> labels = LegacyArchiveEditPath.Update(path, null, null, edit =>
        {
            edit.AddFile("0x1234ABCD", "named by hash"u8.ToArray());
            edit.CreateFolder("dáta");
            edit.AddFile("dáta/fiéld.dat", new byte[90]);
            edit.Rename("dáta/fiéld.dat", "fiéld.xml");
            return edit.LearnedNames;
        });
        var names = LegacyArchiveNames.WithLearnedNames(null, labels);
        using var reopened = LegacyArchive.Open(path, names: names);
        var byHash = Assert.Single(reopened.Entries, e => e.Hash == 0x1234ABCD);
        Assert.Equal("named by hash"u8.ToArray(), reopened.Extract(byHash));
        var unicode = Assert.Single(reopened.Entries, e => e.Path == "dáta/fiéld.xml");
        Assert.True(unicode.IsCompressed);
        Assert.Equal(new byte[90], reopened.Extract(unicode));
    }

    [Fact]
    public void PreservesEncryptedPayloadsAndDoesNotCommitFailedEdits()
    {
        string path = Path.Combine(workspace.FullName, "game.rpf");
        byte[] header = new byte[24];
        BinaryPrimitives.WriteUInt32LittleEndian(header, LegacyArchive.Rpf2Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), uint.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), uint.MaxValue);
        byte[] note = "original stored payload inside an encrypted archive"u8.ToArray();
        byte[] ciphertext = note.ToArray();
        using (var cipher = Aes.Create())
        {
            cipher.Key = fixtureKey;
            var blocks = ciphertext.AsSpan(0, ciphertext.Length & ~15);
            for (int i = 0; i < 16; i++)
                cipher.EncryptEcb(blocks, blocks, PaddingMode.None);
        }
        using (var file = File.Create(path))
            LegacyRpfWriter.Write(file, LegacyArchiveFormat.Rpf2, [new LegacyArchiveWriteEntry("notes.txt")
            {
                Size = note.Length,
                StoredSize = note.Length,
                IsEncrypted = true,
                WritePayload = stream => stream.Write(ciphertext),
            }], header, fixtureKey);

        byte[] before = File.ReadAllBytes(path);
        Assert.Throws<IOException>(() => LegacyArchiveEditPath.Update<bool>(path, fixtureKey, null, edit =>
        {
            edit.Delete("notes.txt");
            edit.AddFile("bad.txt", "changed"u8.ToArray());
            throw new IOException("Stop before committing");
        }));
        Assert.Equal(before, File.ReadAllBytes(path));

        LegacyArchiveEditPath.Update(path, fixtureKey, null, edit =>
        {
            Assert.Throws<IOException>(() => LegacyArchiveEditPath.Update(path, fixtureKey, null,
                concurrent => concurrent.AddFile("interleaved.txt", "should not commit"u8.ToArray())));
            return edit.AddFile("payload.xml", new byte[201]);
        });
        using var opened = LegacyArchive.Open(path, fixtureKey);
        Assert.True(opened.IsEncrypted);
        var unchanged = Assert.Single(opened.Entries, entry => entry.Path == "notes.txt");
        using var raw = new MemoryStream();
        opened.CopyStoredTo(unchanged, raw);
        Assert.Equal(ciphertext, raw.ToArray());
        var added = Assert.Single(opened.Entries, entry => entry.Path == "payload.xml");
        Assert.True(added.IsEncrypted && added.IsCompressed);
        Assert.Equal(new byte[201], opened.Extract(added));
        Assert.DoesNotContain(opened.Entries, entry => entry.Path == "interleaved.txt");
        Assert.Empty(Directory.GetFiles(workspace.FullName, ".opensix-*"));
    }

    [Fact]
    public void AddingAKnownNameReplacesItsUnresolvedRpf3Entry()
    {
        string path = Path.Combine(workspace.FullName, "hashed.rpf");
        LegacyArchiveEditPath.Create(path, LegacyArchiveFormat.Rpf3);
        LegacyArchiveEditPath.Update(path, null, null, edit => edit.AddFile("settings.xml", "old content"u8.ToArray()));
        var labels = LegacyArchiveEditPath.Update(path, null, null, edit =>
        {
            Assert.Equal("settings.xml", edit.AddFile("settings.xml", "replacement content"u8.ToArray()));
            return edit.LearnedNames;
        });
        using var reopened = LegacyArchive.Open(path, names: LegacyArchiveNames.WithLearnedNames(null, labels));
        var entry = Assert.Single(reopened.Entries);
        Assert.Equal("settings.xml", entry.Path);
        Assert.Equal("replacement content"u8.ToArray(), reopened.Extract(entry));
    }

    public void Dispose() => workspace.Delete(recursive: true);
}
