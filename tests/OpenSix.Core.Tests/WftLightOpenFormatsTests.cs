using System.Buffers.Binary;
using System.IO.Compression;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public class WftLightOpenFormatsTests
{
    [Fact]
    public void ExportsAndImportsNativeLightSidecarAndPreservesUneditedRecords()
    {
        var directory = Directory.CreateTempSubdirectory("opensix-oft-light-");
        try
        {
            string oft = Path.Combine(directory.FullName, "hinge.oft");
            string light = Path.Combine(directory.FullName, "hinge", "hinge.light");
            byte[] original = CreateWithLights();
            WftOpenFormats.Export(oft, original);
            Assert.Contains("light\r\n\t{\r\n\t\tlight hinge\\hinge.light\r\n\t}", File.ReadAllText(oft));
            string text = File.ReadAllText(light);
            Assert.StartsWith("Version 1 10\r\n{\r\n\tAttribute 0", text);
            Assert.Contains("Position 1.5 -2 3", text);
            Assert.Contains("Color 10 20 30 40", text);
            Assert.Contains("Flags $D0123456", text);
            Assert.Contains("CoronaHash $DEADBEEF", text);
            Assert.Contains("TypeFlags f0 f3", text);
            Assert.Contains("Type Omni", text);
            Assert.Contains("Type Spot", text);
            Assert.Contains("_f66 44", text);
            Assert.Equal(ReadLights(original), ReadLights(WftOpenFormats.Import(oft)));

            File.WriteAllText(light, text.Replace("Position 1.5 -2 3", "Position 4.25 -2 3")
                .Replace("TypeFlags f0 f3", "TypeFlags f1 f2").Replace("Type Omni", "Type 4"));
            byte[] imported = WftOpenFormats.Import(oft);
            byte[] expected = ReadLights(original);
            BinaryPrimitives.WriteSingleLittleEndian(expected.AsSpan(4), 4.25f);
            expected[0x58] = 6;
            expected[0x5B] = 4;
            Assert.Equal(expected, ReadLights(imported));
            Assert.Single(WftFragment.Load(imported, "hinge.wft").Lods[0]);

            File.WriteAllText(light, text.Replace("TypeFlags f0 f3", "TypeFlags f0 f0"));
            Assert.Throws<InvalidDataException>(() => WftOpenFormats.Import(oft));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void RejectsUnrepresentableLightRecordsBeforeCreatingExportFiles()
    {
        var directory = Directory.CreateTempSubdirectory("opensix-oft-light-");
        try
        {
            string oft = Path.Combine(directory.FullName, "hinge.oft");
            byte[] source = CreateWithLights(firstFlags: 0x10);
            Assert.Throws<NotSupportedException>(() => WftOpenFormats.Export(oft, source));
            Assert.Empty(directory.EnumerateFileSystemInfos());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    internal static byte[] CreateWithLights(byte firstFlags = 9)
    {
        var (system, graphics) = Rsc5Resource.ReadSegments(WftTestFixture.Create(openFormatsData: true, rootOnly: true));
        const int lightOffset = 0x1400, systemSize = 0x1500;
        var file = new byte[12 + systemSize + graphics.Length];
        var data = file.AsSpan(12, systemSize);
        BinaryPrimitives.WriteUInt32LittleEndian(file, Rsc5Resource.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), WftFragment.ResourceType);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(8), 0xC0000000u | (uint)(graphics.Length / 256 << 15) | systemSize / 256);
        system.Span.CopyTo(data);
        graphics.Span.CopyTo(file.AsSpan(12 + systemSize));
        BinaryPrimitives.WriteUInt32LittleEndian(data[0x210..], 0x50000000 + lightOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(data[0x214..], 2);
        BinaryPrimitives.WriteUInt16LittleEndian(data[0x216..], 2);
        for (int i = 0; i < 2; i++)
        {
            var row = data.Slice(lightOffset + i * 0x6C, 0x6C);
            BinaryPrimitives.WriteUInt32LittleEndian(row, 0x0069514C);
            BinaryPrimitives.WriteSingleLittleEndian(row[4..], 1.5f + i);
            BinaryPrimitives.WriteSingleLittleEndian(row[8..], -2 - i);
            BinaryPrimitives.WriteSingleLittleEndian(row[12..], 3 + i);
            BinaryPrimitives.WriteSingleLittleEndian(row[0x10..], 0.5f);
            BinaryPrimitives.WriteSingleLittleEndian(row[0x20..], 4.6f);
            new byte[] { 10, 20, 30, 40 }.CopyTo(row[0x28..]);
            BinaryPrimitives.WriteSingleLittleEndian(row[0x3C..], 10 + i);
            BinaryPrimitives.WriteSingleLittleEndian(row[0x44..], 2.25f);
            BinaryPrimitives.WriteUInt32LittleEndian(row[0x4C..], 0xD0123456);
            BinaryPrimitives.WriteUInt32LittleEndian(row[0x50..], 0xDEADBEEF);
            BinaryPrimitives.WriteUInt32LittleEndian(row[0x54..], 0x43F1C1F2);
            row[0x58] = i == 0 ? firstFlags : (byte)0;
            row[0x5B] = (byte)(i + 1);
            BinaryPrimitives.WriteSingleLittleEndian(row[0x60..], 1.25f);
            BinaryPrimitives.WriteUInt16LittleEndian(row[0x68..], 65534);
            BinaryPrimitives.WriteUInt16LittleEndian(row[0x6A..], 44);
        }
        using var output = new MemoryStream();
        output.Write(file.AsSpan(0, 12));
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(file.AsSpan(12));
        return output.ToArray();
    }

    internal static byte[] ReadLights(byte[] file)
    {
        var system = Rsc5Resource.ReadSegments(file).Virtual.Span;
        int offset = (int)(BinaryPrimitives.ReadUInt32LittleEndian(system[0x210..]) & 0x0FFF_FFFF);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(system[0x214..]);
        Assert.Equal(count, BinaryPrimitives.ReadUInt16LittleEndian(system[0x216..]));
        return system.Slice(offset, count * 0x6C).ToArray();
    }
}
