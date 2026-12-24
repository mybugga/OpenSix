using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

/// <summary>GTA V ped parts converted into GTA VI ones (<see cref="Gta6PedPartConverter"/>), and the geometry writer under it.</summary>
public class Gta6PedPartConverterTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6GameFactAttribute : FactAttribute
    {
        public Gta6GameFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "packs.rpf")) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    static Rpf9Keys? keys;
    static Rpf9Keys Keys => keys ??= Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;

    const string TShirt = "tshirtcrewneck_mr1_012_regular_cc_un_short_full";

    // Jason's T-shirt: the resource data, page flags and type.
    static (byte[] Data, ulong Flags, uint Kind) LoadTShirt()
    {
        using var packs = Rpf9Archive.Open(Path.Combine(Gta6Folder, "packs.rpf"), Keys);
        using var archive = packs.OpenNested(packs.Entries.First(entry => entry.IsArchive && entry.NameHash == Rpf9Names.Hash("packs/base/models/metapeds_t")));
        var entry = archive.Entries.First(entry => entry.NameHash == Rpf9Names.Hash(TShirt) && entry.IsResource && entry.Flags == Gta6DrawableFile.DictionaryKind);
        return (archive.Extract(entry), entry.ResourceFlags!.Value, entry.Flags);
    }

    // Re-encoding the game's own geometry in its own layout gives back the same mesh: the same triangles in the same
    // order, positions within the packing's step, normals within a degree and a half (the writer packs 8-bit octahedral
    // normals where these had 10 bits), texture coordinates and skinning exactly.
    [Gta6GameFact]
    public void ReEncodingTheGamesGeometryGivesItBack()
    {
        var (data, flags, kind) = LoadTShirt();
        var resource = new Gta6Resource(data, flags);
        var file = Gta6DrawableFile.Load(data, flags, kind);
        Assert.Empty(file.Issues);
        long drawable = resource.PointerArray(0x30)[0];
        long model = resource.PointerArray(resource.PointerAt(drawable + 0x50))[0];
        var geometries = resource.PointerArray(model + 0x08);
        var decoded = file.Drawables[0].Model.Lods[0];
        Assert.Equal(geometries.Length, decoded.Count);
        var low = decoded.SelectMany(geometry => geometry.Positions()).Aggregate(new Vector3(float.MaxValue), Vector3.Min);
        var high = decoded.SelectMany(geometry => geometry.Positions()).Aggregate(new Vector3(float.MinValue), Vector3.Max);
        for (int g = 0; g < geometries.Length; g++)
        {
            long vertexBuffer = resource.PointerAt(geometries[g] + 0x08);
            var layout = Gta6GeometryWriter.Layout.Read(resource, vertexBuffer, resource.PointerAt(geometries[g] + 0x40));
            var original = Gta6DrawableGeometry.Read(resource, geometries[g], 0);
            var (elements, count) = Gta6DrawableGeometry.ReadDeclaration(resource, vertexBuffer);
            var buffer = resource.Slice(vertexBuffer, 0x48);
            var vertices = resource.Slice(resource.Pointer(buffer[0x18..]), Gta6Resource.U32(buffer[0x08..]) * 4L).ToArray();
            var raw = elements.Where(element => element.Slot is not (0 or 4 or 28))
                .ToDictionary(element => element.Slot, element => vertices.AsSpan(element.Offset, element.Stride * count).ToArray());
            var normals = original.Normals()!;
            var encoded = Gta6GeometryWriter.Encode(layout, new Gta6GeometryWriter.Mesh
            {
                Positions = original.Positions(),
                Normals = normals,
                Tangents = [.. normals.Select(normal => new Vector4(Vector3.Normalize(Vector3.Cross(normal, MathF.Abs(normal.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX)), 1))],
                TexCoords = original.TexCoords(0)!,
                Bones = new ushort[count * 8],
                Weights = new byte[count * 8],
                Raw = raw,
                Indices = original.Indices,
            }, low, high);

            var copy = Gta6DrawableGeometry.Read(SingleGeometry(encoded, layout), 0, 0);
            Assert.Equal(original.Indices, copy.Indices);
            var (before, after) = (original.Positions(), copy.Positions());
            float step = Vector3.Distance(low, high) / 65535;
            Assert.All(Enumerable.Range(0, count), i => Assert.True(Vector3.Distance(before[i], after[i]) <= step, $"vertex {i}"));
            var (normalsBefore, normalsAfter) = (normals, copy.Normals()!);
            Assert.All(Enumerable.Range(0, count), i => Assert.True(Vector3.Dot(normalsBefore[i], normalsAfter[i]) > MathF.Cos(1.5f * MathF.PI / 180), $"normal {i}"));
            Assert.Equal(original.TexCoords(0), copy.TexCoords(0));
            // The viewer's layout: position, then the four heaviest weights and their palette slots.
            for (int i = 0; i < count; i++)
                Assert.True(original.Vertices.AsSpan(i * original.Stride + 12, 8).SequenceEqual(copy.Vertices.AsSpan(i * copy.Stride + 12, 8)));
            Assert.Equal(original.BonePalette.ToArray(), copy.BonePalette.ToArray());
        }
    }

    // Three vertices with a normal (format 41) and one tangent stream; vehicles are written without GameFrames, and their
    // words stay what they were.
    [Theory]
    [InlineData(false, 0x207F_8080u, 0x7240_FFC8u, 0x3FC0_8049u, 0xE008_03FFu, 0x332E_6600u, 0xE00F_FE00u)]
    [InlineData(true, 0xC008_0200u, 0x900F_FF24u, 0xEFF8_0124u, 0x2008_03FFu, 0xF32E_6600u, 0x200F_FE00u)]
    public void TangentFramesAreStoredAsAskedFor(bool gameFrames, uint first, uint second, uint third, uint tangent0, uint tangent1, uint tangent2)
    {
        var declaration = new byte[Gta6GeometryWriter.DeclarationSize];
        var encoded = Gta6GeometryWriter.Encode(new Gta6GeometryWriter.Layout
        {
            Declaration = declaration,
            StreamHeader = new byte[Gta6GeometryWriter.StreamHeaderSize],
            Elements = [new(Gta6GeometryWriter.NormalSlot, Gta6GeometryWriter.PackedNormal, 4), new(9, Gta6GeometryWriter.Unorm10, 4)],
            IndexHeaderFlags = 0,
        }, new Gta6GeometryWriter.Mesh
        {
            Positions = [new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)],
            Normals = [new(0, 0, 1), new(0, 0.6f, -0.8f), new(-0.6f, 0, 0.8f)],
            Tangents = [new(1, 0, 0, 1), new(0, 0.8f, 0.6f, -1), new(0, 1, 0, 1)],
            TexCoords = new Vector2[3],
            Bones = new ushort[24],
            Weights = new byte[24],
            Raw = [],
            Indices = [0, 1, 2],
            GameFrames = gameFrames,
        }, default, Vector3.One);
        uint Word(int at) => BinaryPrimitives.ReadUInt32LittleEndian(encoded.Vertices.AsSpan(Gta6GeometryWriter.StreamHeaderSize + at * 4));
        uint[] expected = [first, second, third, tangent0, tangent1, tangent2];
        Assert.Equal(expected.Select(word => $"{word:X8}"), Enumerable.Range(0, 6).Select(i => $"{Word(i):X8}"));
    }

    // The game's own frames, taken apart and stored again, come back as they were, and their handedness bit is the one the
    // texture coordinates give (v down the picture).
    [Gta6GameFact]
    public void TheGamesTangentFramesComeBack()
    {
        var (data, flags, _) = LoadTShirt();
        var resource = new Gta6Resource(data, flags);
        long model = resource.PointerArray(resource.PointerAt(resource.PointerArray(0x30)[0] + 0x50))[0];
        int agree = 0, all = 0;
        foreach (long geometry in resource.PointerArray(model + 0x08))
        {
            long vertexBuffer = resource.PointerAt(geometry + 0x08);
            var (elements, count) = Gta6DrawableGeometry.ReadDeclaration(resource, vertexBuffer);
            var stream = elements.First(element => element.Slot == Gta6GeometryWriter.NormalSlot);
            var vertices = resource.Slice(resource.Pointer(resource.Slice(vertexBuffer + 0x18, 8)), stream.Offset + stream.Stride * count);
            var frames = new Vector4[count];
            for (int v = 0; v < count; v++)
            {
                uint word = BinaryPrimitives.ReadUInt32LittleEndian(vertices[(stream.Offset + v * stream.Stride)..]);
                if (word >> 31 == 0)
                    continue;
                var (normal, tangent) = Frame(word);
                frames[v] = new(tangent, (word >> 30 & 1) == 0 ? -1 : 1);
                uint again = Gta6GeometryWriter.PackFrame(normal, frames[v]);
                // One direction can have two octahedral values, so what counts is where they point.
                var (normalAgain, tangentAgain) = Frame(again);
                Assert.Equal(word >> 30, again >> 30);
                Assert.InRange(Vector3.Distance(normal, normalAgain), 0, 0.005f);
                Assert.InRange(Vector3.Distance(tangent, tangentAgain), 0, 0.01f);
            }
            var mesh = Gta6DrawableGeometry.Read(resource, geometry, 0);
            var (positions, normals, uv) = (mesh.Positions(), mesh.Normals()!, mesh.TexCoords(0)!);
            for (int i = 0; i + 2 < mesh.Indices.Length; i += 3)
            {
                int a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
                var (d1, d2) = (uv[b] - uv[a], uv[c] - uv[a]);
                float area = d1.X * d2.Y - d2.X * d1.Y;
                if (frames[a].W == 0 || MathF.Abs(area) < 1e-9f)
                    continue;
                var (e1, e2) = (positions[b] - positions[a], positions[c] - positions[a]);
                var (along, down) = ((e1 * d2.Y - e2 * d1.Y) / area, (e2 * d1.X - e1 * d2.X) / area);
                all++;
                if (Vector3.Dot(Vector3.Cross(normals[a], along), down) < 0 == frames[a].W < 0)
                    agree++;
            }
        }
        Assert.True(all > 1000 && agree > all * 0.97, $"{agree} of {all}");

        static (Vector3 Normal, Vector3 Tangent) Frame(uint word)
        {
            var normal = Gta6MeshReshape.UnpackNormal(word);
            var (first, second) = Gta6GeometryWriter.FrameAxes(normal);
            float turn = (word >> 20 & 0x3FF) / 1023f * MathF.Tau;
            return (normal, first * MathF.Cos(turn) - second * MathF.Sin(turn));
        }
    }

    // The index descriptor says whether the vertices have blend weights: a geometry written in another layout than the
    // template's takes the bit of its new one; any other keeps its flags.
    [Theory]
    [InlineData(0x8097_9400u, true, false, 0x8000_0A80u)]   // weighted (lazer_hi's) rewritten with one bone a vertex
    [InlineData(0x0000_1400u, true, false, 0x8000_0A80u)]
    [InlineData(0x8000_1C80u, false, true, 0x8000_0A00u)]   // the other way round
    [InlineData(0x8097_9400u, true, true, 0x8000_0A00u)]
    [InlineData(0x0000_F400u, true, true, 0x0000_0A00u)]
    [InlineData(0x8000_1C80u, false, false, 0x8000_0A80u)]
    public void TheIndexDescriptorSaysWhetherTheVerticesHaveWeights(uint template, bool wasWeighted, bool weighted, uint expected) =>
        Assert.Equal(expected, Gta6PedPartConverter.ReferenceWord(template, 0x0A, wasWeighted, weighted));

    // A geometry the writer encoded, alone in a resource as the game lays one out: geometry (0x50) at 0, vertex buffer,
    // declaration, index buffer descriptor and index buffer in the system section; vertex and index data in the graphics
    // section.
    static Gta6Resource SingleGeometry(Gta6GeometryWriter.Encoded encoded, Gta6GeometryWriter.Layout layout)
    {
        const int vertexBuffer = 0x50, declaration = 0xA0, descriptor = 0x1E0, indexBuffer = 0x1F0, system = 0x220;
        int vertexData = 0, indexData = (encoded.Vertices.Length + 15) & ~15;
        var data = new byte[system + indexData + encoded.Indices.Length];
        var span = data.AsSpan();
        void Pointer(int at, long target, bool graphics = false) =>
            BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(at), (graphics ? 0x6000_0000UL : 0x5000_0000UL) | (ulong)target);
        Pointer(0x08, vertexBuffer);
        Pointer(0x40, descriptor);
        BinaryPrimitives.WriteUInt32LittleEndian(span[(vertexBuffer + 0x08)..], (uint)encoded.Vertices.Length / 4);
        BinaryPrimitives.WriteUInt32LittleEndian(span[(vertexBuffer + 0x0C)..], 0x0009_0004);
        Pointer(vertexBuffer + 0x18, vertexData, graphics: true);
        Pointer(vertexBuffer + 0x40, declaration);
        encoded.Declaration.CopyTo(span[declaration..]);
        Pointer(descriptor, indexBuffer);
        BinaryPrimitives.WriteUInt16LittleEndian(span[(descriptor + 0x08)..], (ushort)encoded.Meshlets);
        BinaryPrimitives.WriteUInt16LittleEndian(span[(descriptor + 0x0A)..], (ushort)encoded.Triangles);
        BinaryPrimitives.WriteUInt32LittleEndian(span[(descriptor + 0x0C)..], (uint)encoded.References << 8);
        BinaryPrimitives.WriteUInt32LittleEndian(span[(indexBuffer + 0x08)..], (uint)encoded.Indices.Length / 4);
        BinaryPrimitives.WriteUInt32LittleEndian(span[(indexBuffer + 0x0C)..], 0x0008_0004);
        Pointer(indexBuffer + 0x18, indexData, graphics: true);
        encoded.Vertices.CopyTo(span[(system + vertexData)..]);
        encoded.Indices.CopyTo(span[(system + indexData)..]);
        return new Gta6Resource(data, system | (ulong)(data.Length - system) << 32);
    }

    // A GTA V style ped skeleton (bone names and a bind pose like a GTA V ped's: four spine bones, one neck bone).
    static Skeleton GtavSkeleton()
    {
        var skeleton = new Skeleton();
        void Add(string name, string? parent, Vector3 position)
        {
            int parentIndex = parent == null ? -1 : skeleton.Bones.FindIndex(bone => bone.Name == parent);
            var parentPosition = parentIndex < 0 ? Vector3.Zero : skeleton.Bones[parentIndex].Global.Translation;
            var bone = new Bone(name, 0, parentIndex, Matrix4x4.CreateTranslation(position - parentPosition));
            bone.Global = Matrix4x4.CreateTranslation(position);
            skeleton.Bones.Add(bone);
        }
        Add("SKEL_ROOT", null, new(0, 0.007f, -0.019f));
        Add("SKEL_Pelvis", "SKEL_ROOT", new(0, 0.007f, -0.019f));
        Add("SKEL_Spine_Root", "SKEL_ROOT", new(0, 0.007f, -0.019f));
        Add("SKEL_Spine0", "SKEL_Spine_Root", new(0, 0.017f, 0));
        Add("SKEL_Spine1", "SKEL_Spine0", new(0, 0.025f, 0.084f));
        Add("SKEL_Spine2", "SKEL_Spine1", new(0, 0.026f, 0.170f));
        Add("SKEL_Spine3", "SKEL_Spine2", new(0, 0.032f, 0.283f));
        Add("SKEL_L_Clavicle", "SKEL_Spine3", new(0.032f, -0.007f, 0.501f));
        Add("SKEL_L_UpperArm", "SKEL_L_Clavicle", new(0.200f, 0.049f, 0.459f));
        Add("SKEL_L_Forearm", "SKEL_L_UpperArm", new(0.349f, 0.056f, 0.229f));
        Add("SKEL_R_Clavicle", "SKEL_Spine3", new(-0.032f, -0.007f, 0.501f));
        Add("SKEL_R_UpperArm", "SKEL_R_Clavicle", new(-0.200f, 0.049f, 0.459f));
        Add("SKEL_R_Forearm", "SKEL_R_UpperArm", new(-0.349f, 0.056f, 0.229f));
        Add("SKEL_Neck_1", "SKEL_Spine3", new(0, 0.029f, 0.532f));
        Add("SKEL_Head", "SKEL_Neck_1", new(0, 0.003f, 0.642f));
        return skeleton;
    }

    // A tube around the torso from the hips to the shoulders, skinned to the spine by height (two bones per ring), with the
    // top ring also on the clavicles: a stand-in for a GTA V upper-body part. With ownCorners every triangle has three vertices
    // of its own, each with another tangent, as some GTA V parts are made.
    static Drawable GtavTorso(Skeleton skeleton, bool ownCorners = false)
    {
        const int rings = 12, sides = 24;
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var texCoords = new List<Vector2>();
        var weights = new List<byte>();
        var slots = new List<byte>();
        ushort[] palette = [.. Enumerable.Range(0, skeleton.Bones.Count).Select(index => (ushort)index)];
        int Bone(string name) => skeleton.Bones.FindIndex(bone => bone.Name == name);
        string[] spine = ["SKEL_Spine0", "SKEL_Spine1", "SKEL_Spine2", "SKEL_Spine3"];
        for (int r = 0; r < rings; r++)
        {
            float t = r / (rings - 1f), z = -0.05f + t * 0.52f;
            int lower = Math.Min((int)(t * 3), 2);
            float blend = t * 3 - lower;
            for (int s = 0; s < sides; s++)
            {
                float angle = s * MathF.Tau / sides;
                var normal = new Vector3(MathF.Cos(angle), MathF.Sin(angle), 0);
                positions.Add(new Vector3(normal.X * 0.17f, 0.02f + normal.Y * 0.12f, z));
                normals.Add(normal);
                texCoords.Add(new Vector2(s / (float)sides, t));
                byte heavy = (byte)Math.Round((1 - blend) * 255);
                int side = normal.X >= 0 ? Bone("SKEL_L_Clavicle") : Bone("SKEL_R_Clavicle");
                if (r == rings - 1)
                {
                    weights.AddRange([170, 85, 0, 0]);
                    slots.AddRange([(byte)Bone("SKEL_Spine3"), (byte)side, 0, 0]);
                    continue;
                }
                weights.AddRange([heavy, (byte)(255 - heavy), 0, 0]);
                slots.AddRange([(byte)Bone(spine[lower]), (byte)Bone(spine[lower + 1]), 0, 0]);
            }
        }
        var indices = new List<ushort>();
        for (int r = 0; r + 1 < rings; r++)
            for (int s = 0; s < sides; s++)
            {
                int a = r * sides + s, b = r * sides + (s + 1) % sides, c = a + sides, d = b + sides;
                indices.AddRange([(ushort)a, (ushort)b, (ushort)d, (ushort)a, (ushort)d, (ushort)c]);
            }
        if (ownCorners)
        {
            positions = [.. indices.Select(i => positions[i])];
            normals = [.. indices.Select(i => normals[i])];
            texCoords = [.. indices.Select(i => texCoords[i])];
            weights = [.. indices.SelectMany(i => weights.GetRange(i * 4, 4))];
            slots = [.. indices.SelectMany(i => slots.GetRange(i * 4, 4))];
            indices = [.. Enumerable.Range(0, indices.Count).Select(i => (ushort)i)];
        }
        var geometry = Gta6DrawableGeometry.Pack(0, [.. positions], ([.. weights], [.. slots], palette), [.. normals], [.. texCoords], [.. indices]);
        if (ownCorners)
        {
            const int tangent = 14, float4 = 7, size = 16;
            int stride = geometry.Stride;
            var vertices = new byte[geometry.VertexCount * (stride + size)];
            for (int v = 0; v < geometry.VertexCount; v++)
            {
                geometry.Vertices.AsSpan(v * stride, stride).CopyTo(vertices.AsSpan(v * (stride + size)));
                System.Runtime.InteropServices.MemoryMarshal.Write(vertices.AsSpan(v * (stride + size) + stride), new Vector4(MathF.Cos(v), MathF.Sin(v), 0, 1));
            }
            geometry = new DrawableGeometry
            {
                ShaderIndex = 0, VertexCount = geometry.VertexCount, Stride = stride + size, Vertices = vertices, Indices = geometry.Indices,
                ComponentFlags = geometry.ComponentFlags | 1u << tangent, ComponentTypes = geometry.ComponentTypes | (ulong)float4 << (tangent * 4),
                BonePalette = palette,
            };
        }
        var drawable = new Drawable { Name = "uppr_000_u", Skeleton = skeleton };
        drawable.Lods[0].Add(geometry);
        return drawable;
    }

    // A square whose two triangles have three vertices each, every one with its own tangent, is a mesh of four vertices; a
    // hard edge, a texture mirrored along the diagonal or other bones keep both of the diagonal's ends apart.
    [Theory]
    [InlineData(1, 1, 0, true)]
    [InlineData(0, 1, 0, false)]
    [InlineData(1, -1, 0, false)]
    [InlineData(1, 1, 5, false)]
    public void VerticesThatDifferInTheirTangentsOnlyAreOne(float normalZ, float handedness, int bone, bool joined)
    {
        Vector2[] corners = [new(0, 0), new(1, 0), new(1, 1), new(0, 0), new(1, 1), new(0, 1)];
        var first = Gta6PedPartConverter.FirstOfEach([.. corners.Select(p => new Vector3(p, 0))],
            [.. corners.Select((_, v) => v < 3 ? Vector3.UnitZ : new Vector3(1 - normalZ, 0, normalZ))], corners,
            [.. corners.Select((_, v) => ((int, float)[])[(v < 3 ? 0 : bone, 1)])],
            [.. corners.Select((_, v) => new Vector4(MathF.Cos(v), MathF.Sin(v), 0, v < 3 ? 1 : handedness))]);
        Assert.Equal(joined ? [0, 1, 2, 0, 2, 5] : [0, 1, 2, 3, 4, 5], first);
    }

    // A GTA V part converted onto Jason's T-shirt as the template reads back cleanly: each level keeps the template's
    // number of geometries, every source triangle comes back in order with its corners where the retarget puts them, the
    // vertices are skinned to bones of the GTA VI body (spine weights shared over its seven spine bones), the sections fit
    // the page flags and the page map, and the template's other data (shaders, skeleton, name) is unchanged.
    [Gta6GameFact]
    public void ConvertsAGtavPartOntoAGta6Template()
    {
        var (data, flags, kind) = LoadTShirt();
        var body = Gta6PedAssembly.LoadBodySkeleton(Gta6Folder, Keys, Gta6ClipMatch.DefaultMaleBody);
        var skeleton = GtavSkeleton();
        var source = GtavTorso(skeleton);
        var result = Gta6PedPartConverter.Convert(data, flags, kind, source, skeleton, body, new Gta6PedPartOptions { FitOverTemplate = false });

        long system = (long)(result.ResourceFlags & 0xFFFFFFF0), graphics = (long)((result.ResourceFlags >> 32) & 0xFFFFFFF0);
        Assert.Equal(result.Data.Length, system + graphics);
        Assert.Equal(flags & 0xF, result.ResourceFlags & 0xF);
        Assert.True(graphics <= 0x10000 || graphics % 0x10000 == 0, "the graphics section is one loadable chunk");
        Assert.True(system <= 0x10000);
        long pageMap = (long)(BinaryPrimitives.ReadUInt64LittleEndian(result.Data.AsSpan(8)) & 0x0FFFFFFF);
        Assert.Equal([1, 1], result.Data.AsSpan((int)pageMap + 8, 2).ToArray());

        var template = Gta6DrawableFile.Load(data, flags, kind).Drawables[0];
        var file = Gta6DrawableFile.Load(result.Data, result.ResourceFlags, result.Kind);
        Assert.Empty(file.Issues);
        var converted = file.Drawables[0];
        Assert.Equal(template.Name, converted.Name);
        Assert.Equal(template.DictionaryHash, converted.DictionaryHash);
        Assert.Equal(template.Skeleton!.Bones.Select(bone => bone.Id), converted.Skeleton!.Bones.Select(bone => bone.Id));
        Assert.Equal(template.Shaders.Select(shader => shader.NameHash), converted.Shaders.Select(shader => shader.NameHash));

        var retarget = new Gta6PedRetarget(skeleton, body);
        var geometry = source.Lods[0][0];
        var sourcePositions = geometry.Positions();
        var expected = new Vector3[geometry.VertexCount];
        for (int v = 0; v < expected.Length; v++)
        {
            var influences = new List<(int, float)>();
            for (int k = 0; k < 4; k++)
                if (geometry.Vertices[v * geometry.Stride + 12 + k] is > 0 and var weight)
                    influences.Add((geometry.Vertices[v * geometry.Stride + 16 + k], weight / 255f));
            expected[v] = retarget.MapPosition(sourcePositions[v], [.. influences]);
        }
        var spine = Enumerable.Range(0, 7).Select(i => GtaHash.Joaat($"SKEL_Spine{i}")).ToHashSet();
        for (int lod = 0; lod < 4; lod++)
        {
            Assert.Equal(template.Model.Lods[lod].Count, converted.Model.Lods[lod].Count);
            if (converted.Model.Lods[lod].Count == 0)
                continue;
            int corner = 0;
            var used = new HashSet<uint>();
            foreach (var part in converted.Model.Lods[lod])
            {
                var positions = part.Positions();
                foreach (ushort index in part.Indices)
                    Assert.True(Vector3.Distance(expected[geometry.Indices[corner++]], positions[index]) < 1e-4f);
                used.UnionWith(converted.SkinBoneIds[part]);
            }
            Assert.Equal(geometry.Indices.Length, corner);
            Assert.All(used, id => Assert.True(body.IndexOf(id) >= 0));
            Assert.True(used.Count(spine.Contains) >= 5, "the spine weights reach GTA VI's upper spine bones");
        }
    }

    // A ped's part keeps every vertex of its source, also those that differ in their tangents only; clothes ask for one of each.
    [Gta6GameFact]
    public void VerticesAreJoinedOnlyWhenAskedFor()
    {
        var (data, flags, kind) = LoadTShirt();
        var body = Gta6PedAssembly.LoadBodySkeleton(Gta6Folder, Keys, Gta6ClipMatch.DefaultMaleBody);
        var skeleton = GtavSkeleton();
        Drawable shared = GtavTorso(skeleton), source = GtavTorso(skeleton, ownCorners: true);
        int VerticesOf(Drawable source, bool join)
        {
            var result = Gta6PedPartConverter.Convert(data, flags, kind, source, skeleton, body, new Gta6PedPartOptions { FitOverTemplate = false, JoinVertices = join });
            return Gta6DrawableFile.Load(result.Data, result.ResourceFlags, result.Kind).Drawables[0].Model.Lods[0].Sum(part => part.VertexCount);
        }
        Assert.False(new Gta6PedPartOptions().JoinVertices);
        Assert.Equal(source.Lods[0][0].VertexCount, VerticesOf(source, join: false));
        // Joined it is the mesh that shares its vertices, but for the seam, where the texture runs back in one column.
        int few = VerticesOf(shared, join: false);
        Assert.InRange(VerticesOf(source, join: true), few, few * 11 / 10);
    }

    // A garment's levels of detail, and the copy a top has for under others, come out byte for byte the same whether each is
    // fitted anew or all from one fitting, in any order; the source is then fitted once, and not kept where the part replaced decides.
    [Gta6GameFact]
    public void LevelsFromOneFittingAreAsFittedAnew()
    {
        var (data, flags, kind) = LoadTShirt();
        var replaced = Gta6DrawableFile.Load(data, flags, kind).Drawables[0];
        var body = Gta6PedAssembly.LoadBodySkeleton(Gta6Folder, Keys, Gta6ClipMatch.DefaultMaleBody);
        var surfaces = Gta6PedAssembly.LoadBodySkin(Gta6Folder, Keys, female: false);
        var skin = Gta6BodySkin.Of(Gta6PedAssembly.LoadBodySkinDrawables(Gta6Folder, Keys, female: false));
        var skeleton = GtavSkeleton();
        var source = GtavTorso(skeleton, ownCorners: true);
        string legacy = Gta6PedAssembly.LegacyPedPart(female: false);
        var templates = ((string[])["", "+hi", "+lo"]).Select(level => Gta6PedAssembly.ExtractPart(Gta6Folder, Keys, legacy + level)!.Value).ToArray();
        Gta6PedPartConversion Convert((byte[] Data, ulong Flags, uint Kind) template, bool under, Gta6PedPartConverter.Fitting? fitting, bool ownWeights = true) =>
            Gta6PedPartConverter.Convert(template.Data, template.Flags, template.Kind, source, skeleton, body, new Gta6PedPartOptions
            {
                KeepToTemplateRegion = false, FitOverTemplate = true, Top = true, FitOverSkinOnly = true, BodySurfaces = surfaces, TransferWeights = !ownWeights,
                SkinToFollow = skin, Under = under, GameFrames = true, JoinVertices = true, UniformTemplateElements = true, Replaced = replaced, Fitting = fitting,
            });

        foreach (bool underFirst in (bool[])[false, true])
        {
            var fitting = new Gta6PedPartConverter.Fitting(source);
            foreach (bool under in (bool[])[underFirst, !underFirst])
                foreach (var template in templates)
                {
                    Gta6PedPartConversion anew = Convert(template, under, null), kept = Convert(template, under, fitting);
                    Assert.Equal(anew.Data, kept.Data);
                    Assert.Equal(anew.ResourceFlags, kept.ResourceFlags);
                    Assert.Equal((anew.Vertices, anew.Triangles), (kept.Vertices, kept.Triangles));
                    Assert.Equal(anew.Notes, kept.Notes);
                }
            Assert.Equal(1, fitting.Fits);
        }
        Assert.NotEqual(Convert(templates[0], false, null).Data, Convert(templates[0], true, null).Data);

        var unused = new Gta6PedPartConverter.Fitting(source);
        Assert.Equal(Convert(templates[0], false, null, ownWeights: false).Data, Convert(templates[0], false, unused, ownWeights: false).Data);
        Assert.Equal(0, unused.Fits);
        Assert.Throws<ArgumentException>(() => Convert(templates[0], false, new Gta6PedPartConverter.Fitting(GtavTorso(skeleton))));
    }

    // Told of the steps, a conversion makes the same part; every step has the vertices of the one before. A copy for under others is none of them.
    [Gta6GameFact]
    public void TheStepsOfAFittingAreTold()
    {
        var (data, flags, kind) = LoadTShirt();
        var skeleton = GtavSkeleton();
        var source = GtavTorso(skeleton);
        var body = Gta6PedAssembly.LoadBodySkeleton(Gta6Folder, Keys, Gta6ClipMatch.DefaultMaleBody);
        var surfaces = Gta6PedAssembly.LoadBodySkin(Gta6Folder, Keys, female: false);
        var skin = Gta6BodySkin.Of(Gta6PedAssembly.LoadBodySkinDrawables(Gta6Folder, Keys, female: false));
        var steps = new List<(Gta6PortStep Step, Vector3[] Positions)>();
        byte[] Convert(bool under, bool told) => Gta6PedPartConverter.Convert(data, flags, kind, source, skeleton, body, new Gta6PedPartOptions
        {
            KeepToTemplateRegion = false, FitOverTemplate = true, Top = true, FitOverSkinOnly = true, BodySurfaces = surfaces, TransferWeights = false,
            SkinToFollow = skin, Under = under, GameFrames = true, JoinVertices = true, UniformTemplateElements = true,
            Reached = told ? (step, mesh) => steps.Add((step, [.. mesh.Positions])) : null,
        }).Data;
        Assert.Equal(Convert(false, false), Convert(false, true));
        Assert.Equal([Gta6PortStep.Placed, Gta6PortStep.Fitted, Gta6PortStep.Settled], steps.Select(step => step.Step));
        Assert.Single(steps.Select(step => step.Positions.Length).Distinct());
        Assert.NotEqual(steps[0].Positions, steps[1].Positions);
        steps.Clear();
        Assert.Equal(Convert(true, false), Convert(true, true));
        Assert.DoesNotContain(steps, step => step.Step == Gta6PortStep.Settled);
    }

    // Tiling a texture into the Xbox's 4 KB standard swizzle and reading it back gives every mip back as it was: block
    // compressed and plain, odd sizes, and mips small enough to share the tail block.
    [Theory]
    [InlineData(1028, 1028, 1, 8, true)]
    [InlineData(512, 1024, 8, 8, true)]
    [InlineData(64, 64, 7, 16, true)]
    [InlineData(100, 36, 5, 4, false)]
    public void SwizzleWritesWhatItReads(int width, int height, int levels, int unit, bool compressed)
    {
        var layout = new Gta6SwizzleLayout(width, height, 1, levels, unit, compressed, volume: false);
        var tiled = new byte[layout.TotalSize];
        var random = new Random(width * 31 + height);
        var mips = new List<byte[]>();
        for (int level = 0; level < levels; level++)
        {
            int w = Math.Max(1, width >> level), h = Math.Max(1, height >> level);
            var linear = new byte[(compressed ? (w + 3) / 4 * ((h + 3) / 4) : w * h) * unit];
            random.NextBytes(linear);
            mips.Add(linear);
            layout.Write(linear, level, 0, tiled);
        }
        for (int level = 0; level < levels; level++)
        {
            var back = new byte[mips[level].Length];
            layout.Read(tiled, level, 0, 0, back);
            Assert.Equal(mips[level], back);
        }
    }

    // With a legacy ped part as the template and the T-shirt as the part replaced, the converted part keeps the T-shirt's
    // name and dictionary key, embeds the given diffuse texture (read back pixel for pixel by the texture dictionary code)
    // and its shader's DiffuseTex names it by joaat and database hash.
    [Gta6GameFact]
    public void EmbedsADiffuseTextureForTheLegacyPedShader()
    {
        var (data, flags, kind) = LoadTShirt();
        var replaced = Gta6DrawableFile.Load(data, flags, kind).Drawables[0];
        var template = Gta6PedAssembly.ExtractPart(Gta6Folder, Keys, Gta6PedAssembly.LegacyPedPart(female: false))!.Value;
        var body = Gta6PedAssembly.LoadBodySkeleton(Gta6Folder, Keys, Gta6ClipMatch.DefaultMaleBody);
        var skeleton = GtavSkeleton();
        var pixels = new byte[Enumerable.Range(0, 7).Sum(level => Texture.GetLevelSize(TextureFormat.DXT1, 256, 128, level))];
        new Random(5).NextBytes(pixels);
        var diffuse = new Texture { Name = "addon_test_diff", Width = 256, Height = 128, Levels = 7, Stride = Texture.ComputeStride(TextureFormat.DXT1, 256),
            Format = TextureFormat.DXT1, Data = pixels };
        var result = Gta6PedPartConverter.Convert(template.Data, template.Flags, template.Kind, GtavTorso(skeleton), skeleton, body,
            new Gta6PedPartOptions { Replaced = replaced, Name = replaced.Name, Diffuse = diffuse });

        var file = Gta6DrawableFile.Load(result.Data, result.ResourceFlags, result.Kind);
        Assert.Empty(file.Issues);
        var converted = file.Drawables[0];
        Assert.Equal(replaced.Name, converted.Name);
        Assert.Equal(replaced.DictionaryHash, converted.DictionaryHash);
        var embedded = Assert.Single(converted.Model.EmbeddedTextures!.Textures);
        Assert.Equal((256, 128, 7, (byte?)72), (embedded.Width, embedded.Height, embedded.Levels, embedded.DxgiFormat));
        Assert.Equal(pixels, embedded.Data.AsSpan(0, pixels.Length).ToArray());
        var shader = Assert.Single(converted.Shaders);
        Assert.Equal(GtaHash.Joaat("addon_test_diff"), shader.Textures[Gta6Shader.DiffuseTexture]);
        Assert.Equal(Gta6TextureDatabase.NameHash("addon_test_diff"), shader.TextureHashes[Gta6Shader.DiffuseTexture]);
        Assert.Equal(embedded.Name, converted.Model.Shaders[0].DiffuseTexture);
        long graphics = (long)((result.ResourceFlags >> 32) & 0xFFFFFFF0);
        Assert.True(graphics % 0x10000 == 0 || graphics <= 0x10000);
    }

    // Fitted to the T-shirt's smallest variant's slot (44 KB of graphics, 44 KB stored), a part with a 512x512 texture is
    // reduced until it fits: the result has exactly that entry's page flags, reads back cleanly, and compressed as the game
    // stores resources it fits the slot, so it can be written in place.
    [Gta6GameFact]
    public void FitsAPartIntoTheSlotOfTheEntryItReplaces()
    {
        using var packs = Rpf9Archive.Open(Path.Combine(Gta6Folder, "packs.rpf"), Keys);
        using var archive = packs.OpenNested(packs.Entries.First(entry => entry.IsArchive && entry.NameHash == Rpf9Names.Hash("packs/base/models/metapeds_t")));
        var entry = archive.Entries.First(entry => entry.NameHash == Rpf9Names.Hash(TShirt + "+lo") && entry.IsResource && entry.Flags == Gta6DrawableFile.DictionaryKind);
        ulong flags = entry.ResourceFlags!.Value;
        var replaced = Gta6DrawableFile.Load(archive.Extract(entry), flags, entry.Flags).Drawables[0];
        var template = Gta6PedAssembly.ExtractPart(Gta6Folder, Keys, Gta6PedAssembly.LegacyPedPart(female: false) + "+lo")!.Value;
        var body = Gta6PedAssembly.LoadBodySkeleton(Gta6Folder, Keys, Gta6ClipMatch.DefaultMaleBody);
        var skeleton = GtavSkeleton();
        var pixels = new byte[Enumerable.Range(0, 8).Sum(level => Texture.GetLevelSize(TextureFormat.DXT1, 512, 512, level))];
        new Random(9).NextBytes(pixels);
        var diffuse = new Texture { Name = "fit_test", Width = 512, Height = 512, Levels = 8, Stride = Texture.ComputeStride(TextureFormat.DXT1, 512),
            Format = TextureFormat.DXT1, Data = pixels };

        var streams = archive.ResourceStreams(entry);
        var result = Gta6PedPartConverter.ConvertToFit(template.Data, template.Flags, template.Kind, GtavTorso(skeleton), skeleton, body,
            new Gta6PedPartOptions { Replaced = replaced, Name = replaced.Name, Diffuse = diffuse }, flags, streams);

        Assert.Equal(flags, result.ResourceFlags);
        Assert.Contains(result.Notes, note => note.StartsWith("Texture reduced", StringComparison.Ordinal));
        var file = Gta6DrawableFile.Load(result.Data, result.ResourceFlags, result.Kind);
        Assert.Empty(file.Issues);
        Assert.Equal(replaced.DictionaryHash, file.Drawables[0].DictionaryHash);
        Assert.True(Rpf9Archive.FitsStreams(result.Data, streams));
    }

    // GTA V's bind pose is not GTA VI's: the retarget moves each bone's vertices to the matching place on the GTA VI body,
    // so vertices weighted to one bone land at that bone's GTA VI position plus their offset.
    [Gta6GameFact]
    public void RetargetMovesBonesOntoTheGta6Body()
    {
        var body = Gta6PedAssembly.LoadBodySkeleton(Gta6Folder, Keys, Gta6ClipMatch.DefaultMaleBody);
        var skeleton = GtavSkeleton();
        var retarget = new Gta6PedRetarget(skeleton, body);
        var view = body.ToSkeleton();
        Vector3 BodyPosition(string name) => view.FindByName(name)!.Global.Translation;
        int Bone(string name) => skeleton.Bones.FindIndex(bone => bone.Name == name);
        // A joint's own position lands on the body's joint.
        foreach (string name in (string[])["SKEL_Pelvis", "SKEL_Head", "SKEL_L_UpperArm", "SKEL_R_Clavicle"])
            Assert.True(Vector3.Distance(BodyPosition(name), retarget.MapPosition(skeleton.FindByName(name)!.Global.Translation, [(Bone(name), 1)])) < 1e-4f, name);
        // The forearm's elbow end follows the upper arm's turn and stretch onto the body's elbow.
        var elbow = skeleton.FindByName("SKEL_L_Forearm")!.Global.Translation;
        Assert.True(Vector3.Distance(BodyPosition("SKEL_L_Forearm"), retarget.MapPosition(elbow, [(Bone("SKEL_L_UpperArm"), 1)])) < 1e-3f);
        // The neck's weight is shared over the body's three neck bones by height.
        var weights = new Dictionary<int, float>();
        retarget.MapWeights(BodyPosition("SKEL_Neck1") + new Vector3(0, 0, 0.01f), [(Bone("SKEL_Neck_1"), 1)], weights);
        Assert.Equal(1, weights.Values.Sum(), 3);
        Assert.All(weights.Keys, bone => Assert.StartsWith("SKEL_Neck", body.Bones[bone].Name));
    }
}
