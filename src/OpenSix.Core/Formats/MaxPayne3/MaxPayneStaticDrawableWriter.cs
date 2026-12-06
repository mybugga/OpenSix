using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;
using Block = OpenSix.Core.Formats.GtaIv.GtaIvDrawableResourceWriter.Block;
using Segment = OpenSix.Core.Formats.GtaIv.GtaIvDrawableResourceWriter.Segment;
using static OpenSix.Core.Formats.MaxPayne3.MaxPayneDrawableOpenFormats;

namespace OpenSix.Core.Formats.MaxPayne3;

internal sealed partial class MaxPayneStaticDrawableWriter
{
    readonly Segment system = new(0x50000000);
    readonly Segment graphics = new(0x60000000);
    readonly Dictionary<string, uint> textureReferences = new(StringComparer.OrdinalIgnoreCase);

    public static byte[] Write(StaticModel model)
    {
        var writer = new MaxPayneStaticDrawableWriter();
        writer.WriteDrawable(model);
        return writer.Finish();
    }

    public static byte[] WriteDictionary(DictionaryEntry[] dictionary)
    {
        var writer = new MaxPayneStaticDrawableWriter();
        writer.WriteDictionaryRoot(dictionary);
        return writer.Finish();
    }

    void WriteDictionaryRoot(DictionaryEntry[] dictionary)
    {
        var root = system.Object(0x24, "pgDictionary<gtaDrawable>");
        root.Word(4, uint.MaxValue);
        root.Word(0x0C, 1);
        var ordered = dictionary.OrderBy(entry => entry.Hash).ToArray();
        WriteCollection(root, 0x10, ordered.Select(entry => entry.Hash).ToArray());
        WriteCollection(root, 0x18, ordered.Select(entry => WriteDrawable(entry.Model)).ToArray());
    }

    uint WriteDrawable(StaticModel drawable)
    {
        var root = system.Object(0x8C, "gtaDrawable");
        root.Word(4, uint.MaxValue);
        root.Word(8, WriteShaderGroup(drawable.Shaders));
        if (drawable.Skeleton is { } skeleton)
            root.Word(0x0C, WriteSkeleton(skeleton));
        if (drawable.Lights is { Length: > 0 } lights)
        {
            int count = lights.Length / LightRecordSize;
            root.Word(0x80, system.Store(lights).Address);
            root.Half(0x84, count);
            root.Half(0x86, count);
        }
        root.Vector(0x10, drawable.Center);
        root.Vector(0x20, drawable.Min);
        root.Vector(0x30, drawable.Max);
        root.Float(0x70, drawable.Radius);
        for (int i = 0; i < drawable.Lods.Length; i++)
        {
            var lod = drawable.Lods[i];
            root.Float(0x50 + i * 4, lod.Distance);
            if (lod.Meshes.Length == 0)
                continue;
            var array = system.Allocate(8);
            WriteCollection(array, 0, lod.Meshes.Select(mesh => WriteModel(mesh, drawable.Skeleton?.Bones.Length ?? 0)).ToArray());
            root.Word(0x40 + i * 4, array.Address);
            root.Word(0x60 + i * 4, 1); // The supported presets all use render bucket 0.
        }
        return root.Address;
    }

    uint WriteShaderGroup(Material[] materials)
    {
        var group = system.Object(0x24, "grmShaderGroup");
        var embedded = materials.Select(material => material.EmbeddedTexture).OfType<Texture>().Distinct()
            .Select(texture => (Hash: GtaHash.JoaatUtf16(texture.Name), Texture: texture)).OrderBy(entry => entry.Hash).ToArray();
        var pointers = new Dictionary<Texture, uint>();
        if (embedded.Length != 0)
        {
            var dictionary = system.Object(0x20, "pgDictionary<grcTexturePC>");
            dictionary.Word(4, uint.MaxValue);
            dictionary.Word(0x0C, 1);
            foreach (var entry in embedded)
            {
                var texture = entry.Texture;
                var record = system.Allocate(MaxPayneTextureDictionaryWriter.TextureRecordSize);
                uint name = system.Store(Encoding.Latin1.GetBytes($"pack:/{texture.Name}.dds\0")).Address;
                MaxPayneTextureDictionaryWriter.WriteTexture(record.Data, texture, name, graphics.Store(texture.Data).Address);
                pointers.Add(texture, record.Address);
            }
            WriteCollection(dictionary, 0x10, embedded.Select(entry => entry.Hash).ToArray());
            WriteCollection(dictionary, 0x18, embedded.Select(entry => pointers[entry.Texture]).ToArray());
            group.Word(4, dictionary.Address);
        }
        WriteCollection(group, 8, materials.Select(material => WriteShader(material, pointers)).ToArray());
        return group.Address;
    }

