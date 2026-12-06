namespace OpenSix.Core.Formats.Gtav;

public sealed partial class XenonDrawableFile
{
    sealed partial class Reader
    {
        readonly Dictionary<uint, XenonTextureDictionary> embeddedDictionaries = [];

        (TextureDictionary? Textures, List<DrawableShader> Shaders) ReadShaders(uint address, string drawableName)
        {
            var shaders = new List<DrawableShader>();
            if (address is 0 or uint.MaxValue)
                return (null, shaders);

            TextureDictionary? textures = null;
            try
            {
                var group = resource.Resolve(address, 0x10);
                textures = ReadEmbeddedTextures(Word(group[4..]), drawableName);
                var pointers = PointerArray(group[8..]);
                for (int i = 0; i < pointers.Length; i += 4)
                {
                    var shader = new DrawableShader();
                    try
                    {
                        uint shaderAddress = Word(pointers[i..]);
                        if (shaderAddress is not (0 or uint.MaxValue))
                            ReadShaderTextures(shaderAddress, shader);
                    }
                    catch (Exception error) when (error is InvalidDataException or OverflowException)
                    {
                        issues.Add($"{drawableName}, shader {i / 4 + 1}: {error.Message}");
                    }
                    shaders.Add(shader);
                }
            }
            catch (InvalidDataException error)
            {
                issues.Add($"{drawableName}, shaders: {error.Message}");
            }
            return (textures, shaders);
        }

        TextureDictionary? ReadEmbeddedTextures(uint address, string drawableName)
        {
            if (address is 0 or uint.MaxValue)
                return null;
            try
            {
                // The shader group's pgPtr32 references a serialized dictionary. The native
                // loader copies its data after the Delphi class pointer at runtime.
                if (!embeddedDictionaries.TryGetValue(address, out var embedded))
                {
                    embedded = XenonTextureDictionary.ReadEmbedded(resource, address);
                    embeddedDictionaries.Add(address, embedded);
                }
                issues.AddRange(embedded.Issues.Select(issue => $"{drawableName}, embedded textures: {issue}"));
                return embedded.Dictionary;
            }
            catch (Exception error) when (error is InvalidDataException or OverflowException)
            {
                issues.Add($"{drawableName}, embedded textures: {error.Message}");
                return null;
            }
        }

        void ReadShaderTextures(uint address, DrawableShader shader)
        {
            // grmShaderFx reconstructs its runtime array pointers from the packed parameter block.
            var header = resource.Resolve(address, 0x1C);
            int count = header[0x1B];
            if (count == 0)
                return;
            uint parameters = Word(header);
            int hashOffset = Half(header[0x0C..]);
            int parameterBytes = count * 8;
            if (count > header[8] || hashOffset < parameterBytes)
                throw new InvalidDataException("Invalid Xbox 360 shader parameter layout.");
            var data = resource.Resolve(parameters, hashOffset + count * 4);
            for (int i = 0; i < count; i++)
            {
                uint texture = Word(data[(i * 8 + 4)..]);
                if (texture is 0 or uint.MaxValue)
                    continue;
                uint namePointer = Word(resource.Resolve((ulong)texture + 0x20, 4));
                if (namePointer is not (0 or uint.MaxValue) && resource.ReadString(namePointer) is { Length: > 0 } name)
                    shader.Textures[Word(data[(hashOffset + 4 * i)..])] = name;
            }
        }
    }
}
