namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A GTA VI rig dictionary (<c>.zrd</c>, RPF9 resource type 109, <c>anim/rig/*.rpf</c>: <c>canonical@legacy</c>,
/// <c>canonical@source</c>, <c>generated@source</c>, <c>pipelined@source</c>): compiled rig programs that drive bones from
/// other bones (helper and corrective joints), keyed by a hash, plus one of the dictionary's own. A program is a RAGE
/// <c>RIG0</c> block: a header and sections, the first an instruction stream of 32-bit words (an 8-bit opcode over a
/// 24-bit operand offset), the others its data. The instruction set is not reversed: sections are shown as words.
/// </summary>
public sealed class Gta6RigDictionary
{
    public const uint ResourceKind = 109;

    /// <summary>"RIG\x02", the blob that holds a program.</summary>
    public const uint BlobMagic = 0x02474952;
    /// <summary>"RIG0", the program header.</summary>
    public const uint ProgramMagic = 0x30474952;

    // Resources larger than this show only the start of each section.
    const int FullDumpLimit = 512 * 1024, SectionPreview = 256;

    readonly Gta6Resource resource;

    public string Name { get; }
    public uint Hash { get; }
    public Gta6Rig Rig { get; }
    public IReadOnlyList<Gta6Rig> Rigs { get; }

    // Root: the clip dictionary header (+38 atString name, +48 atMap<u64 key, Rig*>, +68 u32 joaat(name)) followed at +70 by
    // the dictionary's own rig blob. Rig (0x30): {u64 0; u64 0; u32 ref count; u32 0; u64 0; Blob*; u64 0}.
    Gta6RigDictionary(Gta6Resource resource)
    {
        this.resource = resource;
        Name = resource.AtString(0x38) ?? "";
        Hash = resource.U32(0x68);
        Rig = Gta6Rig.Read(resource, 0, 0x70);
        Rigs = resource.Map(0x48).Where(entry => entry.Value >= 0)
            .Select(entry => Gta6Rig.Read(resource, entry.Key, resource.PointerAt(entry.Value + 0x20)))
            .OrderBy(rig => rig.Offset).ToArray();
    }

    public static Gta6RigDictionary Load(byte[] data, ulong resourceFlags) => new(new Gta6Resource(data, resourceFlags));

    internal void Write(Gta6ResourceXml xml)
    {
        bool full = resource.Data.Length <= FullDumpLimit;
        xml.Open("RigDictionary");
        xml.Text("Name", Name);
        xml.Part("Rig", () => Rig.Write(xml, resource, "Rig", full));
        xml.Open("Rigs");
        foreach (var rig in Rigs)
            xml.Part("Item", () => rig.Write(xml, resource, "Item", full));
        xml.Close();
        xml.Close();
    }

    internal static int Preview => SectionPreview;
}

/// <summary>One compiled rig program.</summary>
/// <param name="Key">The dictionary key (not a known name's hash); 0 for the dictionary's own.</param>
/// <param name="Offset">Where the blob starts.</param>
/// <param name="Sections">Offset and length of each section, from the <c>RIG0</c> header.</param>
public sealed record Gta6Rig(ulong Key, long Offset, int Size, uint Version, IReadOnlyList<(long Offset, int Length)> Sections)
{
    // Blob: u32 "RIG\x02", u32 size (from the blob's start), 0xF8 bytes of 0, then at +100 the program: u32 "RIG0",
    // u32 version (0x4C010C00), u32 size (the blob's again), u32 0, u32 section count N, N u32 section offsets from "RIG0";
    // section i runs to section i+1, the last to the end.
    internal static Gta6Rig Read(Gta6Resource resource, ulong key, long offset)
    {
        if (resource.U32(offset) != Gta6RigDictionary.BlobMagic)
            throw new InvalidDataException("A GTA VI rig does not start with RIG\\x02.");
        int size = (int)resource.U32(offset + 4);
        long program = offset + 0x100;
        if (size < 0x114 || resource.Slice(offset + 8, 0xF8).IndexOfAnyExcept((byte)0) >= 0 ||
            resource.U32(program) != Gta6RigDictionary.ProgramMagic || resource.U32(program + 8) != size)
            throw new InvalidDataException("A GTA VI rig has an unknown header.");
        resource.Slice(offset, size);
        int count = (int)resource.U32(program + 0x10), end = size - 0x100;
        if (count is <= 0 or > 64)
            throw new InvalidDataException($"A GTA VI rig has {count} sections.");
        var sections = new (long, int)[count];
        for (int i = 0; i < count; i++)
        {
            uint start = resource.U32(program + 0x14 + i * 4), next = i + 1 < count ? resource.U32(program + 0x18 + i * 4) : (uint)end;
            if (start < 0x14 + count * 4 || next < start || next > end)
                throw new InvalidDataException("A GTA VI rig's sections are out of order.");
            sections[i] = (program + start, (int)(next - start));
        }
        return new Gta6Rig(key, offset, size, resource.U32(program + 4), sections);
    }

    internal void Write(Gta6ResourceXml xml, Gta6Resource resource, string name, bool full)
    {
        xml.Open(name);
        if (Key != 0)
            xml.HexValue("Key", (uint)Key);
        xml.HexValue("Version", Version);
        xml.Value("Size", Size);
        xml.Open("Sections");
        for (int i = 0; i < Sections.Count; i++)
        {
            var (offset, length) = Sections[i];
            int shown = full ? length : Math.Min(length, Gta6RigDictionary.Preview);
            xml.Open("Item", Gta6ResourceXml.Attr("length", length) + (shown < length ? Gta6ResourceXml.Attr("truncated", "true") : ""));
            // The first section starts {u32 hash; u32 its own length; u32; u32}, then the instructions.
            if (i == 0 && length >= 16)
            {
                xml.HexValue("Hash", resource.U32(offset));
                xml.Integers("Counts", [resource.U32(offset + 8), resource.U32(offset + 12)]);
                xml.Raw("Code", resource.Slice(offset + 16, (shown - 16) & ~3), offset + 16);
            }
            else
                xml.Raw("Data", resource.Slice(offset, shown & ~3), offset);
            xml.Close();
        }
        xml.Close();
        xml.Close();
    }
}
