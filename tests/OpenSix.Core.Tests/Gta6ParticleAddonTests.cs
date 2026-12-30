using System.Numerics;
using System.Text.Json.Nodes;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Packages;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

/// <summary>Addon particle effects: copies of the game's under new names with changes, and their way into a mods folder and out.</summary>
public class Gta6ParticleAddonTests : IDisposable
{
    const string Source = "scr_css_fmm", Effect = "scr_css_fmm_fist_impact", Dust = "scr_css_fmm_fist_impact_dust";

    readonly string mods = Directory.CreateTempSubdirectory("opensix-mods-").FullName;

    public void Dispose() => Directory.Delete(mods, recursive: true);

    static readonly Lazy<Rpf9Keys> GameKeys = new(() => Rpf9Keys.FindInExecutable(Path.Combine(Gta6GameFactAttribute.Folder, Rpf9Keys.ExecutableName))!);
    static readonly Lazy<(byte[] Data, ulong Flags)> Impact = new(() => Gta6ParticleInstaller.Extract(Gta6GameFactAttribute.Folder, GameKeys.Value, Source));

    static Gta6BuiltParticles Build(Gta6ParticleChanges? changes = null, string dictionary = "my_smash", string name = "my_smash") =>
        Gta6ParticleAddon.Build(Impact.Value.Data, Impact.Value.Flags, Effect, dictionary, name, changes ?? new());

    static Gta6ParticleEffects Load(Gta6BuiltParticles built) => Gta6ParticleEffects.Load(built.Data, built.Flags);

    static IReadOnlyList<Gta6Keyframe> Keys(Gta6ParticleEffects effects, string rule, string property) =>
        effects.EmitterRules.Where(r => r.Name == rule).SelectMany(r => r.Properties)
            .Concat(effects.ParticleRules.Where(r => r.Name == rule).SelectMany(r => r.Behaviours).SelectMany(b => b.Properties))
            .Single(p => p.Name == property).Keyframes;

    [Gta6GameFact]
    public void ACopyDiffersFromTheGamesOnlyInItsNames()
    {
        var built = Build();
        var copy = Load(built);
        var original = Gta6ParticleEffects.Load(Impact.Value.Data, Impact.Value.Flags);

        Assert.Equal("my_smash", copy.Name);
        Assert.Equal(["my_smash"], built.Effects);
        string renamed = original.Describe().Replace($"  {Effect}{Environment.NewLine}", $"  my_smash{Environment.NewLine}");
        Assert.Equal("my_smash" + renamed[Source.Length..], copy.Describe());
        // Where the effect is looked up: the hash of its new name, in the list and in the rule.
        var resource = new Gta6Resource(built.Data, built.Flags);
        var (hash, offset) = Assert.Single(resource.Dictionary(resource.PointerAt(0x28)));
        Assert.Equal(GtaHash.Joaat("my_smash"), hash);
        Assert.Equal(hash, resource.U32(offset + 0x230));
        // What is drawn (the graphics section) is untouched, and the game is told how many pieces to load.
        int graphics = (int)(Impact.Value.Flags >> 32 & 0xFFFFFFF0);
        Assert.Equal(Impact.Value.Data[^graphics..], built.Data[^graphics..]);
        Assert.Equal(Impact.Value.Flags >> 32, built.Flags >> 32);
        Assert.Equal(1, resource.U8(resource.PointerAt(8) + 8));
    }

