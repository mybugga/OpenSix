using System.Numerics;
using System.Text.Json.Nodes;
using OpenSix.Core.Formats.Gta6.Port;

namespace OpenSix.Core.Tests;

/// <summary>
/// The auto-rigger on a blocky person whose joints are known (VicePeds' test character: T-posed, 1.8 m), and the plan the
/// porter makes from an imported model: its own skeleton renamed, or a new one.
/// </summary>
public class Gta6AutoRigTests
{
    // The test character's joints in centimetres, Y up and facing +Z (as VicePeds' tools/make-test-model.mjs has them).
    static readonly Dictionary<string, Vector3> Joints = MakeJoints();

    static Dictionary<string, Vector3> MakeJoints()
    {
        var j = new Dictionary<string, Vector3>
        {
            ["Hips"] = new(0, 95, 0), ["Spine"] = new(0, 105, 0), ["Spine1"] = new(0, 117, 0), ["Spine2"] = new(0, 130, 0),
            ["Neck"] = new(0, 148, 0), ["Head"] = new(0, 158, 0), ["HeadTop"] = new(0, 180, 0),
        };
        foreach (var (side, x) in new[] { ("Left", 1f), ("Right", -1f) })
        {
            j[side + "Shoulder"] = new(5 * x, 142, 0);
            j[side + "Arm"] = new(18 * x, 142, 0);
            j[side + "ForeArm"] = new(45 * x, 142, 0);
            j[side + "Hand"] = new(70 * x, 142, 0);
            j[side + "HandEnd"] = new(88 * x, 142, 0);
            j[side + "UpLeg"] = new(9 * x, 92, 0);
            j[side + "Leg"] = new(9 * x, 50, 0);
            j[side + "Foot"] = new(9 * x, 8, 0);
            j[side + "ToeBase"] = new(9 * x, 2, 12);
            j[side + "ToeEnd"] = new(9 * x, 2, 20);
        }
        return j;
    }

    // Box segments: from joint, to joint, width, depth (cm).
    static readonly (string From, string To, float Width, float Depth)[] Segments =
    [
        ("Hips", "Spine", 30, 20), ("Spine", "Spine1", 30, 19), ("Spine1", "Spine2", 32, 20), ("Spine2", "Neck", 34, 20), ("Neck", "Head", 10, 10),
        ("Head", "HeadTop", 19, 22),
        .. new[] { "Left", "Right" }.SelectMany(s => new (string, string, float, float)[]
        {
            (s + "Shoulder", s + "Arm", 9, 9), (s + "Arm", s + "ForeArm", 9, 9), (s + "ForeArm", s + "Hand", 7, 7), (s + "Hand", s + "HandEnd", 3, 9),
            (s + "UpLeg", s + "Leg", 15, 15), (s + "Leg", s + "Foot", 11, 11), (s + "Foot", s + "ToeBase", 10, 8), (s + "ToeBase", s + "ToeEnd", 9, 5),
        }),
    ];

    // Centimetres, Y up, facing +Z -> Blender's metres, Z up, facing -Y.
    static Vector3 ToBlender(Vector3 cm) => new(cm.X / 100, -cm.Z / 100, cm.Y / 100);

