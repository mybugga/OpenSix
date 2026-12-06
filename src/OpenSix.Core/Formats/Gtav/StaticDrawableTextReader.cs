using System.Globalization;
using System.Numerics;
using OpenSix.Core.Hashing;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Formats.Gtav;

internal static class StaticDrawableTextReader
{
    static readonly string[] LodNames = ["High", "Med", "Low", "Vlow"];
    const string Version = "Version 165 32";

    public static StaticDrawable Read(string path, string? bundleRoot = null,
        Func<Stream, TextureImageFormat, TexturePixels>? readImage = null)
    {
        var (file, root) = OpenBundle(path, bundleRoot, ".odr");
        return ReadDrawable(file, root, readImage);
    }

    public static IReadOnlyList<StaticDrawableEntry> ReadDictionary(string path, string? bundleRoot = null,
        Func<Stream, TextureImageFormat, TexturePixels>? readImage = null)
    {
        var (file, root) = OpenBundle(path, bundleRoot, ".odd");
        var document = new TextDocument(file);
        if (document.Body.Count > ushort.MaxValue)
            throw document.Error(1, "The dictionary contains too many drawables.");

        var entries = new List<StaticDrawableEntry>(document.Body.Count);
        var seen = new HashSet<uint>();
        foreach (var node in document.Body)
        {
            string reference = document.Scalar(node, 1)[0];
            string drawable = ResolveReference(document, node, root, reference, ".odr");
            string name = Path.GetFileNameWithoutExtension(drawable);
            uint hash = GtaHash.Joaat(name);
            if (name.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
                !uint.TryParse(name.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out hash))
                throw document.Error(node.Line, $"Invalid hexadecimal drawable name '{name}'.");
            if (!seen.Add(hash))
                throw document.Error(node.Line, $"The dictionary repeats drawable hash 0x{hash:X8}.");
            entries.Add(new StaticDrawableEntry(hash, ReadDrawable(drawable, root, readImage)));
        }
        entries.Sort((a, b) => a.Hash.CompareTo(b.Hash));
        return entries;
    }

