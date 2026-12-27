using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Imaging;
using OpenSix.Core.Tools;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// Reads a model file (<see cref="Gta6PortSource.ModelExtensions"/>) as an object for <see cref="Gta6ObjectModel"/>, through Blender
/// (<c>export_object.py</c>): what is visible in it as one drawable of one level, its materials as embedded pictures.
/// </summary>
static class Gta6ObjectModelFile
{
    /// <summary>A shader's picture that is a GTA VI surface map already: metalness, roughness and occlusion.</summary>
    public static readonly uint SurfaceSampler = GtaHash.Joaat("opensix_surface");

    static readonly uint BumpSampler = GtaHash.Joaat("BumpSampler"), PlainShader = GtaHash.Joaat("default"), GlowingShader = GtaHash.Joaat("emissive");
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // Position, normal and texture coordinates as floats (see DrawableGeometry).
    const int Stride = 32;
    const uint Components = 1 | 1 << 3 | 1 << 6;
    const ulong ComponentTypes = 6UL | 6UL << 12 | 5UL << 24;

    /// <summary>What the script writes beside its data.</summary>
    internal sealed record Export(List<ExportMaterial> Materials, List<ExportGeometry> Geometries, List<string> Notes, float[] Size, List<string> Objects, bool Scaled);

    internal sealed record ExportMaterial(string Name, string Kind, bool Glows, Dictionary<string, ExportMap> Maps);

    internal sealed record ExportMap(int Offset, int Width, int Height);

    internal sealed record ExportGeometry(int Material, int Offset, int Vertices, int Triangles);

    public static bool IsModel(string name) => Gta6PortSource.ModelExtensions.Contains(Path.GetExtension(name).ToLowerInvariant());

    /// <summary>
    /// The model files of <paramref name="source"/> (one itself, or a folder or archive with some) by the names of their objects. Of
    /// one saved in several formats, the first of <see cref="Preferred"/> is taken.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Find(string source)
    {
        IEnumerable<string> files = Directory.Exists(source) ? Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(source, file))
            : Gta6ModArchive.IsArchive(source) ? Gta6ModArchive.Names(source) : [Path.GetFileName(source)];
        return files.Where(IsModel).GroupBy(file => Path.GetFileNameWithoutExtension(file), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(same => same.Key, same => same.OrderBy(file => Preferred.IndexOf(Path.GetExtension(file).ToLowerInvariant())).ThenBy(file => file, StringComparer.Ordinal).First(),
                StringComparer.OrdinalIgnoreCase);
    }

    // The file it was made in first, then those that keep the most of a material.
    static readonly List<string> Preferred = [".blend", ".glb", ".gltf", ".vrm", ".usdz", ".usdc", ".usda", ".usd", ".fbx", ".dae", ".obj", ".3ds", ".ply", ".stl"];

    /// <summary>
    /// The object in the model file <paramref name="file"/> of <paramref name="source"/>, its longest side <paramref name="size"/> metres
    /// if given.
    /// </summary>
    public static Drawable Load(string source, string file, float? size, string? blender, List<string> log)
    {
        string program = BlenderRunner.Resolve(blender) ?? throw new FileNotFoundException(blender != null ? $"There is no Blender at {blender}."
            : $"{Path.GetFileName(file)} is read with Blender, which was not found: install it, or choose it in OpenSix's options.");
        Drawable? drawable = null;
        void Read(string folder) => drawable = Convert(Path.Combine(folder, file), folder, size, program, log);
        if (Directory.Exists(source))
            Read(source);
        else if (Gta6ModArchive.IsArchive(source))
            Gta6ModArchive.Unpacked(source, Read);
        else
            Read(Path.GetDirectoryName(Path.GetFullPath(source))!);
        return drawable!;
    }

