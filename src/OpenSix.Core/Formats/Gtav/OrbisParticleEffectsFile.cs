using System.Buffers.Binary;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>Embedded textures and drawables from a GTA V PlayStation 4 particle effects resource.</summary>
public sealed class OrbisParticleEffectsFile
{
    public const int ResourceVersion = 68;
    const ulong Root = 0x50000000;

    public OrbisTextureDictionary? Textures { get; }
    public IReadOnlyList<uint> DrawableHashes { get; }
    public IReadOnlyList<Drawable> Drawables { get; }
    public IReadOnlyList<string> DrawableIssues { get; }

    OrbisParticleEffectsFile(OrbisTextureDictionary? textures, IReadOnlyList<uint> drawableHashes,
        IReadOnlyList<Drawable> drawables, IReadOnlyList<string> drawableIssues) =>
        (Textures, DrawableHashes, Drawables, DrawableIssues) = (textures, drawableHashes, drawables, drawableIssues);

    public static OrbisParticleEffectsFile Load(byte[] file)
    {
        if (file.Length < 16 || BinaryPrimitives.ReadUInt32LittleEndian(file) != Rsc7Resource.Magic ||
            BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(4)) != ResourceVersion)
            throw new InvalidDataException("A PlayStation 4 particle effects file requires a little-endian RSC7 version 68 resource.");

        var resource = Rsc7Resource.Load(file);
        var root = resource.Resolve(Root, 0x38);
        // The Orbis particle processor reads ptxFxList texture and drawable dictionaries.
        ulong textureDictionary = OrbisDrawableReader.Pointer(root[0x20..]);
        ulong drawableDictionary = OrbisDrawableReader.Pointer(root[0x30..]);
        var textures = textureDictionary == 0 ? null : OrbisTextureDictionary.Read(resource, textureDictionary);
        var drawables = new List<Drawable>();
        var issues = new List<string>();
        var drawableHashes = drawableDictionary == 0 ? [] : OrbisDrawableReader.ReadDictionary(resource, drawableDictionary, drawables, issues);
        return new OrbisParticleEffectsFile(textures, drawableHashes, drawables, issues);
    }
}
