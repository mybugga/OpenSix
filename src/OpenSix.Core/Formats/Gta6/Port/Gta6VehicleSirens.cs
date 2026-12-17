using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// How an emergency model's roof light bar is ported: the donor's roof siren mount (<see cref="Mounts"/>, part entries of
/// its class archive) and the game's own light bar on it stay fitted, the model's own bar (<see cref="Bar"/>, indices into
/// the model's parts) is left out, and the mount hangs from <see cref="Anchor"/> (a body bone moved to
/// <see cref="AnchorTo"/>, turned square) instead of the chassis, so the game's bar stands where the model's stood.
/// </summary>
public sealed record Gta6SirenPlan(IReadOnlyList<string> Mounts, Vector3 Socket, IReadOnlySet<int> Bar, Vector3 Target, string? Anchor, Vector3 AnchorTo,
    IReadOnlyList<string> Notes);

/// <summary>
/// Emergency light bars. GTA VI flashes a police car's lights through parts, not its body: a mount made for the car
/// (<c>buffalo6_siren_roofbar1_mount_01</c>, a fragment whose bone <c>siren_roof_1</c> is the socket) is fitted at the
/// chassis, and a light bar of common_vehicle's (<c>cmn_siren_roofbar1_01</c> to <c>_05</c>, bones <c>roof_siren1..12</c>,
/// <c>roof_siren_m*</c> and their <c>_glass</c>) at the socket. The bar's mod brings the light: its features name a set of
/// <c>veh_proxy_siren</c> lights, one per bar bone with a colour and a facing (type 0x865400AA), and flash patterns over
/// those bones (type 0x0F93517E), and it raises the trigger (0x011F9D0B) under which the chassis fits the mount. A GTA V
/// model's bar is geometry on its body's bones siren1..siren20, which no car donor's body has (only the ambulances'), so
/// the model's bar never flashed. See docs/vehicle-port-status.md, "Emergency lights".
/// </summary>
public static class Gta6VehicleSirens
{
    /// <summary>The socket bone a light bar of common_vehicle hangs from (on a mount part, or on a few bodies: marshall, firetruk2).</summary>
    public const string Socket = "siren_roof_1";

    /// <summary>A GTA V siren bone (siren1..siren20, siren_glass, siren1_glass...).</summary>
    public static bool IsSirenBone(string bone)
    {
        bone = bone.Split('.')[0].ToLowerInvariant();
        return bone.StartsWith("siren", StringComparison.Ordinal) && bone.Length > 5 && (char.IsDigit(bone[5]) || bone[5..].StartsWith("_glass", StringComparison.Ordinal));
    }

    /// <summary>Whether a class archive's part entry is a roof siren mount of the donor's (<c>&lt;donor&gt;_siren_roof*</c>, not a LOD).</summary>
    public static bool IsRoofMount(string entry, string donor) => entry.StartsWith(donor + "_siren_roof", StringComparison.OrdinalIgnoreCase)
        && !entry.EndsWith("_hi", StringComparison.OrdinalIgnoreCase) && !entry.EndsWith("_mid", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The model's roof light bar (indices into <paramref name="parts"/>, which are in the donor's space): the parts on
    /// siren bones at the top of the model (their middle at most 3 cm under the body shell's highest point; a visor bar
    /// inside the windscreen, lamps on the rear shelf and in the grille are lower), and every other part lying (nine tenths
    /// of its vertices) within their outline, grown 3 cm round and 12 cm down: the bar's housing, feet and base
    /// (2015polstang: extra_1 and misc_d, the bar's body-coloured base). Empty when the model has no siren on its roof.
    /// </summary>
    public static HashSet<int> RoofBar(IReadOnlyList<Gta6VehiclePart> parts)
    {
        var bar = new HashSet<int>();
        static string Bone(Gta6VehiclePart p) => p.Bone.Split('.')[0].ToLowerInvariant();
        var shell = parts.Where(p => Bone(p) == "bodyshell" && p.Positions.Length > 0).ToList();
        if (shell.Count == 0)
            shell = [.. parts.Where(p => Bone(p) == "chassis" && p.Positions.Length > 0)];
        if (shell.Count == 0)
            return bar;
        float top = shell.SelectMany(p => p.Positions).Max(v => v.Z);
        for (int i = 0; i < parts.Count; i++)
            if (IsSirenBone(parts[i].Bone) && parts[i].Positions.Length > 0 && parts[i].Positions.Average(v => v.Z) >= top - 0.03f)
                bar.Add(i);
        if (bar.Count == 0)
            return bar;
        var low = bar.SelectMany(i => parts[i].Positions).Aggregate(Vector3.Min) - new Vector3(0.03f, 0.03f, 0.12f);
        var high = bar.SelectMany(i => parts[i].Positions).Aggregate(Vector3.Max) + new Vector3(0.03f, 0.03f, 0.03f);
        bool Inside(Vector3 v) => v.X >= low.X && v.Y >= low.Y && v.Z >= low.Z && v.X <= high.X && v.Y <= high.Y && v.Z <= high.Z;
        for (int i = 0; i < parts.Count; i++)
            if (!bar.Contains(i) && parts[i].Positions.Length > 0 && !parts[i].Bone.StartsWith("wheel_", StringComparison.OrdinalIgnoreCase)
                && parts[i].Positions.Count(Inside) >= parts[i].Positions.Length * 0.9)
                bar.Add(i);
        return bar;
    }

