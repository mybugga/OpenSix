using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;
using static OpenSix.Core.Formats.GtaIv.GtaIvDrawableImportText;
using Drawable = OpenSix.Core.Formats.GtaIv.GtaIvDrawableImportText.Drawable;
using Geometry = OpenSix.Core.Formats.GtaIv.GtaIvDrawableImportText.Geometry;
using Model = OpenSix.Core.Formats.GtaIv.GtaIvDrawableImportText.Model;

namespace OpenSix.Core.Formats.GtaIv;

internal sealed partial class GtaIvDrawableResourceWriter
{
    const int DrawableSize = 0x88;
    const int DictionarySize = 0x20;
    const int VertexStride = 36;
    const int SkinVertexStride = VertexStride + 8;
    internal const uint VertexProfile = 0x59;
    internal const uint SkinVertexProfile = VertexProfile | 6;
    internal const ulong VertexTypes = 0x6755555555996996;
    readonly Segment system = new(0x50000000);
    readonly Segment graphics = new(0x60000000);
    uint vertexDeclaration;
    uint skinVertexDeclaration;
    internal Segment System => system;

    public static byte[] Write(IReadOnlyList<Drawable> drawables, bool dictionary)
    {
        var writer = new GtaIvDrawableResourceWriter();
        var root = dictionary ? writer.system.Object(DictionarySize, "pgDictionary<gta.Drawable.gtaDrawable>") :
            writer.system.Object(DrawableSize, "gtaDrawable");
        var pages = writer.system.Allocate(0x210);
        pages.Data.AsSpan(4).Fill(0xCD);
        root.Word(4, pages.Address);
        if (dictionary)
            writer.WriteDictionary(root, drawables.OrderBy(drawable => drawable.Hash)
                .Select(drawable => (drawable.Hash, writer.WriteDrawable(drawable).Address)).ToArray());
        else
            writer.WriteDrawable(drawables[0], root);
        return writer.WriteResource();
    }

    internal Block WriteDrawable(Drawable drawable, Block? existing = null, uint inheritedShaderGroup = 0)
    {
        var block = existing ?? system.Object(DrawableSize, "gtaDrawable");
        block.Word(8, inheritedShaderGroup == 0 ? WriteShaders(drawable.Shaders).Address : inheritedShaderGroup);
        if (drawable.Skeleton is { } skeleton)
            block.Word(0x0C, WriteSkeleton(skeleton));
        block.Vector(0x10, drawable.Center);
        block.Vector(0x20, drawable.Min);
        block.Vector(0x30, drawable.Max);
        for (int i = 0; i < drawable.Lods.Length; i++)
        {
            var lod = drawable.Lods[i];
            block.Float(0x50 + i * 4, lod.Distance);
            if (lod.Models.Length == 0)
                continue;

            var collection = system.Allocate(8);
            uint[] models = lod.Models.Select(model => WriteModel(model).Address).ToArray();
            WriteCollection(collection, 0, models);
            block.Word(0x40 + i * 4, collection.Address);

            uint buckets = 0;
            foreach (var model in lod.Models)
                foreach (var geometry in model.Geometries)
                    buckets |= 1u << DrawBucket(drawable.Shaders[geometry.Material]);
            block.Word(0x60 + i * 4, buckets);
        }
        block.Float(0x70, drawable.Radius);
        WriteLights(block, 0x80, drawable.Lights);
        return block;
    }

    internal void WriteLights(Block owner, int offset, byte[] lights)
    {
        if (lights.Length == 0)
            return;
        int count = lights.Length / WftOpenFormats.LightRecordSize;
        if (count > ushort.MaxValue || lights.Length % WftOpenFormats.LightRecordSize != 0)
            throw new InvalidDataException("The GTA IV light collection has an invalid record count or size.");
        owner.Word(offset, system.Store(lights).Address);
        owner.Half(offset + 4, count);
        owner.Half(offset + 6, count);
    }

    Block WriteModel(Model model)
    {
        var block = system.Object(0x1C, "grmModel");
        int count = model.Geometries.Length;
        WriteCollection(block, 4, model.Geometries.Select(WriteGeometry).ToArray());
        var materials = system.Allocate(count * 2);
        if (model.Bounds.Length != 0)
        {
            var bounds = system.Allocate(model.Bounds.Length * 16);
            for (int i = 0; i < model.Bounds.Length; i++)
                bounds.Vector(i * 16, model.Bounds[i]);
            block.Word(0x0C, bounds.Address);
        }
        for (int i = 0; i < count; i++)
            materials.Half(i * 2, model.Geometries[i].Material);
        block.Word(0x10, materials.Address);
        if (model.SkinBoneCount != 0)
        {
            block.Data[0x14] = checked((byte)model.SkinBoneCount);
            block.Data[0x15] = 1;
            block.Data[0x19] = 1;
        }
        block.Data[0x16] = 0xCD;
        block.Half(0x17, model.Binding);
        block.Half(0x1A, count);
        return block;
    }

