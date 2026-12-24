using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Tests;

public class Gta6ParticleBuilderTests
{
    const string Source = "scr_css_fmm", Effect = "scr_css_fmm_fist_impact", Dust = Effect + "_dust", Debris = Effect + "_debris", Spike = Effect + "_spike";
    static readonly Lazy<Rpf9Keys> GameKeys = new(() => Rpf9Keys.FindInExecutable(Path.Combine(Gta6GameFactAttribute.Folder, Rpf9Keys.ExecutableName))!);
    static readonly Lazy<(byte[] Data, ulong Flags)> Impact = new(() => Gta6ParticleInstaller.Extract(Gta6GameFactAttribute.Folder, GameKeys.Value, Source));
    static readonly Lazy<Gta6ParticleEffects> Original = new(() => Gta6ParticleEffects.Load(Impact.Value.Data, Impact.Value.Flags));

    static Gta6ParticleProject Project => new() { Name = "my_smash", Dictionary = Source, Effect = Effect };

    static Gta6ParticleProject Edited(params Gta6ParticleEdit[] edits) => Gta6ParticleEdit.ApplyAll(Project, edits, _ => Original.Value);

    static Gta6ParticleEffectParts Parts(Gta6ParticleProject project) => Gta6ParticleAddon.Parts(Original.Value, project.Effect, project.Changes);

    static Gta6ParticleEffectParts Parts(params Gta6ParticleEdit[] edits) => Parts(Edited(edits));

    static IReadOnlyList<Vector4> Values(Gta6ParticleEffectParts parts, string layer, string property)
    {
        var played = parts.Emitters.Single(emitter => emitter.Layer == layer);
        return [.. played.Emitter.Properties.Concat(played.Emitter.Domains.SelectMany(domain => domain.Properties)).Concat(played.Particle.Behaviours.SelectMany(b => b.Properties))
            .Single(p => p.Name == property).Keyframes.Select(key => key.Value)];
    }

    [Fact]
    public void EmittersThatShareARuleAreOneLayer()
    {
        static Gta6ParticleEffectRule Of(params (string, string)[] emitters) => new("e", [.. emitters.Select(e => new Gta6ParticleEventEmitter(e.Item1, e.Item2))], [], []);
        static string[] Names(Gta6ParticleEffectRule effect) => [.. Gta6ParticleAddon.Layers(effect).Select(layer => $"{layer.Name}:{layer.Emitters.Count}")];

        Assert.Equal(["a:1", "b:1"], Names(Of(("1", "a"), ("2", "b"))));
        Assert.Equal(["a:2", "b:1"], Names(Of(("1", "a"), ("2", "b"), ("3", "A"))));
        // The third has a rule of each of the others.
        Assert.Equal(["a:3"], Names(Of(("1", "a"), ("2", "b"), ("1", "b"))));
    }

    [Fact]
    public void AProjectComesBackAsItWasSaved()
    {
        var project = Project with
        {
            Label = "Smäsh & co", Author = "me",
            Changes = new Gta6ParticleChanges
            {
                Size = 2.5f, Colour = Gta6ParticleProject.ParseColour("#ff8000"), Keys = [new("rule", "ptxu_Size:m_whdMaxKFP", [[0, 1], [1, 2, 3]])],
                Layers = new Dictionary<string, Gta6ParticleAdjustment> { ["dust"] = new() { Off = true, Rise = -3, Tilt = 90, Turn = -45 } },
            },
        };
        string saved = project.Save();
        var loaded = Gta6ParticleProject.Load(saved);

        Assert.Equal(saved, loaded.Save());
        Assert.Contains("\"FF8000\"", saved);
        Assert.Equal((project.Name, project.Label, project.Author, project.Dictionary, project.Effect), (loaded.Name, loaded.Label, loaded.Author, loaded.Dictionary, loaded.Effect));
        Assert.Equal(project.Changes.Layers["dust"], loaded.Changes.Layers["dust"]);
        Assert.Equal(2.5f, loaded.Changes.Size);
        foreach (string bad in new[] { "", "{}", "[]", saved.Replace("\"version\": 1", "\"version\": 9"), saved.Replace("\"size\": 2.5", "\"size\": 0"), saved.Replace("my_smash", "My Smash"),
            saved.Replace("FF8000", "red"), saved.Replace("\"layers\"", "\"layer\"") })
            Assert.Throws<InvalidDataException>(() => Gta6ParticleProject.Load(bad));
    }

    [Fact]
    public void ALayerWithNothingChangedIsNotKept()
    {
        var project = Project.Adjust("dust", made => made with { Size = 2 });
        Assert.Equal(2, project.Adjustment("dust").Size);
        Assert.Empty(project.Adjust("dust", made => made with { Size = 1 }).Changes.Layers);
        Assert.Equal(3, project.Adjust(null, made => made with { Size = 3 }).Changes.Size);
        Assert.Single(project.Adjust(null, made => made with { Size = 3 }).Changes.Layers);
    }

