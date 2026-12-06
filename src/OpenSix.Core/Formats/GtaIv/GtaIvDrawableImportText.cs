using System.Globalization;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Formats.GtaIv;

internal static class GtaIvDrawableImportText
{
    internal sealed record Drawable(uint Hash, Vector4 Center, Vector4 Min, Vector4 Max, float Radius,
        Shader[] Shaders, Lod[] Lods)
    {
        public GtaIvSkeletonImport.Skeleton? Skeleton { get; init; }
        public byte[] Lights { get; init; } = [];
    }
    internal sealed record Shader(string Preset, string? TextureName, Texture? Image, float Specular, float SpecularColor);
    internal sealed record Lod(float Distance, Model[] Models);
    internal sealed record Model(ushort Binding, Vector4[] Bounds, Geometry[] Geometries)
    {
        public int SkinBoneCount { get; init; }
    }
    internal sealed record Geometry(ushort Material, Vertex[] Vertices, ushort[] Indices)
    {
        public ushort[] BonePalette { get; init; } = [];
    }
    internal readonly record struct Vertex(Vector3 Position, Vector3 Normal, uint Color, Vector2 Texcoord,
        uint Weights = 0, uint BoneSlots = 0);

    internal sealed record Node(string Text, List<Node>? Body)
    {
        public string[] Tokens => Split(Text);
        public string Name => Tokens[0];
        public List<Node> Block => Body ?? throw new InvalidDataException($"'{Text}' requires a block.");
    }

