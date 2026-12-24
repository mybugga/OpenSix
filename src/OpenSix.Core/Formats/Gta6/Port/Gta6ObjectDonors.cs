using System.Buffers.Binary;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>What a ported object's material is drawn as, each with a shader of the game's own props.</summary>
enum Gta6ObjectSurface { Solid, Cutout, Glass, Decal, Glow }

/// <summary>
/// The game's own props whose shaders and vertex layouts ported objects take (<see cref="Gta6ObjectModel"/>): the shader
/// record, its parameter values and its texture list are copied, the textures replaced.
/// </summary>
sealed class Gta6ObjectDonors
{
    public const uint DiffuseTexture = 0xC8E8C282, NormalTexture = 0x1E77BF4C, SurfaceTexture = 0xC6F46E79, GlowTexture = 0x8E0D63EE;
    const uint TintTexture = 0x2C8D7182;
    const uint Standard = 0xBCF03FC1, StandardAlpha = 0xE3BA3129, StandardDecal = 0xE0B4C573, StandardEmissiveLayer = 0xF119F925;
    const int ShaderSize = 0x40, ReferenceSize = 0x50, NameRecordSize = 0x20;
    const byte CutoutBucket = 3;

    const string Bar = "levels/americas/props/commercial/am_bar", Chairs = "levels/americas/props/furniture/am_chairs",
        Construction = "levels/americas/props/roadside/am_construction";

    /// <summary>A texture slot of a donor's shader: the parameter, and the donor's reference and name record (null: an empty slot).</summary>
    public sealed record Slot(uint Parameter, byte[]? Reference, byte[]? NameRecord);

    /// <summary>A donor's shader, its values' block (with pointers into itself, from <see cref="ValuesAt"/>) and the vertex layout to draw with it.</summary>
    public sealed record Material(byte[] Shader, byte[] Values, uint ValuesAt, byte[] ParameterTable, IReadOnlyList<Slot> Slots,
        Gta6GeometryWriter.Layout Layout, byte Bucket);

    readonly Dictionary<Gta6ObjectSurface, Material> materials = [];

    public Material this[Gta6ObjectSurface surface] => materials[surface];

    public static Gta6ObjectDonors Load(string gameFolder, Rpf9Keys keys)
    {
        using var levels = Rpf9Archive.Open(Path.Combine(gameFolder, "levels.rpf"), keys, Rpf9Names.Shared());
        return Load(levels);
    }

    // Everything is found by its hash: only the app builds the list of the game's names.
    internal static Gta6ObjectDonors Load(Rpf9Archive levels)
    {
        Gta6Resource Model(string archive, string name)
        {
            using var props = levels.OpenNested(levels.Entries.First(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(archive)));
            var entry = props.Find(name + ".zdr") ?? throw new InvalidDataException($"{archive} has no {name}.");
            return new Gta6Resource(props.Extract(entry), entry.ResourceFlags!.Value);
        }

        var sink = Model(Bar, "mint_underbar_sink_01a");
        // One set of texture coordinates, as floats: the 16-bit ones most props have only reach four repeats.
        var layout = LayoutOf(Model(Chairs, "prop_am_bench_int_08a"), Standard);
        var solid = Read(Model(Bar, "mint_chalkboard_bar_03a"), Standard) with { Layout = layout };
        var donors = new Gta6ObjectDonors();
        donors.materials[Gta6ObjectSurface.Solid] = solid;
        donors.materials[Gta6ObjectSurface.Cutout] = solid with { Bucket = CutoutBucket };
        donors.materials[Gta6ObjectSurface.Glass] = Read(sink, StandardAlpha);
        donors.materials[Gta6ObjectSurface.Decal] = Read(sink, StandardDecal) with { Layout = layout };
        donors.materials[Gta6ObjectSurface.Glow] = Read(Model(Construction, "prefab_am_generator_03a"), StandardEmissiveLayer) with { Layout = donors[Gta6ObjectSurface.Glass].Layout };
        return donors;
    }

    static (long[] Shaders, int Index) Find(Gta6Resource resource, uint name)
    {
        long[] shaders = resource.PointerArray(resource.PointerAt(0x10) + 0x10);
        int index = Array.FindIndex(shaders, shader => resource.U32(shader) == name);
        return index >= 0 ? (shaders, index) : throw new InvalidDataException($"The donor prop has no shader 0x{name:X8}.");
    }