    static Drawable Convert(string file, string folder, float? size, string blender, List<string> log)
    {
        string name = Path.GetFileName(file);
        var work = Directory.CreateTempSubdirectory("opensix-object-");
        try
        {
            string stem = Path.Combine(work.FullName, "object");
            var said = new List<string>();
            void Run(string script, params string[] arguments)
            {
                said.Clear();
                int exit = BlenderRunner.RunAsync(blender, script, arguments, null, line => { lock (said) said.Add(line); }, plain: true).GetAwaiter().GetResult();
                if (exit != 0)
                    throw new InvalidDataException($"Blender could not read {name}: {Reason(said, exit)}");
            }
            if (Gta6PortSource.LegacyExtensions.Contains(Path.GetExtension(file).ToLowerInvariant()))
            {
                Run("import_legacy.py", file, stem + "_legacy.blend");
                file = stem + "_legacy.blend";
            }
            Run("export_object.py", [file, stem, folder, .. size is { } metres ? new[] { metres.ToString(CultureInfo.InvariantCulture) } : []]);
            var export = JsonSerializer.Deserialize<Export>(File.ReadAllText(stem + ".json"), Json)!;
            log.AddRange(export.Notes.Select(note => $"{name}: {note}."));
            string Metres(float value) => value.ToString(value < 1 ? "0.00" : "0.0", CultureInfo.InvariantCulture);
            log.Add($"{name}: {string.Join(" x ", export.Size.Select(Metres))} m (wide, deep, high), of {string.Join(", ", export.Objects)}." +
                (export.Scaled ? "" : " --size gives its longest side another length."));
            return Build(export, File.ReadAllBytes(stem + ".bin"));
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    // The script's own words when it gave up, else the last error.
    static string Reason(List<string> said, int exit) =>
        said.LastOrDefault(line => line.StartsWith("Nothing to import", StringComparison.Ordinal) || line.StartsWith("The model has", StringComparison.Ordinal))
        ?? said.LastOrDefault(line => line.Contains("Error", StringComparison.Ordinal)) ?? $"it ended with code {exit}.";

    internal static Drawable Build(Export export, byte[] data)
    {
        var drawable = new Drawable { EmbeddedTextures = new TextureDictionary() };
        for (int i = 0; i < export.Materials.Count; i++)
        {
            var material = export.Materials[i];
            var shader = new DrawableShader
            {
                NameHash = material.Glows ? GlowingShader : PlainShader,
                DrawBucket = material.Kind switch { "cutout" => 3, "alpha" => 1, _ => 0 },
            };
            void Add(string role, uint sampler, TextureFormat format, bool levels)
            {
                if (!material.Maps.TryGetValue(role, out var map))
                    return;
                var pixels = data.AsSpan(map.Offset, map.Width * map.Height * 4).ToArray();
                for (int at = 0; at < pixels.Length; at += 4)
                    (pixels[at], pixels[at + 2]) = (pixels[at + 2], pixels[at]);
                string name = $"m{i}_{role}";
                int count = levels ? BitOperations.Log2((uint)Math.Max(map.Width, map.Height)) + 1 : 1;
                drawable.EmbeddedTextures.Textures.Add(TextureEncoder.Encode(name, map.Width, map.Height, pixels, format, count));
                shader.Textures[sampler] = name;
            }
            Add("colour", DrawableShader.DiffuseSampler, material.Kind == "opaque" ? TextureFormat.DXT1 : TextureFormat.DXT5, levels: true);
            // (The object model compresses it.)
            Add("normal", BumpSampler, TextureFormat.A8R8G8B8, levels: false);
            Add("surface", SurfaceSampler, TextureFormat.DXT1, levels: true);
            drawable.Shaders.Add(shader);
        }
        foreach (var geometry in export.Geometries)
        {
            var vertices = data.AsSpan(geometry.Offset, geometry.Vertices * Stride);
            var indices = MemoryMarshal.Cast<byte, int>(data.AsSpan(geometry.Offset + vertices.Length, geometry.Triangles * 12));
            drawable.Lods[0].AddRange(Split(geometry.Material, vertices, indices));
        }
        return drawable;
    }

    // A geometry's vertices are numbered with 16 bits: a larger one becomes several.
    static List<DrawableGeometry> Split(int shader, ReadOnlySpan<byte> vertices, ReadOnlySpan<int> indices)
    {
        var parts = new List<DrawableGeometry>();
        var places = new Dictionary<int, ushort>();
        var own = new List<ushort>();
        var bytes = new MemoryStream();
        void End()
        {
            if (own.Count > 0)
                parts.Add(new DrawableGeometry
                {
                    ShaderIndex = shader, VertexCount = places.Count, Stride = Stride, ComponentFlags = Components, ComponentTypes = ComponentTypes,
                    Vertices = bytes.ToArray(), Indices = [.. own],
                });
            places.Clear();
            own.Clear();
            bytes.SetLength(0);
        }
        for (int at = 0; at < indices.Length; at += 3)
        {
            if (places.Count + 3 > ushort.MaxValue)
                End();
            foreach (int vertex in indices.Slice(at, 3))
            {
                if (!places.TryGetValue(vertex, out ushort place))
                {
                    places[vertex] = place = (ushort)places.Count;
                    bytes.Write(vertices.Slice(vertex * Stride, Stride));
                }
                own.Add(place);
            }
        }
        End();
        return parts;
    }
}
