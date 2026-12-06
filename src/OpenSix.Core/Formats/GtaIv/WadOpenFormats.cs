using System.Globalization;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Imaging;
using static OpenSix.Core.Formats.GtaIv.WftOpenFormats;

namespace OpenSix.Core.Formats.GtaIv;

/// <summary>Exports PC GTA IV and EFLC animation dictionaries to OAD and ONIM openFormats files.</summary>
public static partial class WadOpenFormats
{
    const string DictionaryVersion = "Version 1 2";
    const string AnimationVersion = "Version 8 2";

    public static void Export(string descriptorPath, byte[] wad) => Export(descriptorPath, wad, null);

    public static void Export(string descriptorPath, byte[] wad, Func<WadTrack, uint, string?>? resolveTrackValue)
    {
        var dictionary = WadFile.Load(wad);
        ExportAnimations(descriptorPath, dictionary, dictionary.Animations, resolveTrackValue);
    }

    /// <summary>Exports a selected animation as an OAD dictionary with one ONIM sidecar.</summary>
    public static void ExportClip(string descriptorPath, WadFile dictionary, WadAnimation animation,
        Func<WadTrack, uint, string?>? resolveTrackValue = null)
    {
        if (!dictionary.Animations.Any(item => ReferenceEquals(item, animation)))
            throw new ArgumentException("The animation does not belong to this WAD dictionary.", nameof(animation));
        ExportAnimations(descriptorPath, dictionary, [animation], resolveTrackValue);
    }

    static void ExportAnimations(string descriptorPath, WadFile dictionary, IReadOnlyList<WadAnimation> animations,
        Func<WadTrack, uint, string?>? resolveTrackValue)
    {
        descriptorPath = Path.GetFullPath(descriptorPath);
        if (!Path.GetExtension(descriptorPath).Equals(".oad", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The animation dictionary descriptor path must end in .oad.", nameof(descriptorPath));
        string name = Path.GetFileNameWithoutExtension(descriptorPath);
        OtdFile.ValidateExportName(name);

        var output = new Document(DictionaryVersion);
        var files = new List<BundleMember>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var animation in animations)
        {
            if (!animation.HasStoredName)
                throw new InvalidDataException($"Animation 0x{animation.Hash:X8} has no stored name for its ONIM sidecar.");
            OtdFile.ValidateExportName(animation.Name);
            if (!names.Add(animation.Name))
                throw new InvalidDataException($"The WAD contains duplicate animation name '{animation.Name}'.");
            string reference = $"{name}\\{animation.Name}.onim";
            output.Line($"crAnimation {reference}");
            files.Add(new BundleMember(reference, dictionary.DescribeOpenFormatsAnimation(animation, resolveTrackValue)));
        }
        string descriptor = files.Count == 0 ? DictionaryVersion + "\r\n" : output.Finish();
        files.Add(new BundleMember(Path.GetFileName(descriptorPath), descriptor));
        WriteBundle(descriptorPath, files, TextureImageFormat.Dds, null);
    }

    internal static string FormatUsage(byte usage, byte valueFlags) => usage switch
    {
        0 => "BonePosition", 1 => "BoneRotation", 5 => "ModelPosition", 6 => "ModelRotation",
        7 => "CameraPosition", 8 => "CameraRotation", 21 => "Type21", 128 => "ActionFlags", 130 => "UV0",
        131 when (valueFlags & 15) == 3 => "AudioEvent", 131 => "UV1", 132 => "Type132", 133 => "Type133",
        134 => "FacialAnimation", 135 => "Type135", 136 => "CameraFOV", 137 => "CameraDof", 138 => "CameraMatrixRotateFactor",
        139 => "LightColor", 140 => "LightRange", 141 => "LightIntensity1", 142 => "LightIntensity2", 143 => "LightDirection",
        144 => "CameraControl", 145 => "Type145",
        _ => throw new NotSupportedException($"ONIM export does not support WAD track usage {usage}."),
    };

    internal static string FormatValueType(int type) => type switch
    {
        0 => "Float3", 1 => "Float4", 2 => "Float", 3 => "UInt",
        _ => throw new NotSupportedException($"ONIM export does not support WAD value type {type}."),
    };

    internal static string FormatStorage(int storage) => storage switch
    {
        0 => "SingleChannel", 1 => "MultiChannel", 2 => "UnknownType_3",
        _ => throw new NotSupportedException($"ONIM export does not support WAD channel storage {storage}."),
    };

    internal static string FormatFlags(string name, ushort bits) => string.Join(' ', Enumerable.Range(0, 16)
        .Where(index => (bits & 1 << index) != 0).Select(index => FormattableString.Invariant($"FLAG_{index}")).Prepend(name));

    internal static string FormatFloat(float value) => float.IsFinite(value) ? value.ToString("F8", CultureInfo.InvariantCulture) :
        throw new InvalidDataException("An ONIM animation contains a non-finite sample or property.");

    internal static string FormatSample(Vector4 sample, int components) => string.Join(' ', Enumerable.Range(0, components)
        .Select(component => FormatFloat(sample[component])));

    internal static string FormatTrackHash(uint hash, string? name) =>
        name is { Length: > 0 } && !name.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
        !name.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '{' or '}' or '"' or '#') &&
        GtaHash.JoaatUtf16(name) == hash ? name : FormattableString.Invariant($"0x{hash:X8}");