    [Gta6GameFact]
    public void ChangesReachTheKeyframes()
    {
        var plain = Load(Build());
        var changed = Load(Build(new Gta6ParticleChanges
        {
            Colour = new Vector3(0, 0.5f, 1), Size = 2, Speed = 3, Amount = 4, Life = 0.5f,
            Keys = [new(Dust, "ptxu_AnimateTexture:m_animRateKFP", [[0, 1], [0.25f, 2, 3], [1, 4, 5, 6, 7]])],
        }));

        void Times(float factor, string property) => Assert.Equal(Keys(plain, Dust, property).Select(k => k with { Value = k.Value * factor }), Keys(changed, Dust, property));
        Times(2, "ptxu_Size:m_whdMinKFP");
        Times(2, "ptxu_Size:m_whdMaxKFP");
        Times(3, "ptxEmitterRule:m_speedScalarKFP");
        Times(4, "ptxEmitterRule:m_spawnRateOverTimeKFP");
        Times(0.5f, "ptxEmitterRule:m_particleLifeKFP");
        Times(1, "ptxu_Size:m_tblrScalarKFP");
        Assert.Equal([new(0, new(1, 0, 0, 0)), new(0.25f, new(2, 3, 0, 0)), new(1, new(4, 5, 6, 7))], Keys(changed, Dust, "ptxu_AnimateTexture:m_animRateKFP"));

        // The decals are white (brightest), the dust less so; how see-through they are stays, and how strongly they glow.
        static IReadOnlyList<Gta6KeyframeProperty> Colours(Gta6ParticleEffects effects, string rule) =>
            effects.ParticleRules.Single(r => r.Name == rule).Behaviours.Single(b => b.Type == "ptxu_Colour").Properties;
        foreach (int colour in new[] { 1, 2 })
        {
            var before = Colours(plain, Dust)[colour].Keyframes;
            Assert.NotEmpty(before);
            Assert.Equal(before.Select(k => new Vector4(0, 0.5f * k.Value.X, k.Value.X, k.Value.W)), Colours(changed, Dust)[colour].Keyframes.Select(k => k.Value));
        }
        foreach (var rule in plain.ParticleRules)
        {
            Assert.Equal("ptxu_Colour:m_emissiveIntensityKFP", Colours(plain, rule.Name)[0].Name);
            Assert.Equal(Colours(plain, rule.Name)[0].Keyframes, Colours(changed, rule.Name)[0].Keyframes);
        }
    }

    // Written as the game writes them: 0 on the first keyframe, then 1 / (time - previous time).
    [Gta6GameFact]
    public void KeyframesCarryTheGamesOwnSecondNumber()
    {
        var built = Build(new Gta6ParticleChanges { Keys = [new(Dust, "ptxu_AnimateTexture:m_animRateKFP", [[0, 1], [0.25f, 2], [1, 3]])] });
        foreach (var (data, flags) in new[] { Impact.Value, (built.Data, built.Flags) })
        {
            var resource = new Gta6Resource(data, flags);
            var properties = Gta6ParticleEffects.Load(data, flags).ParticleRules.SelectMany(r => r.Behaviours).SelectMany(b => b.Properties).Where(p => p.Keyframes.Count > 0);
            foreach (var property in properties)
                for (int i = 0; i < property.Keyframes.Count; i++)
                    Assert.Equal(i == 0 ? 0 : 1 / (property.Keyframes[i].Time - property.Keyframes[i - 1].Time), resource.F32(resource.PointerAt(property.Offset + 8) + i * 0x20 + 4), 0.01);
        }
    }

    // A big dictionary: one effect of many is left, with what its particles spawn, and the section grows by whole chunks.
    [Gta6GameFact]
    public void OneEffectOfALargeDictionaryIsLeft()
    {
        var (data, flags) = Gta6ParticleInstaller.Extract(Gta6GameFactAttribute.Folder, GameKeys.Value, "exp_core");
        var original = Gta6ParticleEffects.Load(data, flags);
        var spawned = original.ParticleRules.Where(r => r.SpawnedEffects.Count > 0).ToDictionary(r => r.Name, r => r.SpawnedEffects[0]);
        var effect = original.EffectRules.First(e => e.Emitters.Any(m => spawned.TryGetValue(m.ParticleRule, out var other) && other != e.Name && original.EffectRules.Any(r => r.Name == other)));

        var built = Gta6ParticleAddon.Build(data, flags, effect.Name, "my_exp", "my_blast", new Gta6ParticleChanges { Size = 2 });

        Assert.Contains("my_blast", built.Effects);
        Assert.True(built.Effects.Count > 1 && built.Effects.Count < original.EffectRules.Count);
        Assert.DoesNotContain(effect.Name, built.Effects);
        long system = (long)(built.Flags & 0xFFFFFFF0);
        Assert.True(system > 0x10000 && system % 0x10000 == 0);
        var resource = new Gta6Resource(built.Data, built.Flags);
        Assert.Equal(1, resource.U8(resource.PointerAt(8) + 8));
        var hashes = resource.Dictionary(resource.PointerAt(0x28)).Select(e => e.Hash).ToList();
        Assert.Equal(hashes.Order(), hashes);
        Assert.Equal(built.Effects.Select(GtaHash.Joaat), hashes);
    }

