using System.Globalization;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.GtaIv;

public static partial class WadOpenFormats
{
    /// <summary>Imports an OAD dictionary and its ONIM files as a PC RSC5 WAD resource.</summary>
    public static byte[] Import(string descriptorPath)
    {
        descriptorPath = Path.GetFullPath(descriptorPath);
        if (!Path.GetExtension(descriptorPath).Equals(".oad", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The animation dictionary descriptor path must end in .oad.", nameof(descriptorPath));
        var clips = new List<ImportedAnimation>();
        var hashes = new HashSet<uint>();
        var folder = Path.GetDirectoryName(descriptorPath)!;
        foreach (string line in OtdFile.ReadBlock(descriptorPath, DictionaryVersion, allowEmpty: true))
        {
            string[] fields = Fields(line);
            if (fields.Length != 2 || !fields[0].Equals("crAnimation", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("An OAD entry must reference one ONIM file.");
            string path = OtdFile.ResolveSibling(folder, fields[1], ".onim");
            string name = Path.GetFileNameWithoutExtension(path);
            OtdFile.ValidateExportName(name);
            uint hash = AnimationHash(name);
            if (!hashes.Add(hash))
                throw new InvalidDataException($"The OAD repeats the animation hash of '{name}'.");
            if (clips.Count == ushort.MaxValue)
                throw new InvalidDataException("An OAD has too many animations for a PC WAD dictionary.");
            clips.Add(ReadAnimation(path, name, hash));
        }
        return WadResourceWriter.Write(clips);
    }

    static ImportedAnimation ReadAnimation(string path, string name, uint hash)
    {
        var source = OtdFile.ReadBlock(path, AnimationVersion);
        int index = 0;
        var properties = new Dictionary<string, OnimNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in ReadNodes(source, ref index, 0))
        {
            string property = node.Tokens[0];
            if (property.ToUpperInvariant() is not ("FLAGS" or "FRAMES" or "SEQUENCEFRAMELIMIT" or "DURATION" or "_F10"
                or "EXTRAFLAGS" or "SEQUENCES" or "MATERIALID" or "ANIMATION"))
                throw new InvalidDataException($"Unsupported ONIM property '{property}'.");
            if (!properties.TryAdd(property, node))
                throw new InvalidDataException($"The ONIM repeats property '{property}'.");
        }

        string RequiredValue(string field) => properties.TryGetValue(field, out var node) && node.Tokens.Length == 2 && node.Children == null
            ? node.Tokens[1] : throw new InvalidDataException($"ONIM '{name}' requires a value for {field}.");
        ushort frames = UnsignedShort(RequiredValue("Frames"));
        if (!short.TryParse(RequiredValue("SequenceFrameLimit"), NumberStyles.Integer, CultureInfo.InvariantCulture, out short stride))
            throw new InvalidDataException($"ONIM '{name}' has an invalid sequence frame limit.");
        float duration = ReadFloat(RequiredValue("Duration"));
        if (duration < 0)
            throw new InvalidDataException($"ONIM '{name}' has a negative duration.");
        uint field10 = properties.ContainsKey("_f10") ? Unsigned(RequiredValue("_f10")) : 0;
        if (properties.ContainsKey("MaterialID"))
        {
            string material = RequiredValue("MaterialID");
            string expected = MaterialId(name);
            if (material != expected && (!int.TryParse(material, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) ||
                !int.TryParse(expected, NumberStyles.Integer, CultureInfo.InvariantCulture, out int expectedNumber) || number != expectedNumber))
                throw new InvalidDataException($"ONIM '{name}' must use MaterialID {expected} to match its filename.");
        }
        var sequenceNode = properties.GetValueOrDefault("Sequences");
        if (sequenceNode?.Children != null)
            throw new InvalidDataException("ONIM sequence frame counts belong on the Sequences row.");
        var sequenceFrames = sequenceNode?.Tokens.Skip(1).Select(UnsignedShort).ToArray() ?? [];
        if (sequenceFrames.Length > ushort.MaxValue || sequenceFrames.Any(count => count == 0) || sequenceFrames.Length > 1 && stride <= 0)
            throw new InvalidDataException($"ONIM '{name}' has invalid sequence frame counts or stride.");
        var trackNode = properties.GetValueOrDefault("Animation");
        if (trackNode?.Tokens.Length > 1)
            throw new InvalidDataException("The ONIM Animation heading takes a block of tracks.");
        var tracks = trackNode?.Children?.Select(node => ReadTrack(node, sequenceFrames.Length)).ToArray() ?? [];
        if (tracks.Length > ushort.MaxValue || tracks.Length == 0 && sequenceFrames.Length != 0)
            throw new InvalidDataException($"ONIM '{name}' has an invalid track list.");

        return new ImportedAnimation(name, hash, frames, stride, duration, field10, ReadFlags(properties.GetValueOrDefault("Flags")),
            ReadFlags(properties.GetValueOrDefault("ExtraFlags")), sequenceFrames, tracks);
    }

    static ImportedTrack ReadTrack(OnimNode node, int sequences)
    {
        if (node.Tokens.Length != 3)
            throw new InvalidDataException("An ONIM animation track requires usage, value type and bone ID.");
        string usageName = node.Tokens[0];
        byte type = Symbol(node.Tokens[1], ["Float3", "Float4", "Float", "UInt"]);
        ReadOnlySpan<byte> nativeUsages = [0, 1, 5, 6, 7, 8, 21, 128, 130, 131, 132, 133, 134, 135, 136, 137, 138, 139, 140, 141, 142, 143, 144, 145];
        byte usage = byte.MaxValue;
        foreach (byte candidate in nativeUsages)
            if (FormatUsage(candidate, type).Equals(usageName, StringComparison.OrdinalIgnoreCase))
            {
                usage = candidate;
                break;
            }
        if (usage == byte.MaxValue)
            throw new NotSupportedException($"ONIM import does not support the '{usageName}' track.");
        if (usage == 134 && type != 3)
            throw new NotSupportedException("ONIM facial animation requires an unsigned hash channel.");
        var blocks = node.Children?.Select(block => ReadFrameBlock(block, type, WadTrack.UsesEventHashes(usage, type))).ToArray() ?? [];
        if (blocks.Length != sequences)
            throw new InvalidDataException($"The ONIM '{usageName}' track has {blocks.Length} frame blocks for {sequences} sequences.");
        return new ImportedTrack(usage, type, UnsignedShort(node.Tokens[2]), blocks);
    }

    static ImportedFrames ReadFrameBlock(OnimNode node, byte type, bool hashed)
    {
        if (node.Tokens.Length < 2 || !node.Tokens[0].Equals("FramesData", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("An ONIM animation track can contain only FramesData blocks.");
        byte storage = Symbol(node.Tokens[1], ["SingleChannel", "MultiChannel", "UnknownType_3"]);
        int components = type == 0 ? 3 : type == 1 ? 4 : 1;
        if (storage == 0)
            return new ImportedFrames(storage, [ReadChannel(node, 2, type, components, hashed)]);
        if (storage == 2 && type is 2 or 3)
        {
            if (node.Tokens.Length != 2 || node.Children is not [{ } channel] ||
                !channel.Tokens[0].Equals("channel", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("An ONIM UnknownType_3 scalar block requires one channel.");
            return new ImportedFrames(storage, [ReadChannel(channel, 1, type, 1, hashed)]);
        }
        if (storage != 1 || type > 1)
            throw new NotSupportedException("Unsupported ONIM storage for this value type.");
        if (node.Tokens.Length != 2 || node.Children?.Length != components)
            throw new InvalidDataException($"An ONIM multi-channel block requires {components} channels.");
        var channels = node.Children.Select(channel => channel.Tokens[0].Equals("channel", StringComparison.OrdinalIgnoreCase)
            ? ReadChannel(channel, 1, 2, 1) : throw new InvalidDataException("Unexpected field in an ONIM multi-channel block.")).ToArray();
        return new ImportedFrames(storage, channels);
    }

    static ImportedChannel ReadChannel(OnimNode node, int attributes, byte type, int components, bool hashed = false)
    {
        bool constant = node.Tokens.Length == attributes + 1 && node.Tokens[^1].Equals("Static", StringComparison.OrdinalIgnoreCase);
        if ((!constant && node.Tokens.Length != attributes) || node.Children is not { Length: > 0 } rows ||
            rows.Length > ushort.MaxValue || (constant && rows.Length != 1))
            throw new InvalidDataException("An ONIM channel has an invalid heading or sample count.");
        var samples = new uint[rows.Length * components];
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            if (row.Children != null || row.Tokens.Length != components)
                throw new InvalidDataException($"An ONIM sample requires {components} values.");
            for (int component = 0; component < components; component++)
                samples[i * components + component] = type == 3 ? ReadUnsignedSample(row.Tokens[component], hashed) :
                    BitConverter.SingleToUInt32Bits(ReadFloat(row.Tokens[component]));
        }
        return new ImportedChannel(type, constant, components, samples);
    }

    static OnimNode[] ReadNodes(IReadOnlyList<string> lines, ref int index, int depth)
    {
        if (depth > 5)
            throw new InvalidDataException("The ONIM has too many nested blocks.");
        var nodes = new List<OnimNode>();
        while (index < lines.Count)
        {
            string line = lines[index++];
            if (line == "}" && depth != 0)
                return nodes.ToArray();
            if (line is "{" or "}")
                throw new InvalidDataException("The ONIM contains an unexpected brace.");
            OnimNode[]? children = null;
            if (index < lines.Count && lines[index] == "{")
            {
                index++;
                children = ReadNodes(lines, ref index, depth + 1);
            }
            nodes.Add(new OnimNode(Fields(line), children));
        }
        return depth == 0 ? nodes.ToArray() : throw new InvalidDataException("The ONIM has an unclosed block.");
    }

    static ushort ReadFlags(OnimNode? node)
    {
        ushort flags = 0;
        if (node?.Children != null)
            throw new InvalidDataException("ONIM flags belong on one row.");
        foreach (string token in node?.Tokens.Skip(1) ?? [])
        {
            if (!token.StartsWith("FLAG_", StringComparison.OrdinalIgnoreCase) ||
                !int.TryParse(token.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out int bit) || bit is < 0 or > 15)
                throw new InvalidDataException($"Unknown ONIM flag '{token}'.");
            flags |= (ushort)(1 << bit);
        }
        return flags;
    }

    static uint AnimationHash(string name)
    {
        var (baseName, material) = SplitMaterialName(name);
        if (material == null)
            return GtaHash.JoaatUtf16(name);
        int.TryParse(material, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number);
        return unchecked(GtaHash.JoaatUtf16(baseName) + (uint)number + 1);
    }

    static string[] Fields(string line) => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    static byte Symbol(string text, string[] names)
    {
        int index = Array.FindIndex(names, name => name.Equals(text, StringComparison.OrdinalIgnoreCase));
        return index >= 0 ? (byte)index : throw new InvalidDataException($"Unknown ONIM channel descriptor '{text}'.");
    }

    static ushort UnsignedShort(string text) => ushort.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out ushort value)
        ? value : throw new InvalidDataException($"Invalid ONIM 16-bit value '{text}'.");

    static uint Unsigned(string text) => uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out uint value)
        ? value : throw new InvalidDataException($"Invalid ONIM unsigned value '{text}'.");

    static uint ReadUnsignedSample(string text, bool hashed)
    {
        if (!hashed)
            return Unsigned(text);
        if (!text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return GtaHash.JoaatUtf16(text);
        return uint.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint value)
            ? value : throw new InvalidDataException($"Invalid ONIM event hash '{text}'.");
    }

    static float ReadFloat(string text) => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && float.IsFinite(value)
        ? value : throw new InvalidDataException($"Invalid ONIM float value '{text}'.");

    sealed record OnimNode(string[] Tokens, OnimNode[]? Children);

    internal sealed record ImportedAnimation(string Name, uint Hash, ushort Frames, short Stride, float Duration, uint Field10,
        ushort Flags, ushort ExtraFlags, ushort[] SequenceFrames, ImportedTrack[] Tracks);

    internal sealed record ImportedTrack(byte Usage, byte Type, ushort BoneId, ImportedFrames[] Frames);

    internal sealed record ImportedFrames(byte Storage, ImportedChannel[] Channels);

    internal sealed record ImportedChannel(byte Type, bool Constant, int Components, uint[] Samples);
}
