using System.Globalization;
using System.Numerics;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;
using static OpenSix.Core.Formats.GtaIv.GtaIvDrawableImportText;
using static OpenSix.Core.Formats.GtaIv.WftOpenFormats;

namespace OpenSix.Core.Formats.MaxPayne3;

internal static class MaxPayneSkeletonOpenFormats
{
    internal const string Version = "Version 11 21";
    internal const uint PaddedFloat = 0x7F800001;
    internal static readonly string[] VectorNames = ["LocalOffset", "RotationEuler", "RotationQuaternion", "Scale",
        "WorldOffset", "Orient", "Sorient", "TransMin", "TransMax", "RotMin", "RotMax"];
    static readonly string[] FlagNames = ["LOCK_ROT_XYZ", "LOCK_ROT_X", "LOCK_ROT_Y", "LOCK_ROT_Z", "LIMIT_ROT_X", "LIMIT_ROT_Y",
        "LIMIT_ROT_Z", "LOCK_TRANS_X", "LOCK_TRANS_Y", "LOCK_TRANS_Z", "LIMIT_TRANS_X", "LIMIT_TRANS_Y", "LIMIT_TRANS_Z",
        "LOCK_SCALE_X", "LOCK_SCALE_Y", "LOCK_SCALE_Z", "LIMIT_SCALE_X", "LIMIT_SCALE_Y", "LIMIT_SCALE_Z", "INVISIBLE"];

    internal sealed record Skeleton(bool AuthoredOrientation, Bone[] Bones);
    internal sealed record Bone(string Name, ushort Id, ushort MirrorIndex, int Parent, uint Flags, Vector4[] Vectors);

    internal static Skeleton Read(string path)
    {
        var properties = Properties(ReadNodes(path, Version, maxDepth: 512), "NumBones", "AuthoredOrientation", "Bone");
        int count = Count(Require(properties, "NumBones"), 1, byte.MaxValue);
        var authoredNode = Require(properties, "AuthoredOrientation");
        if (authoredNode.Body != null || authoredNode.Tokens is not [_, var value] || !bool.TryParse(value, out bool authored))
            throw new InvalidDataException("AuthoredOrientation requires a True or False value.");

        var bones = new List<Bone>(count);
        var ids = new Dictionary<ushort, ushort>();
        ReadBone(Require(properties, "Bone"), -1, 0);
        if (bones.Count != count)
            throw new InvalidDataException("The Max Payne 3 skeleton bone count does not match its hierarchy.");
        for (int i = 0; i < bones.Count; i++)
        {
            var bone = bones[i];
            if (!ids.TryGetValue(bone.MirrorIndex, out ushort mirror))
                throw new InvalidDataException($"The Max Payne 3 bone '{bone.Name}' references a missing mirror ID.");
            bones[i] = bone with { MirrorIndex = mirror };
        }
        return new Skeleton(authored, bones.ToArray());

        void ReadBone(Node node, int parent, int depth)
        {
            if (node.Tokens is not [var keyword, var name, var idText] ||
                !keyword.Equals("Bone", StringComparison.OrdinalIgnoreCase) || bones.Count >= count || depth >= 256)
                throw new InvalidDataException("The Max Payne 3 skeleton has an invalid bone node.");
            OtdFile.ValidateExportName(name);
            if (name.Any(character => character > 127) || !ushort.TryParse(idText, NumberStyles.None, CultureInfo.InvariantCulture, out ushort id))
                throw new InvalidDataException("A Max Payne 3 skeleton bone requires an ASCII name and a 16-bit ID.");
            ushort index = (ushort)bones.Count;
            if (!ids.TryAdd(id, index))
                throw new InvalidDataException("The Max Payne 3 skeleton repeats a bone ID.");
            var fields = Properties(node.Block, ["MirrorBoneId", "Flags", "Children", .. VectorNames]);
            var mirror = Require(fields, "MirrorBoneId");
            if (mirror.Body != null)
                throw new InvalidDataException("MirrorBoneId requires a single value.");
            ushort mirrorId = (ushort)Count(mirror, 0, ushort.MaxValue);
            var flags = Require(fields, "Flags");
            if (flags.Body != null)
                throw new InvalidDataException("Max Payne 3 bone flags require a single line.");
            uint bits = 0;
            foreach (string nameOfFlag in flags.Tokens.Skip(1))
            {
                int bit = Array.FindIndex(FlagNames, flag => flag.Equals(nameOfFlag, StringComparison.OrdinalIgnoreCase));
                if (bit < 0)
                    throw new NotSupportedException($"Unsupported Max Payne 3 skeleton flag '{nameOfFlag}'.");
                bits |= 1u << bit;
            }
            var vectors = VectorNames.Select((field, i) => ReadVector(Require(fields, field), i == 2)).ToArray();
            bones.Add(new Bone(name, id, mirrorId, parent, bits, vectors));
            if (!fields.TryGetValue("Children", out var children))
                return;
            if (Count(children, 0, count) != children.Block.Count)
                throw new InvalidDataException("A Max Payne 3 bone's child count does not match its hierarchy.");
            foreach (var child in children.Block)
                ReadBone(child, index, depth + 1);
        }
    }

