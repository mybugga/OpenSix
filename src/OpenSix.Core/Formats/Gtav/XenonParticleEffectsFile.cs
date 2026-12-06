using System.Buffers.Binary;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>The embedded texture and model dictionaries in a GTA V Xbox 360 particle effects file.</summary>
public sealed class XenonParticleEffectsFile
{
    public const uint ResourceVersion = 68;

    public string? Name { get; }
    public XenonTextureDictionary? Textures { get; }
    public IReadOnlyList<uint> DrawableHashes { get; }
    public IReadOnlyList<Drawable> Drawables { get; }
    public IReadOnlyList<string> Issues { get; }

    XenonParticleEffectsFile(string? name, XenonTextureDictionary? textures, IReadOnlyList<uint> drawableHashes,
        List<Drawable> drawables, List<string> issues) =>
        (Name, Textures, DrawableHashes, Drawables, Issues) = (name, textures, drawableHashes, drawables, issues);

    public static XenonParticleEffectsFile Load(byte[] file, Func<uint, string?>? resolveName = null)
    {
        if (file.Length < 16 || Word(file) != Rsc7Resource.Magic || Word(file.AsSpan(4)) != ResourceVersion)
            throw new InvalidDataException("An Xbox 360 particle effects file requires a big-endian RSC7 version 68 resource.");

        var resource = Rsc7Resource.LoadXbox360(file);
        var root = resource.Resolve(0x50000000, 0x1C);
        var issues = new List<string>();
        string? name = null;
        uint namePointer = Word(root[8..]);
        if (namePointer is not (0 or uint.MaxValue))
        {
            try
            {
                name = resource.ReadString(namePointer);
            }
            catch (InvalidDataException error)
            {
                issues.Add($"Particle dictionary name: {error.Message}");
            }
        }

        // The x32 ptxFxList stores separate pgDictionary32 pointers for textures and rmcDrawable objects.
        uint texturePointer = Word(root[0x10..]);
        XenonTextureDictionary? textures = null;
        if (texturePointer is not (0 or uint.MaxValue))
        {
            try
            {
                textures = XenonTextureDictionary.ReadEmbedded(resource, texturePointer);
                issues.AddRange(textures.Issues.Select(issue => $"Particle textures: {issue}"));
            }
            catch (Exception error) when (error is InvalidDataException or OverflowException)
            {
                issues.Add($"Particle textures: {error.Message}");
            }
        }

        uint drawablePointer = Word(root[0x18..]);
        XenonDrawableBounds.Entry[] entries = [];
        if (drawablePointer is not (0 or uint.MaxValue))
        {
            try
            {
                entries = XenonDrawableBounds.ReadDictionary(resource, drawablePointer);
            }
            catch (InvalidDataException error)
            {
                issues.Add($"Particle drawables: {error.Message}");
            }
        }
        var drawables = new List<Drawable>();
        var reader = new XenonDrawableFile.Reader(resource, issues);
        foreach (var entry in entries)
        {
            if (entry.Address is 0 or uint.MaxValue)
                continue;
            string drawableName = resolveName?.Invoke(entry.Hash) ?? entry.Name;
            try
            {
                if (reader.ReadDrawable(entry.Address, drawableName) is { } drawable)
                    drawables.Add(drawable);
            }
            catch (Exception error) when (error is InvalidDataException or OverflowException)
            {
                issues.Add($"{drawableName}: {error.Message}");
            }
        }
        return new(name, textures, entries.Select(entry => entry.Hash).ToArray(), drawables, issues);
    }

    static uint Word(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32BigEndian(bytes);
}
