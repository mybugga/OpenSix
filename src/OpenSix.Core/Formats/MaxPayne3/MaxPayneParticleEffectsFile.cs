using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.MaxPayne3;

/// <summary>Displayable models and textures from a Max Payne 3 PC particle effects library.</summary>
public sealed record MaxPayneParticleEffectsFile(IReadOnlyList<Drawable> Drawables, TextureDictionary? Textures,
    IReadOnlyList<string> Issues)
{
    public const uint ResourceType = 0x30;

    public static MaxPayneParticleEffectsFile Load(byte[] file, Func<uint, string?>? resolveName = null) =>
        MaxPayneDrawable.ReadParticleEffects(file, resolveName);
}

public static partial class MaxPayneDrawable
{
    internal static MaxPayneParticleEffectsFile ReadParticleEffects(byte[] file, Func<uint, string?>? resolveName)
    {
        if (file.Length < 12 || Word(file, 0) != Rsc5Resource.Magic || Word(file, 4) != MaxPayneParticleEffectsFile.ResourceType)
            throw new InvalidDataException("Max Payne 3 PC particle effects use RSC5 resource type 48.");
        var (system, graphics) = Rsc5Resource.ReadSegments(file);
        return new Reader(system, graphics).ReadParticleEffects(resolveName);
    }

    sealed partial class Reader
    {
        public MaxPayneParticleEffectsFile ReadParticleEffects(Func<uint, string?>? resolveName)
        {
            var root = Resolve(Root, 0x14);
            uint texturePointer = Word(root, 8);
            uint drawablePointer = Word(root, 0x10);
            var issues = new List<string>();
            TextureDictionary? textures = null;
            IReadOnlyList<Drawable> drawables = [];
            if (Assigned(texturePointer))
            {
                try
                {
                    textures = ReadTextures(texturePointer, issues);
                }
                catch (Exception error) when (error is InvalidDataException or OverflowException)
                {
                    issues.Add($"Texture dictionary: {error.Message}");
                }
            }
            if (Assigned(drawablePointer))
            {
                try
                {
                    drawables = ReadDictionary(drawablePointer, resolveName, issues, useRigidPose: true);
                }
                catch (Exception error) when (error is InvalidDataException or OverflowException)
                {
                    issues.Add($"Drawable dictionary: {error.Message}");
                }
            }
            return new(drawables, textures, issues);
        }
    }
}
