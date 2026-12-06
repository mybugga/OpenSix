using System.Buffers.Binary;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public sealed class GtaIvDrawableLightOpenFormatsTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RoundTripsEditableLightSidecarsForStandaloneDrawablesAndDictionaryMembers(bool dictionary)
    {
        var directory = Directory.CreateTempSubdirectory("opensix-iv-drawable-lights-");
        try
        {
            string descriptor = Path.Combine(directory.FullName, "fixture" + (dictionary ? ".odd" : ".odr"));
            byte[] source = CreateFixture(dictionary);
            GtaIvDrawableOpenFormats.Export(descriptor, source,
                resolveName: hash => hash == FirstHash ? "first" : hash == SecondHash ? "second" : null);
            string stem = dictionary ? "first" : "fixture";
            Assert.Contains($"light fixture\\{stem}.light", File.ReadAllText(descriptor));
            string sidecar = Path.Combine(directory.FullName, "fixture", stem + ".light");
            string text = File.ReadAllText(sidecar);
            Assert.Contains("Color 10 20 30 40", text);
            Assert.Contains("Type Omni", text);
            Assert.Contains("Type Spot", text);
            Assert.Equal(ReadLights(source, dictionary), ReadLights(GtaIvDrawableOpenFormats.Import(descriptor), dictionary));

            File.WriteAllText(sidecar, text.Replace("Range 10", "Range 18.5"));
            byte[] edited = GtaIvDrawableOpenFormats.Import(descriptor);
            var expected = ReadLights(source, dictionary);
            BinaryPrimitives.WriteSingleLittleEndian(expected.AsSpan(0x3C), 18.5f);
            Assert.Equal(expected, ReadLights(edited, dictionary));
            if (dictionary)
            {
                string other = Path.Combine(directory.FullName, "fixture", "second.light");
                Assert.Contains("Color 120 20 30 40", File.ReadAllText(other));
                Assert.Equal(ReadLights(source, true, SecondHash), ReadLights(edited, true, SecondHash));
            }
            else
            {
                File.WriteAllText(descriptor, File.ReadAllText(descriptor).Replace("light fixture\\fixture.light", "light empty"));
                Assert.Empty(ReadLights(GtaIvDrawableOpenFormats.Import(descriptor), dictionary));
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    internal static uint FirstHash => GtaHash.JoaatUtf16("first");
    internal static uint SecondHash => GtaHash.JoaatUtf16("second");

    internal static byte[] CreateFixture(bool dictionary)
    {
        var lights = WftLightOpenFormatsTests.ReadLights(WftLightOpenFormatsTests.CreateWithLights());
        var first = WadActorAnimationTests.CreateActorDefinition("tiles", 2) with { Hash = FirstHash, Lights = lights };
        if (!dictionary)
            return GtaIvDrawableResourceWriter.Write([first], dictionary: false);

        var secondLights = lights.ToArray();
        secondLights[0x28] = 120;
        var second = WadActorAnimationTests.CreateActorDefinition("tiles", 7) with { Hash = SecondHash, Lights = secondLights };
        return GtaIvDrawableResourceWriter.Write([first, second], dictionary: true);
    }

    internal static byte[] ReadLights(byte[] data, bool dictionary, uint? memberHash = null)
    {
        var (system, graphics) = Rsc5Resource.ReadSegments(data);
        int drawable = dictionary ? (int)(GtaIvDrawableDictionary.ReadEntries(system.Span, graphics.Span)
            .Single(entry => entry.Hash == (memberHash ?? FirstHash)).Pointer & 0x0FFFFFFF) : 0;
        var root = system.Span[drawable..];
        int pointer = (int)(BinaryPrimitives.ReadUInt32LittleEndian(root[0x80..]) & 0x0FFFFFFF);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(root[0x84..]);
        Assert.Equal(count, BinaryPrimitives.ReadUInt16LittleEndian(root[0x86..]));
        return system.Span.Slice(pointer, count * 0x6C).ToArray();
    }
}
