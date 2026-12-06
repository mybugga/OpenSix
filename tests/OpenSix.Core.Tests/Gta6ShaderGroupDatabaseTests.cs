using System.Text;
using System.Xml.Linq;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.Core.Tests;

public class Gta6ShaderGroupDatabaseTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6DataFactAttribute : FactAttribute
    {
        public Gta6DataFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "shaders.rpf")) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    static readonly Lazy<Rpf9Keys> Keys = new(() => Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!);

    // shaders.rpf holds two databases (3 MB and 271 MB) and no names; they are told apart by size.
    static Gta6ShaderGroupDatabase Read(bool large)
    {
        using var archive = Rpf9Archive.Open(Path.Combine(Gta6Folder, "shaders.rpf"), Keys.Value);
        var databases = archive.Entries.Where(entry => entry.DetectedExtension == "sgd5").OrderBy(entry => entry.Size).ToList();
        Assert.Equal(2, databases.Count);
        using var input = archive.OpenFile(databases[large ? 1 : 0]);
        return Gta6ShaderGroupDatabase.Read(input);
    }

    static void AssertConsistent(Gta6ShaderGroupDatabase database)
    {
        Assert.Equal(5, database.TrailingBytes);
        foreach (var effect in database.Effects)
        {
            for (int stage = 0; stage < 6; stage++)
                Assert.All(effect.Programs[stage], index => Assert.True(index < database.Programs[stage].Count, $"{effect.Name}: {index}"));
            Assert.Equal(effect.Passes.Length, effect.Techniques.Sum(technique => technique.PassCount));
            Assert.All(effect.Techniques, technique => Assert.False(string.IsNullOrEmpty(technique.Name)));
            foreach (var pass in effect.Passes)
                for (int stage = 0; stage < 6; stage++)
                    Assert.True(pass[stage] <= effect.Programs[stage].Length, $"{effect.Name}: stage {stage} program {pass[stage]}");
        }
    }

    [Gta6DataFact]
    public void ReadsTheSmallDatabase()
    {
        var database = Read(large: false);
        Assert.Equal(Gta6ShaderGroupDatabase.Magic5, database.Magic);
        Assert.Equal(3, database.ConstantBuffers.Count);
        Assert.Equal(299, database.Parameters.Count);
        Assert.Equal(new[] { 500, 1157, 0, 0, 0, 42 }, database.Programs.Select(table => table.Count));
        Assert.Equal(22, database.Effects.Count);
        Assert.Equal("VS_AIFPassthrough_0b7c474a_Wrapped", database.Programs[0][0].Name);
        AssertConsistent(database);

        // An effect: one technique ("draw") whose pass runs the QR code programs.
        var qr = database.Effects.Single(effect => effect.Name == "qr_code");
        var technique = Assert.Single(qr.Techniques);
        Assert.Equal("draw", technique.Name);
        Assert.Equal("VS_QrCode_a769d4a8_Wrapped", database.Programs[0][(int)qr.Programs[0][qr.Passes[technique.FirstPass][0] - 1]].Name);
        Assert.Equal("PS_QrCode_a769d4a8_Wrapped", database.Programs[1][(int)qr.Programs[1][qr.Passes[technique.FirstPass][1] - 1]].Name);
        // Its own parameter table names its samplers.
        Assert.Contains(qr.Parameters, parameter => parameter.Name == "DiffuseSampler");

        var xml = XDocument.Parse(Encoding.UTF8.GetString(database.ToXml()).TrimStart('﻿')).Root!;
        Assert.Equal(22, xml.Element("Effects")!.Elements("Effect").Count());
        Assert.Equal(1699, xml.Descendants("Program").Count());
    }

    // The 271 MB database is read as a stream: the shader code is skipped, so the listing needs little memory.
    [Gta6DataFact]
    public void ReadsTheLargeDatabase()
    {
        var database = Read(large: true);
        Assert.Equal(33, database.ConstantBuffers.Count);
        Assert.Equal(new[] { 11018, 10944, 195, 0, 0, 2647 }, database.Programs.Select(table => table.Count));
        Assert.Equal(910, database.Effects.Count);
        Assert.StartsWith("GS_", database.Programs[2][0].Name);
        Assert.Contains(database.Effects, effect => effect.Name == "normal_spec" && effect.Techniques.Any(technique => technique.Name == "drawmeshlets"));
        AssertConsistent(database);
        Assert.True(database.Programs.Sum(table => table.Sum(program => (long)program.CodeSize)) > 200_000_000);

        var xml = XDocument.Parse(Encoding.UTF8.GetString(database.ToXml()).TrimStart('﻿')).Root!;
        Assert.Equal(910, xml.Element("Effects")!.Elements("Effect").Count());
    }
}
