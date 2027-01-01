using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// The parts an aircraft breaks into: a second drawable of its fragment (see <see cref="Gta6VehicleResize.Drawables"/>),
/// drawn instead of the whole part once it breaks.
/// </summary>
/// <remarks>
/// A model a piece, each on one bone: mammatus's wing roots, wings, wing tips, stabilisers, fin, propeller and gear legs,
/// lazer's fins and wings in three, polmav's tail and its blades in two. By their vertices (within 4 mm of the whole
/// parts', 2026-12-22) a piece is its own bone's part, or its <c>_mesh</c> or <c>_flex</c> child's (wing_l_mesh is wing_l_root,
/// wing_l and wing_l_tip; WING_L_FLEX is wing_l_tip), a gear leg's <c>_frag</c> the whole leg with its wheel; never the
/// flaps, ailerons, rudders and elevators on them, which stay drawn whole. Left as the donor's, the F-22 grew the lazer's
/// fins when it was hit. So the pieces take the model's own faces, each the piece's nearest to it, and a piece the model
/// draws nothing for is left empty.
/// </remarks>
public static partial class Gta6VehicleBody
{
    // What a level's geometry was written with; Bones a vertex's bone, -1 where a piece can't take it (glass and lamps).
    sealed record Written(int Shader, Gta6GeometryWriter.Layout Layout, Gta6GeometryWriter.Mesh Mesh, int[] Bones);

    sealed record BrokenPiece(long Model, int Bone, List<Slot> Slots, Vector3[] Points, Gta6PedPartConverter.NearestGrid Near)
    {
        public float DistanceSquared(Vector3 point) => Vector3.DistanceSquared(point, Points[Near.Nearest(point)]);
    }

    // A level's geometries of the broken parts' drawable, in the models' order.
    static IEnumerable<(long Model, long[] Geometries)> BrokenModels(Gta6Resource resource, long broken, int lod)
    {
        long models = resource.PointerAt(broken + 0x50 + lod * 8);
        return models < 0 ? [] : resource.PointerArray(models).Select(model => (model, resource.PointerArray(model + 0x08)));
    }

    static List<BrokenPiece> BrokenPieces(Gta6Resource resource, long broken, int lod, Gta6Skeleton skeleton)
    {
        var geometries = Gta6Drawable.Read(resource, broken, 0, []).Model.Lods[lod];
        var pieces = new List<BrokenPiece>();
        int index = 0;
        foreach (var (model, offsets) in BrokenModels(resource, broken, lod))
        {
            if (index + offsets.Length > geometries.Count)
                throw new InvalidDataException($"LOD {lod} of the donor's broken parts does not read completely.");
            long shaders = resource.PointerAt(model + 0x20), mask = resource.PointerAt(model + 0x28);
            var slots = new List<Slot>();
            for (int i = 0; i < offsets.Length; i++, index++)
            {
                var layout = Gta6GeometryWriter.Layout.Read(resource, resource.PointerAt(offsets[i] + 0x08), resource.PointerAt(offsets[i] + 0x40));
                slots.Add(new Slot(lod, model, i, offsets[i], geometries[index], layout, Signature(layout)));
            }
            int bone = mask < 0 || shaders < 0 || resource.U16(model + 0x14) != skeleton.Bones.Count ? -1
                : Enumerable.Range(1, skeleton.Bones.Count - 1).FirstOrDefault(b => (resource.U8(mask + b / 8) & (1 << (b % 8))) != 0, -1);
            var points = slots.SelectMany(s => s.Template.Positions()).ToArray();
            if (bone >= 0 && points.Length > 0)
                pieces.Add(new BrokenPiece(model, bone, slots, points, new Gta6PedPartConverter.NearestGrid(points)));
        }
        return pieces;
    }

    /// <summary>Whether a piece that breaks off on one bone is (part of) what the whole vehicle draws on another.</summary>
    internal static bool BreaksFrom(Gta6Skeleton skeleton, int piece, int drawn)
    {
        if (drawn < 0 || drawn >= skeleton.Bones.Count)
            return false;
        if (drawn == piece)
            return true;
        string name = skeleton.Bones[drawn].Name;
        if (skeleton.Bones[drawn].Parent == piece && (name.EndsWith("_mesh", StringComparison.OrdinalIgnoreCase) || name.Contains("_flex", StringComparison.OrdinalIgnoreCase)))
            return true;
        int leg = skeleton.Bones[piece].Parent;
        return leg > 0 && skeleton.Bones[piece].Name.StartsWith("gear_", StringComparison.OrdinalIgnoreCase)
            && skeleton.Bones[piece].Name.EndsWith("_frag", StringComparison.OrdinalIgnoreCase) && IsUnder(skeleton, drawn, leg);
    }