    static StaticDrawable ReadDrawable(string file, string root, Func<Stream, TextureImageFormat, TexturePixels>? readImage)
    {
        var document = new TextDocument(file);
        var fields = document.Fields(document.Body, "Shaders", "Skeleton", "LodGroup", "Joints", "Light", "Bound");
        // rmcDrawableImportWorker.ImportData (0x1929890) follows non-null Skeleton and Joints references, and
        // gtaDrawableImportWorker.ImportData (0x1929E00) non-null Light and Bound references.
        DrawableSkeleton? skeleton = null;
        DrawableJoints? joints = null;
        DrawableLights? lights = null;
        string? bound = null;
        if (fields.TryGetValue("Skeleton", out var skeletonNode) && !Is(document.Value(skeletonNode), "null"))
            skeleton = ReadSidecar(document, skeletonNode, root, ".skel", DrawableSkeletonText.Read, "skeleton");
        if (fields.TryGetValue("Joints", out var jointsNode) && !Is(document.Value(jointsNode), "null"))
            joints = ReadSidecar(document, jointsNode, root, ".joints", DrawableJoints.ReadText, "Joints");
        if (fields.TryGetValue("Light", out var lightNode) && !Is(document.Value(lightNode), "null"))
            lights = ReadSidecar(document, lightNode, root, ".light", DrawableLights.ReadText, "light");
        if (fields.TryGetValue("Bound", out var boundNode) && !Is(document.Value(boundNode), "null"))
            bound = ReadSidecar(document, boundNode, root, ".bound", CollisionOpenFormats.ReadEmbeddedBound, "Collision bound");

        var shadersNode = document.Require(fields, "Shaders");
        var shaders = ReadShaders(document, shadersNode, root, readImage);
        var lodGroup = document.Require(fields, "LodGroup");
        var lodFields = document.Fields(document.Group(lodGroup, 1),
            "Center", "Radius", "AABBMin", "AABBMax", "High", "Med", "Low", "Vlow");
        var center = document.Vector3(document.Require(lodFields, "Center"));
        var radiusNode = document.Require(lodFields, "Radius");
        float radius = document.Finite(radiusNode, document.Value(radiusNode));
        if (radius < 0)
            throw document.Error(radiusNode.Line, "The drawable radius must be nonnegative.");
        var minimumNode = document.Require(lodFields, "AABBMin");
        var minimum = document.LodBounds(minimumNode);
        var maximum = document.LodBounds(document.Require(lodFields, "AABBMax"));
        document.CheckBounds(minimumNode, new Vector3(minimum.X, minimum.Y, minimum.Z),
            new Vector3(maximum.X, maximum.Y, maximum.Z));

        var lods = new List<StaticDrawableLod>(LodNames.Length);
        foreach (string name in LodNames)
        {
            var lod = document.Require(lodFields, name);
            string[] tokens = document.Tokens(lod, 2);
            float distance = document.Finite(lod, tokens[1]);
            var modelNodes = lod.Children ?? [];
            if (modelNodes.Count > ushort.MaxValue)
                throw document.Error(lod.Line, $"The {name} LOD contains too many models.");
            var models = new List<StaticDrawableModel>(modelNodes.Count);
            foreach (var modelNode in modelNodes)
            {
                string[] reference = document.Scalar(modelNode, 2);
                byte flags = (byte)document.Integer(modelNode, reference[1], byte.MaxValue);
                string mesh = ResolveReference(document, modelNode, root, reference[0], ".mesh");
                models.Add(ReadMesh(mesh, flags, shaders));
            }
            lods.Add(new StaticDrawableLod(distance, models));
        }
        return new StaticDrawable(Path.GetFileNameWithoutExtension(file), center, radius, minimum, maximum, shaders, lods)
        {
            Skeleton = skeleton,
            Joints = joints,
            Lights = lights,
            Bound = bound,
        };
    }