    static Vector4 ReadVector(Node node, bool quaternion)
    {
        var values = node.Tokens;
        if (node.Body != null || values.Length is < 4 or > 5 || (quaternion && values.Length != 5))
            throw new InvalidDataException($"The Max Payne 3 skeleton vector '{node.Name}' has an invalid component count.");
        return new Vector4(ParseFloat(values[1]), ParseFloat(values[2]), ParseFloat(values[3]),
            values.Length == 5 ? ParseFloat(values[4]) : BitConverter.UInt32BitsToSingle(PaddedFloat));
    }

    internal static (Matrix4x4[] World, Matrix4x4[] Inverse)? BindMatrices(Skeleton skeleton)
    {
        var bones = skeleton.Bones;
        if (!bones.Any(bone => Xyz(bone.Vectors[5]) != Vector3.Zero || Xyz(bone.Vectors[6]) != Vector3.Zero))
            return null;
        var orientations = new Matrix4x4[bones.Length];
        var world = new Matrix4x4[bones.Length];
        var inverse = new Matrix4x4[bones.Length];
        for (int i = 0; i < bones.Length; i++)
        {
            var bone = bones[i];
            var orientation = GtaIvDrawableResourceWriter.EulerRotation(bone.Vectors[6]) *
                GtaIvDrawableResourceWriter.EulerRotation(bone.Vectors[5]);
            if (bone.Parent >= 0)
                orientation *= orientations[bone.Parent];
            orientations[i] = orientation;
            orientation.Translation = Xyz(bone.Vectors[4]);
            if (!Matrix4x4.Invert(orientation, out inverse[i]))
                throw new InvalidDataException($"The Max Payne 3 bone '{bone.Name}' has a singular bind matrix.");
            world[i] = orientation;
        }
        return (world, inverse);

        static Vector3 Xyz(Vector4 value) => new(value.X, value.Y, value.Z);
    }

    internal static string Describe(Skeleton skeleton)
    {
        var bones = skeleton.Bones;
        var children = Enumerable.Range(0, bones.Length).Select(_ => new List<int>()).ToArray();
        for (int i = 1; i < bones.Length; i++)
            children[bones[i].Parent].Add(i);
        var doc = new Document(Version);
        doc.Number("NumBones", bones.Length);
        doc.Line($"AuthoredOrientation {skeleton.AuthoredOrientation}");
        int nextIndex = 0;
        WriteBone(0, 0);
        return doc.Finish();

        void WriteBone(int index, int depth)
        {
            if (index != nextIndex++ || depth >= 256)
                throw new NotSupportedException("Max Payne 3 OpenFormats requires a skeleton in hierarchy order.");
            var bone = bones[index];
            doc.Open(FormattableString.Invariant($"Bone {bone.Name} {bone.Id}"));
            doc.Number("MirrorBoneId", bones[bone.MirrorIndex].Id);
            var flags = FlagNames.Where((_, bit) => (bone.Flags & (1u << bit)) != 0);
            if ((bone.Flags >> FlagNames.Length) != 0)
                throw new NotSupportedException("A Max Payne 3 skeleton bone uses flags outside the native OpenFormats list.");
            string flagList = string.Join(' ', flags);
            doc.Line(flagList.Length == 0 ? "Flags" : "Flags " + flagList);
            for (int i = 0; i < VectorNames.Length; i++)
            {
                var vector = bone.Vectors[i];
                string value = $"{Format(vector.X)} {Format(vector.Y)} {Format(vector.Z)}";
                if (!float.IsNaN(vector.W))
                    value += " " + Format(vector.W);
                doc.Line($"{VectorNames[i]} {value}");
            }
            if (children[index].Count > 0)
            {
                doc.Open(FormattableString.Invariant($"Children {children[index].Count}"));
                foreach (int child in children[index])
                    WriteBone(child, depth + 1);
                doc.Close();
            }
            doc.Close();
        }
    }
}
