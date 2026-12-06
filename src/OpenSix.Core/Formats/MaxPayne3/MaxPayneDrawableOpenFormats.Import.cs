using System.Globalization;
using System.Numerics;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Imaging;
using static OpenSix.Core.Formats.GtaIv.GtaIvDrawableImportText;

namespace OpenSix.Core.Formats.MaxPayne3;

public static partial class MaxPayneDrawableOpenFormats
{
    public static byte[] Import(string descriptorPath) => Import(descriptorPath, null);

    public static byte[] Import(string descriptorPath, Func<Stream, TextureImageFormat, TexturePixels>? readImage)
    {
        descriptorPath = ValidatePath(descriptorPath);
        return Path.GetExtension(descriptorPath).Equals(".odd", StringComparison.OrdinalIgnoreCase)
            ? MaxPayneStaticDrawableWriter.WriteDictionary(ReadDictionary(descriptorPath, readImage))
            : MaxPayneStaticDrawableWriter.Write(ReadDrawable(descriptorPath, readImage));
    }

    static DictionaryEntry[] ReadDictionary(string descriptorPath, Func<Stream, TextureImageFormat, TexturePixels>? readImage)
    {
        string directory = Path.GetDirectoryName(descriptorPath)!;
        var references = ReadNodes(descriptorPath, Version, allowEmpty: true);
        if (references.Count > ushort.MaxValue)
            throw new InvalidDataException("A Max Payne 3 ODD cannot contain more than 65,535 drawables.");
        var entries = new DictionaryEntry[references.Count];
        var keys = new HashSet<uint>();
        for (int index = 0; index < entries.Length; index++)
        {
            var reference = references[index];
            if (reference.Tokens is not [var path] || reference.Body != null)
                throw new InvalidDataException($"'{reference.Text}' must be a single ODR filename.");
            string child = OtdFile.ResolveSibling(directory, path, ".odr");
            string name = Path.GetFileNameWithoutExtension(child);
            OtdFile.ValidateExportName(name);
            uint hash = GtaHash.JoaatUtf16(name);
            if (name.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
                !uint.TryParse(name.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out hash))
                throw new InvalidDataException($"Invalid Max Payne 3 drawable dictionary key '{name}'.");
            if (!keys.Add(hash))
                throw new InvalidDataException($"The Max Payne 3 ODD repeats drawable key 0x{hash:X8}.");
            entries[index] = new DictionaryEntry(hash, ReadDrawable(child, readImage));
        }
        return entries;
    }

    static StaticModel ReadDrawable(string descriptorPath, Func<Stream, TextureImageFormat, TexturePixels>? readImage)
    {
        string directory = Path.GetDirectoryName(descriptorPath)!;
        var properties = Properties(ReadNodes(descriptorPath, Version), "Shaders", "Skeleton", "LodGroup", "Light");
        string skeletonPath = Value(Require(properties, "Skeleton"));
        var skeleton = skeletonPath.Equals("null", StringComparison.OrdinalIgnoreCase) ? null :
            MaxPayneSkeletonOpenFormats.Read(OtdFile.ResolveSibling(directory, skeletonPath, ".skel"));
        var lights = ReadLights(Require(properties, "Light"), directory);

        var shaderNodes = RequiredBlock(properties, "Shaders");
        if (shaderNodes.Count is 0 or > ushort.MaxValue)
            throw new InvalidDataException("A Max Payne 3 ODR requires a nonempty shader block.");
        var textures = new Dictionary<uint, (string Path, Texture Texture)>();
        var shaders = shaderNodes.Select(node => ReadMaterial(node, directory, textures, readImage)).ToArray();
        var group = Properties(RequiredBlock(properties, "LodGroup"), "Center", "AABBMin", "AABBMax", "Radius",
            "High", "Med", "Low", "Vlow");
        var levels = Levels.Select(name => ReadLevel(Require(group, name), directory, shaders.Length, skeleton?.Bones.Length ?? 0)).ToArray();
        if (levels.All(level => level.Meshes.Length == 0))
            throw new InvalidDataException("A Max Payne 3 ODR must contain at least one mesh.");

        return new StaticModel(ReadVector4(Require(group, "Center")), ReadVector4(Require(group, "AABBMin")),
            ReadVector4(Require(group, "AABBMax")), ParseFloat(Value(Require(group, "Radius"))), shaders, levels, skeleton, lights);
    }

