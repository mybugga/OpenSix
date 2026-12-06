using System.Buffers.Binary;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

static class OrbisShaderReader
{
    public static (TextureDictionary? Textures, DrawableShader[] Shaders) Read(Rsc7Resource resource, ulong pointer,
        string drawableName, List<string> issues)
    {
        if (pointer == 0)
            return (null, []);

        ReadOnlySpan<byte> group;
        try
        {
            group = resource.Resolve(pointer, 0x20);
        }
        catch (InvalidDataException error)
        {
            issues.Add($"{drawableName}: {error.Message}");
            return (null, []);
        }

        TextureDictionary? textures = null;
        ulong dictionary = OrbisDrawableReader.Pointer(group[8..]);
        if (dictionary != 0)
        {
            try
            {
                var embedded = OrbisTextureDictionary.Read(resource, dictionary);
                textures = embedded.Dictionary;
                issues.AddRange(embedded.Issues.Select(issue => $"{drawableName}: {issue}"));
            }
            catch (Exception error) when (error is InvalidDataException or OverflowException)
            {
                issues.Add($"{drawableName}: {error.Message}");
            }
        }

        ReadOnlySpan<byte> shaders;
        try
        {
            shaders = OrbisDrawableReader.ReadPointerArray(resource, group[0x10..]);
        }
        catch (InvalidDataException error)
        {
            issues.Add($"{drawableName}: {error.Message}");
            return (textures, []);
        }
        var result = new DrawableShader[shaders.Length / 8];
        for (int i = 0; i < result.Length; i++)
        {
            try
            {
                ulong shader = OrbisDrawableReader.Pointer(shaders[(i * 8)..]);
                result[i] = shader == 0 ? new DrawableShader() : ReadShader(resource, shader);
            }
            catch (Exception error) when (error is InvalidDataException or OverflowException)
            {
                // Keep the slots numbered even when a material cannot be read.
                result[i] = new DrawableShader();
                issues.Add($"{drawableName}, material {i}: {error.Message}");
            }
        }
        return (textures, result);
    }

    static DrawableShader ReadShader(Rsc7Resource resource, ulong pointer)
    {
        var shader = resource.Resolve(pointer, 0x28);
        var result = new DrawableShader();
        int samplerCount = shader[0x27];
        if (samplerCount == 0)
            return result;

        // The shader's sampler array is stored separately from its parallel parameter-name hashes.
        ulong parameters = OrbisDrawableReader.Pointer(shader);
        int hashOffset = BinaryPrimitives.ReadUInt16LittleEndian(shader[0x14..]);
        if (samplerCount > shader[0x10] || hashOffset < samplerCount * 16)
            throw new InvalidDataException("The PlayStation 4 shader parameter table has inconsistent offsets or counts.");
        var samplers = resource.Resolve(parameters, samplerCount * 16);
        var hashes = resource.Resolve(parameters + (uint)hashOffset, samplerCount * 4);
        for (int i = 0; i < samplerCount; i++)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(hashes[(i * 4)..]) != DrawableShader.DiffuseSampler)
                continue;
            ulong texture = OrbisDrawableReader.Pointer(samplers[(i * 16 + 8)..]);
            if (texture == 0)
                break;
            ulong name = OrbisDrawableReader.Pointer(resource.Resolve(texture + 0x28, 8));
            if (name != 0 && resource.ReadString(name) is { Length: > 0 } textureName)
                result.Textures.Add(DrawableShader.DiffuseSampler, textureName);
            break;
        }
        return result;
    }
}
