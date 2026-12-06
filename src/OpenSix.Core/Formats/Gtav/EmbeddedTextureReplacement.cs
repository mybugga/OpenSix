using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>Replaces pixel data in an existing PC RSC7 texture without moving other resource blocks.</summary>
public static class EmbeddedTextureReplacement
{
    const ulong PhysicalBase = 0x60000000;

    public static bool SharesResourceBlock(Texture first, Texture second) =>
        first.ResourceBlockAddress != 0 && first.ResourceBlockAddress == second.ResourceBlockAddress;

    public static bool CanReplace(Texture texture, IReadOnlyList<Texture> resourceTextures)
    {
        if (texture.ResourceBlockAddress == 0 || texture.SurfaceCount != 1 || texture.IsCubeMap ||
            texture.Width is < 1 or > 16384 || texture.Height is < 1 or > 16384 ||
            texture.Levels < 1 || texture.Levels > BitOperations.Log2((uint)Math.Max(texture.Width, texture.Height)) + 1 ||
            texture.Stride != Texture.ComputeStride(texture.Format, texture.Width) ||
            texture.Data.Length != texture.GetLevelOffset(texture.Levels))
            return false;

        var block = texture.RawBlock;
        if (block is { Length: 0x90 })
        {
            if (block[0x5C] != 0 || BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(0x54)) != 1)
                return false;
        }
        else if (block is { Length: 0x80 })
        {
            if (BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(0x1C)) != 1 ||
                BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(8)) *
                (ulong)BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(0x0C)) != (ulong)texture.Data.Length)
                return false;
        }
        else
        {
            return false;
        }

        ulong address = PixelAddress(texture);
        if (address < PhysicalBase)
            return false;
        foreach (var other in resourceTextures)
        {
            if (SharesResourceBlock(texture, other))
                continue;
            ulong otherAddress = PixelAddress(other);
            if (otherAddress >= PhysicalBase && otherAddress < address + (ulong)texture.Data.Length &&
                address < otherAddress + (ulong)other.Data.Length)
                return false;
        }
        return true;
    }

    public static void Validate(Texture original, Texture replacement)
    {
        if (replacement.Width != original.Width || replacement.Height != original.Height ||
            replacement.Format != original.Format || replacement.Levels != original.Levels ||
            replacement.SurfaceCount != 1 || replacement.IsCubeMap || replacement.Data.Length != original.Data.Length)
            throw new InvalidDataException($"'{original.Name}' needs a {original.Width} × {original.Height} {original.Format} image with {original.Levels} mip level(s).");
    }

    public static byte[] Apply(byte[] file, IReadOnlyList<(Texture Original, Texture Replacement)> edits,
        IReadOnlyList<Texture> resourceTextures)
    {
        if (edits.Count == 0)
            return file;
        var resource = Rsc7Resource.Load(file);
        var addresses = new HashSet<ulong>();
        foreach (var (original, replacement) in edits)
        {
            Validate(original, replacement);
            if (!CanReplace(original, resourceTextures) || !addresses.Add(original.ResourceBlockAddress))
                throw new InvalidDataException($"The embedded layout of '{original.Name}' cannot be replaced safely.");

            var block = original.RawBlock!;
            ulong pixels = PixelAddress(original);
            if (!resource.Resolve(original.ResourceBlockAddress, block.Length).SequenceEqual(block) ||
                !resource.Resolve(pixels, original.Data.Length).SequenceEqual(original.Data))
                throw new InvalidDataException($"The embedded texture '{original.Name}' has changed. Reopen the model before editing it.");
            replacement.Data.CopyTo(resource.Physical.AsSpan((int)(pixels - PhysicalBase), original.Data.Length));
        }

        using var output = new MemoryStream();
        output.Write(file.AsSpan(0, 16));
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write(resource.Virtual);
            deflate.Write(resource.Physical);
        }
        return output.ToArray();
    }

    static ulong PixelAddress(Texture texture) => texture.RawBlock switch
    {
        { Length: 0x90 } legacy => BinaryPrimitives.ReadUInt64LittleEndian(legacy.AsSpan(0x70)),
        { Length: 0x80 } enhanced => BinaryPrimitives.ReadUInt64LittleEndian(enhanced.AsSpan(0x38)),
        _ => 0,
    };
}
