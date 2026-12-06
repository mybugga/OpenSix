using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

public sealed partial class Navmesh
{
    public const uint GtaIvResourceVersion = 1;

    /// <summary>Reads a GTA IV or Episodes from Liberty City PC WNV resource.</summary>
    public static Navmesh LoadGtaIv(byte[] file)
    {
        var (system, graphics) = Rsc5Resource.ReadSegments(file);
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(4));
        if (version != GtaIvResourceVersion)
            throw new InvalidDataException($"Unsupported WNV resource version {version}.");
        return new LegacyNavmeshReader(system, graphics).ReadGtaIv();
    }

    sealed partial class LegacyNavmeshReader(ReadOnlyMemory<byte> system, ReadOnlyMemory<byte> graphics)
    {
        const uint SystemBase = 0x50000000;
        const uint GraphicsBase = 0x60000000;
        const int PolygonSize = 0x28;
        const int BoundSize = 0x0C;
        const int PortalSize = 0x16;

        public Navmesh ReadGtaIv()
        {
            // The PC class record starts after OpenIV's Delphi VMT.
            var header = Resolve(SystemBase, 0xA0, 1);
            var size = ReadVector(header[0x40..]);
            if (size.X < 0 || size.Y < 0 || size.Z < 0)
                throw new InvalidDataException("The WNV extent contains a negative component.");
            var scale = size / 65536f;
            int vertexCount = ReadCount(header[0x78..]);
            int indexCount = ReadCount(header[0x68..]);
            int polygonCount = ReadCount(header[0x7C..]);
            var (vertices, indices, polygons) = ReadSurface(scale,
                Resolve(Word(header, 0x58), vertexCount, 6),
                Resolve(Word(header, 0x60), indexCount, 2),
                Resolve(Word(header, 0x6C), polygonCount, PolygonSize), maxPayne: false);
            uint sector = Word(header, 0x70);
            var portals = ReadPortals(Word(header, 0x74), ReadCount(header[0x8C..]), scale);
            return new Navmesh
            {
                Size = size,
                Origin = sector == 0 ? Vector3.Zero : ReadVector(Resolve(sector, 12, 1)),
                Flags = Word(header, 0x50),
                SectorId = Word(header, 0x80),
                PortalCount = (uint)portals.Length,
                Vertices = vertices,
                Indices = indices,
                Polygons = polygons,
                Bounds = ReadBounds(sector, ReadCount(header[0x88..]), scale),
                Portals = portals,
            };
        }

        static (Vector3[] Vertices, ushort[] Indices, NavmeshPolygon[] Polygons) ReadSurface(Vector3 scale,
            ReadOnlySpan<byte> vertexRows, ReadOnlySpan<byte> indexRows, ReadOnlySpan<byte> polygonRows, bool maxPayne)
        {
            var vertices = new Vector3[vertexRows.Length / 6];
            for (int i = 0; i < vertices.Length; i++)
                vertices[i] = ReadQuantizedPoint(vertexRows[(i * 6)..], scale);
            var indices = new ushort[indexRows.Length / 2];
            for (int i = 0; i < indices.Length; i++)
            {
                ushort index = Half(indexRows, i * 2);
                if (index >= vertices.Length)
                    throw new InvalidDataException("A WNV index points past the vertex table.");
                indices[i] = index;
            }
            var polygons = new NavmeshPolygon[polygonRows.Length / PolygonSize];
            for (int i = 0; i < polygons.Length; i++)
            {
                var row = polygonRows[(i * PolygonSize)..];
                int start = Half(row, 4);
                int count = (int)(Word(row, 0) >> 21 & 0xF);
                if (maxPayne)
                {
                    // The MP3 renderer strips the high flag and draws through the next start index.
                    start &= 0x7FFF;
                    int end = i + 1 < polygons.Length ? Half(row, PolygonSize + 4) & 0x7FFF : indices.Length;
                    count = end - start;
                }
                if (count is < 3 or > 15 || start + count > indices.Length)
                    throw new InvalidDataException("A WNV polygon has an invalid index range.");
                polygons[i] = new NavmeshPolygon(start, count);
            }

            return (vertices, indices, polygons);
        }

        NavmeshPortal[] ReadPortals(uint pointer, int count, Vector3 scale)
        {
            var rows = Resolve(pointer, count, PortalSize);
            var portals = new NavmeshPortal[count];
            for (int index = 0; index < portals.Length; index++)
            {
                var row = rows[(index * PortalSize)..];
                portals[index] = new NavmeshPortal(ReadQuantizedPoint(row, scale), ReadQuantizedPoint(row[0x0A..], scale));
            }
            return portals;
        }

        IReadOnlyList<NavmeshBoundSphere> ReadBounds(uint sector, int count, Vector3 scale)
        {
            if (count == 0)
                return [];
            if (sector == 0 || (long)count * BoundSize > (long)system.Length + graphics.Length)
                throw new InvalidDataException("The WNV sphere count exceeds its resource data.");

            var bounds = new List<NavmeshBoundSphere>(count);
            var pending = new Stack<uint>();
            var visited = new HashSet<uint>();
            pending.Push(sector);
            while (pending.TryPop(out uint pointer))
            {
                if (!visited.Add(pointer))
                    throw new InvalidDataException("The WNV sector tree repeats a node.");
                var node = Resolve(pointer, 0x40, 1);
                uint leaf = Word(node, 0x2C);
                if (leaf == 0)
                {
                    for (int offset = 0x3C; offset >= 0x30; offset -= 4)
                    {
                        uint child = Word(node, offset);
                        if (child != 0)
                            pending.Push(child);
                    }
                    continue;
                }

                var data = Resolve(leaf, 0x10, 1);
                int length = Half(data, 0x0E);
                if (length > count - bounds.Count)
                    throw new InvalidDataException("WNV sector bounds exceed the declared sphere count.");
                var rows = Resolve(Word(data, 8), length, BoundSize);
                for (int offset = 0; offset < rows.Length; offset += BoundSize)
                {
                    var row = rows[offset..];
                    bounds.Add(new NavmeshBoundSphere(ReadQuantizedPoint(row, scale), Half(row, 6) / 65536f));
                }
            }
            if (bounds.Count != count)
                throw new InvalidDataException("The WNV sector tree contains fewer bounds than its header declares.");
            return bounds;
        }

        ReadOnlySpan<byte> Resolve(uint pointer, int count, int stride)
        {
            if (count == 0)
                return [];
            var segment = (pointer & 0xF0000000) switch
            {
                SystemBase => system.Span,
                GraphicsBase => graphics.Span,
                _ => throw new InvalidDataException($"WNV pointer 0x{pointer:X8} has an unknown segment."),
            };
            int offset = (int)(pointer & 0x0FFFFFFF);
            if (offset > segment.Length || count > (segment.Length - offset) / stride)
                throw new InvalidDataException($"WNV pointer 0x{pointer:X8} exceeds its resource segment.");
            return segment.Slice(offset, count * stride);
        }

        static uint Word(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
        static ushort Half(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
    }
}
