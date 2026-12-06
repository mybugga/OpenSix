using System.Globalization;
using System.Numerics;
using System.Text;
using OpenSix.Core.Hashing;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Formats.Gtav;

internal static class StaticDrawableTextWriter
{
    static readonly string[] LodNames = ["High", "Med", "Low", "Vlow"];
    readonly record struct BundleFile(string Path, Action<Stream> Write);

    public static void Write(string descriptorPath, StaticDrawable drawable, TextureImageFormat imageFormat,
        Action<Stream, Texture, TextureImageFormat>? writeImage)
    {
        descriptorPath = Path.GetFullPath(descriptorPath);
        string sidecars = SidecarFolder(descriptorPath, "meshes");
        var files = new List<BundleFile>();
        AddDrawable(files, descriptorPath, sidecars, drawable, imageFormat, writeImage);
        Save(files);
    }

    public static void WriteDictionary(string descriptorPath, IReadOnlyList<StaticDrawableEntry> entries,
        TextureImageFormat imageFormat, Action<Stream, Texture, TextureImageFormat>? writeImage)
    {
        descriptorPath = Path.GetFullPath(descriptorPath);
        string root = Path.GetDirectoryName(descriptorPath)!;
        string sidecars = SidecarFolder(descriptorPath, "models");
        var files = new List<BundleFile>();
        var index = new Document();

        // Like CFiveDrawableDictionaryExportWorker.IsOnlyOneSkeleton (0x19207D0), members share one .skel when their
        // skeletons agree. OpenIV compares only the data CRC; the full comparison here also keeps flags and names.
        var skeletons = entries.Select(entry => entry.Drawable.Skeleton).OfType<DrawableSkeleton>().ToArray();
        string? sharedSkeleton = null;
        if (skeletons.Length > 0 && skeletons.All(skeleton => skeleton.ContentEquals(skeletons[0])))
        {
            sharedSkeleton = ReferenceStem(descriptorPath) + ".skel";
            files.Add(TextFile(Path.Combine(root, sidecars, sharedSkeleton), DrawableSkeletonText.Describe(skeletons[0])));
        }
        foreach (var entry in entries.OrderBy(entry => entry.Hash))
        {
            string name = FormattableString.Invariant($"0x{entry.Hash:X8}.odr");
            string modelFile = Path.Combine(root, sidecars, name);
            AddDrawable(files, modelFile, "", entry.Drawable, imageFormat, writeImage, sharedSkeleton);
            index.Line($"{sidecars}\\{name}");
        }
        files.Add(TextFile(descriptorPath, index.Finish()));
        Save(files);
    }

    static void AddDrawable(List<BundleFile> files, string descriptor, string subfolder, StaticDrawable drawable,
        TextureImageFormat imageFormat, Action<Stream, Texture, TextureImageFormat>? writeImage, string? sharedSkeleton = null)
    {
        var document = new Document();
        WriteShaders(document, files, descriptor, drawable.Shaders, imageFormat, writeImage);
        if (drawable.Skeleton == null)
            document.Line("Skeleton null");
        else if (sharedSkeleton != null)
            document.Line($"Skeleton {sharedSkeleton}");
        else
            document.Line($"Skeleton {AddSidecar(files, descriptor, subfolder, ".skel", DrawableSkeletonText.Describe(drawable.Skeleton))}");
        document.Open("LodGroup");
        document.Line($"Center {Vector(drawable.Center)}");
        document.Line(FormattableString.Invariant($"Radius {drawable.Radius:R}"));
        document.Line($"AABBMin {Vector(drawable.BoundsMin)}");
        document.Line($"AABBMax {Vector(drawable.BoundsMax)}");
        for (int lodIndex = 0; lodIndex < LodNames.Length; lodIndex++)
        {
            var lod = drawable.Lods[lodIndex];
            string title = FormattableString.Invariant($"{LodNames[lodIndex]} {lod.Distance:R}");
            if (lod.Models.Count == 0)
            {
                document.Line(title);
                continue;
            }

            document.Open(title);
            for (int modelIndex = 0; modelIndex < lod.Models.Count; modelIndex++)
            {
                var model = lod.Models[modelIndex];
                string filename = FormattableString.Invariant($"{ReferenceStem(descriptor)}_{LodNames[lodIndex].ToLowerInvariant()}_{modelIndex}.mesh");
                string reference = subfolder.Length == 0 ? filename : $"{subfolder}\\{filename}";
                document.Line(FormattableString.Invariant($"{reference} {model.Flags}"));
                string meshPath = Path.Combine(Path.GetDirectoryName(descriptor)!, subfolder, filename);
                files.Add(TextFile(meshPath, WriteMesh(model)));
            }
            document.Close();
        }
        document.Close();
        document.Line(drawable.Joints == null ? "Joints null"
            : $"Joints {AddSidecar(files, descriptor, subfolder, ".joints", drawable.Joints.Describe())}");
        // gtaDrawableExportWorker.ExportGTA (0x192115C) names the sidecars after the drawable: .light and .bound.
        document.Line(drawable.Lights == null ? "Light null"
            : $"Light {AddSidecar(files, descriptor, subfolder, ".light", drawable.Lights.Describe())}");
        document.Line(drawable.Bound == null ? "Bound null"
            : $"Bound {AddSidecar(files, descriptor, subfolder, ".bound", drawable.Bound)}");
        files.Add(TextFile(descriptor, document.Finish()));
    }