    uint WriteGeometry(Geometry geometry)
    {
        var block = system.Object(0x4C, "grmGeometryQB");
        int vertexCount = geometry.Vertices.Length;
        int indexCount = geometry.Indices.Length;
        bool skinned = geometry.BonePalette.Length != 0;
        int stride = skinned ? SkinVertexStride : VertexStride;
        var vertices = graphics.Allocate(vertexCount * stride);
        for (int i = 0; i < vertexCount; i++)
        {
            var vertex = geometry.Vertices[i];
            int offset = i * stride;
            vertices.Vector(offset, vertex.Position);
            offset += 12;
            if (skinned)
            {
                vertices.Word(offset, vertex.Weights);
                vertices.Word(offset + 4, vertex.BoneSlots);
                offset += 8;
            }
            vertices.Vector(offset, vertex.Normal);
            vertices.Word(offset + 12, vertex.Color);
            vertices.Float(offset + 16, vertex.Texcoord.X);
            vertices.Float(offset + 20, vertex.Texcoord.Y);
        }

        ref uint declarationAddress = ref (skinned ? ref skinVertexDeclaration : ref vertexDeclaration);
        if (declarationAddress == 0)
        {
            var declaration = system.Allocate(16);
            declaration.Word(0, skinned ? SkinVertexProfile : VertexProfile);
            declaration.Data[4] = (byte)stride;
            declaration.Data[7] = skinned ? (byte)6 : (byte)4;
            BinaryPrimitives.WriteUInt64LittleEndian(declaration.Data.AsSpan(8), VertexTypes);
            declarationAddress = declaration.Address;
        }

        var vertexBuffer = system.Object(0x40, "grcVertexBufferD3D");
        vertexBuffer.Half(4, vertexCount);
        vertexBuffer.Word(0x0C, (uint)stride);
        vertexBuffer.Word(0x10, declarationAddress);
        // The D3D buffer keeps its physical data at 0x18. The lock pointer at 0x08 is transient.
        vertexBuffer.Word(0x18, vertices.Address);

        var indices = graphics.Allocate(indexCount * 2);
        for (int i = 0; i < indexCount; i++)
            indices.Half(i * 2, geometry.Indices[i]);
        var indexBuffer = system.Object(0x30, "grcIndexBufferD3D");
        indexBuffer.Word(4, (uint)indexCount);
        indexBuffer.Word(8, indices.Address);

        block.Word(0x0C, vertexBuffer.Address);
        block.Word(0x1C, indexBuffer.Address);
        block.Word(0x2C, (uint)indexCount);
        block.Word(0x30, (uint)(indexCount / 3));
        block.Half(0x34, vertexCount);
        block.Half(0x36, 3);
        block.Half(0x3C, stride);
        if (skinned)
        {
            var palette = system.Allocate(geometry.BonePalette.Length * 2);
            for (int i = 0; i < geometry.BonePalette.Length; i++)
                palette.Half(i * 2, geometry.BonePalette[i]);
            block.Word(0x38, palette.Address);
            block.Half(0x3E, geometry.BonePalette.Length);
        }
        return block.Address;
    }

    Block WriteShaders(Shader[] shaders)
    {
        var group = system.Object(0x50, "grmShaderGroup");
        var embedded = new Dictionary<uint, (Texture Texture, Block Block)>();
        var pointers = new uint[shaders.Length];
        for (int i = 0; i < shaders.Length; i++)
        {
            var shader = shaders[i];
            uint sampler;
            if (shader.Image is { } image)
            {
                uint hash = GtaHash.JoaatUtf16(image.Name);
                if (!embedded.TryGetValue(hash, out var prior))
                {
                    prior = (image, WriteTexture(image));
                    embedded.Add(hash, prior);
                }
                else if (!prior.Texture.Name.Equals(image.Name, StringComparison.OrdinalIgnoreCase) ||
                    prior.Texture.Format != image.Format || prior.Texture.Width != image.Width || prior.Texture.Height != image.Height ||
                    prior.Texture.Levels != image.Levels || !prior.Texture.Data.AsSpan().SequenceEqual(image.Data))
                    throw new InvalidDataException($"Different IV textures use the same dictionary hash as '{image.Name}'.");

                int references = BinaryPrimitives.ReadUInt16LittleEndian(prior.Block.Data.AsSpan(0x0A)) + 1;
                prior.Block.Half(0x0A, references);
                sampler = prior.Block.Address;
            }
            else
                sampler = WriteTextureReference(shader.TextureName ?? "null").Address;
            pointers[i] = WriteShader(shader, sampler);
        }

        if (embedded.Count != 0)
        {
            var textures = system.Object(DictionarySize, "pgDictionary<Rage.Graphics.Texture.grcTexturePC>");
            WriteDictionary(textures, embedded.OrderBy(entry => entry.Key)
                .Select(entry => (entry.Key, entry.Value.Block.Address)).ToArray());
            group.Word(4, textures.Address);
        }

        WriteCollection(group, 8, pointers);
        WriteCollection(group, 0x40, Enumerable.Repeat(VertexProfile, shaders.Length).ToArray());
        WriteCollection(group, 0x48, shaders.Select(ShaderIndex).ToArray());
        return group;
    }

