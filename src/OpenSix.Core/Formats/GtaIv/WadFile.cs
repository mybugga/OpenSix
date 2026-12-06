using System.Buffers.Binary;
using System.Text;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.GtaIv;

public readonly record struct WadSequence(uint FrameCount, uint DataSize, int TrackCount);

public sealed record WadTrackBlock(byte DataFlags, IReadOnlyList<byte> ChannelTypes)
{
    internal uint[] ChannelPointers { get; init; } = [];
    internal uint ResourcePointer { get; init; }
}

public sealed record WadTrack(ushort BoneId, byte Usage, byte DataFlags, int FramesPerSequence,
    IReadOnlyList<WadTrackBlock> Blocks)
{
    public string UsageName => Usage switch
    {
        0 => "Bone position", 1 => "Bone rotation",
        5 => "Model position", 6 => "Model rotation",
        7 => "Camera position", 8 => "Camera rotation",
        128 => "Action flags", 130 => "UV0", 131 when (DataFlags & 15) == 3 => "Audio event", 131 => "UV1",
        134 => "Facial animation", 136 => "Camera field of view", 137 => "Camera depth of field",
        138 => "Camera matrix rotation", 139 => "Light color", 140 => "Light range",
        141 => "Light intensity 1", 142 => "Light intensity 2", 143 => "Light direction", 144 => "Camera control",
        _ => $"Usage {Usage}",
    };

    public string ValueType => (DataFlags & 15) switch
    {
        0 => "Float3", 1 => "Float4", 2 => "Float", 3 => "Unsigned integer", _ => $"Type {DataFlags & 15}",
    };

    public bool HasEventHashes => UsesEventHashes(Usage, DataFlags & 15);

    internal static bool UsesEventHashes(byte usage, int type) => type == 3 && usage is 131 or 134;
}

public sealed record WadAnimation(uint Hash, string Name, float Duration, int FrameCount, short SequenceFrameLimit,
    ushort Flags, ushort ExtraFlags, IReadOnlyList<WadSequence> Sequences, IReadOnlyList<WadTrack> Tracks)
{
    internal uint[] SequencePointers { get; init; } = [];
    internal uint OpenFormatsField10 { get; init; }
    internal bool HasStoredName { get; init; }
}

/// <summary>A PC GTA IV or EFLC type-1 RSC5 animation dictionary.</summary>
public sealed partial class WadFile
{
    public const uint ResourceType = 1;

    public IReadOnlyList<WadAnimation> Animations { get; }

    readonly ReadOnlyMemory<byte> systemData;
    readonly ReadOnlyMemory<byte> graphicsData;

    WadFile(WadAnimation[] animations, ReadOnlyMemory<byte> system, ReadOnlyMemory<byte> graphics)
    {
        Animations = Array.AsReadOnly(animations);
        systemData = system;
        graphicsData = graphics;
    }

    public static WadFile Load(byte[] file)
    {
        if (file.Length >= 8 && Word(file, 0) == Rsc5Resource.Magic && Word(file, 4) != ResourceType)
            throw new InvalidDataException("GTA IV PC WAD files use RSC5 resource type 1.");
        var (system, graphics) = Rsc5Resource.ReadSegments(file);
        var data = system.Span;
        var header = Resolve(data, 0x50000000, 0x20);
        int count = Half(header, 0x1C);
        if (count != Half(header, 0x14))
            throw new InvalidDataException("The WAD dictionary hash and animation counts differ.");
        if (count == 0)
            return new WadFile([], system, graphics);
        var hashes = Resolve(data, Word(header, 0x10), count * 4);
        var animations = Resolve(data, Word(header, 0x18), count * 4);
        var result = new WadAnimation[count];
        for (int i = 0; i < count; i++)
            result[i] = ReadAnimation(data, Word(animations, i * 4), Word(hashes, i * 4));
        return new WadFile(result, system, graphics);
    }