    /// <summary>Adds a sidecar named after the descriptor beside its meshes and returns the relative reference.</summary>
    static string AddSidecar(List<BundleFile> files, string descriptor, string subfolder, string extension, string text)
    {
        string filename = ReferenceStem(descriptor) + extension;
        files.Add(TextFile(Path.Combine(Path.GetDirectoryName(descriptor)!, subfolder, filename), text));
        return subfolder.Length == 0 ? filename : $"{subfolder}\\{filename}";
    }

    static void WriteShaders(Document document, List<BundleFile> files, string descriptor,
        IReadOnlyList<StaticDrawableShader> shaders, TextureImageFormat imageFormat, Action<Stream, Texture, TextureImageFormat>? writeImage)
    {
        string textureFolder = SidecarFolder(descriptor, "textures");
        var embedded = new Dictionary<string, Texture>(StringComparer.OrdinalIgnoreCase);
        document.Open("Shaders");
        foreach (var shader in shaders)
        {
            document.Open(shader.Definition.Preset);
            for (int index = 0; index < shader.Definition.Parameters.Count; index++)
            {
                var parameter = shader.Definition.Parameters[index];
                var value = shader.Values[index];
                string parameterValue;
                if (!parameter.IsSampler)
                    parameterValue = ParameterVector(value.Vector, parameter.Components);
                else if (value.Texture is not { } reference)
                    parameterValue = "*NULL*";
                else if (reference.Embedded is not { } texture)
                    parameterValue = ExternalTextureName(reference.Name);
                else
                {
                    parameterValue = $"{textureFolder}\\{texture.Name}.otx";
                    if (embedded.TryGetValue(texture.Name, out var previous))
                    {
                        if (!ReferenceEquals(previous, texture))
                            throw new InvalidDataException($"Multiple embedded textures use the name '{texture.Name}'.");
                    }
                    else
                    {
                        embedded.Add(texture.Name, texture);
                        AddEmbeddedTexture(files, Path.Combine(Path.GetDirectoryName(descriptor)!, textureFolder),
                            texture, imageFormat, writeImage);
                    }
                }
                document.Line($"{parameter.Name} {parameterValue}");
            }
            document.Close();
        }
        document.Close();
    }

