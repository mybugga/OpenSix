using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using static OpenSix.Core.Formats.GtaIv.GtaIvDrawableImportText;

namespace OpenSix.Core.Formats.GtaIv;

internal static class GtaIvSkeletonImport
{
    internal static readonly string[] SkeletonFlags = ["UnknownFlag0", "HaveBoneMappings", "HaveBoneWorldOrient", "AuthoredOrientation"];
    internal static readonly string[] BoneFlags = ["LockRotXYZ", "LockRotX", "LockRotY", "LockRotZ", "LimitRotX", "LimitRotY", "LimitRotZ",
        "LockTransX", "LockTransY", "LockTransZ", "LimitTransX", "LimitTransY", "LimitTransZ", "LockScaleX", "LockScaleY",
        "LockScaleZ", "LimitScaleX", "LimitScaleY", "LimitScaleZ", "Invisible"];
    internal static readonly string[] BoneVectors = ["LocalOffset", "RotationEuler", "RotationQuaternion", "Scale", "WorldOffset", "Orient",
        "Sorient", "TransMin", "TransMax", "RotMin", "RotMax"];

    // OpenIV leaves component W out of padded three-component vectors.
    internal const uint PaddedFloat = 0x7F800001;
    internal const uint HaveBoneMappings = 1u << 1;
    internal const uint HaveBoneWorldOrient = 1u << 2;
    static readonly string[] BoneProperties = ["Flags", "Index", "Id", "Mirror", "Children", ..BoneVectors];

    internal sealed record Skeleton(string SourcePath, uint Signature, uint Flags, Bone[] Bones);
    internal sealed record Bone(string Name, ushort Index, ushort Id, ushort Mirror, int Parent, uint Flags, Vector4[] Vectors)
    {
        internal Vector4 LocalOffset => Vectors[0];
        internal Vector4 RotationEuler => Vectors[1];
        internal Vector4 Orient => Vectors[5];
        internal Vector4 SOrient => Vectors[6];
    }

    internal static Skeleton Read(string path)
    {
        path = Path.GetFullPath(path);
        var root = Properties(ReadNodes(path, "Version 107 11", maxDepth: 512), "NumBones", "Flags", "bone");
        ushort count = (ushort)SingleValue(Require(root, "NumBones"), 1, 4096);
        uint flags = ReadFlags(Require(root, "Flags"), SkeletonFlags);
        var bones = new List<Bone>(count);
        ReadBone(Require(root, "bone"), -1);
        if (bones.Count != count)
            throw new InvalidDataException("The IV skeleton bone count does not match its hierarchy.");
        if ((flags & HaveBoneMappings) != 0 && bones.Select(bone => bone.Id).Distinct().Count() != count)
            throw new InvalidDataException("The IV skeleton bone mapping contains duplicate IDs.");
        return new Skeleton(path, GtaHash.JoaatUtf16(Path.GetFileName(path)), flags, bones.ToArray());

        void ReadBone(Node node, int parent)
        {
            if (!node.Name.Equals("bone", StringComparison.OrdinalIgnoreCase) || node.Tokens.Length != 2 || bones.Count >= count)
                throw new InvalidDataException("The IV skeleton contains an invalid bone node.");
            string name = node.Tokens[1];
            OtdFile.ValidateExportName(name);
            var properties = Properties(node.Block, BoneProperties);
            int index = SingleValue(Require(properties, "Index"), 0, count - 1);
            if (index != bones.Count)
                throw new InvalidDataException("IV skeleton indices must follow the order of the bone hierarchy.");
            ushort id = (ushort)SingleValue(Require(properties, "Id"), 0, ushort.MaxValue);
            ushort mirror = (ushort)SingleValue(Require(properties, "Mirror"), 0, count - 1);
            uint boneFlags = ReadFlags(Require(properties, "Flags"), BoneFlags);
            var vectors = BoneVectors.Select(name => ReadBoneVector(Require(properties, name))).ToArray();
            bones.Add(new Bone(name, (ushort)index, id, mirror, parent, boneFlags, vectors));

            if (properties.TryGetValue("Children", out var children))
            {
                if (children.Tokens.Length != 1)
                    throw new InvalidDataException("The IV skeleton Children block takes only bone nodes.");
                foreach (var child in children.Block)
                    ReadBone(child, index);
            }
        }
    }

    static int SingleValue(Node node, int minimum, int maximum)
    {
        if (node.Body != null)
            throw new InvalidDataException($"The IV skeleton property '{node.Name}' requires a single value.");
        return Count(node, minimum, maximum);
    }

    static Vector4 ReadBoneVector(Node node)
    {
        var values = node.Tokens;
        if (node.Body != null || values.Length is < 4 or > 5 ||
            (values.Length == 4 && node.Name.Equals("RotationQuaternion", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException($"The IV skeleton vector '{node.Name}' has an invalid component count.");
        float w = values.Length == 5 ? ParseFloat(values[4]) : BitConverter.UInt32BitsToSingle(PaddedFloat);
        return new Vector4(ParseFloat(values[1]), ParseFloat(values[2]), ParseFloat(values[3]), w);
    }

    static uint ReadFlags(Node node, IReadOnlyList<string> names)
    {
        if (node.Body != null)
            throw new InvalidDataException("IV skeleton flags require a single line.");
        uint flags = 0;
        foreach (string token in node.Tokens.Skip(1))
        {
            int index = 0;
            while (index < names.Count && !names[index].Equals(token, StringComparison.OrdinalIgnoreCase))
                index++;
            if (index == names.Count)
                throw new NotSupportedException($"Unsupported IV skeleton flag '{token}'.");
            flags |= 1u << index;
        }
        return flags;
    }
}