    uint WriteShader(Material material, IReadOnlyDictionary<Texture, uint> textures)
    {
        var shader = system.Allocate(0x30);
        const int parameterCount = 4, recordsSize = 0x40, hashesOffset = 0x70, parametersSize = 0xA0;
        var parameters = system.Allocate(parametersSize);
        shader.Word(0, parameters.Address);
        shader.Word(4, GtaHash.JoaatUtf16("default"));
        shader.Data[8] = parameterCount;
        shader.Half(0x0C, hashesOffset);
        shader.Half(0x0E, parametersSize);
        if (material.Preset != Presets[0])
            shader.Word(0x10, GtaHash.JoaatUtf16(material.Preset));
        shader.Data[0x1B] = 1;
        uint samplerHash = GtaHash.JoaatUtf16("DiffuseSampler");
        parameters.Word(0, samplerHash);
        parameters.Word(hashesOffset, samplerHash);
        if (material.EmbeddedTexture is { } texture)
            parameters.Word(8, textures[texture]);
        else if (material.ExternalTexture is { } name)
            parameters.Word(8, GetTextureReference(name));

        uint vectorChecksum = uint.MaxValue;
        for (int i = 0; i < Parameters.Length; i++)
        {
            int record = (i + 1) * 12;
            int vector = recordsSize + 16 * i;
            uint hash = GtaHash.JoaatUtf16(Parameters[i].Name);
            parameters.Word(record, hash);
            parameters.Data[record + 4] = 1;
            parameters.Data[record + 5] = Parameters[i].Register;
            parameters.Word(record + 8, parameters.Address + (uint)vector);
            parameters.Word(hashesOffset + (i + 1) * 4, hash);
            parameters.Vector(vector, new Vector4(material.Values[i], 0));
            var value = material.Values[i];
            vectorChecksum = unchecked(vectorChecksum + BitConverter.SingleToUInt32Bits(value.X) +
                BitConverter.SingleToUInt32Bits(value.Y) + BitConverter.SingleToUInt32Bits(value.Z));
        }
        shader.Word(0x1C, vectorChecksum);
        return shader.Address;
    }

    uint GetTextureReference(string name)
    {
        if (textureReferences.TryGetValue(name, out uint address))
            return address;
        var reference = system.Object(0x24, "grcTextureReference");
        reference.Word(8, 1);
        reference.Half(0x0C, 2);
        reference.Word(0x18, system.Store(Encoding.ASCII.GetBytes(name + '\0')).Address);
        textureReferences.Add(name, reference.Address);
        return reference.Address;
    }

    uint WriteModel(Mesh mesh, int boneCount)
    {
        var model = system.Object(0x20, "grmModel");
        WriteCollection(model, 4, mesh.Geometry.Select(WriteGeometry).ToArray());
        var bounds = system.Allocate(mesh.Boxes.Length * 32);
        for (int i = 0; i < mesh.Boxes.Length; i++)
        {
            bounds.Vector(i * 32, mesh.Boxes[i].Min);
            bounds.Vector(i * 32 + 16, mesh.Boxes[i].Max);
        }
        model.Word(0x0C, bounds.Address);
        var shaders = system.Allocate(mesh.Geometry.Length * 2);
        for (int i = 0; i < mesh.Geometry.Length; i++)
            shaders.Half(i * 2, mesh.Geometry[i].Shader);
        model.Word(0x10, shaders.Address);
        model.Data[0x16] = 0xCD;
        model.Half(0x17, mesh.Binding);
        if (mesh.Skinned)
        {
            model.Data[0x14] = checked((byte)boneCount);
            model.Data[0x15] = 1;
            model.Data[0x19] = 1;
        }
        model.Half(0x1A, mesh.Geometry.Length);
        return model.Address;
    }

