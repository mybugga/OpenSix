using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Imaging;
using OpenSix.Core.Resources;
using static OpenSix.Core.Formats.GtaIv.WftOpenFormats;

namespace OpenSix.Core.Formats.GtaIv;

/// <summary>Converts supported GTA IV and EFLC PC static drawables and their dictionaries.</summary>
public static class GtaIvDrawableOpenFormats
{
    public static byte[] Import(string descriptorPath, Func<Stream, TextureImageFormat, TexturePixels>? readImage = null)
    {
        descriptorPath = Path.GetFullPath(descriptorPath);
        string extension = Path.GetExtension(descriptorPath).ToLowerInvariant();
        if (extension is not (".odr" or ".odd"))
            throw new ArgumentException("The drawable descriptor path must end in .odr or .odd.", nameof(descriptorPath));
        bool dictionary = extension == ".odd";
        return GtaIvDrawableResourceWriter.Write(GtaIvDrawableImportText.Read(descriptorPath, dictionary, readImage), dictionary);
    }

    public static void Export(string descriptorPath, byte[] drawable, TextureImageFormat imageFormat = TextureImageFormat.Dds,
        Action<Stream, Texture, TextureImageFormat>? writeImage = null, Func<uint, string?>? resolveName = null)
    {
        descriptorPath = Path.GetFullPath(descriptorPath);
        string extension = Path.GetExtension(descriptorPath).ToLowerInvariant();
        if (extension is not (".odr" or ".odd"))
            throw new ArgumentException("The drawable descriptor path must end in .odr or .odd.", nameof(descriptorPath));
        string name = Path.GetFileNameWithoutExtension(descriptorPath);
        OtdFile.ValidateExportName(name);
        var files = WftFragment.DescribeDrawableOpenFormats(drawable, name, extension == ".odd", imageFormat, resolveName);
        WriteBundle(descriptorPath, files, imageFormat, writeImage);
    }
}

public static partial class WftFragment
{
    internal static IReadOnlyList<BundleMember> DescribeDrawableOpenFormats(byte[] file, string name, bool dictionary,
        TextureImageFormat imageFormat, Func<uint, string?>? resolveName)
    {
        var (system, graphics) = Rsc5Resource.ReadSegments(file);
        GtaIvDrawableDictionary.RequireDrawableType(file);
        return new Reader(system, graphics).DescribeStaticDrawables(name, dictionary, OtdFile.ImageExtension(imageFormat), resolveName);
    }

    sealed partial class Reader
    {
        const string DrawableVersion = "Version 110 12";

        public IReadOnlyList<BundleMember> DescribeStaticDrawables(string name, bool dictionary, string imageExtension,
            Func<uint, string?>? resolveName)
        {
            var files = new Dictionary<string, BundleMember>(StringComparer.OrdinalIgnoreCase);
            var output = new Document(DrawableVersion);
            if (!dictionary)
            {
                const uint root = 0x50000000;
                DescribeStaticDrawable(output, root, name, name, imageExtension, files);
                string filename = name + ".odr";
                files.Add(filename, new BundleMember(filename, output.Finish()));
                return files.Values.ToArray();
            }

            var entries = GtaIvDrawableDictionary.ReadEntries(system.Span, graphics.Span);
            string descriptor = name + ".odd";
            if (entries.Length == 0)
                return [new BundleMember(descriptor, DrawableVersion + "\r\n")];

            string? sharedSkeleton = HasSharedSkeleton(entries) ? name : null;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (hash, pointer) in entries)
            {
                string modelName = ResolveDrawableName(hash, resolveName);
                if (!names.Add(modelName))
                    throw new InvalidDataException($"The IV drawable dictionary lists '{modelName}' more than once.");
                output.Open("gtaDrawable " + modelName);
                DescribeStaticDrawable(output, pointer, modelName, name, imageExtension, files, sharedSkeleton);
                output.Close();
            }

            files.Add(descriptor, new BundleMember(descriptor, output.Finish()));
            return files.Values.ToArray();
        }

        void DescribeStaticDrawable(Document output, uint pointer, string stem, string folder, string imageExtension,
            Dictionary<string, BundleMember> files, string? sharedSkeleton = null)
        {
            var data = Resolve(pointer, 0x88);
            DescribeDrawableProperties(output, pointer, stem, folder, folder, imageExtension, files,
                child: false, skeletonStem: sharedSkeleton, strictSkeletonFlags: true);
            string filename = $"{folder}\\{stem}.light";
            if (DescribeLightTable(data, 0x80, filename, files))
                output.Line("light " + filename);
        }

        bool HasSharedSkeleton(IReadOnlyList<(uint Hash, uint Pointer)> entries)
        {
            uint skeleton = Word(Resolve(entries[0].Pointer, 0x10), 0x0C);
            if (skeleton == 0)
                return false;
            uint signature = Word(Resolve(skeleton, 0x30), 0x2C);
            foreach (var (_, pointer) in entries.Skip(1))
            {
                skeleton = Word(Resolve(pointer, 0x10), 0x0C);
                if (skeleton == 0 || Word(Resolve(skeleton, 0x30), 0x2C) != signature)
                    return false;
            }
            return true;
        }

        static string ResolveDrawableName(uint hash, Func<uint, string?>? resolveName)
        {
            if (resolveName?.Invoke(hash) is { } label)
            {
                string name = label[(label.LastIndexOfAny(['/', '\\']) + 1)..];
                if (GtaHash.JoaatUtf16(name) != hash)
                    name = Path.GetFileNameWithoutExtension(name);
                if (!name.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && GtaHash.JoaatUtf16(name) == hash)
                {
                    try
                    {
                        OtdFile.ValidateExportName(name);
                        return name;
                    }
                    catch (InvalidDataException)
                    {
                        // The numeric name preserves the key even when its label cannot be used in a bundle.
                    }
                }
            }
            return $"0x{hash:X8}";
        }
    }
}
