using System.Globalization;
using System.Numerics;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Imaging;
using static OpenSix.Core.Formats.GtaIv.WftOpenFormats;

namespace OpenSix.Core.Formats.MaxPayne3;

/// <summary>Converts PC Max Payne 3 drawables and dictionaries using the native default shader layouts.</summary>
public static partial class MaxPayneDrawableOpenFormats
{
    const string Version = "Version 11 20";
    const string MeshVersion = "Version 11 21";
    internal const uint VertexMask = 0x59;
    internal const uint SkinnedVertexMask = 0x5F;
    internal const int MaxBonesPerGeometry = 40;
    // Default shader definitions in the shipped PC Payne ShaderManager catalog.
    internal static readonly VertexLayout PackedLayout = new(false, 36, 12, 24, 28, 0x7755555555996996);
    internal static readonly VertexLayout AlignedLayout = new(true, 64, 16, 48, 32, 0x0000000007097007);
    internal static readonly VertexLayout SkinnedLayout = new(false, 44, 20, 32, 36, PackedLayout.Types, Skinned: true);
    static readonly string[] Levels = ["High", "Med", "Low", "Vlow"];
    internal static readonly string[] Presets = ["custom_default.sps", "default.sps", "gta_default.sps"];
    internal static readonly (string Name, byte Register, Vector3 Default)[] Parameters =
    [
        ("AmbientLightingParams", 198, new(1, 0.3f, 0.25f)),
        ("globalAnimUV1", 197, new(0, 1, 0)),
        ("globalAnimUV0", 196, new(1, 0, 0)),
    ];

    internal sealed record StaticModel(Vector4 Center, Vector4 Min, Vector4 Max, float Radius, Material[] Shaders, Level[] Lods,
        MaxPayneSkeletonOpenFormats.Skeleton? Skeleton = null, byte[]? Lights = null);
    internal sealed record DictionaryEntry(uint Hash, StaticModel Model);
    internal sealed record Material(string Preset, string? ExternalTexture, Vector3[] Values, Texture? EmbeddedTexture = null);
    internal sealed record Level(float Distance, Mesh[] Meshes);
    internal sealed record Mesh(ushort Binding, Bounds[] Boxes, Part[] Geometry, bool Skinned = false);
    internal readonly record struct Bounds(Vector3 Min, Vector3 Max);
    internal readonly record struct VertexLayout(bool Aligned, int Stride, int NormalOffset, int ColorOffset, int UvOffset, ulong Types,
        bool Skinned = false);
    internal sealed record Part(ushort Shader, VertexLayout Layout, Vertex[] Vertices, ushort[] Indices, ushort[]? BonePalette = null);
    internal readonly record struct Vertex(Vector4 Position, Vector4 Normal, uint Color, Vector4 Uv, uint Weights = 0, uint BoneSlots = 0);

    public static void Export(string descriptorPath, byte[] drawable, Func<uint, string?>? resolveName = null) =>
        Export(descriptorPath, drawable, resolveName, TextureImageFormat.Dds, null);

    public static void Export(string descriptorPath, byte[] drawable, Func<uint, string?>? resolveName,
        TextureImageFormat imageFormat, Action<Stream, Texture, TextureImageFormat>? writeImage)
    {
        descriptorPath = ValidatePath(descriptorPath);
        string name = Path.GetFileNameWithoutExtension(descriptorPath);
        var bundle = new List<BundleMember>();
        if (Path.GetExtension(descriptorPath).Equals(".odd", StringComparison.OrdinalIgnoreCase))
            DescribeDictionary(bundle, name, MaxPayneDrawable.ReadStaticDictionary(drawable), resolveName, imageFormat);
        else
            DescribeDrawable(bundle, "", name, MaxPayneDrawable.ReadStaticModel(drawable), imageFormat);
        WriteBundle(descriptorPath, bundle, imageFormat, writeImage);
    }

    static void DescribeDictionary(List<BundleMember> bundle, string name, DictionaryEntry[] entries, Func<uint, string?>? resolveName,
        TextureImageFormat imageFormat)
    {
        var doc = new Document(Version);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string directory = name + "\\";
        foreach (var entry in entries)
        {
            string child = ResolveDictionaryName(entry.Hash, resolveName);
            if (!names.Add(child))
                throw new InvalidDataException($"The Max Payne 3 dictionary repeats drawable name '{child}'.");
            doc.Line($"{directory}{child}.odr");
            DescribeDrawable(bundle, directory, child, entry.Model, imageFormat);
        }
        bundle.Add(new BundleMember(name + ".odd", entries.Length == 0 ? Version + "\r\n" : doc.Finish()));
    }

