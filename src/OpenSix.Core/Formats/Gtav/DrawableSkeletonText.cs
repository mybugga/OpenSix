using System.Globalization;
using System.Numerics;
using static OpenSix.Core.Formats.GtaIv.GtaIvDrawableImportText;
using static OpenSix.Core.Formats.GtaIv.WftOpenFormats;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>
/// GTA V .skel sidecars (Version 165 30): crSkeletonDataExportWorker.Export/WriteBone (0x191AF30, 0x191AF8C) and the
/// matching import worker (0x191B644). Bone flags use the names of WriteBoneFlags (0x191B330) for bits 0 to 11.
/// </summary>
internal static class DrawableSkeletonText
{
    internal const string Version = "Version 165 30";
    static readonly string[] FlagNames = ["ROT_X", "ROT_Y", "ROT_Z", "LIMIT_ROTATION", "TRANS_X", "TRANS_Y", "TRANS_Z",
        "LIMIT_TRANSLATION", "SCALE_X", "SCALE_Y", "SCALE_Z", "LIMIT_SCALE"];

    public static string Describe(DrawableSkeleton skeleton)
    {
        skeleton.Validate();
        var bones = skeleton.Bones;
        var children = Enumerable.Range(0, bones.Count).Select(_ => new List<int>()).ToArray();
        for (int index = 1; index < bones.Count; index++)
            children[bones[index].Parent].Add(index);

        // The RTTI fields sort by offset, so DataCRC (+0x58) precedes NumBones (+0x5E).
        var document = new Document(Version);
        document.Line(FormattableString.Invariant($"DataCRC {skeleton.DataCrc}"));
        document.Line(FormattableString.Invariant($"NumBones {bones.Count}"));
        WriteBone(0);
        return document.Finish();

        void WriteBone(int index)
        {
            var bone = bones[index];
            document.Open(FormattableString.Invariant($"Bone {bone.Name} {bone.Id}"));
            document.Line(FormattableString.Invariant($"MirrorBoneId {bones[bone.Mirror].Id}"));
            var flags = FlagNames.Where((_, bit) => (bone.Flags & (1 << bit)) != 0).ToArray();
            document.Line(flags.Length == 0 ? "Flags" : "Flags " + string.Join(' ', flags));
            var rotation = bone.Rotation;
            document.Line($"RotationQuaternion {Format(rotation.X)} {Format(rotation.Y)} {Format(rotation.Z)} {Format(rotation.W)}");
            document.Line($"LocalOffset {Format(bone.Offset.X)} {Format(bone.Offset.Y)} {Format(bone.Offset.Z)}");
            document.Line($"Scale {Format(bone.Scale.X)} {Format(bone.Scale.Y)} {Format(bone.Scale.Z)}");
            if (children[index].Count > 0)
            {
                document.Open(FormattableString.Invariant($"Children {children[index].Count}"));
                foreach (int child in children[index])
                    WriteBone(child);
                document.Close();
            }
            document.Close();
        }
    }

    public static DrawableSkeleton Read(string path)
    {
        var top = ReadNodes(path, Version, maxDepth: 512);
        var fields = Properties(top, "DataCRC", "NumBones", "Bone");
        int count = Count(Require(fields, "NumBones"), 1, ushort.MaxValue);
        uint dataCrc = uint.MaxValue;
        if (fields.TryGetValue("DataCRC", out var crcNode))
        {
            var tokens = crcNode.Tokens;
            if (crcNode.Body != null || tokens.Length != 2 || !TryParseUInt(tokens[1], out dataCrc))
                throw new InvalidDataException("DataCRC requires one unsigned 32-bit value.");
        }

        var bones = new List<DrawableBone>(count);
        var mirrorIds = new List<ushort>(count);
        ReadBone(Require(fields, "Bone"), -1, 0);
        if (bones.Count != count)
            throw new InvalidDataException($"NumBones does not match count of imported bones. NumBones = {count}, imported bones = {bones.Count}");

        var indexById = new Dictionary<ushort, int>();
        for (int index = 0; index < bones.Count; index++)
            if (!indexById.TryAdd(bones[index].Id, index))
                throw new InvalidDataException($"The skeleton repeats bone ID {bones[index].Id}.");
        for (int index = 0; index < bones.Count; index++)
        {
            if (!indexById.TryGetValue(mirrorIds[index], out int mirror))
                throw new InvalidDataException($"Unknown mirror bone for \"{bones[index].Name}\"");
            bones[index] = bones[index] with { Mirror = mirror };
        }
        var skeleton = new DrawableSkeleton(bones, dataCrc);
        skeleton.Validate();
        return skeleton;

        void ReadBone(Node node, int parent, int depth)
        {
            var tokens = node.Tokens;
            if (!tokens[0].Equals("Bone", StringComparison.OrdinalIgnoreCase) || tokens.Length < 3 || node.Body == null)
                throw new InvalidDataException($"Expected 'Bone <name> <id>' with a block, found '{node.Text}'.");
            if (bones.Count >= count || depth >= 256)
                throw new InvalidDataException("The skeleton contains more bones than NumBones.");
            string name = tokens[1];
            DrawableSkeleton.CheckName(name);
            if (!ushort.TryParse(tokens[2], NumberStyles.None, CultureInfo.InvariantCulture, out ushort id))
                throw new InvalidDataException($"The bone '{name}' requires a 16-bit ID.");
            var properties = Properties(node.Body, "MirrorBoneId", "Flags", "RotationQuaternion", "LocalOffset", "Scale", "Children");
            var mirror = Require(properties, "MirrorBoneId");
            if (mirror.Body != null)
                throw new InvalidDataException($"MirrorBoneId of '{name}' requires a single value.");
            ushort flags = 0;
            var flagNode = Require(properties, "Flags");
            if (flagNode.Body != null)
                throw new InvalidDataException($"Flags of '{name}' must be on one line.");
            foreach (string flag in flagNode.Tokens.Skip(1))
            {
                int bit = Array.FindIndex(FlagNames, candidate => candidate.Equals(flag, StringComparison.OrdinalIgnoreCase));
                if (bit < 0)
                    throw new InvalidDataException($"Unknown bone flag '{flag}' on '{name}'.");
                flags |= (ushort)(1 << bit);
            }
            var rotation = Vector(Require(properties, "RotationQuaternion"), 4);
            var offset = Vector(Require(properties, "LocalOffset"), 3);
            var scale = Vector(Require(properties, "Scale"), 3);
            bones.Add(new DrawableBone(name, id, parent, -1, flags, rotation,
                new Vector3(offset.X, offset.Y, offset.Z), new Vector3(scale.X, scale.Y, scale.Z)));
            mirrorIds.Add((ushort)Count(mirror, 0, ushort.MaxValue));

            int index = bones.Count - 1;
            if (!properties.TryGetValue("Children", out var children))
                return;
            // The importer walks the child nodes; the number after Children is informational.
            foreach (var child in children.Block)
                ReadBone(child, index, depth + 1);
        }
    }

    static Vector4 Vector(Node node, int minimum)
    {
        var tokens = node.Tokens;
        if (node.Body != null || tokens.Length < minimum + 1 || tokens.Length > 5)
            throw new InvalidDataException($"'{node.Name}' requires {minimum} components.");
        return new Vector4(ParseFloat(tokens[1]), ParseFloat(tokens[2]), ParseFloat(tokens[3]), tokens.Length == 5 ? ParseFloat(tokens[4]) : 0);
    }

    static bool TryParseUInt(string text, out uint value) =>
        uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
}
