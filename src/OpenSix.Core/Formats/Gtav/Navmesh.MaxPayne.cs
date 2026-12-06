using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

public sealed partial class Navmesh
{
    public const uint MaxPayneResourceVersion = 2;

    /// <summary>Reads the surface and portals of a Max Payne 3 PC WNV resource.</summary>
    public static Navmesh LoadMaxPayne(byte[] file)
    {
        var (system, graphics) = Rsc5Resource.ReadSegments(file);
        if (BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(4)) != MaxPayneResourceVersion)
            throw new InvalidDataException("Max Payne 3 PC WNV files use RSC5 resource type 2.");
        return new LegacyNavmeshReader(system, graphics).ReadMaxPayne();
    }

    sealed partial class LegacyNavmeshReader
    {
        public Navmesh ReadMaxPayne()
        {
            var header = Resolve(SystemBase, 1, 0xB4);
            var size = ReadVector(header[0x50..]);
            if (size.X < 0 || size.Y < 0 || size.Z < 0)
                throw new InvalidDataException("The Max Payne 3 WNV extent contains a negative component.");
            var scale = size / 65536f;
            var (vertices, indices, polygons) = ReadSurface(scale,
                Resolve(Word(header, 0x60), ReadCount(header[0x84..]), 6),
                Resolve(Word(header, 0x68), ReadCount(header[0x70..]), 2),
                Resolve(Word(header, 0x74), ReadCount(header[0x88..]), PolygonSize), maxPayne: true);
            uint sector = Word(header, 0x78);
            var origin = IsSectorPointer(sector) ? ReadVector(Resolve(sector, 12, 1)) : Vector3.Zero;
            var portals = ReadPortals(Word(header, 0x7C), ReadCount(header[0x98..]), scale);
            IReadOnlyList<NavmeshSector> sectors = [];
            string? sectorIssue = null;
            if (IsSectorPointer(sector))
            {
                try
                {
                    sectors = ReadMaxPayneSectors(sector, origin, polygons.Length, ReadCount(header[0x94..]));
                }
                catch (Exception error) when (error is InvalidDataException or OverflowException)
                {
                    sectorIssue = error.Message;
                }
            }
            return new Navmesh
            {
                Origin = origin,
                Size = size,
                Flags = Word(header, 8),
                SectorId = Word(header, 0x8C),
                PortalCount = (uint)portals.Length,
                Vertices = vertices,
                Indices = indices,
                Polygons = polygons,
                Portals = portals,
                Sectors = sectors,
                SectorIssue = sectorIssue,
            };
        }

        IReadOnlyList<NavmeshSector> ReadMaxPayneSectors(uint root, Vector3 origin, int polygonCount, int totalBounds)
        {
            var sectors = new List<NavmeshSector>();
            var pending = new Stack<(uint Pointer, string Path, int Depth)>();
            var visited = new HashSet<uint>();
            pending.Push((root, "Root", 0));
            while (pending.TryPop(out var entry))
            {
                if (entry.Depth >= 64 || !visited.Add(entry.Pointer))
                    throw new InvalidDataException("The Max Payne 3 WNV sector tree is cyclic or too deep.");
                var row = Resolve(entry.Pointer, 1, 0x40);
                var min = ReadVector(row);
                var max = ReadVector(row[0x10..]);
                if (min.X > max.X || min.Y > max.Y || min.Z > max.Z)
                    throw new InvalidDataException($"WNV sector {entry.Path} has unordered bounds.");
                if (!IsFinite(min - origin) || !IsFinite(max - origin) || !IsFinite(max - min))
                    throw new InvalidDataException($"WNV sector {entry.Path} has bounds outside the supported coordinate range.");

                int childCount = 0;
                for (int child = 3; child >= 0; child--)
                {
                    uint pointer = Word(row, 0x30 + child * 4);
                    if (!IsSectorPointer(pointer))
                        continue;
                    pending.Push((pointer, $"{entry.Path}/{child}", entry.Depth + 1));
                    childCount++;
                }

                ushort[] polygons = [];
                int firstBound = 0, boundCount = 0;
                uint data = Word(row, 0x2C);
                if (IsSectorPointer(data))
                {
                    var leaf = Resolve(data, 1, 0x10);
                    firstBound = Half(leaf, 0);
                    boundCount = Half(leaf, 0x0E);
                    if (boundCount != 0 && firstBound + boundCount > totalBounds)
                        throw new InvalidDataException($"WNV sector {entry.Path} references missing quantized bounds.");
                    _ = Resolve(Word(leaf, 8), boundCount, 12);
                    polygons = new ushort[Half(leaf, 0x0C)];
                    var references = Resolve(Word(leaf, 4), polygons.Length, 2);
                    for (int index = 0; index < polygons.Length; index++)
                    {
                        ushort polygon = Half(references, index * 2);
                        if (polygon >= polygonCount)
                            throw new InvalidDataException($"WNV sector {entry.Path} references a missing polygon.");
                        polygons[index] = polygon;
                    }
                }
                sectors.Add(new(entry.Path, min, max, childCount, polygons, firstBound, boundCount));
            }
            return sectors;
        }

        static bool IsSectorPointer(uint pointer) => pointer is not (0 or uint.MaxValue);

        static bool IsFinite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    }
}
