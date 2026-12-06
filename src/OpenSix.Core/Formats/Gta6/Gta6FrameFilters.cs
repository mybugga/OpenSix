namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A GTA VI frame filter dictionary (<c>.zfd</c>, RPF9 resource type 86, <c>anim/filters.rpf</c>): the bone masks the
/// animation blender weights tracks with (<c>upperbodyfeathered_filter</c>, <c>nomover_filter</c>, <c>nodoors</c>...),
/// built from RAGE's <c>.iff</c> frame filter files. Every filter is a multi-weight filter: a weight per track, chosen by
/// bone, track type and a match mode.
/// </summary>
public sealed class Gta6FrameFilters
{
    public const uint ResourceKind = 86;

    /// <summary>The only filter type the game's dictionaries hold (a weight per track).</summary>
    public const uint MultiWeightType = 14;

    public IReadOnlyList<Gta6FrameFilter> Filters { get; }

    Gta6FrameFilters(IReadOnlyList<Gta6FrameFilter> filters) => Filters = filters;

    // The root is a pgDictionary (+20 hashes, +30 filter pointers), each hash the joaat of the filter's name without
    // "pack:/" and ".iff".
    public static Gta6FrameFilters Load(byte[] data, ulong resourceFlags)
    {
        var resource = new Gta6Resource(data, resourceFlags);
        return new Gta6FrameFilters(resource.Dictionary(0).Select(item => Gta6FrameFilter.Read(resource, item.Offset, item.Hash)).ToArray());
    }

    internal void Write(Gta6ResourceXml xml)
    {
        xml.Open("FrameFilterDictionary");
        xml.Open("Filters");
        foreach (var filter in Filters)
        {
            xml.Open("Item", Gta6ResourceXml.Attr("type", filter.Type == MultiWeightType ? "crFrameFilterMultiWeight" : filter.Type.ToString()));
            xml.Text("Name", filter.Name);
            xml.HexValue("Signature", filter.Signature);
            xml.Open("Entries");
            foreach (var entry in filter.Entries)
            {
                xml.Open("Item");
                if (entry.Mode == Gta6FrameFilterMode.NamePattern)
                    xml.Text("BonePattern", entry.Pattern);
                else
                    xml.Bone("BoneId", entry.BoneId);
                xml.Hash("Track", entry.TrackType);
                xml.Text("Mode", entry.Mode.ToString());
                xml.Value("Weight", entry.Weight);
                xml.Close();
            }
            xml.Close();
            xml.Close();
        }
        xml.Close();
        xml.Close();
    }
}

/// <param name="Name">The source file, <c>pack:/&lt;name&gt;.iff</c>.</param>
/// <param name="Signature">A hash stored with the filter (not of its name).</param>
public sealed record Gta6FrameFilter(string Name, uint Hash, uint Type, uint Signature, IReadOnlyList<Gta6FrameFilterEntry> Entries)
{
    // Filter: +00 u64 0, +08 u32 ref count, +0C u32 signature, +10 u32 type (14), +18 atString name,
    // +28 atArray<Entry> (0x30 each).
    internal static Gta6FrameFilter Read(Gta6Resource resource, long offset, uint hash)
    {
        uint type = resource.U32(offset + 0x10);
        if (type != Gta6FrameFilters.MultiWeightType)
            throw new InvalidDataException($"GTA VI frame filter type {type} is not known.");
        int count = resource.U16(offset + 0x30);
        if (count > resource.U16(offset + 0x32))
            throw new InvalidDataException("A GTA VI frame filter's entry count exceeds its capacity.");
        long items = count == 0 ? -1 : resource.PointerAt(offset + 0x28);
        var entries = new Gta6FrameFilterEntry[count];
        for (int i = 0; i < count; i++)
            entries[i] = Gta6FrameFilterEntry.Read(resource, items + i * 0x30L);
        return new Gta6FrameFilter(resource.AtString(offset + 0x18) ?? "", hash, type, resource.U32(offset + 0xC), entries);
    }
}

/// <summary>How an entry picks the tracks it weights.</summary>
public enum Gta6FrameFilterMode
{
    /// <summary>The bone's own track.</summary>
    Bone = 0,
    /// <summary>Every bone whose name matches <see cref="Gta6FrameFilterEntry.Pattern"/> (<c>SKEL_*</c>); the id is 0xFFFFFFFF.</summary>
    NamePattern = 1,
    /// <summary>The bone and every bone below it (<c>bonemask_no_head</c>: SKEL_Neck0 at weight 0).</summary>
    BoneAndChildren = 2,
}

/// <param name="BoneId">The bone id (joaat of its name), or another track id such as a facial control.</param>
/// <param name="TrackType">The track type hash (<c>boneRotation</c>, <c>boneTranslation</c>...), 0 for every type.</param>
public sealed record Gta6FrameFilterEntry(uint BoneId, float Weight, string? Pattern, uint TrackType, Gta6FrameFilterMode Mode)
{
    // Entry (0x30): +00 u32 bone id, +04 f32 weight, +08 atString bone name pattern, +18 16 bytes of 0, +28 u32 track type,
    // +2C u32 mode.
    internal static Gta6FrameFilterEntry Read(Gta6Resource resource, long offset)
    {
        var data = resource.Slice(offset, 0x30);
        if (data[0x18..0x28].IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("A GTA VI frame filter entry has unknown data at +18.");
        uint mode = Gta6Resource.U32(data[0x2C..]);
        if (mode > 2)
            throw new InvalidDataException($"GTA VI frame filter mode {mode} is not known.");
        return new Gta6FrameFilterEntry(Gta6Resource.U32(data), Gta6Resource.F32(data[4..]), resource.AtString(offset + 8),
            Gta6Resource.U32(data[0x28..]), (Gta6FrameFilterMode)mode);
    }
}