    static string ResolveDictionaryName(uint hash, Func<uint, string?>? resolveName)
    {
        if (resolveName?.Invoke(hash) is { } resolved)
        {
            string name = resolved[(resolved.LastIndexOfAny(['/', '\\']) + 1)..];
            if (GtaHash.JoaatUtf16(name) != hash)
                name = Path.GetFileNameWithoutExtension(name);
            if (!name.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && GtaHash.JoaatUtf16(name) == hash)
            {
                try
                {
                    OtdFile.ValidateExportName(name);
                    return name;
                }
                catch (InvalidDataException)
                {
                    // A numeric name still preserves the dictionary key.
                }
            }
        }
        return $"0x{hash:X8}";
    }

    static void DescribeDrawable(List<BundleMember> bundle, string directory, string name, StaticModel model, TextureImageFormat imageFormat)
    {
        var doc = new Document(Version);
        doc.Open("Shaders");
        var textures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var shader in model.Shaders)
        {
            doc.Open(shader.Preset);
            string? sampler = shader.ExternalTexture;
            if (shader.EmbeddedTexture is { } texture)
            {
                OtdFile.ValidateExportName(texture.Name);
                MaxPayneTextureDictionaryWriter.ValidateTexture(texture);
                if (!MaxPayneWtdOpenFormats.IsImportPixelFormat(texture.Format))
                    throw new NotSupportedException($"Max Payne 3 ODR cannot reimport '{texture.Name}' with OTX pixel format {texture.Format}.");
                sampler = $"{name}\\{texture.Name}.otx";
                if (textures.Add(texture.Name))
                {
                    var selectedFormat = texture.IsCubeMap || texture.IsVolume ? TextureImageFormat.Dds : imageFormat;
                    string image = texture.Name + OtdFile.ImageExtension(selectedFormat);
                    bundle.Add(new BundleMember(directory + name + "\\" + image, null, texture, selectedFormat));
                    bundle.Add(new BundleMember(directory + sampler, MaxPayneWtdOpenFormats.DescribeTexture(texture, image)));
                }
            }
            doc.Line($"DiffuseSampler {sampler ?? "*NULL*"}");
            for (int i = 0; i < Parameters.Length; i++)
            {
                if (shader.Values[i] != Parameters[i].Default)
                    doc.Line($"{Parameters[i].Name} {Vector(shader.Values[i])}");
            }
            doc.Close();
        }
        doc.Close();
        if (model.Skeleton is { } skeleton)
        {
            string skeletonPath = $"{name}\\{name}.skel";
            doc.Line($"Skeleton {skeletonPath}");
            bundle.Add(new BundleMember(directory + skeletonPath, MaxPayneSkeletonOpenFormats.Describe(skeleton)));
        }
        else
        {
            doc.Line("Skeleton null");
        }
        doc.Open("LodGroup");
        doc.Line($"Center {Vector(model.Center)}");
        doc.Line($"AABBMin {Vector(model.Min)}");
        doc.Line($"AABBMax {Vector(model.Max)}");
        doc.Number("Radius", model.Radius);
        for (int level = 0; level < Levels.Length; level++)
        {
            var lod = model.Lods[level];
            string heading = $"{Levels[level]} {Format(lod.Distance)}";
            if (lod.Meshes.Length == 0)
            {
                doc.Line(heading);
                continue;
            }
            doc.Open(heading);
            for (int index = 0; index < lod.Meshes.Length; index++)
            {
                var mesh = lod.Meshes[index];
                string suffix = lod.Meshes.Length == 1 ? "" : FormattableString.Invariant($"_{index}");
                string filename = $"{name}\\{name}_{Levels[level]}{suffix}.mesh";
                doc.Line(FormattableString.Invariant($"{filename} {mesh.Binding}"));
                bundle.Add(new BundleMember(directory + filename, DescribeMesh(mesh)));
            }
            doc.Close();
        }
        doc.Close();
        if (model.Lights is { Length: > 0 } lights)
        {
            string filename = $"{name}\\{name}.light";
            doc.Line($"Light {filename}");
            bundle.Add(new BundleMember(directory + filename, DescribeLights(lights)));
        }
        else
            doc.Line("Light null");
        bundle.Add(new BundleMember(directory + name + ".odr", doc.Finish()));
    }

    static string DescribeMesh(Mesh mesh)
    {
        var doc = new Document(MeshVersion);
        doc.Line("Locked False");
        doc.Line($"Skinned {mesh.Skinned}");
        doc.Open("Bounds");
        foreach (var box in mesh.Boxes)
        {
            doc.Open("Aabb");
            doc.Line($"Min {Vector(box.Min)}");
            doc.Line($"Max {Vector(box.Max)}");
            doc.Close();
        }
        doc.Close();
        doc.Open("Geometries");
        foreach (var geometry in mesh.Geometry)
        {
            doc.Open("Geometry");
            doc.Line(FormattableString.Invariant($"ShaderIndex {geometry.Shader}"));
            doc.Line($"AlignedVertexFormat {geometry.Layout.Aligned}");
            doc.Open(FormattableString.Invariant($"Indices {geometry.Indices.Length}"));
            for (int i = 0; i < geometry.Indices.Length; i += 3)
                doc.Line(FormattableString.Invariant($"{geometry.Indices[i]} {geometry.Indices[i + 1]} {geometry.Indices[i + 2]}"));
            doc.Close();
            doc.Open(FormattableString.Invariant($"Vertices {geometry.Vertices.Length}"));
            foreach (var vertex in geometry.Vertices)
            {
                uint rgba = vertex.Color;
                string color = FormattableString.Invariant($"{rgba & 255} {rgba >> 8 & 255} {rgba >> 16 & 255} {rgba >> 24}");
                if (geometry.Layout.Skinned)
                {
                    string weights = string.Join(' ', Enumerable.Range(0, 4).Select(lane => Format(ByteAt(vertex.Weights, lane) / 255f)));
                    var palette = geometry.BonePalette!;
                    string bones = string.Join(' ', Enumerable.Range(0, 4).Select(lane =>
                    {
                        byte slot = ByteAt(vertex.BoneSlots, lane);
                        if (ByteAt(vertex.BoneSlots, 0) == byte.MaxValue)
                            return slot.ToString(CultureInfo.InvariantCulture);
                        if (slot >= palette.Length)
                            throw new InvalidDataException("A Max Payne 3 OpenFormats vertex references a missing palette slot.");
                        return palette[slot].ToString(CultureInfo.InvariantCulture);
                    }));
                    doc.Line($"{Vector(Xyz(vertex.Position))} / {weights} / {bones} / {Vector(Xyz(vertex.Normal))} / {color} / " +
                        $"{Format(vertex.Uv.X)} {Format(vertex.Uv.Y)}");
                }
                else if (geometry.Layout.Aligned)
                    doc.Line($"{Vector(vertex.Position)} / {Vector(vertex.Normal)} / {Vector(vertex.Uv)} / {color}");
                else
                    doc.Line($"{Vector(Xyz(vertex.Position))} / {Vector(Xyz(vertex.Normal))} / {color} / {Format(vertex.Uv.X)} {Format(vertex.Uv.Y)}");
            }
            doc.Close();
            doc.Close();
        }
        doc.Close();
        return doc.Finish();
    }

    static string ValidatePath(string path)
    {
        path = Path.GetFullPath(path);
        if (Path.GetExtension(path).ToLowerInvariant() is not (".odr" or ".odd"))
            throw new ArgumentException("A Max Payne 3 drawable descriptor must end in .odr or .odd.", nameof(path));
        OtdFile.ValidateExportName(Path.GetFileNameWithoutExtension(path));
        return path;
    }

    static string Vector(Vector3 vector) => $"{Format(vector.X)} {Format(vector.Y)} {Format(vector.Z)}";
    static string Vector(Vector4 vector) => $"{Vector(Xyz(vector))} {Format(vector.W)}";
    internal static byte ByteAt(uint word, int index) => (byte)(word >> (8 * index));
    internal static Vector3 Xyz(Vector4 vector) => new(vector.X, vector.Y, vector.Z);
}