    static (string BaseName, string? Material) SplitMaterialName(string name)
    {
        int marker = name.IndexOf("_uv_", StringComparison.Ordinal);
        return marker < 0 ? (name, null) : (name[..marker], name.Substring(marker + 4, Math.Min(4, name.Length - marker - 4)));
    }

    internal static string MaterialId(string name) => SplitMaterialName(name).Material ?? "-1";

    internal static Document OpenAnimation() => new(AnimationVersion);
}

public sealed partial class WadFile
{
    internal string DescribeOpenFormatsAnimation(WadAnimation animation, Func<WadTrack, uint, string?>? resolveTrackValue = null)
    {
        var output = WadOpenFormats.OpenAnimation();
        output.Line(WadOpenFormats.FormatFlags("Flags", animation.Flags));
        output.Line(FormattableString.Invariant($"Frames {animation.FrameCount}"));
        output.Line(FormattableString.Invariant($"SequenceFrameLimit {animation.SequenceFrameLimit}"));
        output.Line($"Duration {WadOpenFormats.FormatFloat(animation.Duration)}");
        output.Line(FormattableString.Invariant($"_f10 {animation.OpenFormatsField10}"));
        output.Line(WadOpenFormats.FormatFlags("ExtraFlags", animation.ExtraFlags));
        output.Line(string.Join(' ', animation.Sequences.Select(sequence => sequence.FrameCount.ToString(CultureInfo.InvariantCulture)).Prepend("Sequences")));
        output.Line($"MaterialID {WadOpenFormats.MaterialId(animation.Name)}");
        if (animation.Tracks.Count != 0)
        {
            output.Open("Animation");
            foreach (var track in animation.Tracks)
                DescribeOpenFormatsTrack(output, animation, track, resolveTrackValue);
            output.Close();
        }
        else
            output.Line("Animation");
        return output.Finish();
    }

    void DescribeOpenFormatsTrack(Document output, WadAnimation animation, WadTrack track,
        Func<WadTrack, uint, string?>? resolveTrackValue)
    {
        string usage = WadOpenFormats.FormatUsage(track.Usage, track.DataFlags);
        int type = track.DataFlags & 15;
        if (usage == "FacialAnimation" && type != 3)
            throw new NotSupportedException("ONIM facial animation requires an unsigned hash channel.");
        bool hashed = track.HasEventHashes;
        string title = FormattableString.Invariant($"{usage} {WadOpenFormats.FormatValueType(type)} {track.BoneId}");
        if (track.Blocks.Count == 0)
        {
            output.Line(title);
            return;
        }
        output.Open(title);
        foreach (var block in track.Blocks)
        {
            int storage = block.DataFlags >> 4;
            bool singleChannel = storage == 0;
            bool scalarBlock = storage == 2 && type is 2 or 3;
            if (storage == 2 && !scalarBlock || hashed && !singleChannel && !scalarBlock)
                throw new NotSupportedException($"Unsupported ONIM storage for {usage} tracks.");
            if (singleChannel && block.ChannelTypes.Count != 1 || !singleChannel && block.ChannelTypes.Count == 0)
                throw new InvalidDataException("The WAD channel count does not match its storage mode.");
            if (scalarBlock && block.ChannelTypes.Count != 1)
                throw new InvalidDataException("The WAD UnknownType_3 scalar block requires one channel.");
            string header = $"FramesData {WadOpenFormats.FormatStorage(storage)}";
            if (!singleChannel)
                output.Open(header);
            for (int i = 0; i < block.ChannelPointers.Length; i++)
            {
                byte channelType = block.ChannelTypes[i];
                int runLengthFrames = channelType == 12 ? SequenceLength(animation, block.ResourcePointer) : 0;
                DescribeOpenFormatsChannel(output, singleChannel ? header : "channel", block.ChannelTypes[i],
                    block.ChannelPointers[i], singleChannel || scalarBlock ? type : 2, runLengthFrames,
                    hashed ? value => WadOpenFormats.FormatTrackHash(value, resolveTrackValue?.Invoke(track, value)) : null);
            }
            if (!singleChannel)
                output.Close();
        }
        output.Close();
    }

    void DescribeOpenFormatsChannel(Document output, string name, byte channelType, uint address, int valueType, int runLengthFrames,
        Func<uint, string>? formatUnsigned)
    {
        int components = (valueType, channelType) switch
        {
            (0, 2 or 13) => 3,
            (1, 3 or 9) => 4,
            (2, 1 or 4 or 6) => 1,
            (3, 7 or 11 or 12) => 0,
            _ => throw new NotSupportedException($"ONIM export does not support WAD channel type {channelType} in a {WadOpenFormats.FormatValueType(valueType)} track."),
        };
        bool constant = channelType is 4 or 9 or 11 or 13;
        output.Open(constant ? name + " Static" : name);
        if (components == 0)
        {
            var channel = ReadUIntSampleChannel(address, channelType, runLengthFrames);
            for (int i = 0; i < channel.Count; i++)
            {
                uint value = channel.Read(i);
                output.Line(formatUnsigned?.Invoke(value) ?? value.ToString(CultureInfo.InvariantCulture));
            }
        }
        else
        {
            var channel = ReadSampleChannel(address, channelType);
            for (int i = 0; i < channel.Count; i++)
                output.Line(WadOpenFormats.FormatSample(channel.Read(i), components));
        }
        output.Close();
    }

}