    [Gta6GameFact]
    public void WhatCantBeMadeSaysWhy()
    {
        void Refused(string why, Action build) => Assert.Contains(why, Assert.ThrowsAny<ArgumentException>(build).Message);
        Refused("lower-case letters", () => Build(dictionary: "My Smash"));
        Refused("lower-case letters", () => Build(name: ""));
        Refused("has no effect nothing", () => Gta6ParticleAddon.Build(Impact.Value.Data, Impact.Value.Flags, "nothing", "a", "a", new()));
        Refused("The size must be", () => Build(new() { Size = 0 }));
        Refused("The life must be", () => Build(new() { Life = float.NaN }));
        Refused("no property", () => Build(new() { Keys = [new(Dust, "ptxu_Nothing", [[0, 1]])] }));
        Refused("times go up", () => Build(new() { Keys = [new(Dust, "ptxu_Size:m_whdMaxKFP", [[0.5f, 1], [0.5f, 2]])] }));
        Refused("a time and one to four", () => Build(new() { Keys = [new(Dust, "ptxu_Size:m_whdMaxKFP", [[0]])] }));
        Refused("already has", () => Gta6ParticleInstaller.RequireNewName(Gta6GameFactAttribute.Folder, GameKeys.Value, Source));
        Gta6ParticleInstaller.RequireNewName(Gta6GameFactAttribute.Folder, GameKeys.Value, "my_smash");
        Refused("no particle dictionary", () => Gta6ParticleInstaller.Extract(Gta6GameFactAttribute.Folder, GameKeys.Value, "not_there"));
    }

    // Into a copy of the game's data.rpf beside another tool's effect, replaced by a larger one, and out again.
    [Gta6GameFact]
    public void AnInstalledEffectComesOutAgain()
    {
        string data = Path.Combine(mods, "data.rpf");
        File.Copy(Path.Combine(Gta6GameFactAttribute.Folder, "data.rpf"), data);
        long stock = Rpf9Redirect.DataEnd(data);
        string catalog = Gta6ModsPaths.In(mods, Gta6ModsPaths.AssetCatalog);
        Directory.CreateDirectory(Path.GetDirectoryName(catalog)!);
        // As the other tools write it: their lines stay the same, byte for byte.
        string before = JsonNode.Parse("""{"props":[{"name":"my_prop"}],"sounds":[{"event":"zap","label":"Blasters & 'Zaps' + <more>"}],"particles":[{"dictionary":"other_fx","effect":"other","label":"Other & more"}]}""")!
            .ToJsonString(Gta6ObjectPort.CatalogJson);
        Assert.Contains("Blasters & 'Zaps' + <more>", before);
        File.WriteAllText(catalog, before);

        Gta6ParticleInstaller.Install(mods, GameKeys.Value, Build(), "Smash");
        Gta6ParticleInstaller.Install(mods, GameKeys.Value, Build(dictionary: "my_second", name: "second"), "Second");
        var larger = Build(new() { Size = 2 });
        Gta6ParticleInstaller.Install(mods, GameKeys.Value, larger, "Big Smash");

        var file = Rpf9Manifest.Find(mods, "particle my_smash")!;
        // Only sections with this title are looked up by name in the game.
        Assert.Equal("asset-addons", Assert.Single(file.Sections).Group);
        Assert.Empty(Gta6ModsRewind.Validate(mods, GameKeys.Value, [data]));
        Assert.Equal([new("other_fx", "other", "Other & more"), new("my_second", "second", "Second"), new("my_smash", "my_smash", "Big Smash")], Gta6ParticleInstaller.List(mods));
        Assert.Equal(Gta6AddonParts.Chain(larger.Data, larger.Flags).Chain, Stored(data, file.Lines.Single()));
        Assert.Empty(before.Split('\n').Select(line => line.TrimEnd('\r', ',')).Except(File.ReadAllText(catalog).Split('\n').Select(line => line.TrimEnd('\r', ','))));
        // The game's own dictionaries can't be hidden by a name of ours.
        Assert.Contains("already has", Assert.ThrowsAny<ArgumentException>(() => Gta6ParticleInstaller.Install(mods, GameKeys.Value, Build(dictionary: Source), "x")).Message);

        Gta6ParticleInstaller.Uninstall(mods, GameKeys.Value, "my_smash");
        Assert.Empty(Gta6ModsRewind.Validate(mods, GameKeys.Value, [data]));
        Gta6ParticleInstaller.Uninstall(mods, GameKeys.Value, "my_second");

        Assert.Empty(Rpf9Manifest.Read(mods));
        // What is left is the game's file: every byte of its data, zeros up to the 4 KB the added data started on, and its trailer.
        Assert.Equal((stock + 0xFFF) & ~0xFFFL, Rpf9Redirect.DataEnd(data));
        SameFile(Path.Combine(Gta6GameFactAttribute.Folder, "data.rpf"), data, stock);
        Assert.Equal(before, File.ReadAllText(catalog));
        Assert.ThrowsAny<ArgumentException>(() => Gta6ParticleInstaller.Uninstall(mods, GameKeys.Value, "other_fx"));

        // Two at once, with one between them that stays.
        foreach (string name in new[] { "my_first", "my_second", "my_third" })
            Gta6ParticleInstaller.Install(mods, GameKeys.Value, Build(dictionary: name, name: name), name);
        Assert.Contains("other_fx", Assert.ThrowsAny<ArgumentException>(() => Gta6ParticleInstaller.Uninstall(mods, GameKeys.Value, ["my_first", "other_fx"])).Message);
        Gta6ParticleInstaller.Uninstall(mods, GameKeys.Value, ["my_third", "my_first"]);
        var staying = Build(dictionary: "my_second", name: "my_second");
        Assert.Equal(["other_fx", "my_second"], Gta6ParticleInstaller.List(mods).Select(effect => effect.Dictionary));
        Assert.Equal(Gta6AddonParts.Chain(staying.Data, staying.Flags).Chain, Stored(data, Assert.Single(Rpf9Manifest.Read(mods)).Lines.Single()));
        Assert.Empty(Gta6ModsRewind.Validate(mods, GameKeys.Value, [data]));
    }

