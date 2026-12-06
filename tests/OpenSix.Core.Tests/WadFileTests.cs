using System.Buffers.Binary;
using System.IO.Compression;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public class WadFileTests
{
    [Theory]
    [InlineData(LegacyArchiveFormat.Img3, "img")]
    [InlineData(LegacyArchiveFormat.Rpf2, "rpf")]
    public void InspectsAnimationAndTrackMetadataThroughLegacyArchives(LegacyArchiveFormat format, string extension)
    {
        var folder = Directory.CreateTempSubdirectory("opensix-wad-test-");
        try
        {
            string path = Path.Combine(folder.FullName, "anim." + extension);
            LegacyArchiveEditPath.Create(path, format);
            LegacyArchiveEditPath.Update(path, null, null, archive => archive.AddFile("fixture.wad", CreateFixture()));
            using var archive = LegacyArchive.Open(path);
            var entry = Assert.Single(archive.Entries, entry => !entry.IsDirectory);
            var animations = WadFile.Load(archive.Extract(entry)).Animations;
            Assert.Equal(2, animations.Count);
            var animation = animations[0];
            Assert.Equal("idle", animation.Name);
            Assert.Equal(0xBA47CDBAu, animation.Hash);
            Assert.Equal(1.5f, animation.Duration);
            Assert.Equal(31, animation.FrameCount);
            Assert.Equal(29, animation.SequenceFrameLimit);
            Assert.Equal(8, animation.Flags);
            Assert.Equal(4, animation.ExtraFlags);
            Assert.Equal(new WadSequence(30, 18, 1), Assert.Single(animation.Sequences));
            var track = Assert.Single(animation.Tracks);
            Assert.Equal("Bone rotation", track.UsageName);
            Assert.Equal("Float4", track.ValueType);
            Assert.Equal(42, track.BoneId);
            Assert.Equal(30, track.FramesPerSequence);
            Assert.Equal(new byte[] { 2, 13 }, Assert.Single(track.Blocks).ChannelTypes);
            Assert.Equal("0x1234ABCD", animations[1].Name);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void RejectsTracksOutsideTheSystemSegment() =>
        Assert.Contains("WAD pointer", Assert.Throws<InvalidDataException>(() => WadFile.Load(CreateFixture(brokenTrack: true))).Message);

    internal static byte[] CreateFixture(bool brokenTrack = false)
    {
        var data = new byte[512];
        SetPointer(0x10, 0x20);
        Set16(0x14, 2);
        Set16(0x16, 2);
        SetPointer(0x18, 0x28);
        Set16(0x1C, 2);
        Set16(0x1E, 2);
        Set32(0x20, 0xBA47CDBA);
        Set32(0x24, 0x1234ABCD);
        SetPointer(0x28, 0x30);
        SetPointer(0x2C, 0x60);
        const int animation = 0x30, sequence = 0xB0, track = 0xC0, block = 0xD0;
        Set16(animation + 6, 8);
        Set16(animation + 8, 31);
        Set16(animation + 0x0A, 29);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(animation + 0x0C), 1.5f);
        SetPointer(animation + 0x14, 0x90);
        Set16(animation + 0x18, 1);
        SetPointer(animation + 0x1C, 0x110);
        SetPointer(animation + 0x20, 0x94);
        Set16(animation + 0x24, 1);
        Set16(animation + 0x28, 4);
        SetPointer(0x90, sequence);
        SetPointer(0x94, brokenTrack ? data.Length : track);
        SetPointer(0x98, block);
        SetPointer(sequence, 0x98);
        Set16(sequence + 4, 1);
        Set32(sequence + 8, 18);
        Set32(sequence + 0x0C, 30);
        data[track] = 1;
        data[track + 1] = 0x11;
        Set16(track + 2, 42);
        Set16(track + 4, 29);
        SetPointer(track + 8, 0x98);
        Set16(track + 0x0C, 1);
        data[block + 1] = 0x11;
        SetPointer(block + 4, 0xF0);
        SetPointer(block + 8, 0x100);
        Set32(block + 0x14, 2);
        data[0xF5] = 2;
        data[0x105] = 13;
        "pack:/idle.anim\0"u8.CopyTo(data.AsSpan(0x110));

        Span<byte> header = stackalloc byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(header, Rsc5Resource.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], WadFile.ResourceType);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..], 0xC0000002);
        using var output = new MemoryStream();
        output.Write(header);
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(data);
        return output.ToArray();

        void SetPointer(int offset, int target) => Set32(offset, 0x50000000u + (uint)target);
        void Set16(int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), value);
        void Set32(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);
    }
}