    [Gta6GameFact]
    public void ALayersChangesComeOnTopOfTheEffects()
    {
        var plain = Parts();
        var changed = Parts(new Gta6ParticleEdit { Size = 2 }, new Gta6ParticleEdit { Layer = "impact_dust", Size = 1.5f, Life = 3 }, new Gta6ParticleEdit { Layer = "spike", On = false });
        const string size = "ptxu_Size:m_whdMaxKFP", life = "ptxEmitterRule:m_particleLifeKFP", rate = "ptxEmitterRule:m_spawnRateOverTimeKFP";

        Assert.Equal(7, plain.Emitters.Count);
        Assert.Equal(Values(plain, Dust, size).Select(value => value * 2 * 1.5f), Values(changed, Dust, size));
        Assert.Equal(Values(plain, Debris, size).Select(value => value * 2), Values(changed, Debris, size));
        Assert.Equal(Values(plain, Dust, life).Select(value => value * 3), Values(changed, Dust, life));
        Assert.Equal(Values(plain, Debris, life), Values(changed, Debris, life));
        Assert.Equal([Vector4.Zero], Values(changed, Spike, rate));
        Assert.Equal(Values(plain, Dust, rate), Values(changed, Dust, rate));
    }

    [Gta6GameFact]
    public void TiltAndTurnMoveTheTargetAndRiseThePull()
    {
        const string target = "ptxTargetDomain:m_positionKFP", pull = "ptxu_Acceleration:m_xyzMaxKFP";
        // The spikes go straight up, a metre.
        Assert.Equal([new Vector4(0, 0, 1, 0)], Values(Parts(), Spike, target));
        static void Near(Vector3 expected, Vector4 value) => Assert.True((expected - new Vector3(value.X, value.Y, value.Z)).Length() < 1e-4f, $"{value}");
        Near(Vector3.UnitY, Values(Parts(new Gta6ParticleEdit { Layer = "spike", Tilt = 90 }), Spike, target)[0]);
        Near(Vector3.UnitX, Values(Parts(new Gta6ParticleEdit { Layer = "spike", Tilt = 90, Turn = 90 }), Spike, target)[0]);

        var before = Values(Parts(), Debris, pull);
        Assert.NotEmpty(before);
        Assert.Equal(before.Select(value => value with { Z = value.Z + 4 }), Values(Parts(new Gta6ParticleEdit { Rise = 4 }), Debris, pull));
    }

    [Gta6GameFact]
    public void AnEffectThatMakesNothingByItselfIsKnown()
    {
        var (data, flags) = Gta6ParticleInstaller.Extract(Gta6GameFactAttribute.Folder, GameKeys.Value, "anm_smoke");
        static bool Shows(Gta6ParticleEffects dictionary, string effect) => Gta6ParticlePreview.ShowsAnything(dictionary, Gta6ParticleEdit.FindEffect(dictionary, effect));
        Assert.True(Shows(Original.Value, Effect));
        // Steam that needs the game to set its pressure.
        Assert.False(Shows(Gta6ParticleEffects.Load(data, flags), "anm_steam_shower"));
    }

    // What the preview plays is what the file will hold.
    [Gta6GameFact]
    public void ThePartsAreThoseOfTheBuiltFile()
    {
        var project = Edited(new Gta6ParticleEdit { Size = 2, Colour = "40A0FF", Amount = 3, Speed = 1.2f }, new Gta6ParticleEdit { Layer = "impact_dust", Rise = 2, Tilt = 30, Turn = 10, Colour = "FF0000" },
            new Gta6ParticleEdit { Layer = "spike", On = false });
        var built = project.Build(Impact.Value.Data, Impact.Value.Flags);
        var file = Gta6ParticleEffects.Load(built.Data, built.Flags);
        static object[] Keyed(IEnumerable<Gta6KeyframeProperty> properties) => [.. properties.SelectMany(p => p.Keyframes.Select(key => (object)(p.Name, key.Time, key.Value)))];

        foreach (var played in Parts(project).Emitters)
        {
            var emitter = file.EmitterRules.Single(rule => rule.Name == played.Emitter.Name);
            var particle = file.ParticleRules.Single(rule => rule.Name == played.Particle.Name);
            Assert.Equal(Keyed(emitter.Properties), Keyed(played.Emitter.Properties));
            Assert.Equal(Keyed(emitter.Domains.SelectMany(d => d.Properties)), Keyed(played.Emitter.Domains.SelectMany(d => d.Properties)));
            Assert.Equal(Keyed(particle.Behaviours.SelectMany(b => b.Properties)), Keyed(played.Particle.Behaviours.SelectMany(b => b.Properties)));
        }
    }

