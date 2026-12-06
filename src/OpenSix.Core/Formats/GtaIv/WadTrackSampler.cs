using System.Buffers.Binary;
using System.Numerics;

namespace OpenSix.Core.Formats.GtaIv;

public sealed partial class WadFile
{
    internal WadTrackSampler? FindSceneSampler(WadAnimation animation, byte usage, int components)
    {
        if (animation.FrameCount == 0)
            return null;
        if (animation.SequencePointers.Length == 0)
            return FindAggregate();
        if (animation.Sequences.Count != animation.SequencePointers.Length ||
            animation.Sequences.Count > 1 && animation.SequenceFrameLimit <= 0 ||
            animation.Sequences.Any(sequence => sequence.FrameCount is 0 or > ushort.MaxValue + 1u))
            throw new InvalidDataException("A WAD scene clip has invalid sequence timing.");

        var data = systemData.Span;
        var sequences = new WadSampleChannel[animation.SequencePointers.Length][];
        for (int i = 0; i < sequences.Length; i++)
        {
            var header = Resolve(data, animation.SequencePointers[i], 0x10);
            int count = Half(header, 4);
            var pointers = count == 0 ? ReadOnlySpan<byte>.Empty : Resolve(data, Word(header, 0), count * 4);
            WadSampleChannel[]? channels = null;
            for (int j = 0; j < count; j++)
            {
                var block = Resolve(data, Word(pointers, j * 4), 0x18);
                if (block[0] != usage || Half(block, 2) != 0)
                    continue;
                if (ComponentCount(block[1]) == components)
                    channels = ReadSampleChannels(ReadTrackBlock(data, block), components);
                break;
            }
            if (channels == null)
                // Older dictionaries can supply this track only through the aggregate table.
                return FindAggregate();
            sequences[i] = channels;
        }
        return new WadTrackSampler(animation.FrameCount, components, animation.SequenceFrameLimit, sequences) { SequenceLocal = true };

        WadTrackSampler? FindAggregate()
        {
            var track = animation.Tracks.FirstOrDefault(item => item.Usage == usage && item.BoneId == 0);
            return track != null && CreateSampler(animation, track) is { } sampler && sampler.ComponentCount == components ? sampler : null;
        }
    }

    /// <summary>Creates a frame sampler for a scalar, vector or quaternion track with supported channels.</summary>
    public WadTrackSampler? CreateSampler(WadAnimation animation, WadTrack track)
    {
        int components = ComponentCount(track.DataFlags);
        if (animation.FrameCount == 0 || components == 0 || track.Blocks.Count == 0)
            return null;
        int stride = track.FramesPerSequence - 1;
        if (track.Blocks.Count > 1 && stride <= 0)
            throw new InvalidDataException("A WAD track has multiple blocks without a frame stride.");

        var blocks = new WadSampleChannel[track.Blocks.Count][];
        for (int i = 0; i < blocks.Length; i++)
        {
            var channels = ReadSampleChannels(track.Blocks[i], components);
            if (channels == null)
                return null;
            blocks[i] = channels;
        }
        return new WadTrackSampler(animation.FrameCount, components, stride, blocks);
    }

    static int ComponentCount(byte flags) => (flags & 15) switch { 0 => 3, 1 => 4, 2 => 1, _ => 0 };

    WadSampleChannel[]? ReadSampleChannels(WadTrackBlock block, int components)
    {
        bool separateComponents = block.ChannelTypes.Count == components && block.ChannelTypes.All(type => type is 1 or 4 or 6);
        bool packedVector = block.ChannelTypes.Count == 1 && (components, block.ChannelTypes[0]) is
            (3, 2 or 13) or (4, 3 or 9);
        if ((!separateComponents && !packedVector) || block.ChannelPointers.Length != block.ChannelTypes.Count)
            return null;
        var channels = new WadSampleChannel[block.ChannelPointers.Length];
        for (int i = 0; i < channels.Length; i++)
            channels[i] = ReadSampleChannel(block.ChannelPointers[i], block.ChannelTypes[i]);
        return channels;
    }