    uint WriteGeometry(Part geometry)
    {
        var mesh = system.Object(0x54, "grmGeometryQB");
        var layout = geometry.Layout;
        var vertices = graphics.Allocate(geometry.Vertices.Length * layout.Stride);
        for (int i = 0; i < geometry.Vertices.Length; i++)
        {
            int offset = i * layout.Stride;
            var vertex = geometry.Vertices[i];
            if (layout.Aligned)
            {
                vertices.Vector(offset, vertex.Position);
                vertices.Vector(offset + layout.NormalOffset, vertex.Normal);
                vertices.Vector(offset + layout.UvOffset, vertex.Uv);
            }
            else
            {
                vertices.Vector(offset, Xyz(vertex.Position));
                vertices.Vector(offset + layout.NormalOffset, Xyz(vertex.Normal));
                vertices.Float(offset + layout.UvOffset, vertex.Uv.X);
                vertices.Float(offset + layout.UvOffset + 4, vertex.Uv.Y);
            }
            vertices.Word(offset + layout.ColorOffset, vertex.Color);
            if (layout.Skinned)
            {
                vertices.Word(offset + 12, vertex.Weights);
                vertices.Word(offset + 16, vertex.BoneSlots);
            }
        }
        var declaration = system.Allocate(0x10);
        declaration.Word(0, layout.Skinned ? SkinnedVertexMask : VertexMask);
        declaration.Data[4] = (byte)layout.Stride;
        declaration.Data[6] = layout.Aligned ? (byte)1 : (byte)0;
        declaration.Data[7] = layout.Skinned ? (byte)6 : (byte)4;
        BinaryPrimitives.WriteUInt64LittleEndian(declaration.Data.AsSpan(8), layout.Types);
        var vertexBuffer = system.Object(0x44, "grcVertexBufferD3D");
        vertexBuffer.Half(4, layout.Stride);
        vertexBuffer.Data[7] = 4;
        vertexBuffer.Word(0x0C, (uint)geometry.Vertices.Length);
        vertexBuffer.Word(0x10, vertices.Address);
        vertexBuffer.Word(0x18, declaration.Address);

        var indices = graphics.Allocate(checked(geometry.Indices.Length * 2));
        for (int i = 0; i < geometry.Indices.Length; i++)
            indices.Half(i * 2, geometry.Indices[i]);
        var indexBuffer = system.Object(0x34, "grcIndexBufferD3D");
        indexBuffer.Word(4, (uint)geometry.Indices.Length);
        indexBuffer.Word(8, indices.Address);

        mesh.Word(8, 4); // D3DPT_TRIANGLELIST.
        mesh.Word(0x0C, vertexBuffer.Address);
        mesh.Word(0x1C, indexBuffer.Address);
        mesh.Word(0x2C, (uint)geometry.Indices.Length);
        mesh.Word(0x30, (uint)geometry.Indices.Length / 3);
        mesh.Half(0x34, geometry.Vertices.Length);
        mesh.Half(0x36, 3);
        if (geometry.BonePalette is { Length: > 0 } palette)
        {
            var entries = system.Allocate(palette.Length * 2);
            for (int i = 0; i < palette.Length; i++)
                entries.Half(i * 2, palette[i]);
            mesh.Word(0x38, entries.Address);
            mesh.Half(0x3E, palette.Length);
        }
        mesh.Half(0x3C, layout.Stride);
        mesh.Word(0x40, vertices.Address);
        return mesh.Address;
    }

    void WriteCollection(Block result, int offset, uint[] entries)
    {
        if (entries.Length == 0)
            return;
        var values = system.Allocate(entries.Length * 4);
        for (int i = 0; i < entries.Length; i++)
            values.Word(i * 4, entries[i]);
        result.Word(offset, values.Address);
        result.Half(offset + 4, entries.Length);
        result.Half(offset + 6, entries.Length);
    }

    byte[] Finish()
    {
        using var output = new MemoryStream();
        Span<byte> header = stackalloc byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(header, Rsc5Resource.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], MaxPayneDrawable.ResourceType);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..], 0xC0000000 | system.Flags | (graphics.Flags << 15));
        output.Write(header);
        using (var compressed = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            system.Write(compressed);
            graphics.Write(compressed);
        }
        return output.ToArray();
    }
}
