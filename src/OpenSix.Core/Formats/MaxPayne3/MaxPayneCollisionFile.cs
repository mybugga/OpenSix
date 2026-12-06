using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.MaxPayne3;

/// <summary>Standalone Max Payne 3 PC collision bounds and physics stores.</summary>
public sealed record MaxPayneCollisionFile(IReadOnlyList<CollisionDictionaryEntry> Entries, IReadOnlyList<string> Issues)
{
    public const uint ResourceType = 0x28;

    public static MaxPayneCollisionFile Load(byte[] file, bool dictionary) => MaxPayneDrawable.ReadCollision(file, dictionary);
}

public static partial class MaxPayneDrawable
{
    internal static MaxPayneCollisionFile ReadCollision(byte[] file, bool dictionary)
    {
        if (file.Length < 12 || Word(file, 0) != Rsc5Resource.Magic || Word(file, 4) != MaxPayneCollisionFile.ResourceType)
            throw new InvalidDataException("Max Payne 3 PC collision files use RSC5 resource type 40.");
        var (system, graphics) = Rsc5Resource.ReadSegments(file);
        return new Reader(system, graphics).ReadCollision(dictionary);
    }

    sealed partial class Reader
    {
        public MaxPayneCollisionFile ReadCollision(bool dictionary)
        {
            var reader = new CollisionBound.MaxPayneBoundsReader(Resolve);
            if (!dictionary)
                return new([new CollisionDictionaryEntry(0, reader.Read(Root))], []);

            // A physics store holds parallel hash and bound pointer arrays.
            var header = Resolve(Root, 0x20);
            int count = Half(header, 0x1C);
            if (Half(header, 0x14) != count || Half(header, 0x16) < count || Half(header, 0x1E) < count)
                throw new InvalidDataException("The Max Payne 3 WBD has inconsistent hash and bound counts.");
            var hashes = ResolveArray(Word(header, 0x10), count, 4);
            var bounds = ResolveArray(Word(header, 0x18), count, 4);
            var entries = new List<CollisionDictionaryEntry>(count);
            var issues = new List<string>();
            for (int i = 0; i < count; i++)
            {
                uint pointer = Word(bounds, i * 4);
                if (!Assigned(pointer))
                    continue;
                uint hash = Word(hashes, i * 4);
                try
                {
                    entries.Add(new(hash, reader.Read(pointer)));
                }
                catch (Exception error) when (error is InvalidDataException or OverflowException)
                {
                    issues.Add($"0x{hash:X8}: {error.Message}");
                }
            }
            return new(entries, issues);
        }
    }
}
