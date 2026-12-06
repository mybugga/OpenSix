using System.Buffers.Binary;
using System.Numerics;

namespace OpenSix.Core.Formats.GtaIv;

public sealed record PlacementMatch(string Section, int RecordNumber, Vector3 Position)
{
    public uint ModelHash { get; init; }
    public Quaternion? Rotation { get; init; }

    public Matrix4x4 WorldTransform => Rotation is { } orientation
        ? Matrix4x4.CreateFromQuaternion(orientation) * Matrix4x4.CreateTranslation(Position)
        : throw new InvalidDataException("The placement has an invalid rotation.");
}

public static partial class PlacementFile
{
    internal static IReadOnlyList<PlacementMatch> FindIvPlacements(ReadOnlySpan<byte> file, uint hash, CancellationToken cancel)
    {
        Span<(int Start, int Count, int Size)> sections = stackalloc (int, int, int)[SectionNames.Length];
        if (ReadSections(file, sections) != 3)
            throw new InvalidDataException("GTA IV placement search requires a version 3 placement file.");

        var hits = new List<PlacementMatch>();
        FindSection(file, sections[(int)Section.Instances], Section.Instances, 0x1C, hash, hits, cancel);
        FindSection(file, sections[(int)Section.Cars], Section.Cars, 0x18, hash, hits, cancel);
        return hits;
    }

    static void FindSection(ReadOnlySpan<byte> file, (int Start, int Count, int Size) range, Section section, int hashOffset,
        uint hash, List<PlacementMatch> hits, CancellationToken cancel)
    {
        for (int index = 0; index < range.Count; index++)
        {
            cancel.ThrowIfCancellationRequested();
            var row = file.Slice(range.Start + index * range.Size, range.Size);
            if (BinaryPrimitives.ReadUInt32LittleEndian(row[hashOffset..]) != hash)
                continue;
            var position = new Vector3(BinaryPrimitives.ReadSingleLittleEndian(row),
                BinaryPrimitives.ReadSingleLittleEndian(row[4..]), BinaryPrimitives.ReadSingleLittleEndian(row[8..]));
            if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
                throw new InvalidDataException("A matching GTA IV placement has non-finite coordinates.");
            float x = BinaryPrimitives.ReadSingleLittleEndian(row[0x0C..]);
            float y = BinaryPrimitives.ReadSingleLittleEndian(row[0x10..]);
            Quaternion? rotation = float.IsFinite(x) && float.IsFinite(y) ? ReadRotation(row, section, x, y) : null;
            hits.Add(new PlacementMatch(SectionNames[(int)section], index + 1, position) { ModelHash = hash, Rotation = rotation });
        }
    }

    static Quaternion? ReadRotation(ReadOnlySpan<byte> row, Section section, float x, float y)
    {
        // The native preview converts cars' XY direction from +Y to a signed yaw.
        if (section == Section.Cars)
            return Quaternion.CreateFromAxisAngle(Vector3.UnitZ, x == 0 && y == 0 ? 0 : MathF.Atan2(-x, y));

        float z = BinaryPrimitives.ReadSingleLittleEndian(row[0x14..]);
        float w = BinaryPrimitives.ReadSingleLittleEndian(row[0x18..]);
        var orientation = new Quaternion(-x, -y, -z, w);
        return float.IsFinite(orientation.LengthSquared()) ? orientation : null;
    }
}
