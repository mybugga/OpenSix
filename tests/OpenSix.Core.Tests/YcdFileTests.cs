using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public sealed class YcdFileTests
{
    [Fact]
    public void ReadsClipChainsAndSamplesPackedMotion()
    {
        var dictionary = YcdFile.Load(Fixture());
        Assert.Equal(["roof", "roof_list"], dictionary.Clips.Select(clip => clip.Name));
        var clip = dictionary.Clips[0];
        Assert.Equal(0x12345678u, clip.Hash);
        Assert.Equal(2f, clip.Duration);
        var animation = Assert.Single(dictionary.Animations);
        Assert.Same(animation, Assert.Single(dictionary.Clips[1].Parts).Animation);
        Assert.Equal(3, animation.FrameCount);
        Assert.Equal(3, animation.Tracks.Count);
        var motion = animation.DecodeMotion();
        Assert.Equal(new Vector4(1.25f, 1, 2, 1), motion.Sample(0, 0.5f));
        Assert.Equal(new Vector4(2.5f, 4, 2, 1), motion.Sample(0, 2));
        Assert.Equal(new Vector4(0, 0, 0, 1), motion.Sample(1, 1));
        Assert.Equal(new Vector4(4, 1, 2, 1), motion.Sample(2, 2));
    }

    [Fact]
    public void RejectsCyclesInTheClipMap()
    {
        Assert.Throws<InvalidDataException>(() => YcdFile.Load(Fixture(cycle: true)));
    }

    internal static byte[] Fixture(bool cycle = false)
    {
        var builder = new Rsc7Builder();
        var dictionary = builder.Add(new byte[0x40]);
        var clips = builder.Add(new byte[8]);
        var clipRow = builder.Add(new byte[0x20]);
        var listRow = builder.Add(new byte[0x20]);
        var clip = builder.Add(new byte[0x70]);
        var listClip = builder.Add(new byte[0x70]);
        var list = builder.Add(new byte[0x18]);
        var animationMap = builder.Add(new byte[0x30]);
        var animationBuckets = builder.Add(new byte[8]);
        var animationRow = builder.Add(new byte[0x20]);
        var animation = builder.Add(new byte[0x60]);
        var sequences = builder.Add(new byte[8]);
        var tracks = builder.Add([1, 0, 0, 0, 1, 0, 1, 1, 1, 0, 0, 2]);
        var sequence = builder.Add(Sequence());

        builder.Pointer(dictionary, 0x18, animationMap);
        builder.Pointer(dictionary, 0x28, clips);
        Word(dictionary.Data, 0x30, 0x00020001);
        builder.Pointer(clips, 0, clipRow);
        Word(clipRow.Data, 0, 0x12345678);
        builder.Pointer(clipRow, 8, clip);
        builder.Pointer(clipRow, 0x10, cycle ? clipRow : listRow);
        builder.Pointer(listRow, 8, listClip);
        clip.Data[0x10] = 1;
        builder.Pointer(clip, 0x18, builder.Add("pack:/roof.clip\0"u8.ToArray()));
        builder.Pointer(clip, 0x50, animation);
        Float(clip.Data, 0x5C, 2);
        Float(clip.Data, 0x60, 1);
        listClip.Data[0x10] = 2;
        builder.Pointer(listClip, 0x18, builder.Add("pack:/roof_list.clip\0"u8.ToArray()));
        builder.Pointer(listClip, 0x50, list);
        Word(listClip.Data, 0x58, 0x00010001);
        Float(listClip.Data, 0x60, 2);
        Float(list.Data, 4, 2);
        Float(list.Data, 8, 1);
        builder.Pointer(list, 0x10, animation);

        builder.Pointer(animationMap, 0x18, animationBuckets);
        Word(animationMap.Data, 0x20, 0x00010001);
        builder.Pointer(animationBuckets, 0, animationRow);
        Word(animationRow.Data, 0, 0xFEDCBA98);
        builder.Pointer(animationRow, 8, animation);
        Word(animation.Data, 0x14, 0x00020003);
        Float(animation.Data, 0x18, 2);
        builder.Pointer(animation, 0x40, sequences);
        Word(animation.Data, 0x48, 0x00010001);
        builder.Pointer(animation, 0x50, tracks);
        Word(animation.Data, 0x58, 0x00030003);
        builder.Pointer(sequences, 0, sequence);
        return builder.Build(46, builder.Arrange());
    }

    static byte[] Sequence()
    {
        const int header = 32, parameters = 56, frames = 3, stride = 5, table = parameters + frames * stride;
        var output = new byte[header + table + 18 + 5 * 8];
        Word(output, 4, (uint)(output.Length - header));
        Word(output, 0x0C, parameters);
        Word(output, 0x14, frames << 16);
        Word(output, 0x18, stride);
        // Static quaternion occupies twelve bytes. The next three fields are static scalar channels.
        Float(output, header + 12, 2);
        Float(output, header + 16, 1);
        Float(output, header + 20, 2);
        Word(output, header + 24, 2);
        Float(output, header + 28, 0.5f);
        Float(output, header + 32, 1);
        Word(output, header + 36, 5);
        Word(output, header + 40, 0x00010400);
        Float(output, header + 44, 1);
        // A four-bit initial value of one, followed by two positive unit changes in the delta.
        Word(output, header + 52, 0x000001B1);
        for (int frame = 0; frame < frames; frame++)
        {
            Float(output, header + parameters + frame * stride, frame * 2);
            output[header + parameters + frame * stride + 4] = (byte)(frame == 2 ? 3 : frame);
        }
        ushort[] counts = [1, 0, 3, 1, 1, 0, 1, 0, 0];
        for (int i = 0; i < counts.Length; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(header + table + i * 2), counts[i]);
        ushort[] keys = [4, 0, 0, 0, 2, 9, 10, 0, 1, 0, 0, 0, 0, 0, 0, 0, 8, 0, 0, 0];
        for (int i = 0; i < keys.Length; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(header + table + 18 + i * 2), keys[i]);
        return output;
    }

    static void Word(byte[] bytes, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
    static void Float(byte[] bytes, int offset, float value) => BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset), value);
}
