namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// The animation helper resources of GTA VI that OpenSix shows as XML: joint limits (<c>.zjd</c>), frame filters
/// (<c>.zfd</c>), rigs (<c>.zrd</c>), secondary motion (<c>.zsm</c>) and its asset maps (<c>.zsmam</c>), parameterized
/// motions (<c>.zpm</c>), the pose matcher (<c>.zpmd</c>) and motion matching databases (<c>.zmmd</c>).
/// </summary>
public static class Gta6AnimationData
{
    public static bool IsKind(uint kind) => kind is Gta6JointLimits.ResourceKind or Gta6FrameFilters.ResourceKind or Gta6SecondaryMotionAssetMap.ResourceKind or
        Gta6ParameterizedMotionDictionary.ResourceKind or Gta6MotionMatcher.ResourceKind or Gta6PoseMatcher.ResourceKind or
        Gta6RigDictionary.ResourceKind or Gta6SecondaryMotion.ResourceKind;

    /// <summary>The resource as XML, with the parts that could not be read.</summary>
    /// <param name="kind">The RPF9 resource type (<see cref="IsKind"/>).</param>
    /// <param name="data">The resource's inflated data.</param>
    /// <param name="resourceFlags">The resource record's page flags.</param>
    public static Gta6PsoDocument Write(uint kind, byte[] data, ulong resourceFlags, Gta6AnimationNames names)
    {
        var xml = new Gta6ResourceXml(names);
        switch (kind)
        {
            case Gta6JointLimits.ResourceKind:
                Gta6JointLimits.Load(data, resourceFlags).Write(xml);
                break;
            case Gta6FrameFilters.ResourceKind:
                Gta6FrameFilters.Load(data, resourceFlags).Write(xml);
                break;
            case Gta6SecondaryMotionAssetMap.ResourceKind:
                Gta6SecondaryMotionAssetMap.Load(data, resourceFlags).Write(xml);
                break;
            case Gta6ParameterizedMotionDictionary.ResourceKind:
                Gta6ParameterizedMotionDictionary.Load(data, resourceFlags).Write(xml);
                break;
            case Gta6MotionMatcher.ResourceKind:
                Gta6MotionMatcher.Load(data, resourceFlags).Write(xml);
                break;
            case Gta6PoseMatcher.ResourceKind:
                Gta6PoseMatcher.Load(data, resourceFlags).Write(xml);
                break;
            case Gta6RigDictionary.ResourceKind:
                Gta6RigDictionary.Load(data, resourceFlags).Write(xml);
                break;
            case Gta6SecondaryMotion.ResourceKind:
                Gta6SecondaryMotion.Load(data, resourceFlags).Write(xml);
                break;
            default:
                throw new InvalidDataException($"GTA VI resource type {kind} is not an animation helper resource.");
        }
        return xml.Finish();
    }
}