    uint WriteShader(Shader shader, uint sampler)
    {
        var block = system.Object(0x5C, "grmShaderFx");
        bool defaultEffect = shader.Preset == "null.sps";
        string effect = defaultEffect ? "rage_default" : "gta_default";
        var pointers = system.Allocate(6 * 4);
        var types = system.Allocate(6);
        var names = system.Allocate(6 * 4);
        int index = 0;
        if (!defaultEffect)
        {
            Parameter("globalanimuv0", 1, WriteVector(Vector4.UnitX));
            Parameter("globalanimuv1", 1, WriteVector(Vector4.UnitY));
        }
        Parameter("texturesampler", 0, sampler);
        Parameter("shadowmap_res", 1, WriteVector(new(1280, 0, 0, 0)));
        // Defaults from the GTA IV PC ShaderManager registration for these four presets.
        var matrix = system.Allocate(64);
        matrix.Vector(0, -Vector4.UnitX);
        matrix.Vector(16, Vector4.UnitX);
        matrix.Vector(32, -Vector4.UnitY);
        matrix.Vector(48, Vector4.UnitY);
        Parameter("facetmask", 4, matrix.Address);
        if (defaultEffect)
        {
            Parameter("specularfactor", 1, WriteVector(new(shader.Specular, 0, 0, 0)));
            Parameter("specularcolorfactor", 1, WriteVector(new(shader.SpecularColor, 0, 0, 0)));
        }
        Parameter("luminanceconstants", 1, WriteVector(new(0.2125f, 0.7154f, 0.0721f, 0)));

        block.Data[8] = 2;
        block.Data[9] = (byte)DrawBucket(shader);
        block.Data[0x0A] = 1;
        block.Data[0x0B] = 0xCD;
        block.Half(0x0E, (int)ShaderIndex(shader));
        block.Word(0x14, pointers.Address);
        block.Word(0x1C, (uint)index);
        block.Word(0x20, 208);
        block.Word(0x24, types.Address);
        block.Word(0x28, GtaHash.JoaatUtf16(effect));
        block.Word(0x34, names.Address);
        block.Word(0x44, WriteString(effect));
        if (!defaultEffect)
            block.Word(0x48, WriteString(shader.Preset));
        return block.Address;

        void Parameter(string name, byte type, uint address)
        {
            pointers.Word(index * 4, address);
            types.Data[index] = type;
            names.Word(index * 4, GtaHash.JoaatUtf16(name));
            index++;
        }
    }

    uint WriteVector(Vector4 value)
    {
        var block = system.Allocate(16);
        block.Vector(0, value);
        return block.Address;
    }

    static int DrawBucket(Shader shader) => shader.Preset switch { "gta_alpha.sps" => 1, "gta_decal.sps" => 2, _ => 0 };
    static uint ShaderIndex(Shader shader) => shader.Preset == "null.sps" ? 32u : 1u;

    Block WriteTextureReference(string name)
    {
        var texture = system.Object(0x1C, "grcTextureReference");
        texture.Half(0x0A, 1);
        texture.Word(0x14, WriteString(name));
        texture.Data[8] = 2;
        return texture;
    }

