using System.Buffers.Binary;
using System.IO.Compression;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public class ParticleEffectsFileTests
{
    [Fact]
    public void ResolvesRuleNamesAndKeepsHashesForUnreferencedDrawables()
    {
        var system = new byte[0x800];
        const string name = "particles/smoke_chip";
        uint hash = GtaHash.Joaat(name);

        WritePointer(0x30, 0x100); // Drawable dictionary
        WritePointer(0x38, 0x400); // Particle rule dictionary
        WritePointer(0x120, 0x150);
        WriteU16(0x128, 2);
        WritePointer(0x130, 0x160);
        WriteU16(0x138, 2);
        WriteU32(0x150, hash);
        WriteU32(0x154, 0xDEADBEEF);
        WritePointer(0x160, 0x200);
        WritePointer(0x168, 0x2C0);
        // This field is a name pointer on a standalone drawable. Particle drawables have a different field here.
        WritePointer(0x2A8, 0x800);

        WritePointer(0x430, 0x440);
        WriteU16(0x438, 1);
        WritePointer(0x440, 0x480);
        WritePointer(0x690, 0x6C0);
        WriteU16(0x698, 1);
        WritePointer(0x6D0, 0x700);
        WritePointer(0x6D8, 0x200);
        WriteU32(0x6E0, hash);
        "particles/smoke_chip\0"u8.CopyTo(system.AsSpan(0x700));

        using var file = new MemoryStream();
        using (var writer = new BinaryWriter(file, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(Rsc7Resource.Magic);
            writer.Write(ParticleEffectsFile.ResourceVersion);
            writer.Write(0x42000000u);
            writer.Write(0x40000000u);
        }
        using (var compressor = new DeflateStream(file, CompressionLevel.Optimal, leaveOpen: true))
            compressor.Write(system);

        var effects = ParticleEffectsFile.Load(file.ToArray());
        Assert.Equal([name, "0xDEADBEEF"], effects.Drawables.Select(drawable => drawable.Name));
        Assert.Null(effects.Textures);

        void WriteU16(int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(system.AsSpan(offset), value);
        void WriteU32(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(system.AsSpan(offset), value);
        void WritePointer(int offset, uint target) => BinaryPrimitives.WriteUInt64LittleEndian(system.AsSpan(offset), 0x50000000ul + target);
    }
}