    static WadAnimation ReadAnimation(ReadOnlySpan<byte> system, uint pointer, uint hash)
    {
        // Unlike the dictionary header, the animation, node and sequence classes omit Delphi's instance VMT.
        var record = Resolve(system, pointer, 0x2A);
        float duration = BinaryPrimitives.ReadSingleLittleEndian(record[0x0C..]);
        if (!float.IsFinite(duration) || duration < 0)
            throw new InvalidDataException($"WAD animation 0x{hash:X8} has an invalid duration.");

        var sequences = new WadSequence[Half(record, 0x18)];
        var sequencePointers = new uint[sequences.Length];
        if (sequences.Length != 0)
        {
            var pointers = Resolve(system, Word(record, 0x14), sequences.Length * 4);
            for (int i = 0; i < sequences.Length; i++)
            {
                sequencePointers[i] = Word(pointers, i * 4);
                var sequence = Resolve(system, sequencePointers[i], 0x10);
                sequences[i] = new WadSequence(Word(sequence, 0x0C), Word(sequence, 8), Half(sequence, 4));
            }
        }

        var tracks = new WadTrack[Half(record, 0x24)];
        if (tracks.Length != 0)
        {
            var pointers = Resolve(system, Word(record, 0x20), tracks.Length * 4);
            for (int i = 0; i < tracks.Length; i++)
                tracks[i] = ReadTrack(system, Word(pointers, i * 4));
        }
        string? name = ReadName(system, Word(record, 0x1C), hash);
        return new WadAnimation(hash, name ?? FormattableString.Invariant($"0x{hash:X8}"), duration,
            Half(record, 8), BinaryPrimitives.ReadInt16LittleEndian(record[0x0A..]), Half(record, 6), Half(record, 0x28),
            Array.AsReadOnly(sequences), Array.AsReadOnly(tracks))
        {
            SequencePointers = sequencePointers,
            OpenFormatsField10 = Word(record, 0x10),
            HasStoredName = name != null,
        };
    }

    static WadTrack ReadTrack(ReadOnlySpan<byte> system, uint pointer)
    {
        var track = Resolve(system, pointer, 0x10);
        var blocks = new WadTrackBlock[Half(track, 0x0C)];
        if (blocks.Length != 0)
        {
            var pointers = Resolve(system, Word(track, 8), blocks.Length * 4);
            for (int i = 0; i < blocks.Length; i++)
            {
                uint block = Word(pointers, i * 4);
                blocks[i] = ReadTrackBlock(system, Resolve(system, block, 0x18)) with { ResourcePointer = block };
            }
        }
        return new WadTrack(Half(track, 2), track[0], track[1], Half(track, 4) + 1, Array.AsReadOnly(blocks));
    }

    static WadTrackBlock ReadTrackBlock(ReadOnlySpan<byte> system, ReadOnlySpan<byte> block)
    {
        uint channelCount = Word(block, 0x14);
        if (channelCount > 4)
            throw new InvalidDataException("A WAD track block has more than four channels.");
        var types = new byte[(int)channelCount];
        var channels = new uint[types.Length];
        for (int i = 0; i < types.Length; i++)
        {
            channels[i] = Word(block, 4 + i * 4);
            types[i] = Resolve(system, channels[i], 6)[5];
        }
        return new WadTrackBlock(block[1], Array.AsReadOnly(types)) { ChannelPointers = channels };
    }

    static string? ReadName(ReadOnlySpan<byte> system, uint pointer, uint hash)
    {
        if (pointer != 0)
        {
            var name = Resolve(system, pointer, 1, trailing: true);
            int length = name[..Math.Min(name.Length, 4096)].IndexOf((byte)0);
            if (length < 0)
                throw new InvalidDataException($"WAD animation 0x{hash:X8} has an unterminated name.");
            string text = Encoding.Latin1.GetString(name[..length]);
            if (text.StartsWith("pack:/", StringComparison.OrdinalIgnoreCase))
                text = text[6..];
            if (text.EndsWith(".anim", StringComparison.OrdinalIgnoreCase))
                text = text[..^5];
            if (text.Length != 0)
                return text;
        }
        return null;
    }

    static ReadOnlySpan<byte> Resolve(ReadOnlySpan<byte> system, uint pointer, int length, bool trailing = false)
    {
        int offset = (int)(pointer & 0x0FFFFFFF);
        if ((pointer & 0xF0000000) != 0x50000000 || offset > system.Length - length)
            throw new InvalidDataException($"WAD pointer 0x{pointer:X8} lies outside the system segment.");
        return trailing ? system[offset..] : system.Slice(offset, length);
    }

    static uint Word(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);

    static ushort Half(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(bytes[offset..]);
}