    // The pieces of one part (a wing's root, middle and tip; a blade's halves) by the topmost of their bones.
    static int WholeOf(Gta6Skeleton skeleton, int piece, HashSet<int> pieces)
    {
        int top = piece;
        for (int bone = skeleton.Bones[piece].Parent; bone > 0; bone = skeleton.Bones[bone].Parent)
            if (pieces.Contains(bone))
                top = bone;
        return top;
    }

    static void WriteBrokenParts(Gta6Resource resource, byte[] patch, long broken, int lod, Gta6Skeleton skeleton, List<Written> written,
        List<(byte[] Bytes, Action<long> Placed)> appended, List<(byte[] Bytes, Action<long> Placed)> graphics, Dictionary<long, int> declarationUses, List<string> notes, Gta6VehicleDamageCage? cage)
    {
        var pieces = BrokenPieces(resource, broken, lod, skeleton);
        if (pieces.Count == 0)
            return;
        var bones = pieces.Select(p => p.Bone).ToHashSet();
        // Each piece's faces: (what they were written with, their three vertices).
        var faces = pieces.ToDictionary(p => p, _ => new List<(Written From, int A, int B, int C)>());
        foreach (var whole in pieces.GroupBy(p => WholeOf(skeleton, p.Bone, bones)))
        {
            var group = whole.ToList();
            var covered = Enumerable.Range(0, skeleton.Bones.Count).Where(b => group.Any(p => BreaksFrom(skeleton, p.Bone, b))).ToHashSet();
            foreach (var from in written)
                for (int t = 0; t + 2 < from.Mesh.Indices.Length; t += 3)
                {
                    int a = from.Mesh.Indices[t], b = from.Mesh.Indices[t + 1], c = from.Mesh.Indices[t + 2];
                    if (!covered.Contains(from.Bones[a]))
                        continue;
                    var middle = (from.Mesh.Positions[a] + from.Mesh.Positions[b] + from.Mesh.Positions[c]) / 3;
                    faces[group.Count == 1 ? group[0] : group.MinBy(p => p.DistanceSquared(middle))!].Add((from, a, b, c));
                }
        }
        Vector3 low = new(float.MaxValue), high = new(float.MinValue);
        foreach (var piece in pieces)
        {
            long shaders = resource.PointerAt(piece.Model + 0x20);
            int Shader(Slot slot) => resource.U16(shaders + slot.InModel * 2);
            // In the piece's geometry of the same shader, else in its largest.
            var largest = piece.Slots.MaxBy(s => s.Template.VertexCount)!;
            var target = faces[piece].GroupBy(f => piece.Slots.FirstOrDefault(s => Shader(s) == f.From.Shader) ?? largest).ToDictionary(g => g.Key, g => g.ToList());
            var boxes = new List<(Vector3 Low, Vector3 High)>();
            // Where a geometry left empty lies, so that no box reaches for it.
            var rest = faces[piece] is [var first, ..] ? first.From.Mesh.Positions[first.A] : piece.Points[0];
            foreach (var slot in piece.Slots)
            {
                var encoded = BrokenGeometry(resource, slot, Shader(slot), piece.Bone, rest, target.GetValueOrDefault(slot) ?? [], cage);
                Gta6PedPartConverter.PatchGeometry(resource, patch, appended, graphics, declarationUses, slot.Offset, encoded, resource.U16(slot.Offset + 0x2C));
                boxes.Add((encoded.Minimum, encoded.Maximum));
                if (target.ContainsKey(slot))
                    (low, high) = (Vector3.Min(low, encoded.Minimum), Vector3.Max(high, encoded.Maximum));
            }
            if (boxes.Count > 1)
                boxes.Insert(0, (boxes.Select(b => b.Low).Aggregate(Vector3.Min), boxes.Select(b => b.High).Aggregate(Vector3.Max)));
            if (resource.PointerAt(piece.Model + 0x18) is var bounds and >= 0)
                for (int i = 0; i < boxes.Count; i++)
                {
                    Gta6PedPartConverter.WriteBox(patch.AsSpan((int)bounds + i * 0x20), boxes[i].Low);
                    Gta6PedPartConverter.WriteBox(patch.AsSpan((int)bounds + i * 0x20 + 0x10), boxes[i].High);
                }
        }
        if (low.X != float.MaxValue)
        {
            var root = patch.AsSpan((int)broken);
            Gta6PedPartConverter.WriteVector(root[0x20..], (low + high) / 2);
            BinaryPrimitives.WriteSingleLittleEndian(root[0x2C..], Vector3.Distance(low, high) / 2);
            Gta6PedPartConverter.WriteVector(root[0x30..], low);
            Gta6PedPartConverter.WriteVector(root[0x40..], high);
        }
        notes.Add($"LOD {lod}: the parts it breaks into are the model's own (triangles): {string.Join(", ", pieces.Select(p => $"{skeleton.Bones[p.Bone].Name} {faces[p].Count:N0}"))}.");
    }

