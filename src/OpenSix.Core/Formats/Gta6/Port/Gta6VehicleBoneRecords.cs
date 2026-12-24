using System.Buffers.Binary;

namespace OpenSix.Core.Formats.Gta6.Port;

// The bones each geometry of a vehicle's body needs. A model (a part of a level) has one record of 0x90 bytes a geometry at
// +28, in the geometries' order and as many as +36 says: a bit a bone, the root's always set. Which bones the game places for
// a frame is all the drawn bodies' records together. In all 123 models of 40 of the game's bodies a record is the root and
// exactly the bones of its geometry's vertices, or for one without bone indices the one bone it moves with (2026-12-23).
public static partial class Gta6VehicleBody
{
    const int BoneRecordSize = 0x90;
    // Of a model's +31: it has the records, and they start with bone 0.
    const byte HasBoneRecords = 0x30;

    /// <summary>The record of a geometry drawn on <paramref name="bones"/>.</summary>
    internal static byte[] BoneRecord(IEnumerable<int> bones)
    {
        var record = new byte[BoneRecordSize];
        foreach (int bone in bones.Append(0))
            record[bone / 8] |= (byte)(1 << (bone % 8));
        return record;
    }

    static byte[] BoneRecordOf(Gta6Resource resource, long model, int geometry) =>
        resource.Slice(resource.PointerAt(model + 0x28) + geometry * BoneRecordSize, BoneRecordSize).ToArray();

    static bool KeepsBoneRecords(Gta6Resource resource, long model, int bones) =>
        resource.PointerAt(model + 0x28) >= 0 && (resource.U8(model + 0x31) & HasBoneRecords) == HasBoneRecords && resource.U16(model + 0x14) == bones;

    /// <summary>
    /// What is wrong with a body's bone records, read as the game reads them. Past: a record names a bone the skeleton doesn't
    /// have; the game reads its place and crashes (+4DA5B7D: the port put more geometries into a model than the donor had
    /// there without making room for their records, and what lay behind them was read as bones; the Sierra 311 of 311, kim4
    /// 321 of 321, 2026-12-23). Lacking: a record doesn't name a bone its geometry is drawn on.
    /// </summary>
    internal static (List<string> Past, List<string> Lacking) BoneRecordFaults(byte[] data, ulong flags, uint kind)
    {
        var (past, lacking) = (new List<string>(), new List<string>());
        var resource = new Gta6Resource(data, flags);
        long drawable = kind == Gta6DrawableFile.FragmentKind ? resource.PointerAt(0x18) : 0;
        long skeleton = drawable < 0 ? -1 : resource.PointerAt(drawable + 0x18);
        if (skeleton < 0)
            return (past, lacking);
        int bones = resource.U16(skeleton + 0x6C);
        for (int lod = 0; lod < 4; lod++)
        {
            long models = resource.PointerAt(drawable + 0x50 + lod * 8);
            if (models < 0)
                continue;
            foreach (var (model, part) in resource.PointerArray(models).Select((model, part) => (model, part)))
            {
                if (!KeepsBoneRecords(resource, model, bones))
                    continue;
                var geometries = resource.PointerArray(model + 0x08);
                for (int g = 0; g < resource.U16(model + 0x36); g++)
                {
                    var record = BoneRecordOf(resource, model, g);
                    bool Names(int bone) => (record[bone / 8] & (1 << (bone % 8))) != 0;
                    if (Enumerable.Range(bones, BoneRecordSize * 8 - bones).Where(Names).Take(4).ToList() is { Count: > 0 } beyond)
                        past.Add($"level {lod} part {part} geometry {g}: bone {string.Join(", ", beyond)} of {bones}");
                    if (g < geometries.Length && BonesDrawnOn(resource, geometries[g]).Where(bone => bone < BoneRecordSize * 8 && !Names(bone)).Take(4).ToList() is { Count: > 0 } absent)
                        lacking.Add($"level {lod} part {part} geometry {g}: bone {string.Join(", ", absent)}");
                }
            }
        }
        return (past, lacking);
    }

    // The bones a geometry's vertices are weighted to, as stored; none for one without bone indices.
    static SortedSet<int> BonesDrawnOn(Gta6Resource resource, long geometry)
    {
        var drawn = new SortedSet<int>();
        long vertexBuffer = resource.PointerAt(geometry + 0x08);
        var (elements, vertices) = Gta6DrawableGeometry.ReadDeclaration(resource, vertexBuffer);
        var buffer = resource.Slice(vertexBuffer, 0x48);
        var stream = resource.Slice(resource.Pointer(buffer[0x18..]), Gta6Resource.U32(buffer[0x08..]) * 4L);
        for (int set = 0; set < 2; set++)
        {
            var index = elements.FirstOrDefault(e => e.Slot == Gta6GeometryWriter.IndexSlot + set);
            var weight = elements.FirstOrDefault(e => e.Slot == Gta6GeometryWriter.WeightSlot + set);
            // (Of four 32-bit numbers the low 10 bits are the bone.)
            int size = index.Format switch
            {
                Gta6GeometryWriter.Rgba32Uint => 4,
                Gta6GeometryWriter.Rgba16Uint or Gta6GeometryWriter.R16Uint => 2,
                Gta6GeometryWriter.Rgba8Uint or Gta6GeometryWriter.R8Uint => 1,
                _ => 0,
            };
            if (index.Stride == 0 || size == 0)
                continue;
            for (int v = 0; v < vertices; v++)
                for (int k = 0; k < index.Stride / size; k++)
                {
                    if (index.Stride > size && weight.Stride > 0 && (k >= weight.Stride || stream[weight.Offset + v * weight.Stride + k] == 0))
                        continue;
                    var at = stream[(index.Offset + v * index.Stride + k * size)..];
                    drawn.Add(size switch { 1 => at[0], 2 => BinaryPrimitives.ReadUInt16LittleEndian(at), _ => (int)(BinaryPrimitives.ReadUInt32LittleEndian(at) & 0x3FF) });
                }
        }
        return drawn;
    }
}
