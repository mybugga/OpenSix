namespace OpenSix.Core.Formats.Gta6.Port;

// What a geometry's vertices hold must be what the program drawing it reads. In 40 of the game's vehicle bodies every
// program has one set of inputs in all its geometries, bone indices and weights apart (2026-12-24).
public static partial class Gta6VehicleBody
{
    // Vertices of a geometry that draws nothing: one triangle of no size.
    const int EmptyVertices = 3;

    static readonly int[] SurfaceInputs = [0, 4, 24, 25, 28, 29, 33], PanelInputs = [0, 4, 9, 24, 25, 28, 29, 30, 31, 33],
        MaskedInputs = [0, 4, 9, 24, 25, 26, 28, 29, 30, 31, 33];

    // The inputs of the game's vehicle programs without bones and weights: a program draws geometries without those too, on
    // the one bone their model names.
    static readonly Dictionary<uint, int[]> ProgramInputs = new()
    {
        [0x5A693BBE] = SurfaceInputs, [0x29648098] = SurfaceInputs, [0x4AA38282] = PanelInputs, [0x476AC73A] = MaskedInputs,
        [0x389206D1] = MaskedInputs, [0x4D2B05E7] = MaskedInputs, [0xFA9CC069] = MaskedInputs, [0x469EBE36] = MaskedInputs,
        [0x03B27476] = MaskedInputs, [0x4DC0AC6A] = MaskedInputs, [0x412DA645] = [0, 4, 24, 28, 29, 33], [0xBD71BDBF] = [0, 24, 28],
    };

    /// <summary>
    /// The geometries of a body that lack a vertex input of the program drawing them. The Ferrari's seat belts were drawn by
    /// the textured program from the geometry of another one, without normals (2026-12-24).
    /// </summary>
    internal static List<string> LayoutFaults(byte[] data, ulong flags, uint kind)
    {
        var resource = new Gta6Resource(data, flags);
        long drawable = kind == Gta6DrawableFile.FragmentKind ? resource.PointerAt(0x18) : 0;
        long group = drawable < 0 ? -1 : resource.PointerAt(drawable + 0x10);
        if (group < 0)
            return [];
        long shaders = resource.PointerAt(group + 0x10);
        int count = resource.U16(group + 0x18);
        var faults = new List<string>();
        for (int lod = 0; lod < 4; lod++)
        {
            long models = resource.PointerAt(drawable + 0x50 + lod * 8);
            if (models < 0)
                continue;
            foreach (var (model, part) in resource.PointerArray(models).Select((model, part) => (model, part)))
            {
                long shaderIndices = resource.PointerAt(model + 0x20);
                foreach (var (geometry, g) in resource.PointerArray(model + 0x08).Select((geometry, g) => (geometry, g)))
                {
                    int shader = resource.U16(shaderIndices + g * 2);
                    var (elements, vertices) = Gta6DrawableGeometry.ReadDeclaration(resource, resource.PointerAt(geometry + 0x08));
                    if (vertices <= EmptyVertices || shader >= count)
                        continue;
                    uint program = resource.U32(resource.PointerAt(shaders + shader * 8));
                    if (InputsLacking(program, elements.Select(e => e.Slot)) is { Length: > 0 } lacking)
                        faults.Add($"level {lod} part {part} geometry {g}: input {string.Join(", ", lacking)} of program {program:X8}");
                }
            }
        }
        return faults;
    }

    /// <summary>The inputs of a program not among a geometry's; none for a program the game's vehicles don't use.</summary>
    internal static int[] InputsLacking(uint program, IEnumerable<int> slots) =>
        ProgramInputs.TryGetValue(program, out var read) ? [.. read.Except(slots)] : [];
}
