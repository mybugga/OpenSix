using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>Where a particle preview is looked at from: a point, the distance to it, and the camera's angles in degrees.</summary>
public readonly record struct Gta6ParticleView(Vector3 Target, float Distance, float Yaw = 35, float Pitch = 12);

/// <summary>Where and how an effect plays.</summary>
/// <param name="Place">Where it is and how it is turned at a time, in seconds since it started.</param>
/// <param name="Scale">How many times larger it is.</param>
/// <param name="Floor">The height of the ground particles fall on.</param>
/// <param name="End">When it is stopped, in seconds: it makes no more particles from then on.</param>
public sealed record Gta6ParticleStage(Func<float, Gta6Placement> Place, float Scale, float Floor, float End)
{
    /// <summary>By itself: at the origin, on a floor.</summary>
    public static readonly Gta6ParticleStage Alone = new(_ => Gta6Placement.None, 1, 0, float.PositiveInfinity);
}

/// <summary>
/// An effect played roughly, to see what its settings do: how many particles there are, where they go, how large they are
/// and their colours. The game's textures, light, wind and models are missing, so it looks different there. The same
/// effect always plays the same way.
/// </summary>
public sealed class Gta6ParticlePreview
{
    const float Step = 1 / 60f, LeastDuration = 0.05f, MostDuration = 10, LongestPlay = 20, LoopShown = 4;
    const int MostParticles = 4000;
    const float Percent = 0.01f, Degree = MathF.PI / 180;

    struct Particle
    {
        public Emitter From;
        public Vector3 Position, Velocity;
        public float Age, Life, Mix, Size, Pull, Drag;
    }

    /// <summary>An emitter with its properties looked up once.</summary>
    sealed class Emitter
    {
        public readonly Random Random;
        public readonly IReadOnlyList<Gta6Keyframe> Rate, Life, Speed, SizeScale, PullScale, DragScale;
        public readonly IReadOnlyList<Gta6Keyframe> SizeLeast, SizeMost, Stretch, PullLeast, PullMost, DragLeast, DragMost, ColourLeast, ColourMost;
        public readonly Domain Creation, Target;
        // Marks lie on whatever surface is there, so they are left out.
        public readonly bool Glows, Lands, Marks;
        public float Owed = 1;

        public Emitter(Gta6ParticleEmitterParts parts, int seed)
        {
            Random = new Random(seed);
            IReadOnlyList<Gta6Keyframe> Emitted(string name) => Keys(parts.Emitter.Properties, "ptxEmitterRule:m_" + name);
            Rate = Emitted("spawnRateOverTimeKFP");
            Life = Emitted("particleLifeKFP");
            Speed = Emitted("speedScalarKFP");
            SizeScale = Emitted("sizeScalarKFP");
            PullScale = Emitted("accnScalarKFP");
            DragScale = Emitted("dampeningScalarKFP");
            Creation = new Domain(parts.Emitter.Domains.FirstOrDefault(domain => domain.Kind.StartsWith("creation", StringComparison.OrdinalIgnoreCase)));
            Target = new Domain(parts.Emitter.Domains.FirstOrDefault(domain => domain.Kind.StartsWith("target", StringComparison.OrdinalIgnoreCase)));
            var properties = parts.Particle.Behaviours.SelectMany(behaviour => behaviour.Properties).ToList();
            SizeLeast = Keys(properties, "ptxu_Size:m_whdMinKFP");
            SizeMost = Keys(properties, "ptxu_Size:m_whdMaxKFP");
            Stretch = Keys(properties, "ptxu_Size:m_tblrScalarKFP");
            PullLeast = Keys(properties, "ptxu_Acceleration:m_xyzMinKFP");
            PullMost = Keys(properties, "ptxu_Acceleration:m_xyzMaxKFP");
            DragLeast = Keys(properties, "ptxu_Dampening:m_xyzMinKFP");
            DragMost = Keys(properties, "ptxu_Dampening:m_xyzMaxKFP");
            // The glow, then the least and the most colour.
            var colours = parts.Particle.Behaviours.FirstOrDefault(behaviour => behaviour.Type == "ptxu_Colour")?.Properties ?? [];
            Glows = colours.Count > 0 && colours[0].Keyframes.Any(key => key.Value.X > 0);
            ColourLeast = colours.Count > 1 ? colours[1].Keyframes : [];
            ColourMost = colours.Count > 2 ? colours[2].Keyframes : ColourLeast;
            Lands = parts.Particle.Behaviours.Any(behaviour => behaviour.Type == "ptxu_Collision");
            Marks = parts.Particle.Behaviours.Any(behaviour => behaviour.Type == "ptxu_Decal");
        }

