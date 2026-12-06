using System.Buffers.Binary;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>Meshes and collision bounds in a GTA V PlayStation 4 drawable or drawable dictionary.</summary>
public sealed class OrbisDrawableFile
{
    public const int ResourceVersion = 165;
    const ulong Root = 0x50000000;

    public IReadOnlyList<Drawable> Drawables { get; }
    public IReadOnlyDictionary<Drawable, CollisionBound> CollisionBounds { get; }
    public IReadOnlyList<string> Issues { get; }

    OrbisDrawableFile(IReadOnlyList<Drawable> drawables, IReadOnlyDictionary<Drawable, CollisionBound> bounds, IReadOnlyList<string> issues) =>
        (Drawables, CollisionBounds, Issues) = (drawables, bounds, issues);

    public static OrbisDrawableFile Load(byte[] file, string fileName)
    {
        bool dictionary = Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".odr" or ".ydr" => false,
            ".odd" or ".ydd" => true,
            _ => throw new InvalidDataException("Unrecognized PlayStation 4 drawable extension."),
        };
        if (file.Length < 16 || BinaryPrimitives.ReadUInt32LittleEndian(file) != Rsc7Resource.Magic ||
            BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(4)) != ResourceVersion)
            throw new InvalidDataException("A PlayStation 4 drawable requires a little-endian RSC7 version 165 resource.");

        var resource = Rsc7Resource.Load(file);
        var drawables = new List<Drawable>();
        var bounds = new Dictionary<Drawable, CollisionBound>();
        var issues = new List<string>();
        if (dictionary)
            OrbisDrawableReader.ReadDictionary(resource, Root, drawables, issues, bounds);
        else
            OrbisDrawableReader.TryRead(resource, Root, Path.GetFileNameWithoutExtension(fileName), drawables, issues, bounds);
        return new(drawables, bounds, issues);
    }
}
