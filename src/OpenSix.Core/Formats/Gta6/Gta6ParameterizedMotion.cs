namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A GTA VI parameterized motion dictionary (<c>.zpm</c>, RPF9 resource type 70, <c>anim/motions/**</c>): motions
/// (<c>pack:/aim_intro_rh_2h.motion</c>) built from clips of other clip dictionaries (<c>.zcd</c>), named like the
/// clip dictionary they live beside. A motion either plays its clips (kind 1) or blends them by parameters such as speed
/// and direction (kind 2): sample points weight the clips, and each clip carries a curve per parameter.
/// The root has the clip dictionary's layout; its clip dictionary array names the <c>.zcd</c> files used.
/// </summary>
public sealed class Gta6ParameterizedMotionDictionary
{
    public const uint ResourceKind = 70;

    readonly Gta6Resource resource;

    public string Name { get; }
    public uint Hash { get; }
    /// <summary>The joaat names of the clip dictionaries the motions take clips from.</summary>
    public IReadOnlyList<uint> ClipDictionaries { get; }
    public IReadOnlyList<Gta6Motion> Motions { get; }

    // Root (0xB0, as a clip dictionary's): +00 u64 0, +08 page map, +38 atString name, +44 u32 1, +48 atMap<u64 key,
    // Motion*>, +68 u32 joaat(name), +70 atArray<{ClipDictionary* (null); u32 joaat(name); u32 inline}> (0x10),
    // +80 key set of those hashes, +A0 {pool*; u32 size}: the tags and properties.
    Gta6ParameterizedMotionDictionary(Gta6Resource resource)
    {
        this.resource = resource;
        Name = resource.AtString(0x38) ?? "";
        Hash = resource.U32(0x68);
        int count = resource.U16(0x78);
        long items = count == 0 ? -1 : resource.PointerAt(0x70);
        var dictionaries = new uint[count];
        for (int i = 0; i < count; i++)
        {
            if (resource.PointerAt(items + i * 0x10L) >= 0)
                throw new InvalidDataException("A GTA VI motion dictionary holds a clip dictionary of its own.");
            dictionaries[i] = resource.U32(items + i * 0x10L + 8);
        }
        ClipDictionaries = dictionaries;
        Motions = resource.Map(0x48).Where(entry => entry.Value >= 0).OrderBy(entry => entry.Value)
            .Select(entry => Gta6Motion.Read(resource, entry.Value, entry.Key)).ToArray();
    }

    /// <param name="data">The resource's inflated data.</param>
    /// <param name="resourceFlags">The resource record's page flags.</param>
    public static Gta6ParameterizedMotionDictionary Load(byte[] data, ulong resourceFlags) => new(new Gta6Resource(data, resourceFlags));

    internal void Write(Gta6ResourceXml xml)
    {
        xml.Open("ParameterizedMotionDictionary");
        xml.Text("Name", Name);
        xml.Open("ClipDictionaries");
        foreach (uint hash in ClipDictionaries)
            xml.Hash("Item", hash);
        xml.Close();
        xml.Open("Motions");
        foreach (var motion in Motions)
            xml.Part("Item", () => motion.Write(xml, resource));
        xml.Close();
        xml.Close();
    }
}

/// <summary>One motion of a <see cref="Gta6ParameterizedMotionDictionary"/>.</summary>
/// <param name="Key">The map key: joaat of the name without <c>pack:/</c> and <c>.motion</c>.</param>
/// <param name="Kind">1 for a motion that plays its clips, 2 for one that blends them by parameters.</param>
/// <param name="Clips">The clips: the clip dictionary's joaat name and the clip's key in it.</param>
public sealed record Gta6Motion(long Offset, string Name, ulong Key, uint Kind, IReadOnlyList<(uint Dictionary, uint Clip)> Clips)
{
    public const uint ClipsKind = 1, BlendKind = 2;

    // Motion (0x140): +00 u64 0, +10 u32 ref count, +18 dictionary*, +20 shared properties (a tag container), +28 u32 key,
    // +2C u32 joaat(dictionary name), +30 atString name, +50 u32 signature, +54 u32, +58 u32 kind, +5C u32,
    // +60 atArray<{Clip* (null); u32 clip key; u32 joaat(clip dictionary name)}>.
    internal static Gta6Motion Read(Gta6Resource resource, long offset, ulong key)
    {
        if (resource.PointerAt(offset + 0x18) != 0 || resource.U64(offset + 0x40) != 0 || resource.U64(offset + 0x48) != 0)
            throw new InvalidDataException("A GTA VI motion has an unexpected header.");
        uint kind = resource.U32(offset + 0x58);
        if (kind is not (ClipsKind or BlendKind))
            throw new InvalidDataException($"GTA VI motion kind {kind} is not known.");
        var clips = new List<(uint, uint)>();
        foreach (long item in Items(resource, offset + 0x60, 0x10))
        {
            if (resource.PointerAt(item) >= 0)
                throw new InvalidDataException("A GTA VI motion holds a clip of its own.");
            clips.Add((resource.U32(item + 0xC), resource.U32(item + 8)));
        }
        return new Gta6Motion(offset, resource.AtString(offset + 0x30) ?? "", key, kind, clips);
    }

    /// <summary>The element offsets of an atArray <c>{T* items; u16 count; u16 capacity}</c>.</summary>
    static IEnumerable<long> Items(Gta6Resource resource, long offset, int stride)
    {
        int count = resource.U16(offset + 8);
        if (count > resource.U16(offset + 10))
            throw new InvalidDataException("A GTA VI motion array's count exceeds its capacity.");
        long items = count == 0 ? -1 : resource.PointerAt(offset);
        if (count != 0)
            resource.Slice(items, (long)count * stride);
        for (int i = 0; i < count; i++)
            yield return items + (long)i * stride;
    }

    static float[] Floats(Gta6Resource resource, long offset, int count)
    {
        var values = new float[count];
        for (int i = 0; i < count; i++)
            values[i] = resource.F32(offset + i * 4L);
        return values;
    }

    internal void Write(Gta6ResourceXml xml, Gta6Resource resource)
    {
        long at = Offset;
        xml.Open("Item", Gta6ResourceXml.Attr("type", Kind == BlendKind ? "Blend" : "Clips"));
        xml.Text("Name", Name);
        xml.HexValue("Key", (uint)Key);
        xml.HexValue("Signature", resource.U32(at + 0x50));
        xml.Value("Unknown_54", resource.U32(at + 0x54));
        xml.Value("Unknown_5C", resource.U32(at + 0x5C));
        xml.Part("Properties", () =>
        {
            long properties = resource.PointerAt(at + 0x20);
            if (properties < 0)
                xml.Empty("Properties");
            else
                Gta6ClipTagList.Read(resource, properties).Write(xml, "Properties");
        });
        xml.Open("Clips");
        foreach (var (dictionary, clip) in Clips)
        {
            xml.Open("Item");
            xml.Hash("ClipDictionary", dictionary);
            xml.Hash("Clip", clip);
            xml.Close();
        }
        xml.Close();
        xml.Part("ClipTimes", () => WriteClipTimes(xml, resource, at + 0x70));
        xml.Part("ClipCurves", () => WriteClipCurves(xml, resource, at + 0x80));
        xml.Part("SamplePoints", () => WriteSamplePoints(xml, resource, at + 0x90));
        xml.Part("Parameters", () => WriteParameters(xml, resource, at + 0xA0));
        xml.Part("Unknown_E0", () => WriteUnknownArrays(xml, resource, at + 0xE0));
        if (Kind == BlendKind)
        {
            xml.Part("Segments", () => WriteSegments(xml, resource, at + 0x120));
            xml.Part("Nodes", () =>
            {
                xml.Open("Nodes");
                foreach (long item in Items(resource, at + 0x130, 8))
                    WriteNode(xml, resource, "Item", resource.PointerAt(item));
                xml.Close();
            });
        }
        else
        {
            xml.Part("Tags", () => WriteTags(xml, resource, at + 0x120, "Tags"));
            if (resource.U64(at + 0x128) != 0)
                throw new InvalidDataException("A GTA VI motion has unknown data at +128.");
            xml.Part("Node", () => WriteNode(xml, resource, "Node", resource.PointerAt(at + 0x130)));
            xml.Part("Node2", () => WriteNode(xml, resource, "Node2", resource.PointerAt(at + 0x138)));
        }
        xml.Close();
    }

    static void WriteTags(Gta6ResourceXml xml, Gta6Resource resource, long pointer, string name)
    {
        long tags = resource.PointerAt(pointer);
        if (tags < 0)
            xml.Empty(name);
        else
            Gta6ClipTagList.Read(resource, tags).Write(xml, name);
    }

    // Per clip (0x28): {f32 duration; f32 duration; atArray<{f32 clip time; f32 time}> time warp; 16 bytes of 0}.
    static void WriteClipTimes(Gta6ResourceXml xml, Gta6Resource resource, long offset)
    {
        xml.Open("ClipTimes");
        foreach (long item in Items(resource, offset, 0x28))
        {
            xml.Open("Item");
            xml.Value("Duration", resource.F32(item));
            xml.Value("Duration2", resource.F32(item + 4));
            int points = resource.U16(item + 0x10);
            xml.Floats("TimeWarp", points == 0 ? [] : Floats(resource, resource.PointerAt(item + 8), points * 2), 2);
            if (resource.U64(item + 0x18) != 0 || resource.U64(item + 0x20) != 0)
                throw new InvalidDataException("A GTA VI motion clip time has unknown data.");
            xml.Close();
        }
        xml.Close();
    }

    // Per clip an atArray of curves, one per parameter (0x20): {f32* keys; u16 key count; u16 capacity; u32 0; f32 1; f32;
    // f32; f32}, each key a (value, time) pair; the keys are packed back to back (8 bytes each).
    static void WriteClipCurves(Gta6ResourceXml xml, Gta6Resource resource, long offset)
    {
        if (resource.U16(offset + 8) == 0)
        {
            xml.Empty("ClipCurves");
            return;
        }
        xml.Open("ClipCurves");
        foreach (long clip in Items(resource, offset, 0x10))
        {
            xml.Open("Item");
            foreach (long curve in Items(resource, clip, 0x20))
            {
                xml.Open("Item");
                int count = resource.U16(curve + 8);
                if (count > resource.U16(curve + 10))
                    throw new InvalidDataException("A GTA VI motion curve's count exceeds its capacity.");
                xml.Floats("Values", Floats(resource, curve + 0x10, 4), 4);
                xml.Floats("Keys", count == 0 ? [] : Floats(resource, resource.PointerAt(curve), count * 2), 2);
                xml.Close();
            }
            xml.Close();
        }
        xml.Close();
    }

    // Sample points: atArray of atArray<{u32 clip index; f32 weight; f32 rate}> (12 bytes).
    static void WriteSamplePoints(Gta6ResourceXml xml, Gta6Resource resource, long offset)
    {
        xml.Open("SamplePoints");
        foreach (long point in Items(resource, offset, 0x10))
        {
            xml.Open("Item");
            foreach (long item in Items(resource, point, 12))
                xml.Empty("Clip", Gta6ResourceXml.Attr("index", resource.U32(item)) + Gta6ResourceXml.Attr("weight", resource.F32(item + 4)) +
                    Gta6ResourceXml.Attr("rate", resource.F32(item + 8)));
            xml.Close();
        }
        xml.Close();
    }

    // Parameters: +A0 atArray<{u32 name; u32 flags}>, +B0 atArray<u32>, +C0 atArray<f32 minimum>, +D0 atArray<f32 maximum>.
    static void WriteParameters(Gta6ResourceXml xml, Gta6Resource resource, long offset)
    {
        var names = Items(resource, offset, 8).ToArray();
        var values = Items(resource, offset + 0x10, 4).ToArray();
        var minimum = Items(resource, offset + 0x20, 4).ToArray();
        var maximum = Items(resource, offset + 0x30, 4).ToArray();
        if (values.Length != names.Length || minimum.Length != names.Length || maximum.Length != names.Length)
            throw new InvalidDataException("A GTA VI motion's parameter arrays differ in length.");
        if (names.Length == 0)
        {
            xml.Empty("Parameters");
            return;
        }
        xml.Open("Parameters");
        for (int i = 0; i < names.Length; i++)
        {
            xml.Open("Item");
            xml.Hash("Name", resource.U32(names[i]));
            xml.HexValue("Flags", resource.U32(names[i] + 4));
            xml.Value("Unknown_B0", resource.U32(values[i]));
            xml.Value("Minimum", resource.F32(minimum[i]));
            xml.Value("Maximum", resource.F32(maximum[i]));
            xml.Close();
        }
        xml.Close();
    }

    // +E0..+11F: four arrays {u32 count; u32 capacity; T* items}, used by a few motions; their items are not known.
    static void WriteUnknownArrays(Gta6ResourceXml xml, Gta6Resource resource, long offset)
    {
        if (resource.Slice(offset, 0x40).IndexOfAnyExcept((byte)0) < 0)
        {
            xml.Empty("Unknown_E0");
            return;
        }
        xml.Open("Unknown_E0");
        for (int i = 0; i < 4; i++)
        {
            uint count = resource.U32(offset + i * 0x10), capacity = resource.U32(offset + i * 0x10 + 4);
            if (count > capacity)
                throw new InvalidDataException("A GTA VI motion array's count exceeds its capacity.");
            long items = resource.PointerAt(offset + i * 0x10 + 8);
            xml.Open("Item", Gta6ResourceXml.Attr("count", count));
            if (items >= 0)
                xml.Raw("Data", resource.Slice(items, resource.ExtentOf(items, 0x400)), items);
            xml.Close();
        }
        xml.Close();
    }

    // Blend motions, +120: atArray of segments (0x38): {tag container*; u64 0; A*; B*; u32 x5; u32 0}.
    static void WriteSegments(Gta6ResourceXml xml, Gta6Resource resource, long offset)
    {
        xml.Open("Segments");
        foreach (long item in Items(resource, offset, 0x38))
        {
            if (resource.U64(item + 8) != 0 || resource.U32(item + 0x34) != 0)
                throw new InvalidDataException("A GTA VI motion segment has unknown data.");
            xml.Open("Item");
            xml.Integers("Indices", [resource.U32(item + 0x20), resource.U32(item + 0x24), resource.U32(item + 0x28), resource.U32(item + 0x2C),
                resource.U32(item + 0x30)]);
            WriteTags(xml, resource, item, "Tags");
            WriteNode(xml, resource, "A", resource.PointerAt(item + 0x10));
            WriteNode(xml, resource, "B", resource.PointerAt(item + 0x18));
            xml.Close();
        }
        xml.Close();
    }

    // Objects of the motion's evaluation (+00 16 bytes of 0, +10 u32 type, ...), not reversed: shown as words.
    static void WriteNode(Gta6ResourceXml xml, Gta6Resource resource, string name, long offset)
    {
        if (offset < 0)
            xml.Empty(name);
        else
            xml.Raw(name, resource.Slice(offset, resource.ExtentOf(offset, 0x100) & ~3), offset);
    }
}