        static IReadOnlyList<Gta6Keyframe> Keys(IReadOnlyList<Gta6KeyframeProperty> properties, string name) =>
            properties.FirstOrDefault(property => property.Name == name)?.Keyframes ?? [];

        /// <summary>A number the emitter picks for a particle, between the two it has at a time.</summary>
        public float Pick(IReadOnlyList<Gta6Keyframe> keys, float time, float other)
        {
            var value = At(keys, time, new Vector4(other));
            return float.Lerp(value.X, value.Y, Random.NextSingle());
        }
    }

    /// <summary>The region particles are made in or sent towards. Cylinders stand along Y until they are turned.</summary>
    sealed class Domain(Gta6ParticleDomain? domain)
    {
        readonly string shape = domain?.Shape ?? "";
        readonly IReadOnlyList<Gta6Keyframe> position = Keys(domain, "positionKFP"), rotation = Keys(domain, "rotationKFP"),
            outer = Keys(domain, "sizeOuterKFP"), inner = Keys(domain, "sizeInnerKFP"), push = Keys(domain, "normalVelocityKFP");

        static IReadOnlyList<Gta6Keyframe> Keys(Gta6ParticleDomain? domain, string ending) =>
            domain?.Properties.FirstOrDefault(property => property.Name.EndsWith(":m_" + ending, StringComparison.Ordinal))?.Keyframes ?? [];

        /// <summary>A target for a particle made at a point.</summary>
        public Vector3 Aim(float time, Random random, Vector3 from, Domain creation)
        {
            var point = Pick(time, random);
            if (domain?.FromCreation == true)
                point = Vector3.Transform(point, creation.Turn(time)) + (domain.FromPoint ? Vector3.Zero : creation.Place(time));
            return domain?.FromPoint == true ? from + point : point;
        }

        /// <summary>How fast a particle made at a point is pushed out of the region, away from its middle.</summary>
        public Vector3 Push(float time, Random random, Vector3 from)
        {
            const float Middle = 1e-4f;
            var speed = At(push, time, Vector4.Zero);
            var way = from - Place(time);
            float length = way.Length();
            return length > Middle ? way / length * float.Lerp(speed.X, speed.Y, random.NextSingle()) : Vector3.Zero;
        }

        public Vector3 Pick(float time, Random random)
        {
            var size = Xyz(At(outer, time, Vector4.Zero));
            var hollow = Xyz(At(inner, time, Vector4.Zero));
            Vector3 point;
            switch (shape)
            {
                case "sphere":
                    float height = random.NextSingle() * 2 - 1, around = random.NextSingle() * MathF.Tau, flat = MathF.Sqrt(1 - height * height);
                    point = new Vector3(flat * MathF.Cos(around), flat * MathF.Sin(around), height) * float.Lerp(hollow.X, size.X, MathF.Cbrt(random.NextSingle()));
                    break;
                case "cylinder":
                    float angle = random.NextSingle() * MathF.Tau, out1 = MathF.Sqrt(random.NextSingle());
                    point = new Vector3(MathF.Cos(angle) * float.Lerp(hollow.X, size.X, out1), (random.NextSingle() - 0.5f) * size.Y,
                        MathF.Sin(angle) * float.Lerp(hollow.Z, size.Z, out1));
                    break;
                default:
                    point = new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f) * size;
                    break;
            }
            return Place(time) + Vector3.Transform(point, Turn(time));
        }

        Vector3 Place(float time) => Xyz(At(position, time, Vector4.Zero));