    static T ReadSidecar<T>(TextDocument document, Node node, string root, string extension, Func<string, T> read, string label)
    {
        string path = ResolveReference(document, node, root, document.Value(node), extension);
        try
        {
            return read(path);
        }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException or FormatException)
        {
            throw document.Error(node.Line, $"Unable to import {label} file: {document.Value(node)}. {error.Message}");
        }
    }

    static List<StaticDrawableShader> ReadShaders(TextDocument document, Node group, string root,
        Func<Stream, TextureImageFormat, TexturePixels>? readImage)
    {
        if (group.Children == null && Is(document.Value(group), "null"))
            return [];
        var children = document.Group(group, 1);
        if (children.Count > ushort.MaxValue)
            throw document.Error(group.Line, "The drawable contains too many shaders.");
        var shaders = new List<StaticDrawableShader>(children.Count);
        var embedded = new Dictionary<string, StaticDrawableTextureReference>(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var shader in children)
        {
            string name = shader.Name;
            var definition = StaticDrawableFormats.Shaders.FirstOrDefault(candidate => Is(candidate.Preset, name))
                ?? throw document.Unsupported(shader, $"Shader preset '{name}' is unsupported.");
            var parameters = document.Fields(document.Group(shader, 1), definition.Parameters.Select(parameter => parameter.Name).ToArray());
            var values = new List<StaticDrawableShaderValue>(definition.Parameters.Count);
            foreach (var parameter in definition.Parameters)
            {
                if (!parameters.TryGetValue(parameter.Name, out var value))
                {
                    // grmShaderGroupImportWorker.ImportDefaultParam (0x19581F4): an omitted sampler names its default texture.
                    if (parameter.DefaultTexture is { } texture)
                        values.Add(new StaticDrawableShaderValue(default, Is(texture, "*NULL*") ? null : new(texture)));
                    else if (parameter.DefaultValue is { } fallback)
                        values.Add(new StaticDrawableShaderValue(fallback));
                    else
                        throw document.Error(shader.Line, $"Shader '{name}' requires '{parameter.Name}'.");
                }
                else if (parameter.IsSampler)
                    values.Add(new StaticDrawableShaderValue(default, ReadSampler(document, value, root, embedded, readImage)));
                else
                    values.Add(new StaticDrawableShaderValue(document.ParameterVector(value, parameter.Components)));
            }
            shaders.Add(new StaticDrawableShader(definition, values));
        }
        return shaders;
    }

    static StaticDrawableTextureReference? ReadSampler(TextDocument document, Node sampler, string root,
        Dictionary<string, StaticDrawableTextureReference> embedded, Func<Stream, TextureImageFormat, TexturePixels>? readImage)
    {
        string reference = document.Value(sampler);
        if (Is(reference, "*NULL*"))
            return null;
        if (!reference.EndsWith(".otx", StringComparison.OrdinalIgnoreCase))
            return new StaticDrawableTextureReference(reference);

        string path = ResolveReference(document, sampler, root, reference, ".otx");
        if (!embedded.TryGetValue(path, out var result))
        {
            var texture = OtdFile.ReadOtx(path, readImage);
            result = new StaticDrawableTextureReference(texture.Name, texture);
            embedded.Add(path, result);
        }
        return result;
    }

    static StaticDrawableModel ReadMesh(string file, byte modelFlags, IReadOnlyList<StaticDrawableShader> shaders)
    {
        var document = new TextDocument(file);
        var fields = document.Fields(document.Body, "Locked", "Skinned", "BoneCount", "Mask", "Bounds", "Geometries");
        var locked = document.Require(fields, "Locked");
        if (document.Boolean(locked))
            throw document.Unsupported(locked, "Protected model geometry is locked.");
        // grmModelImportWorker.Import (0x1951A04) reads BoneCount only for skinned models.
        bool skinned = document.Boolean(document.Require(fields, "Skinned"));
        byte bones = 0;
        if (skinned)
        {
            var boneCount = document.Require(fields, "BoneCount");
            bones = (byte)document.Integer(boneCount, document.Value(boneCount), byte.MaxValue);
        }
        var mask = document.Require(fields, "Mask");
        byte drawMask = (byte)document.Integer(mask, document.Value(mask), byte.MaxValue);

        var geometriesNode = document.Require(fields, "Geometries");
        var geometryNodes = document.Group(geometriesNode, 1);
        if (geometryNodes.Count > ushort.MaxValue)
            throw document.Error(geometriesNode.Line, "The mesh contains too many geometries.");
        var bounds = ReadMeshBounds(document, document.Require(fields, "Bounds"), geometryNodes.Count);
        var geometries = new List<StaticDrawableGeometry>(geometryNodes.Count);
        foreach (var geometryNode in geometryNodes)
            geometries.Add(ReadGeometry(document, geometryNode, shaders, skinned, bones));
        return new StaticDrawableModel(modelFlags, drawMask, bounds, geometries) { Skinned = skinned, BoneCount = bones };
    }

    static List<StaticDrawableBounds> ReadMeshBounds(TextDocument document, Node boundsNode, int geometryCount)
    {
        var boxes = document.Group(boundsNode, 1);
        bool hasCombined = geometryCount > 0 && boxes.Count == geometryCount + 1;
        if (boxes.Count != geometryCount && !hasCombined)
            throw document.Error(boundsNode.Line, "Expected one Aabb per geometry, with an optional combined Aabb first.");
        var bounds = new List<StaticDrawableBounds>(boxes.Count);
        foreach (var box in boxes)
        {
            if (!Is(box.Name, "Aabb"))
                throw document.Error(box.Line, "Expected an Aabb record.");
            var fields = document.Fields(document.Group(box, 1), "Min", "Max");
            var low = document.Vector3(document.Require(fields, "Min"));
            var high = document.Vector3(document.Require(fields, "Max"));
            document.CheckBounds(box, low, high);
            bounds.Add(new StaticDrawableBounds(low, high));
        }

        if (geometryCount == 1 && hasCombined)
            bounds.RemoveAt(1);
        if (geometryCount > 1 && !hasCombined)
        {
            Vector3 low = bounds[0].Min, high = bounds[0].Max;
            foreach (var bound in bounds)
            {
                low = Vector3.Min(low, bound.Min);
                high = Vector3.Max(high, bound.Max);
            }
            bounds.Insert(0, new StaticDrawableBounds(low, high));
        }
        return bounds;
    }

    static StaticDrawableGeometry ReadGeometry(TextDocument document, Node node, IReadOnlyList<StaticDrawableShader> shaders,
        bool skinned, byte boneCount)
    {
        if (!Is(node.Name, "Geometry"))
            throw document.Error(node.Line, "Expected a Geometry record.");
        var fields = document.Fields(document.Group(node, 1), "ShaderIndex", "Flags", "VertexDeclaration", "Indices", "Vertices");
        var shader = document.Require(fields, "ShaderIndex");
        int shaderIndex = document.Integer(shader, document.Value(shader), ushort.MaxValue);
        if (shaderIndex >= shaders.Count)
            throw document.Error(shader.Line, $"Shader index {shaderIndex} is outside the Shaders list.");

        var definition = shaders[shaderIndex].Definition;
        var declaration = document.Require(fields, "VertexDeclaration");
        string name = document.Value(declaration);
        // grmModelImportWorker.ImportVertexBuffer (0x1952A20) accepts the declarations the preset lists.
        var layout = definition.Layouts.FirstOrDefault(candidate => Is(candidate.Name, name))
            ?? throw document.Unsupported(declaration, $"Vertex declaration ({name}) is not supported by shader ({definition.Preset}).");
        if (layout.Skinned != skinned)
            throw document.Unsupported(declaration, skinned
                ? $"A skinned mesh requires a skinned vertex declaration, found '{name}'."
                : $"Vertex declaration '{name}' is skinned, but the mesh is not.");
        var flags = document.Require(fields, "Flags");
        var (bufferFlags, compact) = ReadVertexFlags(document, flags);
        var bones = skinned ? new BoneMapping(compact) : null;
        var vertices = ReadVertices(document, document.Require(fields, "Vertices"), layout, bones);
        var indices = ReadIndices(document, document.Require(fields, "Indices"), vertices.Length);
        ushort[] boneIds = [];
        if (bones != null)
        {
            // ImportGeometry (0x19522A0): a compact mapping lists the bones in first use; otherwise every model bone maps to itself.
            if (compact && bones.Used.Count > 254)
                throw document.Error(node.Line, "Too many bones in one geometry, you can't use more than 254 bones.");
            boneIds = compact ? bones.Used.ToArray() : Enumerable.Range(0, boneCount).Select(index => (ushort)index).ToArray();
            if (boneIds.Length == 0 || (!compact && bones.Highest >= boneCount))
                throw document.Error(node.Line, $"Blend indices must refer to the mesh's {boneCount} bones.");
        }
        return new StaticDrawableGeometry(shaderIndex, vertices, indices)
        {
            VertexBufferFlags = bufferFlags,
            Layout = layout,
            BoneIds = boneIds,
        };
    }

    /// <summary>Blend index translation of CFormatsBufferWorker.MapBone (0x194B1E0).</summary>
    sealed class BoneMapping(bool compact)
    {
        public List<ushort> Used { get; } = [];
        public int Highest { get; private set; } = -1;

        public byte Map(int bone)
        {
            if (!compact)
            {
                Highest = Math.Max(Highest, bone);
                return (byte)bone;
            }
            int index = Used.IndexOf((ushort)bone);
            if (index < 0)
            {
                index = Used.Count;
                Used.Add((ushort)bone);
            }
            return (byte)index;
        }
    }

    static (byte Flags, bool Compact) ReadVertexFlags(TextDocument document, Node flags)
    {
        string[] tokens = flags.Words;
        if (tokens.Length < 2 || flags.Children != null)
            throw document.Error(flags.Line, "Flags requires '-' or vertex buffer flag names.");
        if (tokens.Length == 2 && tokens[1] == "-")
            return (0, false);

        byte value = 0;
        bool compact = false;
        foreach (string flag in tokens.Skip(1))
        {
            switch (flag.ToUpperInvariant())
            {
                case "FLAG_VB_DYNAMIC":
                    value |= 0x01;
                    break;
                case "FLAG_VB_READ_WRITE":
                    value |= 0x04;
                    break;
                case "FLAG_COMPACT_BONE_MAPPING":
                    compact = true;
                    break;
                default:
                    throw document.Unsupported(flags, $"Unsupported geometry flag '{flag}'.");
            }
        }
        return (value, compact);
    }

    /// <summary>Vertex rows in declaration slot order (CFormatsBufferWorker.ImportVertexData, 0x194B3EC).</summary>
    static StaticDrawableVertex[] ReadVertices(TextDocument document, Node node, StaticDrawableVertexLayout layout, BoneMapping? bones)
    {
        int count = document.Integer(node, document.Tokens(node, 2)[1], ushort.MaxValue);
        var rows = document.Group(node, 2);
        if (count == 0 || count != rows.Count)
            throw document.Error(node.Line, $"Expected {count} vertex rows and at least one vertex.");
        var vertices = new StaticDrawableVertex[count];
        for (int i = 0; i < count; i++)
        {
            var row = rows[i];
            string[] elements = row.Text.Split('/');
            if (row.Children != null || elements.Length != layout.ElementCount)
                throw document.Error(row.Line, $"Declaration {layout.Name} requires {layout.ElementCount} vertex elements separated by slashes.");
            int element = 0;
            string[] Next() => SplitWords(elements[element++]);
            Vector3 position = document.Vector3(row, Next());
            uint weights = layout.Has(1) ? Weights(row, Next()) : 0;
            uint blend = layout.Has(2) ? BlendIndices(row, Next()) : 0;
            Vector3 normal = layout.Has(3) ? document.Vector3(row, Next()) : default;
            uint color = layout.Has(4) ? Bytes(row, Next()) : 0;
            uint color1 = layout.Has(5) ? Bytes(row, Next()) : 0;
            vertices[i] = new StaticDrawableVertex(position, normal, color)
            {
                BlendWeights = weights,
                BlendIndices = blend,
                Color1 = color1,
                Texcoord = layout.Has(6) ? document.Texcoord(row, Next()) : default,
                Texcoord1 = layout.Has(7) ? document.Texcoord(row, Next()) : default,
                Tangent = layout.Has(14) ? document.Tangent(row, Next()) : default,
            };
        }
        return vertices;

        uint Bytes(Node row, string[] tokens)
        {
            if (tokens.Length != 4)
                throw document.Error(row.Line, "Expected four byte values.");
            uint value = 0;
            for (int channel = 0; channel < 4; channel++)
                value |= (uint)document.Integer(row, tokens[channel], byte.MaxValue) << (channel * 8);
            return value;
        }

        uint Weights(Node row, string[] tokens)
        {
            if (tokens.Length != 4)
                throw document.Error(row.Line, "Expected four blend weights.");
            uint value = 0;
            for (int channel = 0; channel < 4; channel++)
            {
                float weight = document.Finite(row, tokens[channel]);
                // System.Round uses banker's rounding, as does the native importer.
                double scaled = Math.Round(weight * 255.0, MidpointRounding.ToEven);
                if (scaled is < 0 or > 255)
                    throw document.Error(row.Line, $"Blend weight '{tokens[channel]}' is outside 0 to 1.");
                value |= (uint)scaled << (channel * 8);
            }
            return value;
        }

        uint BlendIndices(Node row, string[] tokens)
        {
            if (tokens.Length != 4)
                throw document.Error(row.Line, "Expected four blend indices.");
            bool raw = tokens[2] == "255" || bones == null;
            uint value = 0;
            for (int channel = 0; channel < 4; channel++)
            {
                int index = document.Integer(row, tokens[channel], raw ? byte.MaxValue : ushort.MaxValue);
                value |= (uint)(raw ? index : bones!.Map(index)) << (channel * 8);
            }
            return value;
        }
    }

    static ushort[] ReadIndices(TextDocument document, Node node, int vertexCount)
    {
        const int columns = 15;
        int count = document.Integer(node, document.Tokens(node, 2)[1], int.MaxValue / sizeof(ushort));
        if (count == 0 || count % 3 != 0)
            throw document.Error(node.Line, "The index count must contain one or more complete triangles.");
        var rows = document.Group(node, 2);
        if (rows.Count != (count + columns - 1) / columns)
            throw document.Error(node.Line, $"Expected rows of {columns} indices except for the last row.");

        var indices = new ushort[count];
        int offset = 0;
        foreach (var row in rows)
        {
            int lineCount = Math.Min(columns, count - offset);
            foreach (string word in document.Scalar(row, lineCount))
                indices[offset++] = (ushort)document.Integer(row, word, vertexCount - 1);
        }
        return indices;
    }

    static (string File, string Root) OpenBundle(string path, string? bundleRoot, string extension)
    {
        RejectDeviceNamespace(path);
        if (bundleRoot != null)
            RejectDeviceNamespace(bundleRoot);
        string file = Path.GetFullPath(path);
        string root = Path.TrimEndingDirectorySeparator(bundleRoot == null
            ? Path.GetDirectoryName(file)! : Path.GetFullPath(bundleRoot));
        string relative = Path.GetRelativePath(root, file);
        if (!Is(Path.GetExtension(file), extension) || Path.IsPathRooted(relative) ||
            relative is "." or ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidDataException($"Choose a {extension} file within the drawable bundle root.");

        string parent = Path.GetPathRoot(root)!;
        foreach (string component in Path.GetRelativePath(parent, root).Split(Path.DirectorySeparatorChar))
        {
            if (component == ".")
                continue;
            CheckPathPart(component, root);
            parent = Path.Combine(parent, component);
            CheckEntry(parent, directory: true);
        }
        ResolveParts(root, root, relative.Split(Path.DirectorySeparatorChar), relative);
        return (file, root);
    }

    static string ResolveReference(TextDocument document, Node node, string root, string reference, string extension)
    {
        string[] parts = reference.Split(['/', '\\']);
        if (Path.IsPathRooted(reference) || !Is(Path.GetExtension(parts[^1]), extension))
            throw document.Error(node.Line, $"Expected a relative {extension} reference, found '{reference}'.");
        return ResolveParts(root, Path.GetDirectoryName(document.Path)!, parts, reference);
    }

    static string ResolveParts(string root, string directory, string[] parts, string original)
    {
        string actual = directory;
        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i];
            bool last = i == parts.Length - 1;
            if (!last && part == ".")
                continue;
            if (!last && part == "..")
            {
                if (Path.GetRelativePath(root, actual) == ".")
                    throw new InvalidDataException($"Drawable reference '{original}' leaves the bundle root.");
                actual = Path.GetDirectoryName(actual)!;
                continue;
            }
            CheckPathPart(part, original);
            actual = Path.Combine(actual, part);
            CheckEntry(actual, directory: !last);
        }
        return actual;
    }

    static void RejectDeviceNamespace(string value)
    {
        string normalized = value.Replace('\\', '/');
        if (normalized.StartsWith("//?/", StringComparison.Ordinal) || normalized.StartsWith("//./", StringComparison.Ordinal) ||
            normalized.StartsWith("/??/", StringComparison.Ordinal))
            throw new InvalidDataException($"Device paths cannot be used for drawable bundles ('{value}').");
    }

    static void CheckPathPart(string part, string original)
    {
        if (part.Length == 0 || part.EndsWith(' ') || part.EndsWith('.') ||
            part.Any(ch => char.IsControl(ch) || "\\/<>:\"|?*{}".Contains(ch)))
            throw new InvalidDataException($"Invalid drawable bundle path '{original}'.");
        string stem = part.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" or "CLOCK$" ||
            (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
             (stem[3] is >= '1' and <= '9' or '¹' or '²' or '³')))
            throw new InvalidDataException($"Device names cannot be used in drawable bundle paths ('{original}').");
    }

    static void CheckEntry(string path, bool directory)
    {
        FileAttributes attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException($"Linked path '{path}' cannot be used in a drawable bundle.");
        if (((attributes & FileAttributes.Directory) != 0) != directory)
            throw new InvalidDataException(directory ? $"'{path}' must be a directory." : $"'{path}' must be a file.");
    }

    static bool Is(string left, string right) => left.Equals(right, StringComparison.OrdinalIgnoreCase);
    static string[] SplitWords(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    sealed record Node(string Text, int Line, List<Node>? Children = null)
    {
        public string[] Words => SplitWords(Text);
        public string Name => Words[0];
    }

    sealed class TextDocument
    {
        static readonly char[] Braces = ['{', '}'];
        public string Path { get; }
        public List<Node> Body { get; }

        public TextDocument(string path)
        {
            Path = path;
            using var parts = ReadParts(path).GetEnumerator();
            if (!parts.MoveNext() || !Is(string.Join(' ', parts.Current.Words), Version) ||
                !parts.MoveNext() || parts.Current.Text != "{")
                throw Error(1, $"Expected a {Version} openFormats document.");
            Body = ReadBlock(parts, 1);
            if (parts.MoveNext())
                throw Error(parts.Current.Line, "Unexpected data after the document.");
        }

        List<Node> ReadBlock(IEnumerator<Node> parts, int depth)
        {
            int start = parts.Current.Line;
            if (depth > 4)
                throw Error(start, "The drawable document nests beyond the supported format.");
            var nodes = new List<Node>();
            bool more = parts.MoveNext();
            while (more && parts.Current.Text != "}")
            {
                var node = parts.Current;
                if (node.Text == "{")
                    throw Error(node.Line, "A block requires a named property.");
                more = parts.MoveNext();
                if (more && parts.Current.Text == "{")
                {
                    node = node with { Children = ReadBlock(parts, depth + 1) };
                    more = parts.MoveNext();
                }
                nodes.Add(node);
            }
            if (!more)
                throw Error(start, "A block is missing its closing brace.");
            return nodes;
        }

        static IEnumerable<Node> ReadParts(string path)
        {
            int number = 0;
            foreach (string line in File.ReadLines(path))
            {
                number++;
                int start = 0;
                while (start < line.Length)
                {
                    int brace = line.IndexOfAny(Braces, start);
                    int end = brace < 0 ? line.Length : brace;
                    string part = line[start..end].Trim();
                    if (part.Length != 0)
                        yield return new Node(part, number);
                    if (brace >= 0)
                        yield return new Node(line[brace].ToString(), number);
                    start = end + 1;
                }
            }
        }

        public Dictionary<string, Node> Fields(IReadOnlyList<Node> nodes, params string[] names)
        {
            var fields = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
            foreach (var node in nodes)
            {
                string name = node.Name;
                if (!names.Contains(name, StringComparer.OrdinalIgnoreCase))
                    throw Unsupported(node, $"Unsupported drawable property '{name}'.");
                if (!fields.TryAdd(name, node))
                    throw Error(node.Line, $"Duplicate property '{name}'.");
            }
            return fields;
        }

        public Node Require(Dictionary<string, Node> fields, string name) =>
            fields.TryGetValue(name, out var node) ? node : throw Error(1, $"Missing property '{name}'.");

        public string[] Tokens(Node node, int count)
        {
            string[] words = node.Words;
            if (words.Length != count)
                throw Error(node.Line, $"Expected {count} tokens for '{node.Name}'.");
            return words;
        }

        public string[] Scalar(Node node, int count)
        {
            if (node.Children != null)
                throw Error(node.Line, $"'{node.Name}' cannot contain a block.");
            return Tokens(node, count);
        }

        public IReadOnlyList<Node> Group(Node node, int count)
        {
            Tokens(node, count);
            return node.Children ?? throw Error(node.Line, $"'{node.Name}' requires a block.");
        }

        public string Value(Node node) => Scalar(node, 2)[1];

        public bool Boolean(Node node) => bool.TryParse(Value(node), out bool value)
            ? value : throw Error(node.Line, $"'{node.Name}' must be True or False.");

        public int Integer(Node node, string text, int maximum)
        {
            bool hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || text.StartsWith('$');
            ReadOnlySpan<char> digits = hex ? text.AsSpan(text[0] == '$' ? 1 : 2) : text.AsSpan();
            if (!int.TryParse(digits, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out int value) || value < 0 || value > maximum)
                throw Error(node.Line, $"Expected an integer from 0 through {maximum}, found '{text}'.");
            return value;
        }

        public float Finite(Node node, string text) =>
            float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && float.IsFinite(value)
                ? value : throw Error(node.Line, $"Expected a finite number, found '{text}'.");

        public Vector3 Vector3(Node node) => Vector3(node, Scalar(node, 4)[1..]);

        public Vector3 Vector3(Node node, string[] tokens)
        {
            if (tokens.Length != 3)
                throw Error(node.Line, "Expected three vector components.");
            return new Vector3(Finite(node, tokens[0]), Finite(node, tokens[1]), Finite(node, tokens[2]));
        }

        public Vector2 Texcoord(Node node, string[] tokens)
        {
            if (tokens.Length != 2)
                throw Error(node.Line, "Expected two texture coordinates.");
            return new Vector2(Finite(node, tokens[0]), Finite(node, tokens[1]));
        }

        public Vector4 Tangent(Node node, string[] tokens)
        {
            if (tokens.Length != 4)
                throw Error(node.Line, "Expected four tangent components.");
            return new Vector4(Finite(node, tokens[0]), Finite(node, tokens[1]), Finite(node, tokens[2]), Finite(node, tokens[3]));
        }

        public Vector4 ParameterVector(Node node, int components)
        {
            string[] tokens = Scalar(node, components + 1);
            Span<float> values = stackalloc float[4];
            values.Clear();
            for (int i = 0; i < components; i++)
                values[i] = Finite(node, tokens[i + 1]);
            return new Vector4(values[0], values[1], values[2], values[3]);
        }

        public Vector4 LodBounds(Node node)
        {
            int count = node.Words.Length;
            if (count is not (4 or 5))
                throw Error(node.Line, $"'{node.Name}' requires three or four vector components.");
            string[] tokens = Scalar(node, count);
            float w = count == 5 ? Finite(node, tokens[4]) : BitConverter.Int32BitsToSingle(unchecked((int)0xFFC00000));
            return new Vector4(Finite(node, tokens[1]), Finite(node, tokens[2]), Finite(node, tokens[3]), w);
        }

        public void CheckBounds(Node node, Vector3 low, Vector3 high)
        {
            if (low.X > high.X || low.Y > high.Y || low.Z > high.Z)
                throw Error(node.Line, "Each minimum bound must be less than or equal to its maximum.");
        }

        public InvalidDataException Error(int line, string message) => new($"{Path}:{line}: {message}");
        public NotSupportedException Unsupported(Node node, string message) => new($"{Path}:{node.Line}: {message}");
    }
}