    // The character as one mesh of boxes (each its own piece, as the test model has them), in Blender's space.
    static Gta6RigMesh Body()
    {
        var positions = new List<float>();
        var triangles = new List<int>();
        foreach (var (from, to, width, depth) in Segments)
        {
            Vector3 a = Joints[from], b = Joints[to], along = Vector3.Normalize(b - a);
            var across = Vector3.Cross(along, Vector3.UnitZ);
            var w = across.Length() > 0.5f ? Vector3.Normalize(across) : Vector3.UnitY;
            var d = Vector3.Normalize(Vector3.Cross(along, w));
            int first = positions.Count / 3;
            foreach (var end in new[] { a, b })
                foreach (var (sw, sd) in new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) })
                {
                    var p = ToBlender(end + w * (sw * width / 2) + d * (sd * depth / 2));
                    positions.AddRange([p.X, p.Y, p.Z]);
                }
            int[][] faces = [[0, 1, 2, 3], [4, 7, 6, 5], [0, 4, 5, 1], [1, 5, 6, 2], [2, 6, 7, 3], [3, 7, 4, 0]];
            foreach (var f in faces)
                triangles.AddRange([first + f[0], first + f[1], first + f[2], first + f[0], first + f[2], first + f[3]]);
        }
        return new Gta6RigMesh("body", [.. positions], [.. triangles]);
    }

    static readonly (string Marker, string Joint)[] Known =
    [
        ("L.shoulder", "LeftArm"), ("L.elbow", "LeftForeArm"), ("L.wrist", "LeftHand"), ("L.knee", "LeftLeg"), ("L.ankle", "LeftFoot"),
        ("R.shoulder", "RightArm"), ("R.elbow", "RightForeArm"), ("R.wrist", "RightHand"), ("R.knee", "RightLeg"), ("R.ankle", "RightFoot"),
    ];

    [Fact]
    public void FindsTheJointsOfABlockyPerson()
    {
        var result = Gta6AutoRig.Rig([Body()]);
        foreach (var (marker, joint) in Known)
        {
            float off = Vector3.Distance(result.Markers[marker], ToBlender(Joints[joint]));
            Assert.True(off < 0.18f, $"{marker} is {off:0.###} m from {joint}, more than a tenth of the height");
        }
        Assert.Equal(22, result.Bones.Count);
        Assert.Equal(["SKEL_Pelvis", "SKEL_Spine0", "SKEL_Spine1", "SKEL_Spine2", "SKEL_Neck_1", "SKEL_Head"], result.Bones.Take(6).Select(b => b.Name));
        Assert.Contains(result.Bones, b => b.Name == "SKEL_R_Toe0" && b.Parent == "SKEL_R_Foot");
    }

    // A Z-up file read as if it were Y-up (VicePeds' blocky_zup): the same person lying on its back. Stood up, it is found alike.
    [Fact]
    public void ALyingModelIsStoodUp()
    {
        var body = Body();
        var lying = new float[body.Positions.Length];
        for (int i = 0; i < lying.Length; i += 3)
            (lying[i], lying[i + 1], lying[i + 2]) = (body.Positions[i], -body.Positions[i + 2], body.Positions[i + 1]);
        var upright = Gta6AutoRig.Rig([body]);
        var result = Gta6AutoRig.Rig([body with { Positions = lying }]);
        foreach (var (marker, _) in Known)
        {
            var p = result.Markers[marker];
            float off = Vector3.Distance(new Vector3(p.X, p.Z, -p.Y), upright.Markers[marker]);
            Assert.True(off < 0.02f, $"{marker} lying down is {off:0.###} m from where it is standing");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryVertexFollowsItsBonesFully(bool stiff)
    {
        var body = Body();
        var result = Gta6AutoRig.Rig([body], stiff);
        var skin = result.Skins[0];
        int count = body.Positions.Length / 3;
        for (int v = 0; v < count; v++)
            Assert.InRange(skin.Weights[v * 4] + skin.Weights[v * 4 + 1] + skin.Weights[v * 4 + 2] + skin.Weights[v * 4 + 3], 0.999f, 1.001f);
        // The far ends of the hand, the toes and the head (box corners away from any other box) follow those bones.
        string Main(Vector3 cm)
        {
            var place = ToBlender(cm);
            int nearest = Enumerable.Range(0, count).MinBy(v => Vector3.DistanceSquared(new Vector3(body.Positions[v * 3], body.Positions[v * 3 + 1], body.Positions[v * 3 + 2]), place));
            return result.Bones[skin.Bones[nearest * 4]].Name;
        }
        Assert.Equal("SKEL_L_Hand", Main(new Vector3(88, 142, 4.5f)));
        Assert.Equal("SKEL_R_Toe0", Main(new Vector3(-11.5f, 6.5f, 20)));
        Assert.Equal("SKEL_Head", Main(new Vector3(9.5f, 180, 11)));
    }

    [Fact]
    public void GivenMarkersAreUsed()
    {
        var wrist = ToBlender(new Vector3(66, 141, 1));
        var result = Gta6AutoRig.Rig([Body()], markers: new Dictionary<string, Vector3> { ["L.wrist"] = wrist });
        Assert.True(Vector3.Distance(result.Markers["L.wrist"], wrist) < 1e-4f);
        Assert.True(Vector3.Distance(result.Bones.First(b => b.Name == "SKEL_L_Hand").Head, wrist) < 1e-4f);
        Assert.Throws<ArgumentException>(() => Gta6AutoRig.Rig([Body()], markers: new Dictionary<string, Vector3> { ["L.finger"] = wrist }));
    }

    // ------------------------------------------------------------------ the plan

    // A scene as import_any.py lists it: the body mesh, moved by the given armature (or none).
    static string WriteScene(string folder, (string Name, string? Parent)[]? bones)
    {
        string stem = Path.Combine(folder, "source");
        var body = Body();
        var scene = new JsonObject
        {
            ["armatures"] = bones == null ? new JsonArray() : new JsonArray(new JsonObject
            {
                ["name"] = "Armature",
                ["bones"] = new JsonArray([.. bones.Select(b => (JsonNode)new JsonObject
                {
                    ["name"] = b.Name, ["parent"] = b.Parent == null ? -1 : Array.FindIndex(bones, p => p.Name == b.Parent), ["weight"] = 1.0,
                })]),
                ["humanoid"] = new JsonObject(),
            }),
            ["meshes"] = new JsonArray(new JsonObject
            {
                ["name"] = "body", ["armature"] = bones == null ? -1 : 0, ["offset"] = 0,
                ["vertices"] = body.Positions.Length / 3, ["triangles"] = body.Triangles.Length / 3,
            }),
        };
        File.WriteAllText(stem + "_scene.json", scene.ToJsonString());
        using var output = new BinaryWriter(File.Create(stem + "_scene.bin"));
        foreach (float f in body.Positions)
            output.Write(f);
        foreach (int i in body.Triangles)
            output.Write(i);
        return stem;
    }

    static readonly (string, string?)[] Mixamo =
    [
        ("mixamorig:Hips", null), ("mixamorig:Spine", "mixamorig:Hips"), ("mixamorig:Neck", "mixamorig:Spine"), ("mixamorig:Head", "mixamorig:Neck"),
        ("mixamorig:LeftArm", "mixamorig:Spine"), ("mixamorig:LeftForeArm", "mixamorig:LeftArm"), ("mixamorig:LeftHand", "mixamorig:LeftForeArm"),
        ("mixamorig:RightArm", "mixamorig:Spine"), ("mixamorig:RightForeArm", "mixamorig:RightArm"), ("mixamorig:RightHand", "mixamorig:RightForeArm"),
        ("mixamorig:LeftUpLeg", "mixamorig:Hips"), ("mixamorig:LeftLeg", "mixamorig:LeftUpLeg"), ("mixamorig:LeftFoot", "mixamorig:LeftLeg"),
        ("mixamorig:RightUpLeg", "mixamorig:Hips"), ("mixamorig:RightLeg", "mixamorig:RightUpLeg"), ("mixamorig:RightFoot", "mixamorig:RightLeg"),
    ];

    static JsonObject Plan(string stem, Gta6PortRigOptions options, out IReadOnlyList<string> log)
    {
        log = Gta6ModelRigging.Plan(stem, options);
        return (JsonObject)JsonNode.Parse(File.ReadAllText(Gta6ModelRigging.PlanPath(stem)))!;
    }

    [Fact]
    public void ARecognisedSkeletonIsRenamedAndAMissingOneMade()
    {
        string folder = Directory.CreateTempSubdirectory("opensix-rig-").FullName;
        try
        {
            var plan = Plan(WriteScene(folder, Mixamo), new Gta6PortRigOptions(), out _);
            Assert.Equal("rename", (string?)plan["mode"]);
            Assert.Equal("SKEL_L_UpperArm", (string?)plan["renames"]!["Armature"]!["mixamorig:LeftArm"]);
            Assert.Equal("SKEL_Spine0", (string?)plan["renames"]!["Armature"]!["mixamorig:Spine"]);

            plan = Plan(WriteScene(folder, Mixamo), new Gta6PortRigOptions { Mode = Gta6PortRigMode.Always }, out var log);
            Assert.Equal("rig", (string?)plan["mode"]);
            Assert.Contains(log, line => line.Contains("left out", StringComparison.Ordinal));

            plan = Plan(WriteScene(folder, null), new Gta6PortRigOptions(), out _);
            Assert.Equal("rig", (string?)plan["mode"]);
            Assert.Equal(22, plan["bones"]!.AsArray().Count);
            var mesh = plan["meshes"]![0]!;
            Assert.Equal(Body().Positions.Length / 3, (int)mesh["vertices"]!);
            Assert.Equal((int)mesh["vertices"]! * 24L, new FileInfo(Path.Combine(folder, "source_rig.bin")).Length);

            Assert.Throws<InvalidDataException>(() => Plan(WriteScene(folder, null), new Gta6PortRigOptions { Mode = Gta6PortRigMode.Never }, out _));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    // Legs missing: the skeleton can't carry the model, so it gets a new one (and the log says why).
    [Fact]
    public void AnUnusableSkeletonIsReplaced()
    {
        string folder = Directory.CreateTempSubdirectory("opensix-rig-").FullName;
        try
        {
            var plan = Plan(WriteScene(folder, Mixamo[..10]), new Gta6PortRigOptions(), out var log);
            Assert.Equal("rig", (string?)plan["mode"]);
            Assert.Contains(log, line => line.Contains("L.thigh", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
