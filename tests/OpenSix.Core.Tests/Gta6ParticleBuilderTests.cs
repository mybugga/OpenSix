using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Hashing;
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

    // Made half a metre right of and three metres over the effect's place, in a region that is turned, and sent a metre up.
    [Theory]
    [InlineData(false, false, 0.5f, 0, 4)]
    [InlineData(true, false, 0, 0, 1)]
    [InlineData(false, true, 0, 1, 0)]
    [InlineData(true, true, 0, 1, 0)]
    public void TiltAndTurnTurnTheWayParticlesGo(bool point, bool creation, float x, float y, float z)
    {
        var from = new Gta6ParticleDomain("creation", "box", null, [Key("ptxCreationDomain:m_positionKFP", 0.5f, 0, 3), Key("ptxCreationDomain:m_rotationKFP", 90, 0)]);
        var to = new Gta6ParticleDomain("target", "box", null, [Key("ptxTargetDomain:m_positionKFP", x, y, z)]) { FromPoint = point, FromCreation = creation };
        void Goes(float tilt, float turn, Vector3 way)
        {
            // The view goes from the effect's place to where they are made and where they end.
            Vector3 made = new(0.5f, 0, 3), end = made + way;
            var middle = (Vector3.Min(Vector3.Zero, Vector3.Min(made, end)) + Vector3.Max(made, end)) / 2;
            var view = Seen(from, to, new Gta6ParticleChanges { Tilt = tilt, Turn = turn });
            Assert.True((middle - view.Target).Length() < 0.1f, $"{view.Target} and not {middle}");
        }
        Goes(0, 45, Vector3.UnitZ);
        Goes(90, 0, Vector3.UnitY);
        Goes(90, 90, Vector3.UnitX);
        Goes(180, 0, -Vector3.UnitZ);
    }

    [Fact]
    public void ParticlesThatGoAllRoundAreNotTurned()
    {
        // The target is in the middle of where they are made, away from the effect's place.
        var from = new Gta6ParticleDomain("creation", "sphere", null, [Key("ptxCreationDomain:m_positionKFP", 0, 0, 3), Key("ptxCreationDomain:m_sizeOuterKFP", 1, 1, 1)]);
        var to = new Gta6ParticleDomain("target", "box", null, [Key("ptxTargetDomain:m_positionKFP", 0, 0, 3)]);
        var parts = Gta6ParticleAddon.Parts(Sparks(from, to), "spark", new Gta6ParticleChanges { Tilt = 90 });
        Assert.Contains("all round", Assert.Single(parts.NoEffect));
        Assert.Equal([new Vector4(0, 0, 3, 0)], Values(parts, parts.Emitters[0].Layer, "ptxTargetDomain:m_positionKFP"));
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

    // Made on a line four metres long at x = 3 that is turned to stand up, and sent to (2, 2, 0). Given is the middle of the
    // space they fly through; the view leaves out the outermost ones. A target of the creation region turns with it, one of
    // the point leaves them side by side.
    [Theory]
    [InlineData(false, false, 1.5f, 1, 0)]
    [InlineData(true, false, 2.5f, 1, 0)]
    [InlineData(false, true, 2.5f, 0, 0.4f)]
    [InlineData(true, true, 2.5f, 0, 1)]
    public void ThePreviewAimsFromWhereTheTargetIsCounted(bool point, bool creation, float x, float y, float z)
    {
        var from = new Gta6ParticleDomain("creation", "box", null, [Key("ptxCreationDomain:m_positionKFP", 3, 0), Key("ptxCreationDomain:m_rotationKFP", 90, 0),
            Key("ptxCreationDomain:m_sizeOuterKFP", 0, 4)]);
        var to = new Gta6ParticleDomain("target", "box", null, [Key("ptxTargetDomain:m_positionKFP", 2, 2)]) { FromPoint = point, FromCreation = creation };
        var view = Seen(from, to);
        Assert.True((new Vector3(x, y, z) - view.Target).Length() < 0.35f, $"{view.Target}");
    }

    [Fact]
    public void ThePreviewPushesParticlesOutOfTheirRegion()
    {
        static float Distance(float push) => Seen(new Gta6ParticleDomain("creation", "sphere", null, [Key("ptxCreationDomain:m_sizeOuterKFP", 1, 1, 1), Key("ptxCreationDomain:m_normalVelocityKFP", push, push)]),
            new Gta6ParticleDomain("target", "box", null, []) { FromPoint = true }).Distance;
        // Six metres a second for a second, from up to a metre away.
        Assert.InRange(Distance(6) / Distance(0), 5, 8);
    }

    static Gta6KeyframeProperty Key(string name, float a, float b, float c = 0) => new(GtaHash.Joaat(name), [new Gta6Keyframe(0, new Vector4(a, b, c, 0))]);

    // An effect of one kind of sparks that live a second.
    static Gta6ParticleEffects Sparks(Gta6ParticleDomain from, Gta6ParticleDomain to)
    {
        var emitter = new Gta6ParticleEmitterRule("spark", [from, to], [Key("ptxEmitterRule:m_spawnRateOverTimeKFP", 2000, 2000), Key("ptxEmitterRule:m_particleLifeKFP", 1, 1),
            Key("ptxEmitterRule:m_speedScalarKFP", 1, 1), Key("ptxEmitterRule:m_sizeScalarKFP", 1, 1)]);
        var effect = new Gta6ParticleEffectRule("spark", [new Gta6ParticleEventEmitter("spark", "spark")], [], []) { Duration = (0.5f, 0.5f) };
        return new Gta6ParticleEffects("sparks", [effect], [emitter], [new Gta6ParticleRule("spark", [], [], [], [])], [], [], []);
    }

    static Gta6ParticleView Seen(Gta6ParticleDomain from, Gta6ParticleDomain to, Gta6ParticleChanges? changes = null) =>
        new Gta6ParticlePreview(Gta6ParticleAddon.Parts(Sparks(from, to), "spark", changes ?? new Gta6ParticleChanges())).View;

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
