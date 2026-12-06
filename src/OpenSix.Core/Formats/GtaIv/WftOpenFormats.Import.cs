using System.Globalization;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;
using static OpenSix.Core.Formats.GtaIv.GtaIvDrawableImportText;

namespace OpenSix.Core.Formats.GtaIv;

public static partial class WftOpenFormats
{
    const string FragmentMatrixLabel = "[Temporarily|Unknown]";
    static readonly string[] FragmentVectorNames = ["unbrokenCGOffset", "dampingLinearC", "dampingLinearV", "dampingLinearV2",
        "dampingAngularC", "dampingAngularV", "dampingAngularV2"];
    static readonly string[] FragmentPropertyNames = [..FragmentVectorNames, "estimatedCacheSize", "estimatedArticulatedCacheSize",
        "becomeRope", "artAssetID", "attachBottomEnd", "minMoveForce", "CenterOfMass", "gravityFactor", "buoyancyFactor", "flags"];
    static readonly IReadOnlyDictionary<string, byte> FragmentFlags = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase)
    {
        ["DISAPPEARS_WHEN_DEAD"] = 1,
        ["UNKNWON_FLAG"] = 2,
        ["CLONE_BOUND_PARTS_IN_CACHE"] = 8,
        ["FORCE_LOAD_COMMON_DRAWABLE"] = 32,
    };

    public static byte[] Import(string descriptorPath, Func<Stream, TextureImageFormat, TexturePixels>? readImage = null)
    {
        descriptorPath = Path.GetFullPath(descriptorPath);
        if (!Path.GetExtension(descriptorPath).Equals(".oft", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The fragment descriptor path must end in .oft.", nameof(descriptorPath));

        string name = Path.GetFileNameWithoutExtension(descriptorPath);
        OtdFile.ValidateExportName(name);
        string directory = Path.GetDirectoryName(descriptorPath)!;
        var document = Properties(ReadNodes(descriptorPath, "Version 112 2", maxDepth: 264), "fragments", "drawable", "f8", "light");
        byte[] lights = document.TryGetValue("light", out var lightSection) ? ReadLights(lightSection, directory) : [];

        var fragments = ReadOftBlock(Require(document, "fragments"));
        var properties = Properties(fragments.Where(line => !IsOftField(line, "group")), FragmentPropertyNames);
        var drawable = ReadDrawable(0, ReadOftBlock(Require(document, "drawable")), directory, readImage);
        if (drawable.Skeleton == null)
            throw new InvalidDataException("An OFT fragment requires a skeleton sidecar.");

        var data = new FragmentProperties(
            FragmentVectorNames.Select(key => ReadOftVector(Require(properties, key))).ToArray(),
            ReadOftUnsigned(Require(properties, "estimatedCacheSize"), uint.MaxValue),
            ReadOftUnsigned(Require(properties, "estimatedArticulatedCacheSize"), uint.MaxValue),
            (byte)ReadOftUnsigned(Require(properties, "becomeRope"), byte.MaxValue),
            ReadOftSignedByte(Require(properties, "artAssetID")),
            (byte)ReadOftUnsigned(Require(properties, "attachBottomEnd"), byte.MaxValue),
            ReadOftNumber(Require(properties, "minMoveForce")),
            ReadOftVector(Require(properties, "CenterOfMass")),
            ReadOftNumber(Require(properties, "gravityFactor")),
            ReadOftNumber(Require(properties, "buoyancyFactor")),
            ReadOftFlags(Require(properties, "flags")));
        var groups = ReadOftGroups(fragments.Where(line => IsOftField(line, "group")), directory, drawable, readImage);
        var matrices = ReadChildTransforms(Require(document, "f8"), groups.Sum(group => group.Children.Length));
        return new GtaIvFragmentResourceWriter().Write(name, data, drawable, groups, matrices, lights);
    }

    static List<Node> ReadOftBlock(Node node)
    {
        if (node.Tokens.Length != 1)
            throw new InvalidDataException($"The OFT {node.Name} block takes no arguments.");
        return node.Block;
    }

    static string[] ReadOftValues(Node node, int count)
    {
        var tokens = node.Tokens;
        if (node.Body != null || tokens.Length != count + 1)
            throw new InvalidDataException($"The OFT {node.Name} field requires {count} values.");
        return tokens;
    }

    static float ReadOftNumber(Node node) => ParseFloat(ReadOftValues(node, 1)[1]);

    static uint ReadOftUnsigned(Node node, uint max) =>
        ReadOftUnsigned(ReadOftValues(node, 1)[1], node.Name, max);

    static uint ReadOftUnsigned(string text, string field, uint max) =>
        uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out uint value) && value <= max
            ? value : throw new InvalidDataException($"The OFT {field} field must be in the range 0 to {max}.");

    static sbyte ReadOftSignedByte(Node node) =>
        sbyte.TryParse(ReadOftValues(node, 1)[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out sbyte value)
            ? value : throw new InvalidDataException($"The OFT {node.Name} field must be a signed byte.");

    static Vector4 ReadOftVector(Node node)
    {
        var tokens = node.Tokens;
        if (node.Body != null || tokens.Length is < 4 or > 5)
            throw new InvalidDataException($"The OFT {node.Name} field requires three or four coordinates.");
        return new Vector4(ParseFloat(tokens[1]), ParseFloat(tokens[2]), ParseFloat(tokens[3]), tokens.Length == 5
            ? ParseFloat(tokens[4]) : BitConverter.UInt32BitsToSingle(GtaIvSkeletonImport.PaddedFloat));
    }

    static byte ReadOftFlags(Node node)
    {
        if (node.Body != null)
            throw new InvalidDataException("The OFT flags field cannot contain a block.");
        byte flags = 0;
        foreach (string name in node.Tokens.Skip(1))
        {
            if (!FragmentFlags.TryGetValue(name, out byte flag) || (flags & flag) != 0)
                throw new InvalidDataException($"Unknown or repeated OFT fragment flag '{name}'.");
            flags |= flag;
        }
        return flags;
    }

    internal sealed record FragmentProperties(Vector4[] Vectors, uint EstimatedCacheSize, uint EstimatedArticulatedCacheSize,
        byte BecomeRope, sbyte ArtAssetId, byte AttachBottomEnd, float MinMoveForce, Vector4 CenterOfMass,
        float GravityFactor, float BuoyancyFactor, byte Flags);
}