    // A piece's geometry of the given faces (none: one empty triangle). Its damage values are the donor's piece's nearest
    // (they put it on the piece's own patches), the others those the faces were written with, or where they were drawn with
    // another shader the donor's piece's nearest too, with its texture coordinates.
    static Gta6GeometryWriter.Encoded BrokenGeometry(Gta6Resource resource, Slot slot, int shader, int bone, Vector3 rest, List<(Written From, int A, int B, int C)> faces,
        Gta6VehicleDamageCage? cage)
    {
        var numbers = new Dictionary<(Written, int), int>();
        var from = new List<(Written From, int Vertex)>();
        var indices = new List<ushort>();
        foreach (var face in faces)
        {
            // (Past what a geometry holds: the rest of the piece is left out.)
            if (from.Count + 3 > MaxVertices || indices.Count / 3 >= MaxTriangles)
                break;
            foreach (int vertex in new[] { face.A, face.B, face.C })
            {
                if (!numbers.TryGetValue((face.From, vertex), out int number))
                {
                    numbers[(face.From, vertex)] = number = from.Count;
                    from.Add((face.From, vertex));
                }
                indices.Add((ushort)number);
            }
        }
        bool empty = from.Count == 0;
        int count = empty ? 3 : from.Count;
        Vector3[] positions = empty ? [rest, rest, rest] : [.. from.Select(f => f.From.Mesh.Positions[f.Vertex])];
        var near = new Gta6PedPartConverter.NearestGrid(slot.Template.Positions());
        var nearest = positions.Select(near.Nearest).ToArray();
        var raw = slot.Layout.Elements.Where(e => !Gta6GeometryWriter.IsComputed(e)).ToDictionary(e => e.Slot, e => new byte[e.Stride * count]);
        CopyVertexValues(resource, slot.Layout, slot, nearest, 0, count, raw, false);
        SeatInCage(cage, slot.Layout, positions, 0, count, raw);
        if (empty && raw.TryGetValue(MaterialSlot, out var ids))
            Array.Clear(ids);
        var donorCoordinates = slot.Template.TexCoords();
        var coordinates = new Vector2[count];
        for (int v = 0; v < from.Count; v++)
        {
            var (source, vertex) = from[v];
            bool same = source.Shader == shader;
            coordinates[v] = same || donorCoordinates == null ? source.Mesh.TexCoords[vertex] : donorCoordinates[nearest[v]];
            if (!same)
                continue;
            foreach (var (element, bytes) in raw)
                if (element != DamageSlot && slot.Layout.Find(element) is { } mine && source.Layout.Find(element) == mine && source.Mesh.Raw.TryGetValue(element, out var values))
                    values.AsSpan(vertex * mine.Stride, mine.Stride).CopyTo(bytes.AsSpan(v * mine.Stride));
        }
        var blend = new ushort[count * 8];
        var weights = new byte[count * 8];
        for (int v = 0; v < count; v++)
            (blend[v * 8], weights[v * 8]) = ((ushort)bone, 255);
        return Gta6GeometryWriter.Encode(slot.Layout, new Gta6GeometryWriter.Mesh
        {
            Positions = positions,
            Normals = empty ? [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ] : [.. from.Select(f => f.From.Mesh.Normals[f.Vertex])],
            Tangents = empty ? [.. Enumerable.Repeat(new Vector4(1, 0, 0, 1), 3)] : [.. from.Select(f => f.From.Mesh.Tangents[f.Vertex])],
            TexCoords = coordinates,
            Bones = blend,
            Weights = weights,
            Raw = raw,
            Indices = empty ? [0, 1, 2] : [.. indices],
        }, positions.Aggregate(Vector3.Min), positions.Aggregate(Vector3.Max));
    }
}
