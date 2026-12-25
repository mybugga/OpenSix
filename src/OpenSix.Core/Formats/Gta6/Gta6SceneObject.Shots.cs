using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>A shot of a weapon.</summary>
/// <param name="IsReal">Whether a bullet flies in the game, which hurts and breaks what it hits; otherwise there is only the flash.</param>
public readonly record struct Gta6Shot(int Frame, bool IsReal);

// The shots of a weapon are keys, so that they are moved, taken away and saved as those are.
public sealed partial class Gta6SceneObject
{
    /// <summary>The bone the shots of a weapon are keys of: a key whose offset has 1 as X is a real one.</summary>
    public const string Shot = "SHOT";

    public IReadOnlyList<Gta6Shot> Shots => Keys.TryGetValue(Shot, out var track) ? [.. track.Select(key => new Gta6Shot(key.Key, key.Value.Offset.X > 0))] : [];

    public void Shoot(Gta6Shot shot) => SetKey(new Gta6KeyPlace(Shot, shot.Frame), Gta6PoseKey.Rest with { Offset = shot.IsReal ? Vector3.UnitX : Vector3.Zero });

    /// <summary>A shot is over at once: only one at the very frame is copied from there.</summary>
    public override IReadOnlyDictionary<string, Gta6PoseKey> CopyPose(int frame) =>
        base.CopyPose(frame).Where(item => item.Key != Shot || KeyAt(new Gta6KeyPlace(Shot, frame)) != null).ToDictionary();
}
