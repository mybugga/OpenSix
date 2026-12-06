using System.Globalization;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Imaging;
using static OpenSix.Core.Formats.GtaIv.GtaIvDrawableImportText;
using Drawable = OpenSix.Core.Formats.GtaIv.GtaIvDrawableImportText.Drawable;

namespace OpenSix.Core.Formats.GtaIv;

public static partial class WftOpenFormats
{
    static readonly string[] GroupScalarNames = ["strength", "forceTransmissionScaleUp", "forceTransmissionScaleDown", "jointStiffness",
        "minSoftAngle1", "maxSoftAngle1", "maxSoftAngle2", "maxSoftAngle3", "rotationSpeed", "rotationStrength",
        "restoringStrength", "restoringMaxTorque", "latchStrength"];
    static readonly string[] GroupPropertyNames = [..GroupScalarNames, "disappearsWhenDead", "minDamageForce", "damageHealth"];

    static FragmentGroup[] ReadOftGroups(IEnumerable<Node> nodes, string directory, Drawable root,
        Func<Stream, TextureImageFormat, TexturePixels>? readImage)
    {
        var groups = new List<FragmentGroup>();
        int childCount = 0;
        var boneNames = root.Skeleton!.Bones.ToLookup(bone => GtaHash.JoaatUtf16(bone.Name));
        ReadGroups(nodes.ToArray(), byte.MaxValue);
        return groups.ToArray();

        void ReadGroups(Node[] siblings, byte parent)
        {
            if (siblings.Length > 127 || groups.Count + siblings.Length > 255)
                throw new InvalidDataException("The OFT fragment has too many physical groups.");
            int index = groups.Count;
            var subgroups = new Node[siblings.Length][];
            for (int i = 0; i < siblings.Length; i++)
            {
                var node = siblings[i];
                var tokens = node.Tokens;
                if (tokens.Length != 2 || tokens[1].Length >= 44 || tokens[1].Any(character => character is < '!' or > '~'))
                    throw new InvalidDataException("An OFT physical group needs a name of at most 43 printable ASCII characters.");
                string name = tokens[1];
                var fields = Properties(node.Block.Where(field => !IsOftField(field, "child") && !IsOftField(field, "group")), GroupPropertyNames);
                var childNodes = node.Block.Where(field => IsOftField(field, "child")).ToArray();
                if (childNodes.Length > byte.MaxValue - childCount)
                    throw new InvalidDataException("The OFT fragment has too many physical children.");
                childCount += childNodes.Length;
                FragmentChild[] children = [];
                if (childNodes.Length > 0)
                {
                    var matches = boneNames[GtaHash.JoaatUtf16(name)].ToArray();
                    if (matches.Length != 1)
                        throw new InvalidDataException($"The OFT physical group '{name}' requires one matching skeleton bone.");
                    ushort boneIndex = matches[0].Index;
                    children = childNodes.Select(child => ReadOftChild(child, boneIndex, directory, root, readImage)).ToArray();
                }
                subgroups[i] = node.Block.Where(field => IsOftField(field, "group")).ToArray();
                groups.Add(new FragmentGroup(name, parent, byte.MaxValue, (byte)subgroups[i].Length,
                    GroupScalarNames.Select(key => ReadOftNumber(Require(fields, key))).ToArray(),
                    (byte)ReadOftUnsigned(Require(fields, "disappearsWhenDead"), byte.MaxValue),
                    ReadOftNumber(Require(fields, "minDamageForce")), ReadOftNumber(Require(fields, "damageHealth")), children));
            }
            for (int i = 0; i < siblings.Length; i++)
            {
                if (subgroups[i].Length == 0)
                    continue;
                int group = index + i;
                groups[group] = groups[group] with { FirstSubgroup = checked((byte)groups.Count) };
                ReadGroups(subgroups[i], (byte)group);
            }
        }
    }

