using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using OpenSix.Core.Resources;
using static OpenSix.Core.Formats.GtaIv.GtaIvDrawableImportText;
using static OpenSix.Core.Formats.GtaIv.WftOpenFormats;

namespace OpenSix.Core.Formats.Gtav;

internal sealed record DrawableRotationLimit(int BoneId, Vector4 Rotation, Vector4 RotationEulers);

internal sealed record DrawableLimitRange(int BoneId, Vector3 Min, Vector3 Max);

/// <summary>
/// The parts of a Legacy crJointData that openFormats carries. Each list is null when the resource has no array.
/// Twist limits, control points and the other rotation-limit fields are not part of the format and import as zero.
/// </summary>
internal sealed record DrawableJoints(IReadOnlyList<DrawableRotationLimit>? Rotations,
    IReadOnlyList<DrawableLimitRange>? Translations, IReadOnlyList<DrawableLimitRange>? Scales)
{
    internal const string Version = "Version 165 30";
    const ulong JointDataType = 0x140615C60;
    const int RotationSize = 0xC0;
    const int RangeSize = 0x40;

    public static DrawableJoints Read(Rsc7Resource resource, ulong pointer)
    {
        var header = resource.Resolve(pointer, 0x40);
        return new DrawableJoints(
            ReadArray(resource, header, 0x10, 0x30, RotationSize, data => new DrawableRotationLimit(
                BinaryPrimitives.ReadInt32LittleEndian(data[8..]), ReadVector(data[0x20..]), ReadVector(data[0x30..]))),
            ReadArray(resource, header, 0x18, 0x32, RangeSize, ReadRange),
            ReadArray(resource, header, 0x20, 0x34, RangeSize, ReadRange));

        static DrawableLimitRange ReadRange(ReadOnlySpan<byte> data)
        {
            var min = ReadVector(data[0x20..]);
            var max = ReadVector(data[0x30..]);
            return new DrawableLimitRange(BinaryPrimitives.ReadInt32LittleEndian(data[8..]),
                new Vector3(min.X, min.Y, min.Z), new Vector3(max.X, max.Y, max.Z));
        }
    }

    delegate T ElementReader<T>(ReadOnlySpan<byte> data);

    static T[]? ReadArray<T>(Rsc7Resource resource, ReadOnlySpan<byte> header, int pointerAt, int countAt, int size, ElementReader<T> read)
    {
        ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(header[pointerAt..]);
        if (pointer == 0 || pointer == ulong.MaxValue)
            return null;
        int count = BinaryPrimitives.ReadUInt16LittleEndian(header[countAt..]);
        var data = resource.ResolveToEnd(pointer);
        if (data.Length < count * size)
            throw new InvalidDataException("A joint limit array extends past its segment.");
        var result = new T[count];
        for (int index = 0; index < count; index++)
            result[index] = read(data.Slice(index * size, size));
        return result;
    }

    /// <summary>Writes the joint data the way OpenIV's importer fills it.</summary>
    public Rsc7Builder.Block Write(Rsc7Builder builder)
    {
        var header = builder.Add(new byte[0x40]);
        BinaryPrimitives.WriteUInt64LittleEndian(header.Data, JointDataType);
        BinaryPrimitives.WriteUInt16LittleEndian(header.Data.AsSpan(0x36), 1);
        if (Rotations != null)
        {
            var block = AddArray(builder, header, 0x10, 0x30, Rotations.Count, RotationSize);
            for (int index = 0; index < Rotations.Count; index++)
            {
                var limit = Rotations[index];
                var span = block.Data.AsSpan(index * RotationSize);
                BinaryPrimitives.WriteInt32LittleEndian(span[8..], limit.BoneId);
                WriteVector(span[0x20..], limit.Rotation);
                WriteVector(span[0x30..], limit.RotationEulers);
            }
        }
        WriteRanges(Translations, 0x18, 0x32);
        WriteRanges(Scales, 0x20, 0x34);
        return header;

        void WriteRanges(IReadOnlyList<DrawableLimitRange>? ranges, int pointerAt, int countAt)
        {
            if (ranges == null)
                return;
            var block = AddArray(builder, header, pointerAt, countAt, ranges.Count, RangeSize);
            for (int index = 0; index < ranges.Count; index++)
            {
                var span = block.Data.AsSpan(index * RangeSize);
                BinaryPrimitives.WriteInt32LittleEndian(span[8..], ranges[index].BoneId);
                WriteVector(span[0x20..], new Vector4(ranges[index].Min, 0));
                WriteVector(span[0x30..], new Vector4(ranges[index].Max, 0));
            }
        }
    }

    static Rsc7Builder.Block AddArray(Rsc7Builder builder, Rsc7Builder.Block header, int pointerAt, int countAt, int count, int size)
    {
        if (count > ushort.MaxValue)
            throw new InvalidDataException("The joint data has too many limits.");
        BinaryPrimitives.WriteUInt16LittleEndian(header.Data.AsSpan(countAt), (ushort)count);
        // OpenIV keeps an allocated array even when it is empty, so the reference remains distinct from null.
        var block = builder.Add(new byte[Math.Max(count * size, 16)]);
        builder.Pointer(header, pointerAt, block);
        return block;
    }

    /// <summary>The .joints sidecar (crJointDataExportWorker.Export, 0x19186FC).</summary>
    public string Describe()
    {
        var document = new Document(Version);
        if (Rotations is not { Count: > 0 })
            document.Line(Rotations == null ? "RotationLimits null" : "RotationLimits 0");
        else
        {
            document.Open(FormattableString.Invariant($"RotationLimits {Rotations.Count}"));
            foreach (var limit in Rotations)
            {
                document.Open(FormattableString.Invariant($"RotationLimit {limit.BoneId}"));
                document.Line("Rotation " + Vector(limit.Rotation));
                document.Line("RotationEulers " + Vector(limit.RotationEulers));
                document.Close();
            }
            document.Close();
        }
        WriteRanges("TranslationLimits", "TranslationLimit", Translations);
        WriteRanges("ScaleLimits", "ScaleLimit", Scales);
        return document.Finish();

        void WriteRanges(string group, string item, IReadOnlyList<DrawableLimitRange>? ranges)
        {
            if (ranges is not { Count: > 0 })
            {
                document.Line(group + (ranges == null ? " null" : " 0"));
                return;
            }
            document.Open(FormattableString.Invariant($"{group} {ranges.Count}"));
            foreach (var range in ranges)
            {
                document.Open(FormattableString.Invariant($"{item} {range.BoneId}"));
                document.Line($"LimitMin {Format(range.Min.X)} {Format(range.Min.Y)} {Format(range.Min.Z)}");
                document.Line($"LimitMax {Format(range.Max.X)} {Format(range.Max.Y)} {Format(range.Max.Z)}");
                document.Close();
            }
            document.Close();
        }

        static string Vector(Vector4 value) => $"{Format(value.X)} {Format(value.Y)} {Format(value.Z)} {Format(value.W)}";
    }

    /// <summary>
    /// Reads a .joints sidecar. OpenIV 4.1 routes ScaleLimits through its translation importer; OpenSix
    /// keeps them as scale limits.
    /// </summary>
    public static DrawableJoints ReadText(string path)
    {
        var fields = Properties(ReadNodes(path, Version), "RotationLimits", "TranslationLimits", "ScaleLimits");
        var rotations = ReadGroup(fields, "RotationLimits", "RotationLimit", node =>
        {
            var values = Properties(node.Block, "Rotation", "RotationEulers");
            return new DrawableRotationLimit(BoneId(node), Vector(Require(values, "Rotation")), Vector(Require(values, "RotationEulers")));
        });
        return new DrawableJoints(rotations, ReadRanges("TranslationLimits", "TranslationLimit"), ReadRanges("ScaleLimits", "ScaleLimit"));

        DrawableLimitRange[]? ReadRanges(string group, string item) => ReadGroup(fields, group, item, node =>
        {
            var values = Properties(node.Block, "LimitMin", "LimitMax");
            var min = Vector(Require(values, "LimitMin"));
            var max = Vector(Require(values, "LimitMax"));
            return new DrawableLimitRange(BoneId(node), new Vector3(min.X, min.Y, min.Z), new Vector3(max.X, max.Y, max.Z));
        });
    }

    static T[]? ReadGroup<T>(Dictionary<string, Node> fields, string group, string item, Func<Node, T> read)
    {
        if (!fields.TryGetValue(group, out var node) || (node.Body == null && node.Tokens is [_, var value] &&
            value.Equals("null", StringComparison.OrdinalIgnoreCase)))
            return null;
        int count = Count(node, 0, ushort.MaxValue);
        var children = node.Body ?? [];
        if (children.Count != count)
            throw new InvalidDataException($"{group} declares {count} entries but contains {children.Count}.");
        return children.Select(child => child.Name.Equals(item, StringComparison.OrdinalIgnoreCase) && child.Body != null
            ? read(child) : throw new InvalidDataException($"Expected '{item}' in {group}, found '{child.Text}'.")).ToArray();
    }

    static int BoneId(Node node) => node.Tokens is [_, var text] &&
        int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value)
        ? value : throw new InvalidDataException($"'{node.Text}' requires a bone ID.");

    static Vector4 Vector(Node node)
    {
        var tokens = node.Tokens;
        if (node.Body != null || tokens.Length is < 4 or > 5)
            throw new InvalidDataException($"'{node.Name}' requires three or four components.");
        return new Vector4(ParseFloat(tokens[1]), ParseFloat(tokens[2]), ParseFloat(tokens[3]), tokens.Length == 5 ? ParseFloat(tokens[4]) : 0);
    }

    static Vector4 ReadVector(ReadOnlySpan<byte> data)
    {
        var value = new Vector4(BinaryPrimitives.ReadSingleLittleEndian(data), BinaryPrimitives.ReadSingleLittleEndian(data[4..]),
            BinaryPrimitives.ReadSingleLittleEndian(data[8..]), BinaryPrimitives.ReadSingleLittleEndian(data[12..]));
        return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z) && float.IsFinite(value.W)
            ? value : throw new InvalidDataException("A joint limit contains a non-finite value.");
    }

    static void WriteVector(Span<byte> data, Vector4 value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(data, value.X);
        BinaryPrimitives.WriteSingleLittleEndian(data[4..], value.Y);
        BinaryPrimitives.WriteSingleLittleEndian(data[8..], value.Z);
        BinaryPrimitives.WriteSingleLittleEndian(data[12..], value.W);
    }

    public bool ContentEquals(DrawableJoints other) => Same(Rotations, other.Rotations) && Same(Translations, other.Translations) &&
        Same(Scales, other.Scales);

    static bool Same<T>(IReadOnlyList<T>? left, IReadOnlyList<T>? right) =>
        left == null ? right == null : right != null && left.SequenceEqual(right);
}
