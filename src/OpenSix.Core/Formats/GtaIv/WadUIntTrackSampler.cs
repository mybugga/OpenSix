using System.Buffers.Binary;

namespace OpenSix.Core.Formats.GtaIv;

public sealed partial class WadFile
{
    /// <summary>Creates a frame sampler for a native unsigned ActionFlags, AudioEvent or FacialAnimation track.</summary>
    public WadUIntTrackSampler? CreateUIntSampler(WadAnimation animation, WadTrack track)
    {
        if ((track.DataFlags & 15) != 3 || animation.FrameCount == 0 || track.Blocks.Count == 0)
            return null;
        int stride = track.FramesPerSequence - 1;
        if (track.Blocks.Count > 1 && stride <= 0)
            throw new InvalidDataException("A WAD track has multiple blocks without a frame stride.");

        var blocks = new WadUIntSampleChannel[track.Blocks.Count];
        for (int i = 0; i < blocks.Length; i++)
        {
            var block = track.Blocks[i];
            if (block.DataFlags >> 4 is not (0 or 2) || block.ChannelTypes.Count != 1 || block.ChannelPointers.Length != 1 ||
                block.ChannelTypes[0] is not (7 or 11 or 12))
                return null;
            byte type = block.ChannelTypes[0];
            int frameCount = type == 12 ? SequenceLength(animation, block.ResourcePointer) : 0;
            blocks[i] = ReadUIntSampleChannel(block.ChannelPointers[0], type, frameCount);
        }
        return new WadUIntTrackSampler(animation.FrameCount, stride, blocks);
    }

    WadUIntSampleChannel ReadUIntSampleChannel(uint address, byte type, int frameCount)
    {
        var system = systemData.Span;
        if (type == 11)
            return new WadUIntSampleChannel(1, Word(Resolve(system, address, 0x0C), 8), default);
        var header = Resolve(system, address, type == 12 ? 0x19 : 0x0E);
        int count = Half(header, 0x0C);
        if (count == 0)
            throw new InvalidDataException("An unsigned WAD channel has no samples.");
        var samples = ReadSampleData(Word(header, 8), count * 4);
        if (type == 7)
            return new WadUIntSampleChannel(count, null, samples);
        if (type != 12)
            throw new NotSupportedException($"Unsupported WAD unsigned channel type {type}.");

        uint bits = Word(header, 0x14);
        int width = header[0x18];
        if (bits is 0 or > int.MaxValue || width > 31)
            throw new InvalidDataException("A run-length WAD channel has invalid packed data.");
        var packed = ReadSampleData(Word(header, 0x10), (int)((bits + 31L) / 32L * 4)).Span;
        var ends = new List<int>(count);
        int offset = 0, end = 0;
        for (int run = 0; run < count && end < frameCount; run++)
        {
            long quotient = 0;
            while (ReadRunBit(packed, (int)bits, ref offset) == 0)
                quotient++;
            long length = quotient << width;
            for (int i = 0; i < width; i++)
                length |= (long)ReadRunBit(packed, (int)bits, ref offset) << i;
            if (length != 0 && ReadRunBit(packed, (int)bits, ref offset) != 0)
                throw new InvalidDataException("A run-length WAD channel has a negative run length.");
            end = run == count - 1 ? frameCount : (int)Math.Min(frameCount, end + length);
            ends.Add(end);
        }
        return new WadUIntSampleChannel(frameCount, null, samples) { RunEnds = ends.ToArray() };
    }

    int SequenceLength(WadAnimation animation, uint block)
    {
        var system = systemData.Span;
        for (int i = 0; i < animation.SequencePointers.Length; i++)
        {
            var sequence = animation.Sequences[i];
            if (sequence.TrackCount == 0)
                continue;
            var header = Resolve(system, animation.SequencePointers[i], 0x10);
            var pointers = Resolve(system, Word(header, 0), sequence.TrackCount * 4);
            for (int j = 0; j < sequence.TrackCount; j++)
                if (Word(pointers, j * 4) == block && sequence.FrameCount is > 0 and <= ushort.MaxValue)
                    return (int)sequence.FrameCount;
        }
        throw new InvalidDataException("A run-length WAD channel has no sequence frame count.");
    }

    static int ReadRunBit(ReadOnlySpan<byte> data, int bitCount, ref int index)
    {
        if (index >= bitCount)
            throw new InvalidDataException("A run-length WAD channel ends before its declared runs.");
        int selected = index++;
        return data[selected / 8] >> (selected % 8) & 1;
    }
}

/// <summary>Samples exact 32-bit flags or event hashes at stored WAD frame indices.</summary>
public sealed class WadUIntTrackSampler
{
    readonly int stride;
    readonly WadUIntSampleChannel[] blocks;

    internal WadUIntTrackSampler(int frameCount, int stride, WadUIntSampleChannel[] blocks)
    {
        FrameCount = frameCount;
        this.stride = stride;
        this.blocks = blocks;
    }

    public int FrameCount { get; }

    public uint ReadFrame(int frame)
    {
        var (block, localFrame) = WadTrackSampler.SampleLocation(frame, FrameCount, stride, blocks.Length);
        return blocks[block].Read(localFrame);
    }
}

internal readonly record struct WadUIntSampleChannel(int Count, uint? Constant, ReadOnlyMemory<byte> Data)
{
    public int[]? RunEnds { get; init; }

    public uint Read(int frame)
    {
        if (Constant is uint value)
            return value;
        int sample = Math.Min(frame, Count - 1);
        if (RunEnds is { } ends)
        {
            // Repeated end indices are zero-length runs. Find the first run whose end lies after this frame.
            int start = 0, finish = ends.Length;
            while (start < finish)
            {
                int middle = start + (finish - start) / 2;
                if (ends[middle] <= sample)
                    start = middle + 1;
                else
                    finish = middle;
            }
            sample = start;
        }
        return BinaryPrimitives.ReadUInt32LittleEndian(Data.Span[(sample * 4)..]);
    }
}
