using System.Buffers.Binary;
using System.Text;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>
/// GTA V audio metadata (<c>.dat151.rel</c> game objects, <c>.dat54.rel</c> sounds): the type, the objects' data, the name
/// table (in sounds files the wave containers their simple sounds name, such as <c>RESIDENT\WEAPONS</c>) and the index of
/// {name joaat, offset, length} that finds an object. Files indexed by name strings (speech, type 4) have no objects here.
/// </summary>
public sealed class GtavAudioRel
{
    readonly Dictionary<uint, (int Offset, int Length)> index = [];

    public uint Type { get; }
    public byte[] Data { get; }
    public IReadOnlyList<string> Names { get; }

    GtavAudioRel(uint type, byte[] data, IReadOnlyList<string> names)
    {
        Type = type;
        Data = data;
        Names = names;
    }

    public static GtavAudioRel Load(byte[] file)
    {
        if (file.Length < 12)
            throw new InvalidDataException("The audio metadata file is truncated.");
        uint type = Word(file, 0);
        int length = (int)Word(file, 4);
        if (length < 0 || length > file.Length - 8)
            throw new InvalidDataException("The audio metadata's data extends beyond the file.");
        int at = 8 + length;
        // The name table: its length (counting the count and offsets), the count, an offset per name, the strings.
        int tableLength = (int)Word(file, at), count = (int)Word(file, at + 4);
        int strings = at + 8 + 4 * count;
        if (count < 0 || tableLength < 4 + 4 * count || at + 4 + tableLength > file.Length)
            throw new InvalidDataException("The audio metadata's name table extends beyond the file.");
        var names = new string[count];
        for (int i = 0; i < count; i++)
        {
            int start = strings + (int)Word(file, at + 8 + 4 * i);
            int end = Array.IndexOf(file, (byte)0, start);
            names[i] = Encoding.ASCII.GetString(file, start, (end < 0 ? file.Length : end) - start);
        }
        var rel = new GtavAudioRel(type, file.AsSpan(8, length).ToArray(), names);
        at += 4 + tableLength;
        if (type == 4 || at + 4 > file.Length)
            return rel;
        int objects = (int)Word(file, at);
        if (objects < 0 || objects > (file.Length - at - 4) / 12)
            throw new InvalidDataException("The audio metadata's index extends beyond the file.");
        for (int i = 0; i < objects; i++)
        {
            int entry = at + 4 + 12 * i;
            int offset = (int)Word(file, entry + 4), size = (int)Word(file, entry + 8);
            if (offset >= 0 && size > 0 && offset <= length - size)
                rel.index.TryAdd(Word(file, entry), (offset, size));
        }
        return rel;
    }

    /// <summary>The object <paramref name="name"/>'s bytes, or null when this file has none.</summary>
    public ReadOnlyMemory<byte>? Object(uint name) =>
        index.TryGetValue(name, out var place) ? new ReadOnlyMemory<byte>(Data, place.Offset, place.Length) : (ReadOnlyMemory<byte>?)null;

    static uint Word(byte[] data, int at) => at >= 0 && at <= data.Length - 4 ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at))
        : throw new InvalidDataException("The audio metadata file is truncated.");
}