    public static IReadOnlyList<Drawable> Read(string descriptorPath, bool dictionary,
        Func<Stream, TextureImageFormat, TexturePixels>? readImage)
    {
        string directory = Path.GetDirectoryName(descriptorPath)!;
        var lines = ReadNodes(descriptorPath, "Version 110 12", allowEmpty: dictionary);
        if (!dictionary)
            return [ReadDrawable(0, lines, directory, readImage, allowLights: true)];

        if (lines.Count > ushort.MaxValue)
            throw new InvalidDataException("An IV drawable dictionary cannot contain more than 65,535 drawables.");
        var entries = new List<Drawable>();
        var hashes = new HashSet<uint>();
        foreach (var line in lines)
        {
            var tokens = line.Tokens;
            if (tokens.Length != 2 || !line.Name.Equals("gtaDrawable", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("An IV ODD requires inline gtaDrawable blocks.");
            OtdFile.ValidateExportName(tokens[1]);
            uint hash = GtaHash.JoaatUtf16(tokens[1]);
            if (tokens[1].StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
                !uint.TryParse(tokens[1].AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out hash))
                throw new InvalidDataException($"Invalid IV drawable dictionary hash '{tokens[1]}'.");
            if (!hashes.Add(hash))
                throw new InvalidDataException($"Duplicate IV drawable dictionary hash 0x{hash:X8}.");
            entries.Add(ReadDrawable(hash, line.Block, directory, readImage, allowLights: true));
        }
        return entries;
    }

    internal static Drawable ReadDrawable(uint hash, List<Node> lines, string directory,
        Func<Stream, TextureImageFormat, TexturePixels>? readImage, Shader[]? inheritedShaders = null,
        GtaIvSkeletonImport.Skeleton? inheritedSkeleton = null, bool allowLights = false)
    {
        var parameters = Properties(lines, "shadinggroup", "lodgroup", "skel", "light");
        byte[] lights = [];
        if (parameters.TryGetValue("light", out var light))
        {
            if (!allowLights)
                throw new InvalidDataException("OFT drawable sections use the fragment's top-level light collection.");
            lights = WftOpenFormats.ReadLightSidecar(light, directory);
        }
        GtaIvSkeletonImport.Skeleton? skeleton = parameters.TryGetValue("skel", out var sidecar)
            ? GtaIvSkeletonImport.Read(OtdFile.ResolveSibling(directory, Values(sidecar, 2)[1], ".skel"))
            : null;
        var shaders = parameters.TryGetValue("shadinggroup", out var shading)
            ? ReadShaders(shading.Block, directory, readImage)
            : inheritedShaders ?? throw new InvalidDataException("The IV openFormats block is missing 'shadinggroup'.");
        var lod = Properties(Require(parameters, "lodgroup").Block, "high", "med", "low", "vlow", "center", "AABBMin", "AABBMax", "radius");
        int boneCount = (skeleton ?? inheritedSkeleton)?.Bones.Length ?? 0;
        var models = new[] { "high", "med", "low", "vlow" }
            .Select(name => ReadLod(Require(lod, name), directory, shaders.Length, boneCount)).ToArray();
        if (models.All(level => level.Models.Length == 0))
            throw new InvalidDataException("An IV drawable must have at least one model.");

        return new Drawable(hash, ReadVector(Require(lod, "center"), 1), ReadVector(Require(lod, "AABBMin"), 1),
            ReadVector(Require(lod, "AABBMax"), 1), ReadNumber(Require(lod, "radius"), 1), shaders, models)
            { Skeleton = skeleton, Lights = lights };
    }

    static Shader[] ReadShaders(List<Node> lines, string directory, Func<Stream, TextureImageFormat, TexturePixels>? readImage)
    {
        var node = Require(Properties(lines, "Shaders"), "Shaders");
        int count = Count(node, 0, ushort.MaxValue);
        var entries = node.Body ?? [];
        if (entries.Count != count)
            throw new InvalidDataException("The IV drawable shader count does not match its entries.");
        var shaders = new Shader[count];
        for (int i = 0; i < shaders.Length; i++)
        {
            var tokens = entries[i].Tokens;
            string preset = tokens[0].ToLowerInvariant();
            int parameters = preset switch
            {
                "gta_default.sps" or "gta_alpha.sps" or "gta_decal.sps" => 1,
                "null.sps" => 3,
                _ => throw new NotSupportedException($"IV drawable import does not support shader '{tokens[0]}'."),
            };
            if (entries[i].Body != null || tokens.Length != parameters + 1)
                throw new InvalidDataException($"Shader '{preset}' has an invalid set of parameters.");
            var (texture, image) = ReadImage(tokens[1], directory, readImage);
            float specular = parameters == 3 ? ParseFloat(tokens[2]) : 0;
            float specularColor = parameters == 3 ? ParseFloat(tokens[3]) : 0;
            shaders[i] = new Shader(preset, texture, image, specular, specularColor);
        }
        return shaders;
    }

    static (string? Name, Texture? Image) ReadImage(string file, string directory,
        Func<Stream, TextureImageFormat, TexturePixels>? readImage)
    {
        if (file.Equals("null", StringComparison.OrdinalIgnoreCase))
            return (null, null);
        string extension = Path.GetExtension(file).ToLowerInvariant();
        if (extension.Length == 0)
        {
            OtdFile.ValidateExportName(file);
            return (file, null);
        }
        var imageFormat = extension switch
        {
            ".dds" => TextureImageFormat.Dds,
            ".png" => TextureImageFormat.Png,
            ".bmp" => TextureImageFormat.Bmp,
            ".jpg" or ".jpeg" => TextureImageFormat.Jpeg,
            _ => throw new NotSupportedException($"Unsupported IV drawable texture image '{file}'."),
        };
        string path = OtdFile.ResolveSibling(directory, file, extension);
        string name = Path.GetFileNameWithoutExtension(path);
        OtdFile.ValidateExportName(name);
        if (imageFormat == TextureImageFormat.Dds)
            return (name, DdsReader.ReadLegacyPc(File.ReadAllBytes(path), name));
        if (readImage == null)
            throw new NotSupportedException($"This tool cannot read {extension} images in an IV drawable bundle.");
        using var input = File.OpenRead(path);
        var image = readImage(input, imageFormat);
        int levels = BitOperations.Log2((uint)Math.Max(image.Width, image.Height)) + 1;
        return (name, TextureEncoder.Encode(name, image.Width, image.Height, image.Bgra, TextureFormat.A8R8G8B8, levels));
    }

    static Lod ReadLod(Node node, string directory, int shaders, int boneCount)
    {
        var tokens = node.Tokens;
        if (node.Body != null || tokens.Length < 3)
            throw new InvalidDataException($"Invalid IV LOD record '{node.Text}'.");
        float distance = ParseFloat(tokens[^1]);
        if (tokens.Length == 3 && tokens[1].Equals("none", StringComparison.OrdinalIgnoreCase))
            return new Lod(distance, []);
        int count = ParseInt(tokens[1], 1, ushort.MaxValue);
        if (tokens.Length != 2 * count + 3)
            throw new InvalidDataException("The IV LOD model count does not match its sidecars.");
        var models = new Model[count];
        for (int i = 0; i < count; i++)
            models[i] = ReadModel(OtdFile.ResolveSibling(directory, tokens[2 + 2 * i], ".mesh"),
                (ushort)ParseInt(tokens[3 + 2 * i], 0, ushort.MaxValue), shaders, boneCount);
        return new Lod(distance, models);
    }

    static Model ReadModel(string path, ushort binding, int shaders, int boneCount)
    {
        var sections = ReadNodes(path, "Version 11 13");
        var properties = Properties(sections.Where(node => !node.Name.Equals("Mtl", StringComparison.OrdinalIgnoreCase)), "Skinned", "Bounds");
        bool skinned = ParseInt(Values(Require(properties, "Skinned"), 2)[1], 0, 1) != 0;
        var materials = sections.Where(node => node.Name.Equals("Mtl", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (materials.Length is < 1 or > ushort.MaxValue || shaders == 0)
            throw new InvalidDataException("An IV mesh requires geometry and a drawable shader group.");
        if (skinned)
        {
            if (boneCount is < 1 or > byte.MaxValue)
                throw new NotSupportedException("Skinned IV meshes require a skeleton with 1 to 255 bones.");
            if (properties.ContainsKey("Bounds"))
                throw new InvalidDataException("An IV skinned mesh omits the static Bounds records.");
            return new Model(binding, [], materials.Select(material => ReadGeometry(material, shaders, boneCount)).ToArray())
                { SkinBoneCount = boneCount };
        }

        var bounds = Require(properties, "Bounds");
        int count = Count(bounds, 1, ushort.MaxValue + 1);
        if (count != (materials.Length > 1 ? materials.Length + 1 : 1) || bounds.Block.Count != count)
            throw new InvalidDataException("The IV mesh bounding records do not match its geometries.");

        return new Model(binding, bounds.Block.Select(ReadMeshBound).ToArray(),
            materials.Select(material => ReadGeometry(material, shaders, 0)).ToArray());
    }

    static Geometry ReadGeometry(Node material, int shaders, int boneCount)
    {
        int shader = Count(material, 0, shaders - 1);
        var primitive = Require(Properties(material.Block, "Prim"), "Prim");
        if (Count(primitive, 0, 3) != 0)
            throw new NotSupportedException("IV drawable import supports the primary triangle stream.");
        var data = Properties(primitive.Block, "Idx", "Verts");
        var vertices = Require(data, "Verts");
        int vertexCount = Count(vertices, 1, ushort.MaxValue);
        if (vertices.Block.Count != vertexCount)
            throw new InvalidDataException("The IV mesh vertex count does not match its data.");

        var indices = Require(data, "Idx");
        int indexCount = Count(indices, 3, 16_777_216);
        if (indexCount % 3 != 0 || indices.Block.Any(row => row.Body != null) || indices.Block.Sum(row => (long)row.Tokens.Length) != indexCount)
            throw new InvalidDataException("The IV mesh requires complete triangle lists.");

        var boneSlots = new Dictionary<ushort, byte>();
        var buffer = vertices.Block.Select(vertex => ReadVertex(vertex, boneCount, boneSlots)).ToArray();
        return new Geometry((ushort)shader, buffer, indices.Block.SelectMany(row => row.Tokens)
            .Select(token => (ushort)ParseInt(token, 0, vertexCount - 1)).ToArray())
            { BonePalette = boneSlots.OrderBy(slot => slot.Value).Select(slot => slot.Key).ToArray() };
    }

    static Vertex ReadVertex(Node row, int boneCount, Dictionary<ushort, byte> boneSlots)
    {
        bool skinned = boneCount != 0;
        var fields = row.Text.Split('/');
        if (row.Body != null || fields.Length != (skinned ? 8 : 10))
            throw new InvalidDataException("An IV mesh vertex has the wrong number of fields.");
        var position = Split(fields[0]);
        var normal = Split(fields[1]);
        var color = Split(fields[skinned ? 4 : 2]);
        var uv = Split(fields[skinned ? 6 : 4]);
        if (position.Length != 3 || normal.Length != 3 || color.Length != 4 || uv.Length != 2 ||
            !HasZeroComponents(fields[skinned ? 5 : 3], 4) || fields.Skip(skinned ? 7 : 5).Any(field => !HasZeroComponents(field, 2)))
            throw new NotSupportedException("The supported IV shader layout has position, normal, color and one UV set.");

        uint rgba = (uint)(ParseInt(color[3], 0, 255) << 24 | ParseInt(color[0], 0, 255) << 16 |
            ParseInt(color[1], 0, 255) << 8 | ParseInt(color[2], 0, 255));
        var vertex = new Vertex(new Vector3(ParseFloat(position[0]), ParseFloat(position[1]), ParseFloat(position[2])),
            new Vector3(ParseFloat(normal[0]), ParseFloat(normal[1]), ParseFloat(normal[2])), rgba, new Vector2(ParseFloat(uv[0]), ParseFloat(uv[1])));
        if (!skinned)
            return vertex;

        var weights = Split(fields[2]);
        var bones = Split(fields[3]);
        if (weights.Length != 4 || bones.Length != 4)
            throw new InvalidDataException("An IV skinned vertex requires four weights and four bone indices.");
        uint encodedWeights = 0, encodedSlots = 0;
        for (int i = 0; i < 4; i++)
        {
            float weight = ParseFloat(weights[i]);
            if (weight is < 0 or > 1)
                throw new InvalidDataException("An IV skin weight must be between zero and one.");
            ushort bone = (ushort)ParseInt(bones[i], 0, boneCount - 1);
            if (!boneSlots.TryGetValue(bone, out byte slot))
            {
                slot = (byte)boneSlots.Count;
                boneSlots.Add(bone, slot);
            }
            encodedWeights |= (uint)MathF.Round(weight * 255) << (i * 8);
            encodedSlots |= (uint)slot << (i * 8);
        }
        return vertex with { Weights = encodedWeights, BoneSlots = encodedSlots };
    }

    static Vector4 ReadMeshBound(Node node)
    {
        var tokens = node.Tokens;
        if (node.Body != null || tokens.Length is < 3 or > 4)
            throw new InvalidDataException("An IV mesh bound has an invalid set of coordinates.");
        return new Vector4(ParseFloat(tokens[0]), ParseFloat(tokens[1]), ParseFloat(tokens[2]),
            tokens.Length == 4 ? ParseFloat(tokens[3]) : BitConverter.UInt32BitsToSingle(GtaIvSkeletonImport.PaddedFloat));
    }

    static bool HasZeroComponents(string field, int count)
    {
        string[] tokens = Split(field);
        return tokens.Length == count && tokens.All(value => ParseFloat(value) == 0);
    }

    internal static List<Node> ReadNodes(string path, string version, bool allowEmpty = false, int maxDepth = 8)
    {
        var lines = OtdFile.ReadBlock(path, version, allowEmpty);
        int index = 0;
        var result = Read(0);
        if (index != lines.Count)
            throw new InvalidDataException($"An unexpected closing brace appears in '{Path.GetFileName(path)}'.");
        return result;

        List<Node> Read(int depth)
        {
            if (depth > maxDepth)
                throw new InvalidDataException("An IV openFormats block is nested too deeply.");
            var nodes = new List<Node>();
            while (index < lines.Count && lines[index] != "}")
            {
                string label = lines[index++];
                if (label == "{")
                    throw new InvalidDataException("An IV openFormats block requires a label.");
                List<Node>? children = null;
                if (index < lines.Count && lines[index] == "{")
                {
                    index++;
                    children = Read(depth + 1);
                    if (index == lines.Count)
                        throw new InvalidDataException("An IV openFormats block has no closing brace.");
                    index++;
                }
                nodes.Add(new Node(label, children));
            }
            return nodes;
        }
    }

    internal static Dictionary<string, Node> Properties(IEnumerable<Node> lines, params string[] names)
    {
        var result = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
            if (!names.Contains(line.Name, StringComparer.OrdinalIgnoreCase) || !result.TryAdd(line.Name, line))
                throw new InvalidDataException($"Unknown or duplicate IV openFormats property '{line.Name}'.");
        return result;
    }

    internal static Node Require(Dictionary<string, Node> nodes, string name) => nodes.TryGetValue(name, out var node) ? node :
        throw new InvalidDataException($"The IV openFormats block is missing '{name}'.");

    static Vector4 ReadVector(Node node, int offset)
    {
        var tokens = node.Tokens;
        if (node.Body != null || tokens.Length < offset + 3 || tokens.Length > offset + 4)
            throw new InvalidDataException($"Unexpected IV openFormats vector in '{node.Text}'.");
        return new Vector4(ParseFloat(tokens[offset]), ParseFloat(tokens[offset + 1]), ParseFloat(tokens[offset + 2]),
            tokens.Length == offset + 4 ? ParseFloat(tokens[offset + 3]) : BitConverter.UInt32BitsToSingle(GtaIvSkeletonImport.PaddedFloat));
    }

    static float ReadNumber(Node node, int offset) => ParseFloat(Values(node, offset + 1)[offset]);

    static string[] Values(Node node, int count)
    {
        var tokens = node.Tokens;
        if (node.Body != null || tokens.Length != count)
            throw new InvalidDataException($"Unexpected IV openFormats values in '{node.Text}'.");
        return tokens;
    }

    internal static int Count(Node node, int minimum, int maximum)
    {
        var tokens = node.Tokens;
        if (tokens.Length != 2)
            throw new InvalidDataException($"Expected one value in '{node.Text}'.");
        return ParseInt(tokens[1], minimum, maximum);
    }

    static int ParseInt(string text, int minimum, int maximum) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) && value >= minimum && value <= maximum ? value :
            throw new InvalidDataException($"Invalid IV openFormats integer '{text}'.");

    internal static float ParseFloat(string text) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && float.IsFinite(value) ? value :
            throw new InvalidDataException($"Invalid IV openFormats number '{text}'.");

    static string[] Split(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
}
