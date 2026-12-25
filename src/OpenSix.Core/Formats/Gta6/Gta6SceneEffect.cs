namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A particle effect of a scene: one of the game's, or one made from it in the Particle Builder. It plays at a place of the
/// scene, or on a ped's bone, a vehicle or a prop, and goes with that; what it is on is never the whole of a ped. It has no keys of
/// its own: the game puts an effect on something and leaves it there.
/// </summary>
public sealed class Gta6SceneEffect : Gta6TurnedPart
{
    public const float LeastScale = 0.01f, MostScale = 100;

    /// <summary>The game's effect, and what is changed on it for one of the scene's own.</summary>
    public required Gta6ParticleProject Particles { get; set; }

    /// <summary>Whether it is played with the changes, under the name they are given: the scene brings it into the game then.</summary>
    public required bool IsOwn { get; set; }

    /// <summary>The frame it starts at.</summary>
    public int From { get; set; }

    /// <summary>The frame it is stopped at; without one it goes on until the scene is over. One that ends by itself has none.</summary>
    public int? To { get; set; }

    public float Scale { get; set; } = 1;

    /// <summary>The names the game plays it by.</summary>
    public (string Dictionary, string Effect) Plays => IsOwn ? (Particles.Name, Particles.Name) : (Particles.Dictionary, Particles.Effect);

    public override string? MovingBone => null;

    public Gta6SceneEffect Clone()
    {
        var copy = new Gta6SceneEffect { Name = Name, Particles = Particles, IsOwn = IsOwn, From = From, To = To, Scale = Scale };
        CopyTo(copy);
        return copy;
    }
}