    // The layout of the first geometry drawn with the shader.
    static Gta6GeometryWriter.Layout LayoutOf(Gta6Resource resource, uint shader)
    {
        int index = Find(resource, shader).Index;
        foreach (long model in resource.PointerArray(resource.PointerAt(0x50)))
        {
            long[] geometries = resource.PointerArray(model + 0x08);
            long indices = resource.PointerAt(model + 0x20);
            for (int i = 0; i < geometries.Length; i++)
                if (resource.U16(indices + i * 2) == index)
                    return Gta6GeometryWriter.Layout.Read(resource, resource.PointerAt(geometries[i] + 0x08), resource.PointerAt(geometries[i] + 0x40));
        }
        throw new InvalidDataException($"The donor prop draws nothing with shader 0x{shader:X8}.");
    }

    static Material Read(Gta6Resource resource, uint name)
    {
        var (shaders, index) = Find(resource, name);
        long shader = shaders[index];
        long values = resource.PointerAt(shader + 0x08), pointers = resource.PointerAt(shader + 0x10), table = resource.PointerAt(shader + 0x20);
        int textures = resource.U8(table + 1), entries = resource.U8(table + 4);
        var slots = new List<Slot>();
        for (int i = 0; i < textures; i++)
        {
            uint parameter = resource.U32(table + 8 + i * 8);
            long reference = resource.PointerAt(pointers + i * 8);
            // The tint palettes colour a prop by its placement: a ported one has none.
            if (reference < 0 || parameter == TintTexture)
            {
                slots.Add(new Slot(parameter, null, null));
                continue;
            }
            long record = resource.PointerAt(reference + 0x30) - 0x10;
            slots.Add(new Slot(parameter, resource.Slice(reference, ReferenceSize).ToArray(), resource.Slice(record, NameRecordSize).ToArray()));
        }
        return new Material(resource.Slice(shader, ShaderSize).ToArray(), resource.Slice(values, pointers - values).ToArray(), checked((uint)values),
            resource.Slice(table, 8 + entries * 8).ToArray(), slots, LayoutOf(resource, name), resource.U8(shader + 0x39));
    }

    /// <summary>
    /// A copy of <paramref name="material"/>'s shader in <paramref name="builder"/>, its slots showing <paramref name="textures"/>
    /// (names embedded in the same drawable, by parameter) and the donor's own textures elsewhere.
    /// </summary>
    public static Gta6ResourceBuilder.Block AddShader(Gta6ResourceBuilder builder, Material material, IReadOnlyDictionary<uint, string> textures)
    {
        const uint SystemBase = 0x5000_0000;
        var shader = builder.System([.. material.Shader]);
        shader.U8(0x39, material.Bucket);
        shader.U32(0x3C, 0xFF00u | 1u << material.Bucket);
        var values = builder.System([.. material.Values]);
        for (int at = 0; at + 8 <= material.Values.Length; at += 8)
        {
            ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(material.Values.AsSpan(at));
            ulong offset = (pointer & ~7UL) - SystemBase - material.ValuesAt;
            if (pointer >= SystemBase && offset < (ulong)material.Values.Length)
                values.Link(at, values, (int)offset, (uint)(pointer & 7));
        }
        shader.Link(0x08, values);
        shader.Link(0x20, builder.System([.. material.ParameterTable]));
        var pointers = builder.System(material.Slots.Count * 8);
        shader.Link(0x10, pointers);
        for (int i = 0; i < material.Slots.Count; i++)
        {
            var slot = material.Slots[i];
            if (slot.Reference == null)
                continue;
            var record = textures.TryGetValue(slot.Parameter, out string? name) ? AddName(builder, name) : AddName(builder, slot.NameRecord!);
            var reference = builder.System([.. slot.Reference]);
            reference.Link(0x30, record, 0x10);
            pointers.Link(i * 8, reference);
        }
        return shader;
    }

    /// <summary>
    /// A texture's name record, whose owner points at +10. Each owner needs its own: the game turns the record's pointer
    /// into an address in place, once per owner.
    /// </summary>
    public static Gta6ResourceBuilder.Block AddName(Gta6ResourceBuilder builder, string name)
    {
        var record = new byte[NameRecordSize];
        BinaryPrimitives.WriteUInt32LittleEndian(record, 6);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(0x08), GtaHash.Joaat(name));
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(0x18), Gta6TextureDatabase.NameHash(name));
        return AddName(builder, record);
    }

    static Gta6ResourceBuilder.Block AddName(Gta6ResourceBuilder builder, byte[] record)
    {
        var block = builder.System([.. record]);
        block.Link(0x10, block, 0, 5);
        return block;
    }
}
