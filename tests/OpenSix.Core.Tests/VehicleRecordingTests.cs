using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Crypto;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public sealed class VehicleRecordingTests
{
    static VehicleRecordingItem Sample(uint time, short velocity, sbyte axis, sbyte steering, byte handBrake, Vector3 position) =>
        new(time, velocity, (short)-velocity, 0, axis, (sbyte)-axis, 0, 0, 0, 127, steering, 66, 0, handBrake, position);

    [Fact]
    public void SavesTheStockLayoutAndReadsItBack()
    {
        var recording = new VehicleRecording { Vtable = 0x140573228 };
        recording.Items.Add(Sample(0, 2281, 100, -3, 0, new Vector3(2297.2505f, 1130.74f, 78.37663f)));
        recording.Items.Add(Sample(127, -32768, -128, 127, 1, new Vector3(-1e-3f, 7.4936553E+31f, -0f)));

        byte[] file = recording.Save();
        var resource = Rsc7Resource.Load(file);
        Assert.Equal(VehicleRecording.ResourceVersion, resource.Version);
        Assert.Equal(0x00020000u, resource.SystemFlags);
        Assert.Equal(0x10000000u, resource.GraphicsFlags);
        Assert.Equal(0x2000, resource.Virtual.Length);
        var root = resource.Virtual.AsSpan(0, 0x20).ToArray();
        Assert.Equal(Convert.FromHexString("28325740010000006000005000000000" + "20000050000000000200020000000000"), root);
        Assert.Equal(1, resource.Virtual[0x60 + 8]);

        var loaded = VehicleRecording.Load(file);
        Assert.Equal(recording.Vtable, loaded.Vtable);
        Assert.Equal(recording.Items, loaded.Items);
        Assert.Equal(-0f, loaded.Items[1].Position.Z);
        Assert.True(float.IsNegative(loaded.Items[1].Position.Z));
    }

    [Theory]
    [InlineData(0, 0x00020000u, 0x2000)]
    [InlineData(254, 0x00020000u, 0x2000)]
    [InlineData(255, 0x00040000u, 0x4000)]
    [InlineData(256, 0x00000800u, 0x4000)]
    [InlineData(511, 0x00001000u, 0x8000)]
    [InlineData(4094, 0x00000010u, 0x20000)]
    [InlineData(4095, 0x00000011u, 0x40000)]
    public void ChoosesTheStockPages(int count, uint systemFlags, int size)
    {
        var recording = new VehicleRecording();
        for (int i = 0; i < count; i++)
            recording.Items.Add(Sample((uint)i, 1, 1, 1, 0, Vector3.One));
        var resource = Rsc7Resource.Load(recording.Save());
        Assert.Equal(systemFlags, resource.SystemFlags);
        Assert.Equal(size, resource.Virtual.Length);
        ulong pageMap = BitConverter.ToUInt64(resource.Virtual, 8);
        Assert.Equal(0x50000020UL + (ulong)count * 0x20, pageMap);
        Assert.Equal(count == 0 ? 0UL : 0x50000020UL, BitConverter.ToUInt64(resource.Virtual, 0x10));
        Assert.Equal(count, VehicleRecording.Load(recording.Save()).Items.Count);
    }

    [Theory]
    // Values and text from OpenIV 4.1 build 1502 exports of stock recordings.
    [InlineData(2297.25048828125f, "2297.25100000")]
    [InlineData(78.906097412109375f, "78.90609000")]
    [InlineData(-9.2910556793212890625f, "-9.29105500")]
    [InlineData(0.267342150211334228515625f, "0.26734210")]
    [InlineData(7.4936553E+31f, "7.493656E31")]
    [InlineData(1130.74f, "1130.74000000")]
    [InlineData(0f, "0.00000000")]
    [InlineData(-0f, "0.00000000")]
    [InlineData(float.NaN, "NAN")]
    [InlineData(float.NegativeInfinity, "-INF")]
    public void FormatsNumbersAsOpenIvDoes(float value, string expected) =>
        Assert.Equal(expected, VehicleRecordingOpenFormats.FormatFloat(value));

    [Fact]
    public void WritesOpenIvsGrammar()
    {
        var recording = new VehicleRecording();
        recording.Items.Add(new VehicleRecordingItem(127, 1, -1, 32767, 127, -127, 0, 0, 0, 0, 7, 66, 100, 1,
            new Vector3(1f, -2.5f, 0f)));
        Assert.Equal("""
            Version 1 30
            {
            	Item
            	{
            		Time 127
            		Position 1.00000000 -2.50000000 0.00000000
            		Velocity 0.00366222 -0.00366222 120.00000000
            		Right 1.00000000 -1.00000000 0.00000000
            		Top 0.00000000 0.00000000 0.00000000
            		SteeringAngle 0.35000000
            		GasPedalPower 0.66000000
            		BreakPedalPower 1.00000000
            		UseHandBrake true
            	}
            }

            """.ReplaceLineEndings("\r\n"), VehicleRecordingOpenFormats.ToText(recording));
        Assert.Equal("Version 1 30\r\n", VehicleRecordingOpenFormats.ToText(new VehicleRecording()));
    }

    [Fact]
    public void ImportRoundsToTheNearestStep()
    {
        var source = new VehicleRecording();
        source.Items.Add(new VehicleRecordingItem(uint.MaxValue, -1, 0, 32767, 127, -127, 0, -128, 64, -1, 7, -100, 3, 2,
            new Vector3(-326.44235f, 6512.5f, 31.0f)));
        var imported = VehicleRecordingOpenFormats.FromText(VehicleRecordingOpenFormats.ToText(source));
        var item = Assert.Single(imported.Items);

        Assert.Equal(uint.MaxValue, item.Time);
        // Positions keep OpenIV's seven significant digits.
        Assert.Equal(new Vector3(-326.4424f, 6512.5f, 31.0f), item.Position);
        // OpenIV floors here, so -1, -128 and -1 would come back a step lower; rounding to nearest keeps every value,
        // including the full-scale 32767 and 127 that sit exactly on the type's maximum.
        Assert.Equal((-1, 0, 32767), (item.VelocityX, item.VelocityY, item.VelocityZ));
        Assert.Equal((127, -127, 0), (item.RightX, item.RightY, item.RightZ));
        Assert.Equal((-128, 64, -1), (item.TopX, item.TopY, item.TopZ));
        Assert.Equal((7, -100, 3), (item.SteeringAngle, item.GasPedalPower, item.BrakePedalPower));
        // UseHandBrake only records whether the stored byte was exactly 1.
        Assert.Equal(0, item.HandBrake);
        Assert.Equal(VehicleRecording.OpenIvVtable, imported.Vtable);
        Assert.Equal(0x6EE0E256UL, VehicleRecording.OpenIvVtable); // joaat("cvehiclerecording")
    }

    [Fact]
    public void ImportAcceptsAnyFieldOrderAndRejectsBadDescriptors()
    {
        const string item = """
            Version 1 30
            {
                Item
                {
                    UseHandBrake false
                    Time 0x10
                    Position 1 2 3
                    Velocity 0 0 0
                    Right 1 0 0
                    Top 0 0 1
                    SteeringAngle 0
                    GasPedalPower 0.5
                    BreakPedalPower 0
                }
            }
            """;
        var recording = VehicleRecordingOpenFormats.FromText(item);
        Assert.Equal(16u, recording.Items[0].Time);
        Assert.Equal(50, recording.Items[0].GasPedalPower);
        Assert.Empty(VehicleRecordingOpenFormats.FromText("Version 1 30\r\n").Items);

        Assert.Throws<InvalidDataException>(() => VehicleRecordingOpenFormats.FromText(item.Replace("Version 1 30", "Version 1 31")));
        Assert.Throws<InvalidDataException>(() => VehicleRecordingOpenFormats.FromText(item.Replace("Top 0 0 1", "")));
        Assert.Throws<InvalidDataException>(() => VehicleRecordingOpenFormats.FromText(item.Replace("Top 0 0 1", "Top 0 0 1\nTop 0 0 1")));
        Assert.Throws<InvalidDataException>(() => VehicleRecordingOpenFormats.FromText(item.Replace("Top 0 0 1", "Bottom 0 0 1")));
        Assert.Throws<InvalidDataException>(() => VehicleRecordingOpenFormats.FromText(item.Replace("false", "False")));
        Assert.Throws<InvalidDataException>(() => VehicleRecordingOpenFormats.FromText(item.Replace("Right 1 0 0", "Right 1 0")));
        Assert.Throws<InvalidDataException>(() => VehicleRecordingOpenFormats.FromText(item.Replace("Position 1 2 3", "Position 1 2 NAN")));
        Assert.Throws<InvalidDataException>(() => VehicleRecordingOpenFormats.FromText(item.Replace("Position 1 2 3", "Position 1 2 1e39")));
        Assert.Throws<InvalidDataException>(() => VehicleRecordingOpenFormats.FromText(item.Replace("Item", "Sample")));
        Assert.Throws<InvalidDataException>(() => VehicleRecordingOpenFormats.FromText(item[..^1]));
    }

    [Fact]
    public void ExportAndImportUseFilesWithExtensions()
    {
        var folder = Directory.CreateTempSubdirectory("opensix-yvr-");
        try
        {
            var recording = new VehicleRecording();
            recording.Items.Add(Sample(5, 100, 50, 4, 1, new Vector3(10, 20, 30)));
            string descriptor = Path.Combine(folder.FullName, "car001.ovr");
            VehicleRecordingOpenFormats.Export(recording.Save(), descriptor);
            byte[] text = File.ReadAllBytes(descriptor);
            Assert.True(text.All(b => b < 0x80));
            Assert.Equal("Version 1 30\r\n{\r\n", Encoding.ASCII.GetString(text, 0, 17));

            var rebuilt = VehicleRecording.Load(VehicleRecordingOpenFormats.Import(descriptor));
            Assert.Equal(recording.Items[0].Time, rebuilt.Items[0].Time);
            Assert.Equal(recording.Items[0].Position, rebuilt.Items[0].Position);
            Assert.Equal(".ovr", VehicleRecordingOpenFormats.DescriptorExtension("CAR001.YVR"));
            Assert.Equal(".yvr", VehicleRecordingOpenFormats.ResourceExtension(descriptor));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    const string LegacyCarRecordings = @"update\update.rpf\x64\data\cdimages\carrec.rpf";

    static string LegacyFolder => Environment.GetEnvironmentVariable("OPENSIX_GTAV_LEGACY") ?? "";

    static GtaVKeys? Keys => GtaVKeys.TryLoadFromDirectory(GtaVKeys.DefaultDirectory, out var keys) ? keys : null;

    sealed class LegacyGameFactAttribute : FactAttribute
    {
        public LegacyGameFactAttribute()
        {
            if (!File.Exists(Path.Combine(LegacyFolder, @"update\update.rpf")) || Keys == null)
                Skip = "GTA V Legacy and its archive keys are not installed.";
        }
    }

    [LegacyGameFact]
    public void StockRecordingsRebuildByteForByte()
    {
        using var location = Rpf7Path.Open(Path.Combine(LegacyFolder, LegacyCarRecordings), Keys);
        var archive = location.Archive;
        int checkedFiles = 0;
        foreach (var file in archive.Entries.OfType<Rpf7ResourceFile>().Where(f => VehicleRecording.IsVehicleRecordingName(f.Name)))
        {
            byte[] stock = archive.ReadResource(file);
            var original = Rsc7Resource.Load(stock);
            var rebuilt = Rsc7Resource.Load(VehicleRecording.Load(stock).Save());
            Assert.Equal(original.SystemFlags, rebuilt.SystemFlags);
            Assert.Equal(original.GraphicsFlags, rebuilt.GraphicsFlags);
            Assert.True(original.Virtual.AsSpan().SequenceEqual(rebuilt.Virtual), file.Name);
            checkedFiles++;
        }
        Assert.Equal(3801, checkedFiles);
    }

    [LegacyGameFact]
    public void StockRecordingsSurviveExportAndImportApartFromPositionDigits()
    {
        using var location = Rpf7Path.Open(Path.Combine(LegacyFolder, LegacyCarRecordings), Keys);
        var archive = location.Archive;
        foreach (var file in archive.Entries.OfType<Rpf7ResourceFile>().Where(f => VehicleRecording.IsVehicleRecordingName(f.Name)).Take(200))
        {
            var stock = VehicleRecording.Load(archive.ReadResource(file));
            var rebuilt = VehicleRecordingOpenFormats.FromText(VehicleRecordingOpenFormats.ToText(stock));
            Assert.Equal(stock.Items.Count, rebuilt.Items.Count);
            for (int i = 0; i < stock.Items.Count; i++)
            {
                var expected = stock.Items[i] with { Position = default, HandBrake = stock.Items[i].HandBrake == 1 ? (byte)1 : (byte)0 };
                Assert.Equal(expected, rebuilt.Items[i] with { Position = default });
            }
        }
    }

    [LegacyGameFact]
    public void StockExportsMatchOpenIv()
    {
        // SHA-256 of the descriptors OpenIV 4.1 build 1502 exported from the same stock files.
        (string Name, string Hash)[] expected =
        [
            ("agencyprep001", "415B9434A05F4CC65BF51C7E45C74F810264245B66F33384008E37CCC3744C22"),
            ("airplanelandingredux101", "23BA5941DBF94C0BDF838606D4F0AAEFE4EBCEE5557FAEEE0DF0C8AD2D3859D0"),
            ("airplanelandingredux102", "B500D9A93D86A1B4D085730BE2E62619B17261F1166788FDD993CA6768CF208C"),
            ("airplanelandingredux103", "B2A8C6EEB9A7075E4C675D8701E4E9CF5B32655B3F514167888B81DB00E3C81A"),
            ("airplanelandingredux104", "B4AE3148E1CB5B9BA84EB7A9AF521593BED06557EFD0FDA332F4743573FDD6F2"),
            ("alubersetup036", "9745FBE3ABBD1166CDF2CE76BFB7A0804F0046DE490639ABDE2A4C01AC4E8F96"),
        ];
        foreach (var (name, hash) in expected)
        {
            using var location = Rpf7Path.Open(Path.Combine(LegacyFolder, LegacyCarRecordings, name + ".yvr"), Keys);
            string text = VehicleRecordingOpenFormats.Export(location.Archive.Extract((Rpf7File)location.Entry!));
            Assert.Equal(hash, Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(text))));
        }
    }
}
