using System.Buffers.Binary;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

public sealed record YcdClipPart(YcdAnimation Animation, float StartTime, float EndTime, float Rate);

public sealed record YcdClip(uint Hash, string Name, byte Type, float Duration, IReadOnlyList<YcdClipPart> Parts);

public readonly record struct YcdBoneTrack(ushort BoneTag, byte Format, byte Track);

public sealed class YcdAnimation
{
    readonly Rsc7Resource resource;
    readonly ulong sequences;
    readonly int framesPerSequence;

    internal YcdAnimation(Rsc7Resource resource, ulong address, uint hash)
    {
        this.resource = resource;
        Hash = hash;
        var header = resource.Resolve(address, 0x60);
        FrameCount = YcdFile.U16(header[0x14..]);
        framesPerSequence = YcdFile.U16(header[0x16..]);
        Duration = YcdFile.Float(header[0x18..]);
        SequenceCount = YcdFile.U16(header[0x48..]);
        sequences = YcdFile.Pointer(header[0x40..]);
        int count = YcdFile.U16(header[0x58..]);
        var tracks = new YcdBoneTrack[count];
        if (count != 0)
        {
            var rows = resource.Resolve(YcdFile.Pointer(header[0x50..]), count * 4);
            for (int i = 0; i < count; i++)
            {
                var row = rows[(i * 4)..];
                tracks[i] = new YcdBoneTrack(YcdFile.U16(row), row[2], row[3]);
            }
        }
        Tracks = tracks;
    }

    public uint Hash { get; }
    public int FrameCount { get; }
    public float Duration { get; }
    public int SequenceCount { get; }
    public IReadOnlyList<YcdBoneTrack> Tracks { get; }

    public YcdMotion DecodeMotion() => new(this, resource, sequences, framesPerSequence);
}

/// <summary>A PC GTA V version-46 clip dictionary and its linked animation headers.</summary>
public sealed class YcdFile
{
    public IReadOnlyList<YcdClip> Clips { get; }
    public IReadOnlyList<YcdAnimation> Animations { get; }

    YcdFile(IReadOnlyList<YcdClip> clips, IReadOnlyList<YcdAnimation> animations)
    {
        Clips = clips;
        Animations = animations;
    }

    public static YcdFile Load(byte[] file)
    {
        var resource = Rsc7Resource.Load(file);
        if (resource.Version != 46)
            throw new InvalidDataException($"Unsupported GTA V YCD resource version {resource.Version}.");
        var root = resource.Resolve(0x50000000, 0x40);
        var animations = new Dictionary<ulong, YcdAnimation>();
        if (Pointer(root[0x18..]) is var animationMap && animationMap != 0)
        {
            var map = resource.Resolve(animationMap, 0x30);
            ReadMap(resource, Pointer(map[0x18..]), U16(map[0x20..]), U16(map[0x22..]),
                (address, hash) => Animation(address, hash));
        }

        var clips = new List<YcdClip>();
        ReadMap(resource, Pointer(root[0x28..]), U16(root[0x30..]), U16(root[0x32..]), (address, hash) =>
        {
            var clip = resource.Resolve(address, 0x70);
            ulong namePointer = Pointer(clip[0x18..]);
            string name = namePointer == 0 ? "" : resource.ReadString(namePointer);
            if (name.StartsWith("pack:/", StringComparison.OrdinalIgnoreCase))
                name = name[6..];
            if (name.EndsWith(".clip", StringComparison.OrdinalIgnoreCase))
                name = name[..^5];

            ulong data = Pointer(clip[0x50..]);
            var parts = new List<YcdClipPart>();
            float duration = 0;
            switch (clip[0x10])
            {
                case 1 when data != 0:
                    var part = Part(data, clip[0x58..]);
                    parts.Add(part);
                    duration = part.Rate > 0 ? Math.Max(0, part.EndTime - part.StartTime) / part.Rate : 0;
                    break;
                case 2:
                    int count = U16(clip[0x58..]);
                    duration = Float(clip[0x60..]);
                    if (count == 0)
                        break;
                    var entries = resource.Resolve(data, count * 0x18);
                    for (int i = 0; i < count; i++)
                    {
                        var row = entries[(i * 0x18)..];
                        if (Pointer(row[0x10..]) is var animation && animation != 0)
                            parts.Add(Part(animation, row));
                    }
                    break;
            }
            clips.Add(new YcdClip(hash, name.Length == 0 ? $"0x{hash:X8}" : name, clip[0x10], duration, parts.AsReadOnly()));
        });
        return new YcdFile(clips.AsReadOnly(), animations.Values.ToArray());

        YcdAnimation Animation(ulong address, uint hash)
        {
            if (!animations.TryGetValue(address, out var animation))
                animations.Add(address, animation = new YcdAnimation(resource, address, hash));
            return animation;
        }

        YcdClipPart Part(ulong address, ReadOnlySpan<byte> values) =>
            new(Animation(address, 0), Float(values), Float(values[4..]), Float(values[8..]));
    }

    static void ReadMap(Rsc7Resource resource, ulong buckets, int capacity, int count, Action<ulong, uint> visit)
    {
        if (capacity == 0 && count == 0)
            return;
        var rows = resource.Resolve(buckets, capacity * 8);
        var visited = new HashSet<ulong>();
        for (int offset = 0; offset < rows.Length; offset += 8)
        {
            ulong entry = Pointer(rows[offset..]);
            while (entry != 0)
            {
                if (!visited.Add(entry) || visited.Count > count)
                    throw new InvalidDataException("The YCD dictionary map exceeds its declared entry count or repeats a link.");
                var row = resource.Resolve(entry, 0x20);
                ulong value = Pointer(row[8..]);
                if (value != 0)
                    visit(value, U32(row));
                entry = Pointer(row[0x10..]);
            }
        }
        if (visited.Count != count)
            throw new InvalidDataException("The YCD dictionary map has fewer entries than declared.");
    }

    internal static ulong Pointer(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt64LittleEndian(bytes);
    internal static uint U32(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32LittleEndian(bytes);
    internal static ushort U16(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16LittleEndian(bytes);

    internal static float Float(ReadOnlySpan<byte> bytes)
    {
        float value = BinaryPrimitives.ReadSingleLittleEndian(bytes);
        return float.IsFinite(value) ? value : throw new InvalidDataException("The YCD contains a non-finite animation value.");
    }
}