    Block WriteTexture(Texture image)
    {
        int stride = Texture.ComputeStride(image.Format, image.Width);
        if (!WtdTextureDictionary.IsValidTextureName(image.Name) || !WtdTextureDictionary.IsSupportedFormat(image.Format) ||
            image.SurfaceCount != 1 || image.IsCubeMap || image.Width is < 1 or > 16384 || image.Height is < 1 or > 16384 ||
            image.Levels < 1 || image.Levels > BitOperations.Log2((uint)Math.Max(image.Width, image.Height)) + 1 ||
            stride > ushort.MaxValue)
            throw new InvalidDataException($"'{image.Name}' does not have a supported GTA IV PC texture layout.");
        int length = 0;
        for (int i = 0; i < image.Levels; i++)
            length = checked(length + image.GetLevelSize(i));
        if (length != image.Data.Length)
            throw new InvalidDataException($"'{image.Name}' has a texture payload of the wrong length.");

        var texture = system.Object(0x50, "grcTexturePC");
        texture.Half(0x0A, 1);
        texture.Word(0x14, WriteString($"pack:/{image.Name}.dds"));
        texture.Half(0x1C, image.Width);
        texture.Half(0x1E, image.Height);
        texture.Word(0x20, (uint)image.Format);
        texture.Half(0x24, stride);
        texture.Data[0x27] = (byte)image.Levels;
        texture.Vector(0x28, Vector3.One);
        texture.Word(0x48, graphics.Store(image.Data).Address);
        return texture;
    }

    internal uint WriteString(string name)
    {
        if (name.Any(character => character > 0xFF))
            throw new InvalidDataException($"'{name}' cannot be stored as a GTA IV PC resource name.");
        return system.Store(Encoding.Latin1.GetBytes(name + "\0")).Address;
    }

    void WriteDictionary(Block dictionary, (uint Hash, uint Address)[] entries)
    {
        dictionary.Word(0x0C, 1);
        WriteCollection(dictionary, 0x10, entries.Select(entry => entry.Hash).ToArray());
        WriteCollection(dictionary, 0x18, entries.Select(entry => entry.Address).ToArray());
    }

    void WriteCollection(Block block, int offset, uint[] entries)
    {
        if (entries.Length == 0)
            return;
        var data = system.Allocate(entries.Length * 4);
        for (int i = 0; i < entries.Length; i++)
            data.Word(i * 4, entries[i]);
        block.Word(offset, data.Address);
        block.Half(offset + 4, entries.Length);
        block.Half(offset + 6, entries.Length);
    }

    internal byte[] WriteResource(uint resourceType = GtaIvDrawableDictionary.ResourceType)
    {
        using var output = new MemoryStream();
        Span<byte> header = stackalloc byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(header, Rsc5Resource.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], resourceType);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..], 0xC0000000 | system.Flags | (graphics.Flags << 15));
        output.Write(header);
        using (var compressed = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            system.Write(compressed);
            graphics.Write(compressed);
        }
        return output.ToArray();
    }

    internal sealed class Segment(uint address)
    {
        readonly List<Block> blocks = [];
        int end;
        int Unit
        {
            get
            {
                int unit = 256;
                while (Align(end, unit) / unit > 0x7FF)
                    unit <<= 1;
                return unit;
            }
        }
        public uint Flags => (uint)(Align(end, Unit) / Unit | ((BitOperations.Log2((uint)Unit) - 8) << 11));

        public Block Allocate(int length) => Store(new byte[length]);

        public Block Store(byte[] data)
        {
            int offset = Align(end, 16);
            end = checked(offset + data.Length);
            if (end > 0x10000000)
                throw new InvalidDataException("The IV drawable exceeds the RSC5 segment address space.");
            var block = new Block(address + (uint)offset, data);
            blocks.Add(block);
            return block;
        }

        public Block Object(int length, string type)
        {
            var block = Allocate(length);
            block.Word(0, GtaHash.JoaatUtf16(type));
            return block;
        }

        public void Write(Stream stream)
        {
            int offset = 0;
            byte[] padding = new byte[Unit];
            foreach (var block in blocks)
            {
                int start = (int)(block.Address - address);
                stream.Write(padding.AsSpan(0, start - offset));
                stream.Write(block.Data);
                offset = start + block.Data.Length;
            }
            stream.Write(padding.AsSpan(0, Align(offset, Unit) - offset));
        }

        static int Align(int size, int unit) => (size + unit - 1) & -unit;
    }

    internal sealed record Block(uint Address, byte[] Data)
    {
        public void Word(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(Data.AsSpan(offset), value);
        public void Half(int offset, int value) => BinaryPrimitives.WriteUInt16LittleEndian(Data.AsSpan(offset), checked((ushort)value));
        public void Float(int offset, float value) => Word(offset, BitConverter.SingleToUInt32Bits(value));
        public void Vector(int offset, Vector3 value)
        {
            Float(offset, value.X);
            Float(offset + 4, value.Y);
            Float(offset + 8, value.Z);
        }
        public void Vector(int offset, Vector4 value)
        {
            Vector(offset, new Vector3(value.X, value.Y, value.Z));
            Float(offset + 12, value.W);
        }
    }
}
