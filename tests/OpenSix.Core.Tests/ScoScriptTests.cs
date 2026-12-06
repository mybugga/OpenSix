using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;

namespace OpenSix.Core.Tests;

public sealed class ScoScriptTests
{
    static readonly byte[] key = Enumerable.Range(13, 32).Select(value => (byte)value).ToArray();
    static readonly byte[] code =
    [
        0x2F, 1, 4, 0,                   // enter, offset 0
        0x50,                            // ipush1 -16
        0x28, 0x34, 0x12,                // ipush2 4660
        0x2D, 1, 0, 0xAC, 0x16, 0x67, 0x26, // native WAIT at offset 8
        0x43, 5, (byte)'a', 13, 34, 92, 0,
        0x42, 1, 0xF9, 0xFF, 0xFF, 0xFF, 43, 0, 0, 0, // switch at 22
        0x22, 49, 0, 0, 0,              // fallthrough/default jump at 32
        0x2E, 46, 0, 0, 0,
        0x2B,
        0x00,
        0x45, 0x20,
        0x30, 0, 0,
    ];
    static readonly int[] globals = [14, -7, 42, 0, int.MaxValue];
    static readonly int[] publicVariables = [-8, 0, 9, int.MinValue, 3, 7];

    [Theory]
    [InlineData(ScoStorage.Plain)]
    [InlineData(ScoStorage.EncryptedSegments)]
    [InlineData(ScoStorage.EncryptedDeflate)]
    public void ReadsContainersAndResolvesAbsoluteBranchLabels(ScoStorage storage)
    {
        var script = ScoScript.Load(Fixture(storage), key);
        Assert.Equal(storage, script.Storage);
        Assert.Equal(code.Length, script.CodeSize);
        Assert.Equal(7u, script.Flags);
        Assert.Equal(0x7E204400u, script.Signature);
        Assert.Equal(globals, script.Globals);
        Assert.Equal(publicVariables, script.PublicVariables);
        Assert.Equal(new[] { 0, 4, 5, 8, 15, 22, 32, 37, 42, 43, 44, 46 }, script.Instructions.Select(i => i.Offset));
        Assert.Equal("-16", script.Instructions[1].Operands);
        Assert.Equal("4660", script.Instructions[2].Operands);
        Assert.Equal(0x266716ACu, script.Instructions[3].NativeHash);
        Assert.Equal("\"a\\r\\\"\\\\\"", script.Instructions[4].Operands);
        Assert.Equal(new ScoBranch(43, -7), Assert.Single(script.Instructions[5].Branches));
        Assert.Equal(new ScoBranch(49), Assert.Single(script.Instructions[6].Branches));
        Assert.Equal(new ScoBranch(46), Assert.Single(script.Instructions[7].Branches));
        string listing = script.ToDisassembly();
        Assert.Contains("WAIT 0x266716AC args=1 returns=0", listing);
        Assert.Contains("-7: L_0000002B", listing);
        Assert.Contains("L_0000002E:", listing);
        Assert.Contains("L_00000031: ; end of code", listing);
    }

    [Fact]
    public void InspectsAnEncryptedScriptExtractedFromAnImgArchive()
    {
        var scratch = Directory.CreateTempSubdirectory("opensix-sco-img-");
        try
        {
            string path = Path.Combine(scratch.FullName, "script.img");
            LegacyArchiveEditPath.Create(path, LegacyArchiveFormat.Img3, key);
            LegacyArchiveEditPath.Update(path, key, null, edit => edit.AddFile("example.sco", Fixture(ScoStorage.EncryptedSegments)));
            using var archive = LegacyArchive.Open(path, key);
            byte[] raw = archive.Extract(Assert.Single(archive.Entries));
            Assert.Throws<InvalidOperationException>(() => ScoScript.Load(raw));
            Assert.Equal(12, ScoScript.Load(raw, key).Instructions.Count);
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    [Fact]
    public void DetectsTruncatedOpcodesAndReportsBadBranchTargets()
    {
        var branch = ScoScript.Load(Fixture(ScoStorage.Plain, [0x22, 2, 0, 0, 0]));
        Assert.Contains("0x00000002 (invalid target)", branch.ToDisassembly());
        var instruction = Assert.Throws<InvalidDataException>(() => ScoScript.Load(Fixture(ScoStorage.Plain, [0x00, 0x2D, 1])));
        Assert.Contains("0x00000001", instruction.Message);
        Assert.Throws<InvalidDataException>(() => ScoScript.Load(Fixture(ScoStorage.Plain, [0x4F])));
        Assert.Throws<InvalidDataException>(() => ScoScript.Load(Fixture(ScoStorage.EncryptedDeflate)[..^2], key));
        byte[] oversized = Fixture(ScoStorage.Plain);
        BinaryPrimitives.WriteUInt32LittleEndian(oversized.AsSpan(8), uint.MaxValue);
        Assert.Throws<InvalidDataException>(() => ScoScript.Load(oversized));
    }

    static byte[] Fixture(ScoStorage storage, byte[]? instructions = null)
    {
        instructions ??= code;
        byte[] header = new byte[24];
        var magic = storage switch
        {
            ScoStorage.Plain => "SCR\r"u8,
            ScoStorage.EncryptedSegments => "scr\u000e"u8,
            _ => "Scr\u000e"u8,
        };
        magic.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), instructions.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), globals.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), publicVariables.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), 7);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), 0x7E204400);
        byte[] g = globals.SelectMany(BitConverter.GetBytes).ToArray();
        byte[] p = publicVariables.SelectMany(BitConverter.GetBytes).ToArray();
        if (storage == ScoStorage.Plain)
            return [.. header, .. instructions, .. g, .. p];
        if (storage == ScoStorage.EncryptedSegments)
            return [.. header, .. Encrypt(instructions), .. Encrypt(g), .. Encrypt(p)];
        using var compressed = new MemoryStream();
        using (var zip = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            zip.Write(instructions);
            zip.Write(g);
            zip.Write(p);
        }
        byte[] encoded = Encrypt(compressed.ToArray());
        return [.. header, .. BitConverter.GetBytes(encoded.Length), .. encoded];
    }

    static byte[] Encrypt(byte[] input)
    {
        byte[] result = input.ToArray();
        using var aes = Aes.Create();
        aes.Key = key;
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.None;
        using var encryptor = aes.CreateEncryptor();
        int length = result.Length & ~15;
        for (int pass = 0; pass < 16; pass++)
            encryptor.TransformFinalBlock(result, 0, length).CopyTo(result, 0);
        return result;
    }
}
