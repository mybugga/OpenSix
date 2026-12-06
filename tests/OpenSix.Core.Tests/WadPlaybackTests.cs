using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public class WadPlaybackTests
{
    [Fact]
    public void SamplesPackedFloatsAcrossByteWordAndBlockBoundaries()
    {
        var wad = WadFile.Load(CreatePlaybackFixture());
        var animation = Assert.Single(wad.Animations);
        var sampler = Assert.IsType<WadTrackSampler>(wad.CreateSampler(animation, animation.Tracks[0]));
        Assert.Equal(1, sampler.ComponentCount);
        Assert.Equal(new[] { 0f, 10f, 20f, 30f, 4100f, 2056f, 60f },
            Enumerable.Range(0, sampler.FrameCount).Select(frame => sampler.ReadFrame(frame).X));
        Assert.Throws<ArgumentOutOfRangeException>(() => sampler.ReadFrame(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => sampler.ReadFrame(7));
    }

    [Fact]
    public void SamplesRawAndConstantVectorsAndQuaternions()
    {
        var wad = WadFile.Load(CreatePlaybackFixture());
        var animation = Assert.Single(wad.Animations);
        var vector = Assert.IsType<WadTrackSampler>(wad.CreateSampler(animation, animation.Tracks[1]));
        Assert.Equal(3, vector.ComponentCount);
        Assert.Equal(new Vector4(19, 20, 21, 0), vector.ReadFrame(2));
        Assert.Equal(new Vector4(70, 80, 90, 0), vector.ReadFrame(4));
        var quaternion = Assert.IsType<WadTrackSampler>(wad.CreateSampler(animation, animation.Tracks[2]));
        Assert.Equal(4, quaternion.ComponentCount);
        Assert.Equal(new Vector4(0, 0, 1, 0), quaternion.ReadFrame(1));
        Assert.Equal(new Vector4(0, 0, 0, 1), quaternion.ReadFrame(6));
        var components = Assert.IsType<WadTrackSampler>(wad.CreateSampler(animation, animation.Tracks[3]));
        Assert.Equal(new Vector4(-2, 3, 4.5f, 0), components.ReadFrame(5));
    }

    [Fact]
    public void KeepsMetadataAvailableForUnsupportedAndMalformedTracks()
    {
        var wad = WadFile.Load(WadFileTests.CreateFixture());
        Assert.Null(wad.CreateSampler(wad.Animations[0], Assert.Single(wad.Animations[0].Tracks)));

        var malformed = WadFile.Load(CreatePlaybackFixture(brokenSamples: true));
        var animation = Assert.Single(malformed.Animations);
        Assert.Equal(7, animation.FrameCount);
        Assert.Throws<InvalidDataException>(() => malformed.CreateSampler(animation, animation.Tracks[0]));
        Assert.NotNull(malformed.CreateSampler(animation, animation.Tracks[1]));
    }

    internal static byte[] CreatePlaybackFixture(bool brokenSamples = false, bool actorMotion = false, bool runLength = false,
        bool unnamed = false, byte unsignedUsage = 128)
    {
        var file = new byte[12 + 0x500];
        BinaryPrimitives.WriteUInt32LittleEndian(file, Rsc5Resource.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), WadFile.ResourceType);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(8), 0xC0000005);
        var data = file.AsMemory(12);
        Pointer(0x10, 0x20);
        Half(0x14, 1);
        Pointer(0x18, 0x24);
        Half(0x1C, 1);
        Word(0x20, 0xDEADF00D);
        Pointer(0x24, 0x30);
        const int animation = 0x30;
        Half(animation + 6, 0x103);
        Half(animation + 8, 7);
        Half(animation + 0x0A, 3);
        Single(animation + 0x0C, 0.6f);
        Word(animation + 0x10, 0x1234);
        Pointer(animation + 0x14, 0x3C0);
        Half(animation + 0x18, 2);
        if (!unnamed)
            Pointer(animation + 0x1C, 0x320);
        Pointer(animation + 0x20, 0x70);
        Half(animation + 0x24, 4);
        Half(animation + 0x28, 0x80);
        "pack:/sample.anim\0"u8.CopyTo(data.Span[0x320..]);

        SetTrack(0, usage: 136, valueType: 2, firstType: 1, secondType: 6);
        SetTrack(1, usage: 0, valueType: 0, firstType: 2, secondType: 13);
        SetTrack(2, usage: 1, valueType: 1, firstType: 3, secondType: 9);

        Pointer(0x188, 0x240);
        Half(0x18C, 4);
        for (int i = 0; i < 4; i++)
            Single(0x240 + i * 4, i * 10);
        Pointer(0x1A8, brokenSamples ? 0x4FE : 0x250);
        Word(0x1AC, 11);
        Word(0x1B0, 4);
        Single(0x1B4, 2);
        Single(0x1B8, 6);
        const ulong packed = (27UL << 33) | (1025UL << 22) | (2047UL << 11) | 12UL;
        BinaryPrimitives.WriteUInt64LittleEndian(data.Span[0x250..], packed);

        Pointer(0x1C8, 0x260);
        Half(0x1CC, 4);
        for (int i = 0; i < 4; i++)
            Vector(0x260 + i * 16, actorMotion ? new Vector4(2, i * 0.25f, 0, 0) : new Vector4(i * 9 + 1, i * 9 + 2, i * 9 + 3, -7));
        Pointer(0x1E8, 0x2A0);
        Vector(0x2A0, actorMotion ? new Vector4(2, 0.75f, 0, 0) : new Vector4(70, 80, 90, -9));

        Pointer(0x208, 0x2C0);
        Half(0x20C, 4);
        Vector(0x2C0, new Vector4(0, 0, 0, 1));
        Vector(0x2D0, actorMotion ? new Vector4(0, 0, 0, 1) : new Vector4(0, 0, 1, 0));
        Vector(0x2E0, actorMotion ? new Vector4(0, 0, 0, 1) : new Vector4(0, 1, 0, 0));
        Vector(0x2F0, actorMotion ? new Vector4(0, 0, 0, 1) : new Vector4(1, 0, 0, 0));
        Pointer(0x228, 0x300);
        Vector(0x300, new Vector4(0, 0, 0, 1));

        Pointer(0x7C, 0x340);
        data.Span[0x340] = 5;
        data.Span[0x341] = 0x10;
        Half(0x344, 3);
        Pointer(0x348, 0x350);
        Half(0x34C, 2);
        Pointer(0x350, 0x360);
        Pointer(0x354, 0x360);
        data.Span[0x361] = 0x10;
        Word(0x374, 3);
        SetConstant(0x364, 0x380, -2);
        SetConstant(0x368, 0x390, 3);
        SetConstant(0x36C, 0x3A0, 4.5f);

        Half(0x092, 10);
        SetAction(0x0D0, 136, 2, 0);
        SetAction(0x100, 0, 0, 10);
        SetAction(0x118, 0, 0, 10);
        SetAction(0x130, 1, 1, 0);
        SetAction(0x148, 1, 1, 0);
        SetAction(0x360, 0, 0x10, 777);
        SetAction(0x450, 1, 1, 10);
        Pointer(0x454, 0x1C0);
        Word(0x464, 1);
        SetSequence(0x3C0, 0x3D0, 0x400, [0x100, 0x130, 0x0D0, 0x360, 0x450]);
        SetSequence(0x3C4, 0x3E0, 0x420, runLength ? [0x118, 0x148, 0x0E8] : [0x118, 0x148]);
        if (runLength)
        {
            data.Span[0x80] = unsignedUsage;
            data.Span[0x81] = 3;
            SetAction(0x0D0, unsignedUsage, 3, 0);
            SetAction(0x0E8, unsignedUsage, 3, 0);
            Pointer(0x0D4, 0x470);
            Pointer(0x0EC, 0x490);
            data.Span[0x475] = 12;
            Pointer(0x478, 0x4A0);
            Half(0x47C, 2);
            Pointer(0x480, 0x4B0);
            Word(0x484, 7);
            data.Span[0x488] = 1;
            Word(0x4A0, 0xABCDEF12);
            Word(0x4A4, 1);
            data.Span[0x4B0] = 0b00110110;
            data.Span[0x495] = 11;
            Word(0x498, 1);
        }
        using var output = new MemoryStream();
        output.Write(file.AsSpan(0, 12));
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(data.Span);
        return output.ToArray();

        void SetTrack(int index, byte usage, byte valueType, byte firstType, byte secondType)
        {
            int track = 0x80 + index * 16;
            int blockPointers = 0xB0 + index * 8;
            int block = 0xD0 + index * 0x30;
            int channel = 0x180 + index * 0x40;
            Pointer(0x70 + index * 4, track);
            data.Span[track] = usage;
            data.Span[track + 1] = valueType;
            Half(track + 4, 3);
            Pointer(track + 8, blockPointers);
            Half(track + 0x0C, 2);
            SetBlock(blockPointers, block, channel, firstType);
            SetBlock(blockPointers + 4, block + 0x18, channel + 0x20, secondType);
        }

        void SetBlock(int blockPointer, int block, int channel, byte channelType)
        {
            Pointer(blockPointer, block);
            Pointer(block + 4, channel);
            Word(block + 0x14, 1);
            data.Span[channel + 5] = channelType;
        }

        void SetConstant(int channelPointer, int channel, float value)
        {
            Pointer(channelPointer, channel);
            data.Span[channel + 5] = 4;
            Single(channel + 8, value);
        }

        void SetAction(int block, byte usage, byte valueType, ushort boneId)
        {
            data.Span[block] = usage;
            data.Span[block + 1] = valueType;
            Half(block + 2, boneId);
        }

        void SetSequence(int pointer, int sequence, int blocks, int[] entries)
        {
            Pointer(pointer, sequence);
            Pointer(sequence, blocks);
            Half(sequence + 4, (ushort)entries.Length);
            Word(sequence + 0x0C, 4);
            for (int i = 0; i < entries.Length; i++)
                Pointer(blocks + i * 4, entries[i]);
        }

        void Vector(int offset, Vector4 value)
        {
            for (int i = 0; i < 4; i++)
                Single(offset + i * 4, value[i]);
        }

        void Pointer(int offset, int target) => Word(offset, 0x50000000u + (uint)target);
        void Half(int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(data.Span[offset..], value);
        void Word(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.Span[offset..], value);
        void Single(int offset, float value) => BinaryPrimitives.WriteSingleLittleEndian(data.Span[offset..], value);
    }
}