    WadSampleChannel ReadSampleChannel(uint pointer, byte type)
    {
        var system = systemData.Span;
        switch (type)
        {
            case 1:
            case 2:
            case 3:
            {
                var header = Resolve(system, pointer, 0x0E);
                int count = Half(header, 0x0C);
                if (count == 0)
                    throw new InvalidDataException("A raw WAD channel has no samples.");
                int sampleSize = type == 1 ? 4 : 16;
                return new WadSampleChannel(type, count, ReadSampleData(Word(header, 8), count * sampleSize));
            }
            case 4:
                return new WadSampleChannel(type, 1, default) { Constant = new Vector4(Single(Resolve(system, pointer, 0x0C), 8), 0, 0, 0) };
            case 6:
            {
                var header = Resolve(system, pointer, 0x1C);
                uint bits = Word(header, 0x0C);
                uint count = Word(header, 0x10);
                if (bits is < 1 or > 32 || count == 0 || count > int.MaxValue)
                    throw new InvalidDataException("A quantized WAD channel has an invalid width or sample count.");
                long size = ((long)bits * count + 7) / 8;
                if (size > int.MaxValue)
                    throw new InvalidDataException("A quantized WAD channel has an invalid width or sample count.");
                return new WadSampleChannel(type, (int)count, ReadSampleData(Word(header, 8), (int)size))
                {
                    BitWidth = (int)bits,
                    Scale = Single(header, 0x14),
                    Bias = Single(header, 0x18),
                };
            }
            default:
            {
                uint values = Word(Resolve(system, pointer, 0x0C), 8);
                var data = ReadSampleData(values, type == 13 ? 12 : 16).Span;
                return new WadSampleChannel(type, 1, default) { Constant = ReadVector(data, type == 13 ? 3 : 4) };
            }
        }
    }

    ReadOnlyMemory<byte> ReadSampleData(uint pointer, int length)
    {
        var segment = (pointer & 0xF0000000) switch
        {
            0x50000000 => systemData,
            0x60000000 => graphicsData,
            _ => throw new InvalidDataException($"WAD sample pointer 0x{pointer:X8} has an invalid segment."),
        };
        int offset = (int)(pointer & 0x0FFFFFFF);
        if (offset > segment.Length - length)
            throw new InvalidDataException($"WAD sample pointer 0x{pointer:X8} lies outside its segment.");
        return segment.Slice(offset, length);
    }

    internal static float Single(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadSingleLittleEndian(bytes[offset..]);

    internal static Vector4 ReadVector(ReadOnlySpan<byte> bytes, int count) =>
        new(Single(bytes, 0), Single(bytes, 4), Single(bytes, 8), count == 4 ? Single(bytes, 12) : 0);
}

/// <summary>Samples one WAD track by stored frame number, without expanding the full animation.</summary>
public sealed class WadTrackSampler
{
    readonly int stride;
    readonly WadSampleChannel[][] blocks;

    internal WadTrackSampler(int frameCount, int componentCount, int stride, WadSampleChannel[][] blocks)
    {
        FrameCount = frameCount;
        ComponentCount = componentCount;
        this.stride = stride;
        this.blocks = blocks;
    }

    public int FrameCount { get; }
    public int ComponentCount { get; }
    internal bool SequenceLocal { get; init; }

    public Vector4 ReadFrame(int frame)
    {
        var (block, localFrame) = SampleLocation(frame, FrameCount, stride, blocks.Length);
        return ReadBlockFrame(block, localFrame);
    }

    internal Vector4 ReadBlockFrame(int block, int localFrame) => WadSampleChannel.ReadComponents(blocks[block], localFrame);

    internal static (int Block, int Frame) SampleLocation(int frame, int frameCount, int stride, int blockCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(frame);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(frame, frameCount);
        // Adjacent blocks duplicate the frame where they meet. Use the earlier block at that boundary.
        int block = blockCount == 1 || frame == 0 ? 0 : Math.Min((frame - 1) / stride, blockCount - 1);
        return (block, frame - block * stride);
    }
}

internal readonly record struct WadSampleChannel(byte Type, int Count, ReadOnlyMemory<byte> Data)
{
    public Vector4 Constant { get; init; }
    public int BitWidth { get; init; }
    public float Scale { get; init; }
    public float Bias { get; init; }

    public static Vector4 ReadComponents(WadSampleChannel[] channels, int frame) => channels.Length == 1
        ? channels[0].Read(frame)
        : new Vector4(channels[0].Read(frame).X, channels[1].Read(frame).X, channels[2].Read(frame).X,
            channels.Length == 4 ? channels[3].Read(frame).X : 0);

    public Vector4 Read(int frame)
    {
        int index = Math.Min(frame, Count - 1);
        var data = Data.Span;
        return Type switch
        {
            1 => new Vector4(WadFile.Single(data, index * 4), 0, 0, 0),
            2 or 3 => WadFile.ReadVector(data[(index * 16)..], Type == 2 ? 3 : 4),
            6 => new Vector4(ReadQuantized(data, index), 0, 0, 0),
            _ => Constant,
        };
    }

    float ReadQuantized(ReadOnlySpan<byte> data, int index)
    {
        long start = (long)index * BitWidth;
        int offset = (int)(start / 8);
        int shift = (int)(start % 8);
        int byteCount = (shift + BitWidth + 7) / 8;
        ulong packed = 0;
        for (int i = 0; i < byteCount; i++)
            packed |= (ulong)data[offset + i] << (i * 8);
        ulong value = (packed >> shift) & ((1UL << BitWidth) - 1);
        return (float)(value * (double)Scale + Bias);
    }
}