    static Material ReadMaterial(Node node, string folder, Dictionary<uint, (string Path, Texture Texture)> textures,
        Func<Stream, TextureImageFormat, TexturePixels>? readImage)
    {
        string? preset = Presets.FirstOrDefault(name => name.Equals(node.Name, StringComparison.OrdinalIgnoreCase));
        if (preset == null || node.Tokens.Length != 1)
            throw new NotSupportedException($"Max Payne 3 ODR import does not support shader '{node.Text}'.");
        var properties = Properties(node.Block, "DiffuseSampler", "AmbientLightingParams", "globalAnimUV1", "globalAnimUV0");
        string? texture = Value(Require(properties, "DiffuseSampler"));
        Texture? embedded = null;
        if (texture.Equals("*NULL*", StringComparison.OrdinalIgnoreCase))
            texture = null;
        else if (Path.GetExtension(texture).Equals(".otx", StringComparison.OrdinalIgnoreCase))
        {
            string source = OtdFile.ResolveSibling(folder, texture, ".otx");
            string name = Path.GetFileNameWithoutExtension(source);
            OtdFile.ValidateExportName(name);
            uint hash = GtaHash.JoaatUtf16(name);
            if (!textures.TryGetValue(hash, out var existing))
            {
                embedded = MaxPayneWtdOpenFormats.ReadTexture(source, name, readImage);
                MaxPayneTextureDictionaryWriter.ValidateTexture(embedded);
                textures.Add(hash, (source, embedded));
            }
            else
            {
                if (!source.Equals(existing.Path, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    throw new InvalidDataException($"The Max Payne 3 drawable uses different OTX files for texture hash 0x{hash:X8}.");
                embedded = existing.Texture;
            }
            texture = null;
        }
        else
        {
            OtdFile.ValidateExportName(texture);
            if (Path.GetExtension(texture).Length != 0)
                throw new NotSupportedException("A Max Payne 3 diffuse sampler requires a texture name or an OTX sidecar.");
        }
        var values = Parameters.Select(parameter => properties.TryGetValue(parameter.Name, out var vector)
            ? ReadVector3(vector) : parameter.Default).ToArray();
        return new Material(preset, texture, values, embedded);
    }

    static Level ReadLevel(Node node, string directory, int shaders, int bones)
    {
        string[] tokens = node.Tokens;
        if (tokens.Length != 2)
            throw new InvalidDataException($"'{node.Text}' requires one LOD distance.");
        var meshes = node.Body ?? [];
        if (meshes.Count > ushort.MaxValue)
            throw new InvalidDataException("A Max Payne 3 drawable LOD has too many mesh references.");
        return new Level(ParseFloat(tokens[1]), meshes.Select(mesh => ReadMesh(mesh, directory, shaders, bones)).ToArray());
    }

    static Mesh ReadMesh(Node mesh, string directory, int shaders, int bones)
    {
        var words = mesh.Tokens;
        if (words.Length != 2 || mesh.Body != null)
            throw new InvalidDataException($"'{mesh.Text}' requires a mesh path and its binding value.");
        ushort binding = ParseUshort(words[1], ushort.MaxValue);
        string path = OtdFile.ResolveSibling(directory, words[0], ".mesh");
        var fields = Properties(ReadNodes(path, MeshVersion), "Locked", "Skinned", "Bounds", "Geometries");
        RequireLiteral(Require(fields, "Locked"), "False");
        if (!bool.TryParse(Value(Require(fields, "Skinned")), out bool skinned))
            throw new InvalidDataException("Skinned requires a True or False value.");
        if (skinned && bones == 0)
            throw new InvalidDataException("A skinned Max Payne 3 OpenFormats mesh requires a skeleton.");

        var geometryNodes = RequiredBlock(fields, "Geometries");
        if (geometryNodes.Count is 0 or > ushort.MaxValue)
            throw new InvalidDataException("A Max Payne 3 mesh requires a supported number of geometries.");
        var geometry = geometryNodes.Select(part => ReadPart(part, shaders, skinned ? bones : 0)).ToArray();
        var boxes = RequiredBlock(fields, "Bounds");
        if (boxes.Count != geometry.Length + 1)
            throw new InvalidDataException("The mesh must provide its combined bounds and one bounds record per geometry.");
        return new Mesh(binding, boxes.Select(ReadBox).ToArray(), geometry, skinned);
    }

    static Bounds ReadBox(Node node)
    {
        if (!node.Text.Equals("Aabb", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Unsupported Max Payne 3 mesh bounds '{node.Text}'.");
        var properties = Properties(node.Block, "Min", "Max");
        return new Bounds(ReadVector3(Require(properties, "Min")), ReadVector3(Require(properties, "Max")));
    }

    static Part ReadPart(Node part, int shaders, int bones)
    {
        if (!part.Text.Equals("Geometry", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Unsupported Max Payne 3 geometry block '{part.Text}'.");
        var fields = Properties(part.Block, "ShaderIndex", "AlignedVertexFormat", "Indices", "Vertices");
        ushort shader = ParseUshort(Value(Require(fields, "ShaderIndex")), shaders - 1);
        if (!bool.TryParse(Value(Require(fields, "AlignedVertexFormat")), out bool aligned))
            throw new InvalidDataException("AlignedVertexFormat requires a True or False value.");
        if (aligned && bones > 0)
            throw new NotSupportedException("Max Payne 3 skinned ODR import supports the packed vertex declaration.");
        var layout = bones > 0 ? SkinnedLayout : aligned ? AlignedLayout : PackedLayout;
        var palette = bones == 0 ? null : new List<ushort>();
        var vertexNode = Require(fields, "Vertices");
        int count = Count(vertexNode, 1, ushort.MaxValue);
        if (vertexNode.Block.Count != count)
            throw new InvalidDataException("The Max Payne 3 mesh vertex count does not match its rows.");
        var vertices = vertexNode.Block.Select(vertex => ReadVertex(vertex, layout, bones, palette)).ToArray();
        var indexNode = Require(fields, "Indices");
        int indexCount = Count(indexNode, 3, int.MaxValue / 2);
        if (indexCount % 3 != 0 || indexNode.Block.Any(row => row.Body != null))
            throw new InvalidDataException("A Max Payne 3 mesh requires complete triangles.");
        var indices = indexNode.Block.SelectMany(row => row.Tokens).Select(index => ParseUshort(index, count - 1)).ToArray();
        if (indices.Length != indexCount)
            throw new InvalidDataException("The Max Payne 3 mesh index count does not match its rows.");
        return new Part(shader, layout, vertices, indices, palette?.ToArray());
    }

    static Vertex ReadVertex(Node vertex, VertexLayout layout, int boneCount, List<ushort>? palette)
    {
        string[][] fields = vertex.Text.Split('/').Select(field => field.Split((char[]?)null,
            StringSplitOptions.RemoveEmptyEntries)).ToArray();
        int normal = layout.Skinned ? 3 : 1;
        int color = layout.Skinned ? 4 : layout.Aligned ? 3 : 2;
        int uv = layout.Skinned ? 5 : layout.Aligned ? 2 : 3;
        int vectorWidth = layout.Aligned ? 4 : 3;
        int uvWidth = layout.Aligned ? 4 : 2;
        if (vertex.Body != null || fields.Length != (layout.Skinned ? 6 : 4) ||
            fields[color].Length != 4 || fields[uv].Length != uvWidth ||
            fields[0].Length != vectorWidth || fields[normal].Length != vectorWidth)
            throw new InvalidDataException("A Max Payne 3 mesh vertex does not match the selected vertex declaration.");
        uint rgba = 0;
        for (int i = 0; i < 4; i++)
            rgba |= (uint)ParseUshort(fields[color][i], 255) << (i * 8);
        var (weights, slots) = layout.Skinned ? ReadInfluences(fields[1], fields[2], boneCount, palette!) : (0u, 0u);
        return new Vertex(ParseVertexVector(fields[0]), ParseVertexVector(fields[normal]), rgba, ParseVertexVector(fields[uv]), weights, slots);
    }

    static (uint Weights, uint Slots) ReadInfluences(string[] weights, string[] indices, int boneCount, List<ushort> palette)
    {
        if (weights.Length != 4 || indices.Length != 4)
            throw new InvalidDataException("A Max Payne 3 skinned vertex requires four weights and four bone indices.");
        bool unbound = ParseUshort(indices[0], ushort.MaxValue) == byte.MaxValue;
        uint packedWeights = 0, slots = 0;
        for (int i = 0; i < 4; i++)
        {
            float weight = ParseFloat(weights[i]);
            if (weight is < 0 or > 1)
                throw new InvalidDataException("A Max Payne 3 vertex weight must be between zero and one.");
            packedWeights |= (uint)Math.Round(weight * 255d) << (i * 8);
            ushort bone = ParseUshort(indices[i], unbound ? byte.MaxValue : boneCount - 1);
            int slot = unbound ? bone : palette.IndexOf(bone);
            if (slot < 0)
            {
                if (palette.Count >= MaxBonesPerGeometry)
                    throw new InvalidDataException("A Max Payne 3 OpenFormats geometry can use up to 40 bones.");
                slot = palette.Count;
                palette.Add(bone);
            }
            slots |= (uint)slot << (i * 8);
        }
        return (packedWeights, slots);
    }

    static Vector4 ParseVertexVector(string[] values) => new(ParseFloat(values[0]), ParseFloat(values[1]),
        values.Length > 2 ? ParseFloat(values[2]) : 0, values.Length > 3 ? ParseFloat(values[3]) : 0);

    static Vector4 ReadVector4(Node node)
    {
        var values = node.Tokens[1..];
        if (node.Body != null || values.Length is not (3 or 4))
            throw new InvalidDataException($"'{node.Text}' requires a vector.");
        return new Vector4(ParseFloat(values[0]), ParseFloat(values[1]), ParseFloat(values[2]),
            values.Length == 4 ? ParseFloat(values[3]) : 0);
    }

    static Vector3 ReadVector3(string[] values, string name)
    {
        if (values.Length != 3)
            throw new InvalidDataException($"'{name}' requires three coordinates.");
        return new Vector3(ParseFloat(values[0]), ParseFloat(values[1]), ParseFloat(values[2]));
    }

    static Vector3 ReadVector3(Node node) => node.Body == null ? ReadVector3(node.Tokens[1..], node.Text) :
        throw new InvalidDataException($"'{node.Text}' requires three coordinates.");

    static List<Node> RequiredBlock(Dictionary<string, Node> properties, string name)
    {
        var node = Require(properties, name);
        if (node.Tokens.Length != 1)
            throw new InvalidDataException($"'{node.Text}' contains unexpected block values.");
        return node.Block;
    }

    static string Value(Node node) => node.Tokens is [_, var value] && node.Body == null ? value :
        throw new InvalidDataException($"'{node.Text}' requires one value.");

    static void RequireLiteral(Node node, string literal)
    {
        if (!Value(node).Equals(literal, StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException($"This static Max Payne 3 converter requires '{node.Name} {literal}'.");
    }

    static ushort ParseUshort(string value, int maximum) =>
        ushort.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out ushort parsed) && parsed <= maximum ? parsed :
            throw new InvalidDataException($"Invalid Max Payne 3 mesh number '{value}'.");
}