    // One file to share: written, written again (the same mod, so it replaces the installed one), and read back to install.
    [Gta6GameFact]
    public void AnEffectIsAPackageOfItsOwn()
    {
        string path = Path.Combine(mods, "smash.o6mod");
        Gta6ParticleAddon.WritePackage(path, Build(), "Smash", "Someone");
        string id;
        using (var first = Gta6ModPackage.Open(path))
            id = first.Manifest.Id;
        var larger = Build(new() { Size = 2 });
        Gta6ParticleAddon.WritePackage(path, larger, "Smash", "Someone");

        using (var package = Gta6ModPackage.Open(path))
        {
            Assert.Equal(id, package.Manifest.Id);
            Assert.Empty(package.Manifest.Validate(package.Has));
            var item = Assert.IsType<Gta6PackageParticlesItem>(Assert.Single(package.Manifest.Items));
            var read = Gta6ParticleAddon.Read(package.Read(item.File), item.Flags);
            Assert.Equal((larger.Dictionary, larger.Flags), (read.Dictionary, read.Flags));
            Assert.Equal(larger.Data, read.Data);
            Assert.Equal(larger.Effects, read.Effects);
            Assert.Throws<InvalidDataException>(() => Gta6ParticleAddon.Read(read.Data[..^16], read.Flags));
        }
        Assert.Throws<InvalidOperationException>(() => Gta6ParticleAddon.WritePackage(path, Build(dictionary: "other"), "Other", "Someone"));
    }

    static void SameFile(string expectedPath, string actualPath, long dataEnd)
    {
        using var expected = File.OpenRead(expectedPath);
        using var actual = File.OpenRead(actualPath);
        byte[] one = new byte[1 << 20], two = new byte[1 << 20];
        void Same(long length)
        {
            for (long left = length; left > 0;)
            {
                int count = (int)Math.Min(left, one.Length);
                long at = expected.Position;
                expected.ReadExactly(one, 0, count);
                actual.ReadExactly(two, 0, count);
                Assert.True(one.AsSpan(0, count).SequenceEqual(two.AsSpan(0, count)), $"The megabyte at {at:X} differs.");
                left -= count;
            }
        }
        Same(dataEnd);
        for (long padding = actual.Length - expected.Length; padding > 0; padding--)
            Assert.Equal(0, actual.ReadByte());
        Same(expected.Length - dataEnd);
        Assert.Equal(actual.Length, actual.Position);
    }

    // An added entry's data as it is stored, without the 16 bytes before it.
    static byte[] Stored(string archive, string line)
    {
        var range = Rpf9PayloadRange.Of(line)!;
        using var data = Rpf9Archive.Open(archive, GameKeys.Value);
        long start = data.Entries.Single(entry => entry.IsArchive && entry.NameHash == Rpf9Names.Hash(Gta6ParticleInstaller.ArchivePath)).Offset;
        return data.ReadStored(start + range.Offset, (int)range.Length)[16..];
    }
}
