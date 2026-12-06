using System.Buffers.Binary;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>Render assets embedded in a GTA V Legacy particle effects file (.ypt).</summary>
public sealed class ParticleEffectsFile
{
    public const int ResourceVersion = 68;
    const ulong Root = 0x50000000;

    public IReadOnlyList<Drawable> Drawables { get; }
    public TextureDictionary? Textures { get; }

    ParticleEffectsFile(IReadOnlyList<Drawable> drawables, TextureDictionary? textures) =>
        (Drawables, Textures) = (drawables, textures);

    public static ParticleEffectsFile Load(byte[] rsc7File)
    {
        var resource = Rsc7Resource.Load(rsc7File);
        if (resource.Version != ResourceVersion)
            throw new InvalidDataException($"GTA V Legacy particle effects use RSC7 version {ResourceVersion}, found {resource.Version}.");

        var root = resource.Resolve(Root, 0x60);
        ulong textureDictionary = Pointer(root, 0x20);
        ulong drawableDictionary = Pointer(root, 0x30);
        ulong ruleDictionary = Pointer(root, 0x38);
        var textures = textureDictionary == 0 ? null : TextureDictionary.Read(resource, textureDictionary);
        var drawables = drawableDictionary == 0 ? [] : ReadDrawables(resource, drawableDictionary, ruleDictionary);
        return new ParticleEffectsFile(drawables, textures);
    }

    static Drawable[] ReadDrawables(Rsc7Resource resource, ulong pointer, ulong ruleDictionary)
    {
        var dictionary = resource.Resolve(pointer, 0x40);
        int count = Count(dictionary, 0x38);
        if (count == 0)
            return [];
        if (Count(dictionary, 0x28) != count)
            throw new InvalidDataException("The particle drawable dictionary's hash and model counts differ.");
        var hashes = resource.Resolve(Pointer(dictionary, 0x20), count * 4);
        var pointers = resource.Resolve(Pointer(dictionary, 0x30), count * 8);
        var names = ReadDrawableNames(resource, ruleDictionary);

        var models = new Drawable[count];
        for (int i = 0; i < count; i++)
        {
            uint hash = BinaryPrimitives.ReadUInt32LittleEndian(hashes[(i * 4)..]);
            string name = names.GetValueOrDefault(hash) ?? $"0x{hash:X8}";
            // Particle drawables share the geometry layout, but store name references in the particle rules.
            models[i] = Drawable.Read(resource, Pointer(pointers, i * 8), name);
        }
        return models;
    }

    static Dictionary<uint, string> ReadDrawableNames(Rsc7Resource resource, ulong dictionaryPointer)
    {
        var names = new Dictionary<uint, string>();
        if (dictionaryPointer == 0)
            return names;

        var dictionary = resource.Resolve(dictionaryPointer, 0x40);
        int ruleCount = Count(dictionary, 0x38);
        if (ruleCount == 0)
            return names;
        var rules = resource.Resolve(Pointer(dictionary, 0x30), ruleCount * 8);
        for (int i = 0; i < ruleCount; i++)
        {
            ulong rule = Pointer(rules, i * 8);
            if (rule == 0)
                continue;
            var list = resource.Resolve(rule + 0x210, 0x10);
            int referenceCount = Count(list, 8);
            if (referenceCount == 0)
                continue;
            const int referenceSize = 0x30;
            var references = resource.Resolve(Pointer(list, 0), referenceCount * referenceSize);
            for (int j = 0; j < referenceCount; j++)
            {
                var item = references[(j * referenceSize)..];
                ulong namePointer = Pointer(item, 0x10);
                if (namePointer == 0)
                    continue;
                string name = resource.ReadString(namePointer);
                uint hash = BinaryPrimitives.ReadUInt32LittleEndian(item[0x20..]);
                if (name.Length != 0 && GtaHash.Joaat(name) == hash)
                    names.TryAdd(hash, name);
            }
        }
        return names;
    }

    static int Count(ReadOnlySpan<byte> block, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(block[offset..]);

    static ulong Pointer(ReadOnlySpan<byte> block, int offset)
    {
        ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(block[offset..]);
        return pointer is ulong.MaxValue or uint.MaxValue ? 0 : pointer;
    }
}
