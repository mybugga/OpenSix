using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>Triangle meshes, bind poses, materials and collision in a GTA V Xbox 360 drawable.</summary>
public sealed partial class XenonDrawableFile
{
    public IReadOnlyList<Drawable> Drawables { get; }
    public XenonDrawableBounds Collision { get; }
    public IReadOnlyList<string> Issues { get; }

    XenonDrawableFile(List<Drawable> drawables, XenonDrawableBounds bounds, List<string> issues) =>
        (Drawables, Collision, Issues) = (drawables, bounds, issues);

    public static XenonDrawableFile Load(byte[] file, string fileName)
    {
        var (resource, entries) = XenonDrawableBounds.Open(file, fileName);
        var bounds = XenonDrawableBounds.Read(resource, entries);
        var drawables = new List<Drawable>();
        var issues = new List<string>();
        var reader = new Reader(resource, issues);
        foreach (var entry in entries)
        {
            if (entry.Address is 0 or uint.MaxValue)
                continue;
            try
            {
                if (reader.ReadDrawable(entry.Address, entry.Name) is { } drawable)
                    drawables.Add(drawable);
            }
            catch (Exception error) when (error is InvalidDataException or OverflowException)
            {
                issues.Add($"{entry.Name}: {error.Message}");
            }
        }
        return new(drawables, bounds, issues);
    }

    internal sealed partial class Reader(Rsc7Resource resource, List<string> issues)
    {
        public Drawable? ReadDrawable(uint address, string name, bool allowEmpty = false,
            uint? sharedShaderGroup = null, int? fragmentParentBone = null)
        {
            // rmcDrawable embeds grmLodGroup after its shader and skeleton pointers.
            var root = resource.Resolve(address, 0x50);
            uint shaderGroup = sharedShaderGroup ?? Word(root[8..]);
            var (textures, shaders) = ReadShaders(shaderGroup, name);
            var bindPose = ReadBindPose(Word(root[0x0C..]), name);
            var drawable = new Drawable
            {
                Name = name,
                BoundsMin = Vector(root[0x20..]),
                BoundsMax = Vector(root[0x30..]),
                EmbeddedTextures = textures,
                Skeleton = bindPose?.Skeleton,
            };
            drawable.Shaders.AddRange(shaders);
            for (int lod = 0; lod < drawable.Lods.Length; lod++)
            {
                uint pointer = Word(root[(0x40 + lod * 4)..]);
                if (pointer is 0 or uint.MaxValue)
                    continue;
                try
                {
                    var models = PointerArray(resource.Resolve(pointer, 8));
                    // Xenon FixChildPositions rewrites the first two LODs using the
                    // root bone index plus one for high and plus two for medium.
                    byte? fragmentBinding = lod < 2 && fragmentParentBone is int bone ? unchecked((byte)(bone + lod + 1)) : null;
                    for (int i = 0; i < models.Length; i += 4)
                        ReadModel(Word(models[i..]), drawable.Lods[lod], bindPose, fragmentBinding, $"{name}, LOD {lod + 1}, model {i / 4 + 1}");
                }
                catch (Exception error) when (error is InvalidDataException or OverflowException)
                {
                    issues.Add($"{name}, LOD {lod + 1}: {error.Message}");
                }
            }
            return allowEmpty || drawable.Lods.Any(lod => lod.Count > 0) ? drawable : null;
        }

        void ReadModel(uint address, List<DrawableGeometry> output, BindPose? bindPose, byte? fragmentBinding, string name)
        {
            try
            {
                var model = resource.Resolve(address, 0x1C);
                var skin = model[0x15] != 0 ? bindPose : null;
                byte bone = model[0x19] != 1 && fragmentBinding.HasValue ? fragmentBinding.Value : model[0x17];
                var rigid = skin == null ? GetRigidBinding(bindPose, bone) : null;
                var geometries = PointerArray(model[4..]);
                uint materialAddress = Word(model[0x10..]);
                var materials = materialAddress is 0 or uint.MaxValue || geometries.IsEmpty
                    ? []
                    : ReadMaterials(materialAddress, geometries.Length / 2, name);
                for (int i = 0; i < geometries.Length; i += 4)
                {
                    try
                    {
                        int material = materials.IsEmpty ? ushort.MaxValue : Half(materials[(i / 2)..]);
                        ReadGeometry(Word(geometries[i..]), material, output, skin, rigid, $"{name}, geometry {i / 4 + 1}");
                    }
                    catch (Exception error) when (error is InvalidDataException or OverflowException)
                    {
                        issues.Add($"{name}, geometry {i / 4 + 1}: {error.Message}");
                    }
                }
            }
            catch (Exception error) when (error is InvalidDataException or OverflowException)
            {
                issues.Add($"{name}: {error.Message}");
            }
        }

        ReadOnlySpan<byte> ReadMaterials(uint address, int bytes, string name)
        {
            try
            {
                return resource.Resolve(address, bytes);
            }
            catch (InvalidDataException error)
            {
                issues.Add($"{name}, material indices: {error.Message}");
                return [];
            }
        }

        ReadOnlySpan<byte> PointerArray(ReadOnlySpan<byte> array)
        {
            int count = Half(array[4..]);
            if (count > Half(array[6..]))
                throw new InvalidDataException("An Xbox 360 array count exceeds its capacity.");
            return count == 0 ? [] : resource.Resolve(Word(array), count * 4);
        }
    }

    static Vector3 Vector(ReadOnlySpan<byte> data) => new(Float(data), Float(data[4..]), Float(data[8..]));
    static float Float(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadSingleBigEndian(data);
    static ushort Half(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt16BigEndian(data);
    static uint Word(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt32BigEndian(data);
}