    /// <summary>
    /// The donor's roof siren mounts in its class archive and where each holds the light bar (its <see cref="Socket"/>
    /// bone, in the vehicle's space: a mount hangs at the chassis, the vehicle's origin).
    /// </summary>
    public static List<(string Name, Vector3 Socket)> Mounts(Rpf9Archive classArchive, string donor)
    {
        var result = new List<(string, Vector3)>();
        foreach (var entry in classArchive.Entries.Where(e => e.IsResource && (e.Flags & 0xFF) == Gta6DrawableFile.FragmentKind && e.Path is { Length: > 0 }))
        {
            string name = Path.GetFileNameWithoutExtension(entry.Path!);
            if (!IsRoofMount(name, donor))
                continue;
            try
            {
                var skeleton = Gta6DrawableFile.Load(classArchive.Extract(entry), entry.ResourceFlags!.Value, Gta6DrawableFile.FragmentKind).Drawables[0].Skeleton?.ToSkeleton();
                if (skeleton?.FindByName(Socket) is { } socket)
                    result.Add((name.ToLowerInvariant(), socket.Global.Translation));
            }
            catch (Exception error) when (error is InvalidDataException or OverflowException or ArgumentException)
            {
            }
        }
        return [.. result.OrderBy(m => m.Item1, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Where the game's light bar goes on the model and which body bone carries the mount there. The socket goes over the
    /// middle of the model's bar, as high above the model's roof (its highest point within 40 cm across and 10 cm along of
    /// the bar's middle, the bar left out) as the donor's socket stands above the donor's roof (its body's least detailed
    /// level): on buffalo6 2.3 cm. The mount, made to hang at the chassis, then hangs from a body bone moved by the
    /// socket's difference: one of the donor's siren sockets on its body (<c>siren_roof_round_1</c> first; every other
    /// siren part is left off an addon) hanging from the root, with nothing under it and no geometry of the donor's on it.
    /// Without one the mount stays at the chassis, the bar where the donor has it.
    /// </summary>
    public static Gta6SirenPlan? Plan(IReadOnlyList<Gta6VehiclePart> fitted, HashSet<int> bar, List<(string Name, Vector3 Socket)> mounts,
        Gta6Drawable donorBody)
    {
        if (bar.Count == 0 || mounts.Count == 0 || donorBody.Skeleton is not { } skeleton)
            return null;
        var notes = new List<string>();
        var socket = mounts[0].Socket;
        var different = mounts.Where(m => Vector3.Distance(m.Socket, socket) > 0.01f).Select(m => m.Name).ToList();
        if (different.Count > 0)
            notes.Add($"Light bar: {string.Join(", ", different)} hold the bar elsewhere than {mounts[0].Name}; placed for {mounts[0].Name}.");
        var barPoints = bar.SelectMany(i => fitted[i].Positions).ToList();
        var middle = (barPoints.Aggregate(Vector3.Min) + barPoints.Aggregate(Vector3.Max)) / 2;
        float? Top(IEnumerable<Vector3> points, Vector3 at)
        {
            float best = float.NegativeInfinity;
            foreach (var v in points)
                if (MathF.Abs(v.X - at.X) < 0.4f && MathF.Abs(v.Y - at.Y) < 0.1f && v.Z > best)
                    best = v.Z;
            return float.IsNegativeInfinity(best) ? null : best;
        }
        var modelRoof = Top(fitted.Where((p, i) => !bar.Contains(i) && p.Category != Gta6VehiclePart.Glass && !IsSirenBone(p.Bone)).SelectMany(p => p.Positions), middle);
        var donorLevel = donorBody.Model.Lods.LastOrDefault(l => l.Count > 0);
        var donorRoof = donorLevel == null ? null : Top(donorLevel.SelectMany(g => g.Positions()), socket);
        float clearance = donorRoof is float d ? socket.Z - d : 0.02f;
        float lowest = barPoints.Min(v => v.Z);
        var target = new Vector3(0, middle.Y, (modelRoof ?? lowest) + clearance);
        notes.Add(FormattableString.Invariant($"Light bar: the model's roof bar ({bar.Count} parts, {barPoints.Count:N0} vertices) is left out; the game's light bar is fitted on ")
            + FormattableString.Invariant($"{string.Join(" / ", mounts.Select(m => m.Name))}, its socket at (0, {target.Y:0.000}, {target.Z:0.000}): {clearance * 100:0.0} cm above the model's roof ")
            + FormattableString.Invariant($"({(modelRoof is float r ? r.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) : "not found, the bar's foot taken")}), as the donor's stands above its own. ")
            + FormattableString.Invariant($"The donor's socket is at (0, {socket.Y:0.000}, {socket.Z:0.000}), {Vector3.Distance(target, socket) * 100:0} cm away."));

        // The anchor: a siren socket on the donor's body, hanging from the root, with no children.
        var global = skeleton.ToSkeleton();
        var used = new HashSet<int>();
        foreach (var geometry in donorBody.Model.Lods.SelectMany(l => l))
            foreach (int b in BonesOf(geometry))
                used.Add(b);
        var candidates = skeleton.Bones.Where(b => b.Name.StartsWith("siren_", StringComparison.OrdinalIgnoreCase) && !b.Name.Equals(Socket, StringComparison.OrdinalIgnoreCase)
                && b.Parent >= 0 && skeleton.Bones[b.Parent].Parent < 0 && !skeleton.Bones.Any(c => c.Parent == b.Index) && !used.Contains(b.Index)
                && global.Bones[skeleton.Bones[b.Parent].Index].Global.Translation.LengthSquared() < 1e-8f)
            .OrderBy(b => b.Name.StartsWith("siren_roof", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(b => b.Name, StringComparer.Ordinal).ToList();
        if (candidates.Count == 0 || Vector3.Distance(target, socket) < 0.01f)
        {
            if (candidates.Count == 0)
                notes.Add("Light bar: the donor's body has no free siren socket to hang the mount from, so it stays at the chassis and the bar where the donor has it.");
            return new Gta6SirenPlan([.. mounts.Select(m => m.Name)], socket, bar, target, null, Vector3.Zero, notes);
        }
        var anchor = candidates[0];
        // The mount hangs at the anchor as it did at the chassis (the root, square at the origin): the anchor goes the
        // socket's difference from the origin, turned square.
        var to = target - socket;
        notes.Add(FormattableString.Invariant($"Light bar: the mounts hang from the body bone {anchor.Name} (a siren socket of the donor's, left free), moved to ({to.X:0.000}, {to.Y:0.000}, {to.Z:0.000}) and turned square, instead of the chassis."));
        return new Gta6SirenPlan([.. mounts.Select(m => m.Name)], socket, bar, target, anchor.Name, to, notes);
    }

    // The skeleton indices a geometry's vertices are bound to (any weight), or its rigid bone.
    static IEnumerable<int> BonesOf(Formats.Gtav.DrawableGeometry geometry)
    {
        int slots = geometry.OffsetOf(2);
        var palette = geometry.BonePalette.Span.ToArray();
        if (slots < 0 || palette.Length == 0)
        {
            if (geometry.RigidBoneIndex is int rigid)
                yield return rigid;
            yield break;
        }
        int weights = geometry.OffsetOf(1);
        var seen = new HashSet<int>();
        for (int v = 0; v < geometry.VertexCount; v++)
            for (int k = 0; k < 4; k++)
            {
                if (weights >= 0 && geometry.Vertices[v * geometry.Stride + weights + k] == 0)
                    continue;
                int slot = geometry.Vertices[v * geometry.Stride + slots + k];
                if (slot < palette.Length && seen.Add(palette[slot]))
                    yield return palette[slot];
            }
    }

    /// <summary>The joaat of a bone name, as part recipes name the bone they hang from (member 0x079BABA7).</summary>
    public static uint BoneHash(string bone) => GtaHash.Joaat(bone.ToLowerInvariant());
}