    [Gta6GameFact]
    public void EditsAreMadeAllOrNoneAndFindLayersByAPart()
    {
        var edits = Gta6ParticleEdit.Read("""[{"name":"boom","label":"Boom"},{"layer":"spike","colour":"00FF00"},{"layer":"spike","colour":"own","size":3}]""");
        var project = Edited([.. edits]);
        Assert.Equal(("boom", "Boom"), (project.Name, project.Label));
        Assert.Equal(new Gta6ParticleAdjustment { Size = 3 }, project.Changes.Layers[Spike]);
        Assert.Empty(Gta6ParticleEdit.ApplyAll(project, [new() { Reset = true }], _ => Original.Value).Changes.Layers);
        Assert.Empty(Gta6ParticleEdit.ApplyAll(project, [new() { Effect = Effect }], _ => Original.Value).Changes.Layers);

        void Refused(string why, params Gta6ParticleEdit[] wrong) => Assert.Contains(why, Assert.ThrowsAny<ArgumentException>(() => Edited(wrong)).Message);
        Refused("no layer smoke", new Gta6ParticleEdit { Layer = "smoke" });
        Refused("Several layers", new Gta6ParticleEdit { Layer = "decal" });
        Refused("no effect other", new Gta6ParticleEdit { Effect = "other" });
        Refused("RRGGBB", new Gta6ParticleEdit { Colour = "red" });
        Refused("The size must be", new Gta6ParticleEdit { Size = 1000 });
        Refused("The tilt must be", new Gta6ParticleEdit { Tilt = float.NaN });
        Refused("lower-case letters", new Gta6ParticleEdit { Name = "My Boom" });
        Assert.Throws<ArgumentException>(() => Gta6ParticleEdit.Read("""[{"sise":2}]"""));
        Assert.Throws<ArgumentException>(() => Gta6ParticleEdit.Read("[]"));
    }

    [Gta6GameFact]
    public void ThePreviewFollowsTheSettings()
    {
        static int Most(Gta6ParticleEffectParts parts)
        {
            var preview = new Gta6ParticlePreview(parts);
            int most = 0;
            for (float time = 0; time < preview.Length; time += 0.05f)
            {
                preview.PlayTo(time);
                most = Math.Max(most, preview.Count);
            }
            Assert.False(preview.Loops);
            return most;
        }
        var plain = Parts();
        int normal = Most(plain);
        Assert.InRange(normal, 10, 2000);
        Assert.True(Most(Parts(new Gta6ParticleEdit { Amount = 3 })) > 2 * normal);
        Assert.Equal(0, Most(Parts(new Gta6ParticleEdit { On = false })));
        Assert.True(new Gta6ParticlePreview(Parts(new Gta6ParticleEdit { Life = 2 })).Length > new Gta6ParticlePreview(plain).Length);
        Assert.True(new Gta6ParticlePreview(Parts(new Gta6ParticleEdit { Speed = 5, Size = 5 })).View.Distance > new Gta6ParticlePreview(plain).View.Distance);
    }

    [Gta6GameFact]
    public void ThePreviewIsTheSameEachTime()
    {
        var parts = Parts(new Gta6ParticleEdit { Colour = "FF0000" });
        byte[] once = Gta6ParticlePreview.Picture(parts, [0.1f, 0.5f], 128);
        Assert.Equal(once, Gta6ParticlePreview.Picture(parts, [0.1f, 0.5f], 128));
        var (pixels, width, height) = PngCodec.Read(once);
        Assert.Equal((256, 128), (width, height));
        Assert.Contains(Enumerable.Range(0, width * height), i => pixels[i * 4 + 2] > pixels[i * 4 + 1] + 40);
        Assert.Throws<ArgumentException>(() => Gta6ParticlePreview.Picture(parts, [], 128));

        // Going back starts over and comes to the same.
        var preview = new Gta6ParticlePreview(parts);
        uint[] first = new uint[64 * 64], again = new uint[64 * 64];
        preview.PlayTo(0.3f);
        preview.Draw(first, 64, 64, preview.View);
        preview.PlayTo(0.8f);
        preview.PlayTo(0.3f);
        preview.Draw(again, 64, 64, preview.View);
        Assert.Equal(first, again);
    }

    [Fact]
    public async Task AnOpenWindowAnswersTheCommandLine()
    {
        using var closed = new CancellationTokenSource();
        int revision = 0;
        string name = "test_" + Guid.NewGuid().ToString("N");
        var window = Gta6ParticleLive.Listen(request => request.Command == Gta6ParticleCommand.Undo ? throw new InvalidOperationException("There is nothing to undo.")
            : Task.FromResult(new Gta6ParticleReply(new Gta6ParticleState((Project with { Name = name }).Save(), null, true, request.Edits?[0].Layer, ++revision, "cli"))), closed.Token);

        var (pipe, state) = Gta6ParticleLive.Windows().Single(open => Gta6ParticleProject.Load(open.State.Project).Name == name);
        Assert.Equal(1, state.Revision);
        var edited = Gta6ParticleLive.Ask(pipe, new Gta6ParticleRequest(Gta6ParticleCommand.Edit) { Edits = [new() { Layer = "dust", Rise = -2.5f }] });
        Assert.Equal(("dust", 2), (edited.Layer, edited.Revision));
        Assert.Contains("nothing to undo", Assert.Throws<InvalidOperationException>(() => Gta6ParticleLive.Ask(pipe, new Gta6ParticleRequest(Gta6ParticleCommand.Undo))).Message);
        // The two builders' windows don't answer each other.
        Assert.DoesNotContain(Gta6AnimationLive.Windows(), open => open.Pipe == pipe);
        closed.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => window);
    }
}
