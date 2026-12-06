using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public class Gta6ParticleEffectsTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6DataFactAttribute : FactAttribute
    {
        public Gta6DataFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "data.rpf")) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    static readonly Lazy<Rpf9Keys> Keys = new(() => Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!);

    static Rpf9Archive Open(string name) => Rpf9Archive.Open(Path.Combine(Gta6Folder, name), Keys.Value);

    // Entries are found by the hash of their path without its extension, so the tests don't need the user's name list.
    static Rpf9Entry Find(Rpf9Archive archive, string path) =>
        archive.Entries.Where(entry => entry.NameHash == Rpf9Names.Hash(path)).OrderByDescending(entry => entry.IsArchive || entry.IsResource).First();

    static Gta6ParticleEffects Load(Rpf9Archive fxlists, string name)
    {
        var entry = Find(fxlists, name);
        Assert.Equal(Gta6ParticleEffects.ResourceKind, entry.Flags);
        return Gta6ParticleEffects.Load(fxlists.Extract(entry), entry.ResourceFlags!.Value);
    }

    // A small dictionary, read through: one effect playing two emitters, each with its own particle rule, and the
    // keyframed properties named as in GTA V.
    [Gta6DataFact]
    public void ReadsTheRulesOfAParticleDictionary()
    {
        using var data = Open("data.rpf");
        using var fxlists = data.OpenNested(Find(data, "data/effects/ptfx/fxlists"));
        var effects = Load(fxlists, "anm_ci_sc");
        Assert.Empty(effects.Issues);
        Assert.Equal("anm_ci_sc", effects.Name);

        var effect = Assert.Single(effects.EffectRules);
        Assert.Equal("anm_ci_safe_cracking_spray", effect.Name);
        Assert.Equal(["anm_ci_safe_cracking_spray_jet", "anm_ci_safe_cracking_spray_spray"], effect.Emitters.Select(emitter => emitter.EmitterRule));
        Assert.Equal(effect.Emitters.Select(emitter => emitter.EmitterRule), effect.Emitters.Select(emitter => emitter.ParticleRule));
        Assert.Equal("ptxEffectRule:m_colourTintMinKFP", effect.Properties[0].Name);

        var jet = effects.EmitterRules.Single(rule => rule.Name == "anm_ci_safe_cracking_spray_jet");
        Assert.Equal(["creation", "target"], jet.Domains.Select(domain => domain.Kind));
        var spawnRate = jet.Properties.Single(property => property.Name == "ptxEmitterRule:m_spawnRateOverTimeKFP");
        Assert.Equal(new Gta6Keyframe(0, new(10, 10, 15, 0)), Assert.Single(spawnRate.Keyframes));

        // The behaviours follow the rule's type mask: age, velocity, rotation, size, matrix weight, animate texture,
        // colour and the sprite that draws it.
        var spray = effects.ParticleRules.Single(rule => rule.Name == "anm_ci_safe_cracking_spray_spray");
        Assert.Equal(["ptxu_Age", "ptxu_Velocity", "ptxu_Rotation", "ptxu_Size", "ptxu_MatrixWeight", "ptxu_AnimateTexture", "ptxu_Colour", "ptxd_Sprite"],
            spray.Behaviours.Select(behaviour => behaviour.Type));
        var size = spray.Behaviours.Single(behaviour => behaviour.Type == "ptxu_Size").Properties[0];
        Assert.Equal("ptxu_Size:m_whdMinKFP", size.Name);
        Assert.Equal([0f, 1f], size.Keyframes.Select(keyframe => keyframe.Time));
        // Its textures are named by texture database hash.
        Assert.Contains(0x3D5CBD72D28CC1F8UL, spray.Textures);
        Assert.Contains("Particle rules", effects.Describe());
    }

    // The models the rules draw are in the drawable dictionaries of the drawables.rpf beside fxlists.rpf, keyed by the
    // joaat of the names the rules give them: amb_lights.zdd holds the light bulbs, exp_core.zdd the embers. The sampler
    // domains' models are a .zdr in drawablesamplers.rpf.
    [Gta6DataFact]
    public void FindsTheModelsBesideTheDictionary()
    {
        using var data = Open("data.rpf");
        using var fxlists = data.OpenNested(Find(data, "data/effects/ptfx/fxlists"));
        using var drawables = data.OpenNested(Find(data, Gta6ParticleEffects.ModelArchivePath));
        var effects = Load(fxlists, "amb_lights");
        Assert.Empty(effects.Issues);
        Assert.Equal(6, effects.ModelHashes.Count);
        Assert.Equal(4, effects.SamplerModelHashes.Count);
        var references = effects.ParticleRules.SelectMany(rule => rule.Models).ToList();
        Assert.All(references, model => Assert.Equal(GtaHash.Joaat(model.Name), model.Hash));
        Assert.Equal(effects.ModelHashes.Order(), references.Select(model => model.Hash).Distinct().Order());
        Assert.Contains(effects.EmitterRules.SelectMany(rule => rule.Domains), domain => domain.SamplerModel == "ptfx_model_tbl_bulb_vfx_emitter_mesh");

        var issues = new List<string>();
        var drawn = effects.ReadModels([drawables], issues);
        Assert.Empty(issues);
        Assert.Equal(effects.ModelHashes.Order(), drawn.Select(drawable => drawable.DictionaryHash).Order());
        Assert.All(drawn, drawable => Assert.True(drawable.Model.Lods[0].Count > 0, drawable.Name));
        Assert.Contains(drawn, drawable => drawable.Name == "ptfx_model_embers_01");
    }

    // Every particle dictionary of the base game decodes, and every rule an effect plays is in the dictionary.
    [Gta6DataFact]
    public void DecodesEveryBaseGameDictionary()
    {
        using var data = Open("data.rpf");
        using var fxlists = data.OpenNested(Find(data, "data/effects/ptfx/fxlists"));
        int files = 0, rules = 0;
        foreach (var entry in fxlists.Entries.Where(entry => entry.IsResource && entry.Flags == Gta6ParticleEffects.ResourceKind))
        {
            var effects = Gta6ParticleEffects.Load(fxlists.Extract(entry), entry.ResourceFlags!.Value);
            Assert.True(effects.Issues.Count == 0, $"{entry.Path}: {string.Join("; ", effects.Issues.Take(3))}");
            var emitters = effects.EmitterRules.Select(rule => rule.Name).ToHashSet();
            var particles = effects.ParticleRules.Select(rule => rule.Name).ToHashSet();
            foreach (var emitter in effects.EffectRules.SelectMany(effect => effect.Emitters))
            {
                Assert.True(emitter.EmitterRule.Length == 0 || emitters.Contains(emitter.EmitterRule), $"{entry.Path}: {emitter.EmitterRule}");
                Assert.True(emitter.ParticleRule.Length == 0 || particles.Contains(emitter.ParticleRule), $"{entry.Path}: {emitter.ParticleRule}");
            }
            rules += effects.EffectRules.Count + effects.EmitterRules.Count + effects.ParticleRules.Count;
            files++;
        }
        Assert.Equal(147, files);
        Assert.True(rules > 15000, $"{rules} rules");
    }
}
