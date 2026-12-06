using static OpenSix.Core.Formats.GtaIv.WadOpenFormats;
using Block = OpenSix.Core.Formats.GtaIv.GtaIvDrawableResourceWriter.Block;

namespace OpenSix.Core.Formats.GtaIv;

internal sealed class WadResourceWriter
{
    readonly GtaIvDrawableResourceWriter resource = new();

    public static byte[] Write(IReadOnlyList<ImportedAnimation> animations)
    {
        var writer = new WadResourceWriter();
        var dictionary = writer.resource.System.Object(0x20, "pgDictionary<crAnimation>");
        var pages = writer.resource.System.Allocate(0x210);
        pages.Data.AsSpan(4).Fill(0xCD);
        dictionary.Word(4, pages.Address);
        dictionary.Word(0x0C, 1);
        var ordered = animations.OrderBy(animation => animation.Hash).ToArray();
        writer.WriteCollection(dictionary, 0x10, ordered.Select(animation => animation.Hash).ToArray());
        writer.WriteCollection(dictionary, 0x18, ordered.Select(writer.WriteAnimation).ToArray());
        return writer.resource.WriteResource(WadFile.ResourceType);
    }

    uint WriteAnimation(ImportedAnimation animation)
    {
        var system = resource.System;
        var block = system.Object(0x30, "crAnimation");
        block.Half(4, 1);
        block.Half(6, animation.Flags);
        block.Half(8, animation.Frames);
        block.Half(0x0A, unchecked((ushort)animation.Stride));
        block.Float(0x0C, animation.Duration);
        block.Word(0x10, animation.Field10);
        block.Word(0x1C, resource.WriteString($"pack:/{animation.Name}.anim"));
        block.Half(0x28, animation.ExtraFlags);

        var sequenceBlocks = new (uint Address, int Size)[animation.Tracks.Length][];
        var tracks = new uint[animation.Tracks.Length];
        for (int i = 0; i < tracks.Length; i++)
        {
            var track = animation.Tracks[i];
            var node = system.Allocate(0x14);
            node.Data[0] = track.Usage;
            node.Data[1] = track.Type;
            node.Half(2, track.BoneId);
            node.Half(4, unchecked((ushort)animation.Stride));
            var frames = track.Frames.Select(frame => WriteFrames(track, frame)).ToArray();
            WriteCollection(node, 8, frames.Select(frame => frame.Address).ToArray());
            sequenceBlocks[i] = frames;
            tracks[i] = node.Address;
        }
        WriteCollection(block, 0x20, tracks);

        var sequences = new uint[animation.SequenceFrames.Length];
        for (int i = 0; i < sequences.Length; i++)
        {
            var sequence = system.Allocate(0x14);
            var frames = sequenceBlocks.Select(track => track[i]).ToArray();
            WriteCollection(sequence, 0, frames.Select(frame => frame.Address).ToArray());
            sequence.Word(8, checked((uint)(0x14 + frames.Sum(frame => frame.Size + frames.Length * 4))));
            sequence.Word(0x0C, animation.SequenceFrames[i]);
            sequences[i] = sequence.Address;
        }
        WriteCollection(block, 0x14, sequences);
        return block.Address;
    }

    (uint Address, int Size) WriteFrames(ImportedTrack track, ImportedFrames frames)
    {
        var block = resource.System.Allocate(0x1C);
        block.Data[0] = track.Usage;
        block.Data[1] = (byte)((frames.Storage << 4) | track.Type);
        block.Half(2, track.BoneId);
        block.Word(0x14, (uint)frames.Channels.Length);
        int size = block.Data.Length;
        for (int i = 0; i < frames.Channels.Length; i++)
        {
            var (address, channelSize) = WriteChannel(frames.Channels[i]);
            block.Word(4 + i * 4, address);
            size += channelSize;
        }
        return (block.Address, size);
    }

    (uint Address, int Size) WriteChannel(ImportedChannel source)
    {
        var (kind, className) = (source.Type, source.Constant) switch
        {
            (0, false) => (2, "crAnimChannelRawVector3"), (0, true) => (13, "crAnimChannelStaticVector3"),
            (1, false) => (3, "crAnimChannelRawQuaternion"), (1, true) => (9, "crAnimChannelStaticQuaternion"),
            (2, false) => (1, "crAnimChannelRawFloat"), (2, true) => (4, "crAnimChannelStaticFloat"),
            (3, false) => (7, "crAnimChannelRawUInt"), (3, true) => (11, "crAnimChannelStaticUInt"),
            _ => throw new InvalidDataException("Invalid ONIM channel type."),
        };
        var system = resource.System;
        var channel = system.Object(source.Constant ? 0x0C : 0x10, className);
        channel.Data[5] = (byte)kind;
        if (source.Constant && source.Components == 1)
        {
            channel.Word(8, source.Samples[0]);
            return (channel.Address, channel.Data.Length);
        }

        int frames = source.Samples.Length / source.Components;
        int stride = source.Components == 1 ? 4 : 16;
        var data = system.Allocate(frames * stride);
        for (int i = 0; i < frames; i++)
            for (int component = 0; component < source.Components; component++)
                data.Word(i * stride + component * 4, source.Samples[i * source.Components + component]);
        channel.Word(8, data.Address);
        if (!source.Constant)
        {
            channel.Half(0x0C, frames);
            channel.Half(0x0E, frames);
        }
        return (channel.Address, channel.Data.Length + data.Data.Length);
    }

    void WriteCollection(Block block, int offset, uint[] items)
    {
        if (items.Length == 0)
            return;
        var table = resource.System.Allocate(items.Length * 4);
        for (int i = 0; i < items.Length; i++)
            table.Word(i * 4, items[i]);
        block.Word(offset, table.Address);
        block.Half(offset + 4, items.Length);
        block.Half(offset + 6, items.Length);
    }
}
