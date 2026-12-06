using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;
using OpenSix.Core.Resources;
using static OpenSix.Core.Formats.GtaIv.WftOpenFormats;

namespace OpenSix.Core.Formats.GtaIv;

public sealed record GtaIvParticleModel(uint Hash, Drawable Drawable);

/// <summary>Models and shared textures from a GTA IV or EFLC PC WPFL effects library.</summary>
public sealed record GtaIvParticleEffectsFile(IReadOnlyList<GtaIvParticleModel> Models, TextureDictionary? Textures, IReadOnlyList<string> Issues)
{
    public const uint ResourceType = 0x24;

    public static GtaIvParticleEffectsFile Load(byte[] file, Func<uint, string?>? resolveName = null) =>
        WftFragment.ReadParticleEffects(file, resolveName);

    public static void ExportModel(string descriptorPath, byte[] file, uint modelHash,
        TextureImageFormat imageFormat = TextureImageFormat.Dds, Action<Stream, Texture, TextureImageFormat>? writeImage = null)
    {
        descriptorPath = Path.GetFullPath(descriptorPath);
        if (!Path.GetExtension(descriptorPath).Equals(".odr", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The particle model descriptor path must end in .odr.", nameof(descriptorPath));

        string name = Path.GetFileNameWithoutExtension(descriptorPath);
        OtdFile.ValidateExportName(name);
        var files = WftFragment.DescribeParticleModel(file, modelHash, name, OtdFile.ImageExtension(imageFormat));
        WriteBundle(descriptorPath, files, imageFormat, writeImage);
    }
}

public static partial class WftFragment
{
    internal static GtaIvParticleEffectsFile ReadParticleEffects(byte[] file, Func<uint, string?>? resolveName) =>
        OpenParticleEffects(file).ReadParticleEffects(resolveName);

    internal static IReadOnlyList<BundleMember> DescribeParticleModel(byte[] file, uint hash, string name, string imageExtension) =>
        OpenParticleEffects(file).DescribeParticleModel(hash, name, imageExtension);

    static Reader OpenParticleEffects(byte[] file)
    {
        if (file.Length < 12 || Word(file, 0) != Rsc5Resource.Magic || Word(file, 4) != GtaIvParticleEffectsFile.ResourceType)
            throw new InvalidDataException("GTA IV PC particle effects use RSC5 resource type 36.");
        var (system, graphics) = Rsc5Resource.ReadSegments(file);
        return new Reader(system, graphics);
    }

    sealed partial class Reader
    {
        public GtaIvParticleEffectsFile ReadParticleEffects(Func<uint, string?>? resolveName)
        {
            // RSC5 ptxFile stores its texture dictionary at +0 and its drawable dictionary at +8.
            var root = Resolve(0x50000000, 0x1C);
            var issues = new List<string>();
            TextureDictionary? textures = null;
            uint texturePointer = Word(root, 0);
            if (texturePointer != 0)
            {
                try
                {
                    var dictionary = WtdTextureDictionary.ReadDictionary(system.Span, graphics.Span, texturePointer);
                    textures = dictionary.Dictionary;
                    issues.AddRange(dictionary.Issues);
                }
                catch (Exception error) when (error is InvalidDataException or OverflowException)
                {
                    issues.Add($"Texture dictionary: {error.Message}");
                }
            }
            var models = new List<GtaIvParticleModel>();
            (uint Hash, uint Pointer)[] entries;
            try
            {
                entries = ReadParticleDrawableEntries(Word(root, 8));
            }
            catch (Exception error) when (error is InvalidDataException or OverflowException)
            {
                issues.Add($"Drawable dictionary: {error.Message}");
                entries = [];
            }
            foreach (var (hash, pointer) in entries)
            {
                string name = ResolveDrawableName(hash, resolveName);
                try
                {
                    var drawable = ReadDrawable(pointer, name);
                    if (HasMeshes(drawable))
                        models.Add(new GtaIvParticleModel(hash, drawable));
                    else
                        issues.Add($"{name}: No displayable geometry.");
                }
                catch (Exception error) when (error is InvalidDataException or OverflowException or NotSupportedException)
                {
                    issues.Add($"{name}: {error.Message}");
                }
            }
            return new GtaIvParticleEffectsFile(models.AsReadOnly(), textures, issues.AsReadOnly());
        }

        public IReadOnlyList<BundleMember> DescribeParticleModel(uint hash, string name, string imageExtension)
        {
            var root = Resolve(0x50000000, 0x1C);
            var entry = ReadParticleDrawableEntries(Word(root, 8)).SingleOrDefault(item => item.Hash == hash);
            if (entry.Pointer == 0)
                throw new InvalidDataException($"Particle model 0x{hash:X8} is absent from the WPFL library.");
            var output = new Document(DrawableVersion);
            var files = new Dictionary<string, BundleMember>(StringComparer.OrdinalIgnoreCase);
            DescribeDrawableProperties(output, entry.Pointer, name, name, name, imageExtension, files, child: false, strictSkeletonFlags: true);
            string filename = name + ".odr";
            files.Add(filename, new BundleMember(filename, output.Finish()));
            return files.Values.ToArray();
        }

        (uint Hash, uint Pointer)[] ReadParticleDrawableEntries(uint pointer) => pointer == 0 ? [] :
            GtaIvDrawableDictionary.ReadEntries(system.Span, graphics.Span, Resolve(pointer, 0x20));
    }
}