        Quaternion Turn(float time) => TurnOf(At(rotation, time, Vector4.Zero));
    }

    readonly Gta6ParticleEffectParts parts;
    readonly Gta6ParticleStage stage;
    readonly float duration;
    readonly Lazy<(float Length, Gta6ParticleView View)> measured;
    readonly List<Emitter> emitters = [];
    readonly List<Particle> particles = [];
    int steps;

    public Gta6ParticlePreview(Gta6ParticleEffectParts parts, Gta6ParticleStage? stage = null)
    {
        (this.parts, this.stage) = (parts, stage ?? Gta6ParticleStage.Alone);
        var (least, most) = parts.Effect.Duration;
        float middle = (least + most) / 2;
        duration = float.IsFinite(middle) ? Math.Clamp(middle, LeastDuration, MostDuration) : 1;
        measured = new(() => new Gta6ParticlePreview(parts, stage).Measure());
        Restart();
    }

    /// <summary>It goes on until it is stopped.</summary>
    public bool Loops => parts.Effect.Loops;

    /// <summary>How long it plays until its last particle is gone; for one that goes on, how long shows it well.</summary>
    public float Length => measured.Value.Length;

    /// <summary>A view with the whole effect in it.</summary>
    public Gta6ParticleView View => measured.Value.View;

    public float Time => steps * Step;

    public int Count => particles.Count;

    /// <summary>What the effect also has that the preview leaves out.</summary>
    public static IReadOnlyList<string> NotShown(Gta6ParticleEffectParts parts)
    {
        var types = parts.Emitters.SelectMany(emitter => emitter.Particle.Behaviours).Select(behaviour => behaviour.Type).ToHashSet();
        return [.. new[]
        {
            ("ptxd_Model", "models"), ("ptxd_Trail", "trails"), ("ptxu_Decal", "marks on surfaces"), ("ptxu_FogVolume", "fog"),
            ("ptxu_CloudVolume", "clouds"), ("ptxu_Light", "light"),
        }.Where(kind => types.Contains(kind.Item1)).Select(kind => kind.Item2)];
    }

    /// <summary>
    /// The effect makes particles by itself. Many of the game's make none until the game sets one of their values, such as
    /// a pressure.
    /// </summary>
    public static bool ShowsAnything(Gta6ParticleEffects dictionary, Gta6ParticleEffectRule effect) => effect.Emitters.Any(played =>
        dictionary.EmitterRules.Any(rule => rule.Name.Equals(played.EmitterRule, StringComparison.OrdinalIgnoreCase) &&
            rule.Properties.Any(property => property.Name == "ptxEmitterRule:m_spawnRateOverTimeKFP" && property.Keyframes.Any(key => key.Value.X > 0 || key.Value.Y > 0))));

    public void Restart()
    {
        steps = 0;
        particles.Clear();
        emitters.Clear();
        // Each emitter has its own chance, by its rules: turning one off leaves the others as they are.
        for (int i = 0; i < parts.Emitters.Count; i++)
            emitters.Add(new Emitter(parts.Emitters[i], i + 1));
    }

    /// <summary>Plays on to a time; an earlier one starts over.</summary>
    public void PlayTo(float time)
    {
        int to = (int)MathF.Round(Math.Clamp(time, 0, 3600) / Step);
        if (to < steps)
            Restart();
        while (steps < to)
            Advance();
    }

    void Advance()
    {
        float time = Time;
        if (time < stage.End && (Loops || time < duration))
        {
            var place = stage.Place(time);
            foreach (var emitter in emitters)
                Emit(emitter, time % duration / duration, place);
        }
        for (int i = particles.Count - 1; i >= 0; i--)
        {
            var particle = particles[i];
            if (Move(ref particle, stage.Floor))
                particles[i] = particle;
            else
            {
                particles[i] = particles[^1];
                particles.RemoveAt(particles.Count - 1);
            }
        }
        steps++;
    }

    void Emit(Emitter emitter, float time, Gta6Placement place)
    {
        float rate = emitter.Pick(emitter.Rate, time, 0);
        if (!(rate > 0))
            return;
        emitter.Owed = Math.Min(emitter.Owed + rate * Step, MostParticles);
        for (; emitter.Owed >= 1; emitter.Owed--)
        {
            var from = emitter.Creation.Pick(time, emitter.Random);
            var to = emitter.Target.Aim(time, emitter.Random, from, emitter.Creation);
            var particle = new Particle
            {
                From = emitter,
                Position = place.Apply(from * stage.Scale),
                Velocity = Vector3.Transform(((to - from) * emitter.Pick(emitter.Speed, time, 1) + emitter.Creation.Push(time, emitter.Random, from)) * stage.Scale, place.Turn),
                Life = emitter.Pick(emitter.Life, time, 1),
                Mix = emitter.Random.NextSingle(),
                Size = emitter.Pick(emitter.SizeScale, time, 100) * Percent * stage.Scale,
                Pull = emitter.Pick(emitter.PullScale, time, 100) * Percent,
                Drag = emitter.Pick(emitter.DragScale, time, 100) * Percent,
            };
            if (particle.Life > 0 && particles.Count < MostParticles)
                particles.Add(particle);
        }
    }

    // False when its life is over.
    static bool Move(ref Particle particle, float floor)
    {
        const float Bounce = 0.3f, Slide = 0.6f;
        particle.Age += Step;
        if (particle.Age >= particle.Life)
            return false;
        var pull = Xyz(Between(particle, particle.From.PullLeast, particle.From.PullMost, Vector4.Zero)) * particle.Pull;
        var drag = Xyz(Between(particle, particle.From.DragLeast, particle.From.DragMost, Vector4.Zero)) * particle.Drag;
        particle.Velocity += pull * Step;
        particle.Velocity *= new Vector3(MathF.Exp(-drag.X * Step), MathF.Exp(-drag.Y * Step), MathF.Exp(-drag.Z * Step));
        particle.Position += particle.Velocity * Step;
        if (particle.From.Lands && particle.Position.Z < floor && particle.Velocity.Z < 0)
        {
            particle.Position.Z = floor;
            particle.Velocity = new Vector3(particle.Velocity.X * Slide, particle.Velocity.Y * Slide, -particle.Velocity.Z * Bounce);
        }
        return float.IsFinite(particle.Position.LengthSquared());
    }

    // Plays it once, to know how long it is and how far it goes.
    (float Length, Gta6ParticleView View) Measure()
    {
        const int Every = 4, MostPoints = 200_000;
        const float Left = 0.02f, Room = 1.2f, Nearest = 1.2f;
        float longest = Loops ? LoopShown : LongestPlay;
        var seen = new List<(Vector3 At, float Reach)> { (Vector3.Zero, 0.01f) };
        while (Time < longest && (Time < duration || particles.Count > 0))
        {
            Advance();
            if (steps % Every == 0 && seen.Count < MostPoints)
                seen.AddRange(particles.Where(particle => !particle.From.Marks).Select(particle => (particle.Position, SizeOf(particle) / 2)));
        }
        float length = Loops ? LoopShown : Math.Max(Time, Step);
        var low = Vector3.Zero;
        var high = Vector3.Zero;
        // Large particles count for more: a few grains that fall for seconds don't make the rest tiny.
        float all = seen.Sum(point => point.Reach);
        for (int axis = 0; axis < 3; axis++)
        {
            seen.Sort((a, b) => a.At[axis].CompareTo(b.At[axis]));
            float past = 0;
            foreach (var (at, reach) in seen)
            {
                past += reach;
                if (past > all * Left && past < all * (1 - Left))
                {
                    low[axis] = Math.Min(low[axis], at[axis] - reach);
                    high[axis] = Math.Max(high[axis], at[axis] + reach);
                }
            }
        }
        // Grains that fall past where the ground would be are not followed.
        low.Z = Math.Max(low.Z, -Math.Max(high.Z, Math.Max(high.X - low.X, high.Y - low.Y)));
        float half = (high - low).Length() / 2;
        return (length, new Gta6ParticleView((low + high) / 2, Math.Max(Nearest, half * Room / MathF.Tan(Gta6PictureCamera.FieldAngle * Degree))));
    }

    // ------------------------------------------------------------------ values

    static Vector3 Xyz(Vector4 value) => new(value.X, value.Y, value.Z);

    /// <summary>How a region's rotation, in degrees, turns it: round X first, then Y, then Z.</summary>
    internal static Quaternion TurnOf(Vector4 rotation)
    {
        var turn = Xyz(rotation) * Degree;
        return Quaternion.CreateFromAxisAngle(Vector3.UnitZ, turn.Z) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, turn.Y) *
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, turn.X);
    }

    /// <summary>The value keyframes have at a time, or another one when there are none.</summary>
    internal static Vector4 At(IReadOnlyList<Gta6Keyframe> keys, float time, Vector4 other)
    {
        if (keys.Count == 0)
            return other;
        int next = 0;
        while (next < keys.Count && keys[next].Time <= time)
            next++;
        if (next == 0)
            return keys[0].Value;
        if (next == keys.Count)
            return keys[^1].Value;
        var (from, to) = (keys[next - 1], keys[next]);
        return Vector4.Lerp(from.Value, to.Value, (time - from.Time) / (to.Time - from.Time));
    }

    static Vector4 Between(in Particle particle, IReadOnlyList<Gta6Keyframe> least, IReadOnlyList<Gta6Keyframe> most, Vector4 other)
    {
        float time = particle.Age / particle.Life;
        return Vector4.Lerp(At(least, time, other), At(most, time, other), particle.Mix);
    }

    static float SizeOf(in Particle particle)
    {
        var size = Between(particle, particle.From.SizeLeast, particle.From.SizeMost, Vector4.One);
        // How far each of the four sides is from the middle, times.
        var sides = At(particle.From.Stretch, particle.Age / particle.Life, Vector4.One);
        return Math.Max(0, (size.X + size.Y) / 2 * (sides.X + sides.Y + sides.Z + sides.W) / 4 * particle.Size);
    }

    // ------------------------------------------------------------------ drawing

    const uint Background = 0xFF24272B, Grid = 0xFF3A3F45, Person = 0xFF7D868F;

    readonly record struct Disc(float X, float Y, float Radius, float Depth, Vector3 Colour, float Alpha, bool Glows);

    /// <summary>Draws the effect as it is now, as soft round particles over a floor with a line each metre.</summary>
    /// <param name="pixels">The picture's pixels (BGRA), row by row.</param>
    public void Draw(uint[] pixels, int width, int height, Gta6ParticleView view)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pixels.Length, width * height);
        var camera = Gta6PictureCamera.Of(view, width, height);
        Array.Fill(pixels, Background, 0, width * height);
        DrawFloor(pixels, width, height, camera);
        Draw(pixels, width, height, camera);
    }

    /// <summary>Draws the particles over a picture that is there. Where it is see-through its colours are multiplied by how solid they are.</summary>
    /// <param name="depths">How far what the picture shows is along the camera's way: particles behind that aren't seen.</param>
    public void Draw(uint[] pixels, int width, int height, Gta6PictureCamera camera, float[]? depths = null)
    {
        // A texture covers a part of its particle only: without this, many of them would be one solid ball.
        const float Covered = 0.6f, CoveredByGlow = 0.35f;
        const float SmallestShown = 0.4f, FaintestShown = 0.004f, LeastRadius = 0.8f, Small = 3;
        const int BandHeight = 16;
        var discs = new List<Disc>(particles.Count);
        foreach (var particle in particles)
        {
            var colour = Between(particle, particle.From.ColourLeast, particle.From.ColourMost, Vector4.One);
            float alpha = Math.Clamp(colour.W, 0, 1);
            if (particle.From.Marks || alpha < FaintestShown || !camera.Project(particle.Position, out var at, out float metre, out float depth))
                continue;
            float radius = SizeOf(particle) / 2 * metre;
            if (radius < SmallestShown)
                alpha *= radius / SmallestShown;
            // Sparks and grains stay as clear as they are.
            if (radius > Small)
                alpha *= particle.From.Glows ? CoveredByGlow : Covered;
            radius = Math.Clamp(radius, LeastRadius, 2 * height);
            if (radius > 0 && at.X + radius > 0 && at.X - radius < width && at.Y + radius > 0 && at.Y - radius < height)
                discs.Add(new Disc(at.X, at.Y, radius, depth, Vector3.Clamp(Xyz(colour), Vector3.Zero, Vector3.One) * 255, alpha, particle.From.Glows));
        }
        discs.Sort((a, b) => b.Depth.CompareTo(a.Depth));
        Parallel.For(0, (height + BandHeight - 1) / BandHeight, band =>
        {
            int top = band * BandHeight, end = Math.Min(height, top + BandHeight);
            foreach (var disc in discs)
                DrawDisc(pixels, depths, width, top, end, disc);
        });
    }

    // Compiled at its best at once: the preview would stutter for its first seconds.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static void DrawDisc(uint[] pixels, float[]? depths, int width, int top, int end, in Disc disc)
    {
        int first = Math.Max(top, (int)(disc.Y - disc.Radius)), last = Math.Min(end - 1, (int)(disc.Y + disc.Radius));
        int left = Math.Max(0, (int)(disc.X - disc.Radius)), right = Math.Min(width - 1, (int)(disc.X + disc.Radius));
        float part = 1 / (disc.Radius * disc.Radius);
        bool glows = disc.Glows;
        for (int y = first; y <= last; y++)
        {
            float down = y + 0.5f - disc.Y;
            for (int x = left; x <= right; x++)
            {
                float across = x + 0.5f - disc.X, inside = 1 - (across * across + down * down) * part;
                if (inside <= 0 || depths != null && depths[y * width + x] < disc.Depth)
                    continue;
                float alpha = disc.Alpha * inside * inside;
                uint under = pixels[y * width + x];
                // Light makes nothing more solid. (Rounded: what is solid has to stay so.)
                uint solid = glows ? under >> 24 : (uint)((under >> 24) * (1 - alpha) + 255 * alpha + 0.5f);
                pixels[y * width + x] = solid << 24 | Mixed(under >> 16 & 0xFF, disc.Colour.X) << 16 |
                    Mixed(under >> 8 & 0xFF, disc.Colour.Y) << 8 | Mixed(under & 0xFF, disc.Colour.Z);
                // Light adds up, but never past white.
                uint Mixed(uint below, float above) => (uint)(glows ? below + (255 - below) * above / 255 * alpha : below * (1 - alpha) + above * alpha);
            }
        }
    }

    // A line each metre (each ten when it is seen from far), and a post as tall as a person to compare sizes with.
    static void DrawFloor(uint[] pixels, int width, int height, in Gta6PictureCamera camera)
    {
        const int Lines = 10;
        const float PersonHeight = 1.8f, LeastGap = 12;
        camera.Project(Vector3.Zero, out _, out float metre, out _);
        float gap = metre >= LeastGap ? 1 : 10, reach = Lines * gap;
        for (int i = -Lines; i <= Lines; i++)
        {
            Line(pixels, width, height, camera, new Vector3(i * gap, -reach, 0), new Vector3(i * gap, reach, 0), Grid);
            Line(pixels, width, height, camera, new Vector3(-reach, i * gap, 0), new Vector3(reach, i * gap, 0), Grid);
        }
        var foot = new Vector3(-1, 0, 0);
        Line(pixels, width, height, camera, foot, foot + new Vector3(0, 0, PersonHeight), Person);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static void Line(uint[] pixels, int width, int height, in Gta6PictureCamera camera, Vector3 from, Vector3 to, uint colour)
    {
        const int Parts = 40;
        bool started = camera.Project(from, out var last, out _, out _);
        for (int part = 1; part <= Parts; part++)
        {
            bool shown = camera.Project(Vector3.Lerp(from, to, part / (float)Parts), out var at, out _, out _);
            var way = at - last;
            // Lines that run far off the picture come from points beside the camera.
            if (started && shown && way.Length() < 4 * width)
            {
                int pixelsLong = 1 + (int)Math.Max(MathF.Abs(way.X), MathF.Abs(way.Y));
                for (int i = 0; i <= pixelsLong; i++)
                {
                    var spot = last + way * (i / (float)pixelsLong);
                    if (spot.X >= 0 && spot.X < width && spot.Y >= 0 && spot.Y < height)
                        pixels[(int)spot.Y * width + (int)spot.X] = colour;
                }
            }
            (last, started) = (at, shown);
        }
    }

    /// <summary>Pictures of the effect at some times side by side, as a PNG file.</summary>
    public static byte[] Picture(Gta6ParticleEffectParts parts, IReadOnlyList<float> times, int size)
    {
        const int LeastSize = 64, MostSize = 1024, MostTimes = 12;
        if (times.Count is 0 or > MostTimes || size is < LeastSize or > MostSize)
            throw new ArgumentException($"A picture shows 1 to {MostTimes} times, each {LeastSize} to {MostSize} pixels wide.");
        var preview = new Gta6ParticlePreview(parts);
        var pixels = new uint[size * size];
        byte[] sheet = new byte[times.Count * size * size * 4];
        for (int i = 0; i < times.Count; i++)
        {
            preview.PlayTo(times[i]);
            preview.Draw(pixels, size, size, preview.View);
            for (int y = 0; y < size; y++)
                MemoryMarshal.AsBytes(pixels.AsSpan(y * size, size)).CopyTo(sheet.AsSpan((y * times.Count + i) * size * 4));
        }
        return PngCodec.Write(sheet, times.Count * size, size);
    }
}