    static string ExternalTextureName(string name)
    {
        if (name.Length == 0 || name.Any(character => character <= ' ' || character > '~' || character is '{' or '}') ||
            name.Equals("*NULL*", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".otx", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"The external texture reference '{name}' cannot be represented in an ODR shader.");
        return name;
    }

    static void AddEmbeddedTexture(List<BundleFile> files, string folder, Texture texture, TextureImageFormat imageFormat,
        Action<Stream, Texture, TextureImageFormat>? writeImage)
    {
        if (imageFormat != TextureImageFormat.Dds && writeImage == null)
            throw new NotSupportedException("This tool exports embedded drawable textures only as DDS.");
        string imageName = texture.Name + OtdFile.ImageExtension(imageFormat);
        string otx = OtdFile.DescribeOtx(texture, imageName);
        files.Add(new BundleFile(Path.Combine(folder, imageName), stream =>
        {
            if (imageFormat == TextureImageFormat.Dds)
                stream.Write(DdsWriter.Write(texture));
            else
                writeImage!(stream, texture, imageFormat);
        }));
        files.Add(TextFile(Path.Combine(folder, texture.Name + ".otx"), otx));
    }

    static string WriteMesh(StaticDrawableModel model)
    {
        var document = new Document();
        document.Line("Locked False");
        document.Line($"Skinned {model.Skinned}");
        document.Line(FormattableString.Invariant($"BoneCount {model.BoneCount}"));
        document.Line(FormattableString.Invariant($"Mask {model.DrawMask}"));
        document.Open("Bounds");
        foreach (var bounds in model.Bounds)
        {
            document.Open("Aabb");
            document.Line($"Min {Vector(bounds.Min)}");
            document.Line($"Max {Vector(bounds.Max)}");
            document.Close();
        }
        document.Close();
        document.Open("Geometries");
        foreach (var geometry in model.Geometries)
        {
            document.Open("Geometry");
            document.Line(FormattableString.Invariant($"ShaderIndex {geometry.ShaderIndex}"));
            // ExportGeometry (0x1951240) marks a mapping that differs from the model's bone count as compact.
            bool compact = model.Skinned && geometry.BoneIds.Length != model.BoneCount;
            document.Line($"Flags {BufferFlags(geometry.VertexBufferFlags, compact)}");
            document.Line($"VertexDeclaration {geometry.Layout.Name}");
            document.Open(FormattableString.Invariant($"Indices {geometry.Indices.Length}"));
            foreach (var row in geometry.Indices.Chunk(15))
                document.Line(string.Join(' ', row.Select(index => index.ToString(CultureInfo.InvariantCulture))));
            document.Close();
            document.Open(FormattableString.Invariant($"Vertices {geometry.Vertices.Length}"));
            foreach (var vertex in geometry.Vertices)
                document.Line(VertexRow(geometry.Layout, vertex, geometry.BoneIds));
            document.Close();
            document.Close();
        }
        document.Close();
        return document.Finish();
    }

    static string BufferFlags(byte flags, bool compact)
    {
        if ((flags & ~5) != 0)
            throw new InvalidDataException("A mesh has vertex buffer flags that this exporter cannot represent.");
        var names = new List<string>(3);
        if ((flags & 1) != 0)
            names.Add("FLAG_VB_DYNAMIC");
        if ((flags & 4) != 0)
            names.Add("FLAG_VB_READ_WRITE");
        if (compact)
            names.Add("FLAG_COMPACT_BONE_MAPPING");
        return names.Count == 0 ? "-" : string.Join(' ', names);
    }

    /// <summary>
    /// One vertex row in declaration order (CFormatsBufferWorker.ExportVertexData, 0x194A62C): blend weights as
    /// fractions of 255, blend indices through the geometry's bone mapping unless the third index is 255, and colors
    /// as their stored bytes.
    /// </summary>
    static string VertexRow(StaticDrawableVertexLayout layout, StaticDrawableVertex vertex, ushort[] boneIds)
    {
        var elements = new List<string>(layout.ElementCount) { Vector(vertex.Position) };
        if (layout.Has(1))
            elements.Add(string.Join(' ', Bytes(vertex.BlendWeights).Select(value => (value / 255f).ToString("R", CultureInfo.InvariantCulture))));
        if (layout.Has(2))
        {
            var indices = Bytes(vertex.BlendIndices);
            bool raw = indices[2] == byte.MaxValue;
            elements.Add(string.Join(' ', indices.Select(value => (raw ? value : MapBone(value)).ToString(CultureInfo.InvariantCulture))));
        }
        if (layout.Has(3))
            elements.Add(Vector(vertex.Normal));
        if (layout.Has(4))
            elements.Add(string.Join(' ', Bytes(vertex.Color)));
        if (layout.Has(5))
            elements.Add(string.Join(' ', Bytes(vertex.Color1)));
        if (layout.Has(6))
            elements.Add(FormattableString.Invariant($"{vertex.Texcoord.X:R} {vertex.Texcoord.Y:R}"));
        if (layout.Has(7))
            elements.Add(FormattableString.Invariant($"{vertex.Texcoord1.X:R} {vertex.Texcoord1.Y:R}"));
        if (layout.Has(14))
            elements.Add(ParameterVector(vertex.Tangent, 4));
        return string.Join(" / ", elements);

        int MapBone(byte slot) => slot < boneIds.Length ? boneIds[slot]
            : throw new InvalidDataException("Skinning data is present in vertex buffer, but bone mapping does not exist.");
        static byte[] Bytes(uint value) => [(byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24)];
    }

    static string Vector(Vector3 vector) => FormattableString.Invariant($"{vector.X:R} {vector.Y:R} {vector.Z:R}");

    static string Vector(Vector4 vector) => float.IsNaN(vector.W)
        ? Vector(new Vector3(vector.X, vector.Y, vector.Z))
        : FormattableString.Invariant($"{vector.X:R} {vector.Y:R} {vector.Z:R} {vector.W:R}");

    static string ParameterVector(Vector4 vector, int components) => components switch
    {
        1 => vector.X.ToString("R", CultureInfo.InvariantCulture),
        2 => FormattableString.Invariant($"{vector.X:R} {vector.Y:R}"),
        3 => Vector(new Vector3(vector.X, vector.Y, vector.Z)),
        4 => FormattableString.Invariant($"{vector.X:R} {vector.Y:R} {vector.Z:R} {vector.W:R}"),
        _ => throw new InvalidDataException("Unsupported drawable shader parameter size."),
    };

    static string SidecarFolder(string path, string suffix) => $"{ReferenceStem(path)}_{suffix}";

    static string ReferenceStem(string path)
    {
        string stem = Path.GetFileNameWithoutExtension(path);
        string ascii = new(stem.Select(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_').ToArray());
        return ascii.Length <= 96 ? ascii : FormattableString.Invariant($"{ascii[..87]}_{GtaHash.Joaat(stem):X8}");
    }

    static BundleFile TextFile(string path, string text) => new(path, stream => stream.Write(Encoding.ASCII.GetBytes(text)));

    static void Save(List<BundleFile> files)
    {
        var directories = files.Select(file => Path.GetDirectoryName(file.Path)!).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(directory => directory.Length).ToArray();
        if (files.Select(file => file.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Count ||
            files.Any(file => File.Exists(file.Path) || Directory.Exists(file.Path)))
            throw new IOException("A descriptor or mesh sidecar already exists. Choose an unused export path.");

        var written = new List<string>();
        var createdDirectories = new List<string>();
        try
        {
            foreach (string directory in directories)
            {
                if (!Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                    createdDirectories.Add(directory);
                }
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException($"The drawable bundle directory '{directory}' is a link.");
            }
            foreach (var file in files)
            {
                using var output = new FileStream(file.Path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                written.Add(file.Path);
                file.Write(output);
            }
        }
        catch
        {
            foreach (string file in written)
            {
                try { File.Delete(file); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            for (int index = createdDirectories.Count - 1; index >= 0; index--)
            {
                try { Directory.Delete(createdDirectories[index]); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            throw;
        }
    }

    sealed class Document
    {
        readonly StringBuilder text = new("Version 165 32\r\n{\r\n");
        int indent = 1;

        public void Line(string value) => text.Append('\t', indent).Append(value).Append("\r\n");

        public void Open(string name)
        {
            Line(name);
            Line("{");
            indent++;
        }

        public void Close()
        {
            indent--;
            Line("}");
        }

        public string Finish()
        {
            Close();
            return text.ToString();
        }
    }
}