    static FragmentChild ReadOftChild(Node node, ushort boneIndex, string directory, Drawable root,
        Func<Stream, TextureImageFormat, TexturePixels>? readImage)
    {
        var references = node.Tokens;
        if (references.Length != 3)
            throw new InvalidDataException("An OFT child requires normal and damaged drawable references.");
        var fields = Properties(node.Block, "pristineMass", "damagedMass", "f50");
        float mass = ReadOftNumber(Require(fields, "pristineMass"));
        float damagedMass = ReadOftNumber(Require(fields, "damagedMass"));
        if (mass <= 0 || damagedMass < 0)
            throw new InvalidDataException("An OFT child requires a positive pristine mass and nonnegative damaged mass.");
        if (references[1].Equals("null", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("OFT import requires a normal drawable for each physical child.");
        var normal = ReadOftChildDrawable(references[1], directory, root, readImage, damaged: false);
        var damaged = references[2].Equals("null", StringComparison.OrdinalIgnoreCase) ? null
            : ReadOftChildDrawable(references[2], directory, root, readImage, damaged: true);
        return new FragmentChild(boneIndex, mass, damagedMass, ReadOftMatrix(Require(fields, "f50"), FragmentMatrixLabel), normal, damaged);
    }

    static FragmentChildDrawable ReadOftChildDrawable(string reference, string directory, Drawable root,
        Func<Stream, TextureImageFormat, TexturePixels>? readImage, bool damaged)
    {
        string path = OtdFile.ResolveSibling(directory, reference, ".child");
        var fields = Properties(ReadNodes(path, "Version 112 2", maxDepth: GtaIvCollisionOpenFormats.MaxDepth * 2 + 4),
            "drawable", "boundTransform", "bound");
        var drawableFields = ReadOftBlock(Require(fields, "drawable"));
        if (drawableFields.Any(line => IsOftField(line, "skel")))
            throw new NotSupportedException("OFT child drawables must use the fragment skeleton.");
        var drawable = ReadDrawable(0, drawableFields, Path.GetDirectoryName(path)!, readImage, root.Shaders, root.Skeleton);
        var transform = ReadOftMatrix(Require(fields, "boundTransform"));
        var bound = ReadOftBound(ReadOftBlock(Require(fields, "bound")), damaged);
        return new FragmentChildDrawable(drawable, transform, bound, drawableFields.Any(line => IsOftField(line, "shadinggroup")));
    }

    static FragmentBound? ReadOftBound(List<Node> lines, bool damaged)
    {
        if (lines is [var empty] && IsOftField(empty, "empty") && empty.Tokens.Length == 1 && empty.Body == null)
            return null;
        var types = lines.Where(line => IsOftField(line, "Type")).ToArray();
        if (types.Length != 1)
            throw new InvalidDataException("An OFT child collision requires exactly one Type field.");
        string type = ReadOftValues(types[0], 1)[1];
        bool composite = type.Equals("BoundComposite", StringComparison.OrdinalIgnoreCase);
        if (composite || type.Equals("BoundCurvedGeometry", StringComparison.OrdinalIgnoreCase))
        {
            if (composite && !damaged)
                throw new NotSupportedException("OFT BoundComposite child collision is supported only for damaged drawables.");
            var bound = GtaIvCollisionOpenFormats.ReadEmbeddedBound(lines);
            return new FragmentBound((FragmentBoundType)bound.Type, bound.Radius, bound.WorldRadius, bound.Min, bound.Max,
                bound.CentroidPresent == 0 ? null : bound.Centroid, bound.CgPresent == 0 ? null : bound.CenterOfMass,
                0, 0, 0, null, null, null, null) { Embedded = bound };
        }
        var kind = type.ToLowerInvariant() switch
        {
            "boundsphere" => FragmentBoundType.Sphere,
            "boundcapsule" => FragmentBoundType.Capsule,
            "boundbox" => FragmentBoundType.Box,
            "boundgeometry" => FragmentBoundType.Geometry,
            "boundbvh" => FragmentBoundType.Bvh,
            _ => throw new NotSupportedException($"OFT import does not support child collision type '{type}'."),
        };
        string[] shapeProperties = kind switch
        {
            FragmentBoundType.Capsule => ["Material", "CapsuleRadius", "CapsuleHeight"],
            FragmentBoundType.Box => ["Material", "Margin", "VertexScale", "VertexOffset"],
            FragmentBoundType.Geometry => ["Margin", "VertexScale", "VertexOffset", "Polygons", "Vertices", "Shrunk", "Materials"],
            FragmentBoundType.Bvh => ["Margin", "VertexScale", "VertexOffset", "Polygons", "Vertices", "Materials"],
            _ => ["Material"],
        };
        var fields = Properties(lines, ["Type", "CentroidPresent", "CGPresent", "Radius", "WorldRadius", "AABBMax", "AABBMin",
            "Centroid", "CenterOfMass", ..shapeProperties]);
        Vector4? margin = kind is FragmentBoundType.Box or FragmentBoundType.Geometry or FragmentBoundType.Bvh
            ? ReadOftVector(Require(fields, "Margin")) : null;
        CapsuleDimensions? capsule = kind == FragmentBoundType.Capsule
            ? new(ReadOftNumber(Require(fields, "CapsuleRadius")), ReadOftNumber(Require(fields, "CapsuleHeight"))) : null;
        BoxDimensions? box = kind == FragmentBoundType.Box
            ? new(ReadOftVector(Require(fields, "VertexScale")), ReadOftVector(Require(fields, "VertexOffset"))) : null;
        var centroid = ReadOptionalVector("CentroidPresent", "Centroid");
        var center = ReadOptionalVector("CGPresent", "CenterOfMass");
        float radius = ReadOftNumber(Require(fields, "Radius"));
        float worldRadius = ReadOftNumber(Require(fields, "WorldRadius"));
        var min = ReadOftVector(Require(fields, "AABBMin"));
        var max = ReadOftVector(Require(fields, "AABBMax"));
        if (radius < 0 || kind == FragmentBoundType.Sphere && radius == 0 || worldRadius < 0 ||
            capsule is { Radius: <= 0 } or { Height: < 0 } || margin is { X: < 0 } or { Y: < 0 } or { Z: < 0 } ||
            min.X > max.X || min.Y > max.Y || min.Z > max.Z)
            throw new InvalidDataException($"An OFT {type} collision has invalid dimensions or bounds.");
        if (kind is FragmentBoundType.Geometry or FragmentBoundType.Bvh)
        {
            var geometry = GtaIvCollisionOpenFormats.ReadEmbeddedGeometry(fields, bvh: kind == FragmentBoundType.Bvh);
            return new FragmentBound(kind, radius, worldRadius, min, max, centroid, center, 0, 0, 0, null, null, margin, geometry);
        }
        var material = ReadOftValues(Require(fields, "Material"), 3);
        return new FragmentBound(kind, radius, worldRadius, min, max, centroid, center, (byte)ReadOftUnsigned(material[1], "Material", byte.MaxValue),
            (byte)ReadOftUnsigned(material[2], "Material", byte.MaxValue), (ushort)ReadOftUnsigned(material[3], "Material", ushort.MaxValue),
            capsule, box, margin, null);

        Vector4? ReadOptionalVector(string flag, string name)
        {
            bool present = ReadOftUnsigned(Require(fields, flag), 1) != 0;
            if (fields.TryGetValue(name, out var node) != present)
                throw new InvalidDataException($"The OFT {type} {name} field does not match its presence flag.");
            return node == null ? null : ReadOftVector(node);
        }
    }

    static Matrix4x4[] ReadChildTransforms(Node node, int count)
    {
        if (node.Tokens is not [_, FragmentMatrixLabel] || (node.Body?.Count ?? 0) != count)
            throw new InvalidDataException("The OFT child matrix list must match the physical children.");
        var matrices = new Matrix4x4[count];
        for (int i = 0; i < count; i++)
        {
            var item = node.Block[i];
            if (item.Name != i.ToString(CultureInfo.InvariantCulture))
                throw new InvalidDataException("The OFT child matrix indices must be in ascending order from zero.");
            matrices[i] = ReadOftMatrix(item);
        }
        return matrices;
    }

    static Matrix4x4 ReadOftMatrix(Node node, string? label = null)
    {
        var tokens = node.Tokens;
        if ((label == null ? tokens.Length != 1 : tokens.Length != 2 || tokens[1] != label) || node.Block.Count != 4)
            throw new InvalidDataException($"The OFT {node.Name} matrix requires four rows.");
        var rows = node.Block.Select(row => ReadOftValues(row, 2).Select(ParseFloat).ToArray()).ToArray();
        return new Matrix4x4(rows[0][0], rows[0][1], rows[0][2], 0, rows[1][0], rows[1][1], rows[1][2], 0,
            rows[2][0], rows[2][1], rows[2][2], 0, rows[3][0], rows[3][1], rows[3][2], 1);
    }

    static bool IsOftField(Node node, string name) => node.Name.Equals(name, StringComparison.OrdinalIgnoreCase);

    internal sealed record FragmentGroup(string Name, byte Parent, byte FirstSubgroup, byte SubgroupCount, float[] Scalars,
        byte DisappearsWhenDead, float MinDamageForce, float DamageHealth, FragmentChild[] Children);
    internal sealed record FragmentChild(ushort BoneIndex, float Mass, float DamagedMass, Matrix4x4 Matrix,
        FragmentChildDrawable Normal, FragmentChildDrawable? Damaged);
    internal sealed record FragmentChildDrawable(Drawable Drawable, Matrix4x4 Transform, FragmentBound? Bound, bool HasOwnShaders);
    internal enum FragmentBoundType : byte { Sphere = 0, Capsule = 1, Box = 3, Geometry = 4, CurvedGeometry = 5, Bvh = 10, Composite = 12 }
    internal sealed record FragmentBound(FragmentBoundType Type, float Radius, float WorldRadius, Vector4 Min, Vector4 Max, Vector4? Centroid,
        Vector4? Center, byte Material, byte MaterialFlags, ushort MaterialUserData, CapsuleDimensions? Capsule, BoxDimensions? Box,
        Vector4? Margin, GtaIvCollisionOpenFormats.MeshData? Geometry)
    {
        public GtaIvCollisionOpenFormats.BoundData? Embedded { get; init; }
    }
    internal readonly record struct CapsuleDimensions(float Radius, float Height);
    internal readonly record struct BoxDimensions(Vector4 Scale, Vector4 Offset);
}
