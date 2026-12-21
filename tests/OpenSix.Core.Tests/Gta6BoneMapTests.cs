using OpenSix.Core.Formats.Gta6.Port;

namespace OpenSix.Core.Tests;

/// <summary>Model files' skeletons matched to GTA V's main bones by their names, whatever program made them.</summary>
public class Gta6BoneMapTests
{
    // A skeleton from (name, parent name) pairs, every bone carrying weight unless listed in unweighted.
    static List<Gta6RigBone> Skeleton((string Name, string? Parent)[] bones, params string[] unweighted) =>
        [.. bones.Select(b => new Gta6RigBone(b.Name, b.Parent == null ? -1 : Array.FindIndex(bones, p => p.Name == b.Parent), unweighted.Contains(b.Name) ? 0 : 1))];

    static Dictionary<string, string> Names(List<Gta6RigBone> bones, Gta6BoneMapping mapping) =>
        mapping.Names.ToDictionary(n => bones[n.Key].Name, n => n.Value);

    // A humanoid named by NAME(part, side): the trunk, both arms and legs, three-joint fingers.
    static (string, string?)[] Humanoid(Func<string, string?, string> name, string[] spine, bool palm = false)
    {
        var bones = new List<(string, string?)> { (name("hips", null), null) };
        string parent = name("hips", null);
        foreach (string s in spine)
        {
            bones.Add((s, parent));
            parent = s;
        }
        bones.Add((name("neck", null), parent));
        bones.Add((name("head", null), name("neck", null)));
        foreach (string side in new[] { "L", "R" })
        {
            bones.Add((name("clavicle", side), parent));
            bones.Add((name("upperarm", side), name("clavicle", side)));
            bones.Add((name("forearm", side), name("upperarm", side)));
            bones.Add((name("hand", side), name("forearm", side)));
            foreach (string finger in new[] { "thumb", "index", "middle", "ring", "pinky" })
            {
                string up = name("hand", side);
                for (int j = palm && finger != "thumb" ? 0 : 1; j <= 3; j++)
                {
                    bones.Add((name($"{finger}{j}", side), up));
                    up = name($"{finger}{j}", side);
                }
            }
            bones.Add((name("thigh", side), name("hips", null)));
            bones.Add((name("calf", side), name("thigh", side)));
            bones.Add((name("foot", side), name("calf", side)));
            bones.Add((name("toe", side), name("foot", side)));
        }
        return [.. bones];
    }

    static string Mixamo(string part, string? side)
    {
        string s = side == "L" ? "Left" : side == "R" ? "Right" : "";
        var finger = System.Text.RegularExpressions.Regex.Match(part, @"^([a-z]+)(\d)$");
        string bone = finger.Success ? $"Hand{char.ToUpperInvariant(finger.Groups[1].Value[0])}{finger.Groups[1].Value[1..]}{finger.Groups[2].Value}" : part switch
        {
            "hips" => "Hips", "neck" => "Neck", "head" => "Head", "clavicle" => "Shoulder", "upperarm" => "Arm", "forearm" => "ForeArm",
            "hand" => "Hand", "thigh" => "UpLeg", "calf" => "Leg", "foot" => "Foot", _ => "ToeBase",
        };
        return "mixamorig:" + s + bone;
    }

    [Fact]
    public void MixamoMapsToGtavNames()
    {
        var bones = Skeleton(Humanoid(Mixamo, ["mixamorig:Spine", "mixamorig:Spine1", "mixamorig:Spine2"]));
        var mapping = Gta6BoneMap.Map(bones);
        Assert.True(mapping.Usable);
        var names = Names(bones, mapping);
        Assert.Equal("SKEL_Pelvis", names["mixamorig:Hips"]);
        Assert.Equal("SKEL_Spine0", names["mixamorig:Spine"]);
        Assert.Equal("SKEL_Spine2", names["mixamorig:Spine2"]);
        Assert.Equal("SKEL_Neck_1", names["mixamorig:Neck"]);
        Assert.Equal("SKEL_L_Clavicle", names["mixamorig:LeftShoulder"]);
        Assert.Equal("SKEL_L_UpperArm", names["mixamorig:LeftArm"]);
        Assert.Equal("SKEL_R_Forearm", names["mixamorig:RightForeArm"]);
        Assert.Equal("SKEL_L_Calf", names["mixamorig:LeftLeg"]);
        Assert.Equal("SKEL_R_Toe0", names["mixamorig:RightToeBase"]);
        // GTA V's fingers: three joints, the thumb's Finger00-02, the index finger's Finger10-12.
        Assert.Equal("SKEL_L_Finger00", names["mixamorig:LeftHandThumb1"]);
        Assert.Equal("SKEL_L_Finger12", names["mixamorig:LeftHandIndex3"]);
        Assert.Equal("SKEL_R_Finger42", names["mixamorig:RightHandPinky3"]);
    }

    [Fact]
    public void UnrealTwistBonesAndMetacarpalsStayTheirOwn()
    {
        static string Unreal(string part, string? side)
        {
            string s = side == null ? "" : "_" + side.ToLowerInvariant();
            var finger = System.Text.RegularExpressions.Regex.Match(part, @"^([a-z]+)(\d)$");
            if (finger.Success)
                return finger.Groups[2].Value == "0" ? $"{finger.Groups[1].Value}_metacarpal{s}" : $"{finger.Groups[1].Value}_0{finger.Groups[2].Value}{s}";
            return part switch
            {
                "hips" => "pelvis", "neck" => "neck_01", "head" => "head", "upperarm" => "upperarm", "forearm" => "lowerarm", "toe" => "ball", _ => part,
            } + s;
        }
        var list = Humanoid(Unreal, ["spine_01", "spine_02", "spine_03", "spine_04", "spine_05"], palm: true).ToList();
        list.Add(("upperarm_twist_01_l", "upperarm_l"));
        list.Add(("thigh_twist_01_r", "thigh_r"));
        var bones = Skeleton([.. list]);
        var mapping = Gta6BoneMap.Map(bones);
        Assert.True(mapping.Usable);
        var names = Names(bones, mapping);
        Assert.Equal("SKEL_Spine4", names["spine_05"]);
        Assert.Equal("SKEL_L_Forearm", names["lowerarm_l"]);
        Assert.Equal("SKEL_L_Toe0", names["ball_l"]);
        Assert.Equal("SKEL_L_Finger10", names["index_01_l"]);
        Assert.DoesNotContain("index_metacarpal_l", names.Keys);
        Assert.DoesNotContain("upperarm_twist_01_l", names.Keys);
        Assert.DoesNotContain("thigh_twist_01_r", names.Keys);
    }

    [Theory]
    [InlineData("J_Bip_L_UpperArm", "L", "upperArm")]
    [InlineData("J_Bip_C_Neck", null, "neck")]
    [InlineData("CC_Base_R_Forearm", "R", "forearm")]
    [InlineData("CC_Base_NeckTwist01", null, "neck")]
    [InlineData("lShldrBend", "L", "upperArm")]
    [InlineData("rShin", "R", "calf")]
    [InlineData("lThighTwist", "L", null)]
    [InlineData("Bip01 L Clavicle", "L", "clavicle")]
    [InlineData("Bip01 R Toe0", "R", "toe")]
    [InlineData("ValveBiped.Bip01_Head1", null, "head")]
    [InlineData("ValveBiped.Bip01_L_Calf", "L", "calf")]
    [InlineData("DEF-upper_arm.L", "L", "upperArm")]
    [InlineData("upper_armL", "L", "upperArm")]
    [InlineData("MCH-shin_ik.L", "L", null)]
    [InlineData("左腕", "L", "upperArm")]
    [InlineData("右ひざ", "R", "calf")]
    [InlineData("下半身", null, "hips")]
    [InlineData("SKEL_L_Thigh", "L", "thigh")]
    public void ClassifiesTheNamesOfEachProgram(string name, string? side, string? part)
    {
        var kind = Gta6BoneMap.Classify(name);
        Assert.Equal(part, kind.Part);
        if (part != null)
            Assert.Equal(side, kind.Side);
    }

    // Rigify names no hips, neck or head: a chain of spine bones, the one under the shoulders the chest.
    [Fact]
    public void RigifyNumberedSpineFindsHipsNeckAndHead()
    {
        static string Rigify(string part, string? side) => part switch
        {
            "hips" => "DEF-spine", "neck" => "DEF-spine.004", "head" => "DEF-spine.006",
            _ => $"DEF-{part switch { "clavicle" => "shoulder", "upperarm" => "upper_arm", "calf" => "shin", _ => part }}.{side}",
        };
        var list = Humanoid(Rigify, ["DEF-spine.001", "DEF-spine.002", "DEF-spine.003"]).ToList();
        int neck = list.FindIndex(b => b.Item1 == "DEF-spine.004");
        list.Insert(neck + 1, ("DEF-spine.005", "DEF-spine.004"));
        list[list.FindIndex(b => b.Item1 == "DEF-spine.006")] = ("DEF-spine.006", "DEF-spine.005");
        var bones = Skeleton([.. list]);
        var mapping = Gta6BoneMap.Map(bones);
        Assert.True(mapping.Usable, string.Join(", ", mapping.Missing));
        var names = Names(bones, mapping);
        Assert.Equal("SKEL_Pelvis", names["DEF-spine"]);
        Assert.Equal("SKEL_Neck_1", names["DEF-spine.004"]);
        Assert.Equal("SKEL_Head", names["DEF-spine.006"]);
        Assert.Equal("SKEL_Spine2", names["DEF-spine.003"]);
        Assert.Equal("SKEL_R_Calf", names["DEF-shin.R"]);
    }

    // Rigify's ORG- bones copy the DEF- ones' names but move no skin: the GTA V name goes to the bone that does.
    [Fact]
    public void BonesThatMoveTheSkinWinOverCopiesThatDont()
    {
        var bones = Skeleton(
        [
            ("ORG-hips", null), ("DEF-hips", null), ("ORG-neck", "ORG-hips"), ("DEF-neck", "DEF-hips"), ("ORG-head", "ORG-neck"), ("DEF-head", "DEF-neck"),
        ], "ORG-hips", "ORG-neck", "ORG-head");
        var names = Names(bones, Gta6BoneMap.Map(bones));
        Assert.Equal("SKEL_Pelvis", names["DEF-hips"]);
        Assert.Equal("SKEL_Head", names["DEF-head"]);
        Assert.DoesNotContain("ORG-hips", names.Keys);
    }

    [Fact]
    public void VrmRolesNameTheBones()
    {
        string Odd(string part, string? side) => $"bone_{part}_{side}";
        var bones = Skeleton(Humanoid(Odd, ["bone_spine_", "bone_chest_"]));
        var roles = new Dictionary<int, string>();
        foreach (var (name, role) in new[] { ("bone_hips_", "hips"), ("bone_neck_", "neck"), ("bone_head_", "head"), ("bone_upperarm_L", "leftUpperArm"),
            ("bone_forearm_L", "leftLowerArm"), ("bone_hand_L", "leftHand"), ("bone_upperarm_R", "rightUpperArm"), ("bone_forearm_R", "rightLowerArm"),
            ("bone_hand_R", "rightHand"), ("bone_thigh_L", "leftUpperLeg"), ("bone_calf_L", "leftLowerLeg"), ("bone_foot_L", "leftFoot"),
            ("bone_thigh_R", "rightUpperLeg"), ("bone_calf_R", "rightLowerLeg"), ("bone_foot_R", "rightFoot") })
            roles[bones.FindIndex(b => b.Name == name)] = role;
        var mapping = Gta6BoneMap.Map(bones, roles);
        Assert.True(mapping.Usable, string.Join(", ", mapping.Missing));
        Assert.Equal("SKEL_L_Forearm", Names(bones, mapping)["bone_forearm_L"]);
    }

    // A GTA V rig keeps its names; a GTA VI one's fingers (a palm joint more) go by their order.
    [Fact]
    public void GtaRigsKeepTheirNamesAndGta6FingersShiftByOne()
    {
        static string Gtav(string part, string? side)
        {
            var finger = System.Text.RegularExpressions.Regex.Match(part, @"^([a-z]+)(\d)$");
            if (finger.Success)
            {
                int f = Array.IndexOf(new[] { "thumb", "index", "middle", "ring", "pinky" }, finger.Groups[1].Value), j = finger.Groups[2].Value[0] - '0';
                return $"SKEL_{side}_Finger{f}{(f == 0 ? j - 1 : j)}";
            }
            return part switch
            {
                "hips" => "SKEL_Pelvis", "neck" => "SKEL_Neck0", "head" => "SKEL_Head", "upperarm" => $"SKEL_{side}_UpperArm", "toe" => $"SKEL_{side}_Toe0",
                _ => $"SKEL_{side}_{char.ToUpperInvariant(part[0])}{part[1..]}",
            };
        }
        var bones = Skeleton(Humanoid(Gtav, ["SKEL_Spine0", "SKEL_Spine1", "SKEL_Spine2", "SKEL_Spine3", "SKEL_Spine4", "SKEL_Spine5", "SKEL_Spine6"], palm: true));
        var mapping = Gta6BoneMap.Map(bones);
        Assert.True(mapping.Usable);
        var names = Names(bones, mapping);
        Assert.Equal("SKEL_Neck_1", names["SKEL_Neck0"]);
        Assert.Equal("SKEL_L_Finger10", names["SKEL_L_Finger11"]);
        Assert.Equal("SKEL_L_Finger12", names["SKEL_L_Finger13"]);
        Assert.DoesNotContain("SKEL_L_Finger10", names.Keys);
        Assert.DoesNotContain("SKEL_Spine3", names.Keys);
    }

    [Fact]
    public void ASkeletonWithoutLegsIsNotUsable()
    {
        var bones = Skeleton([("Hips", null), ("Spine", "Hips"), ("Neck", "Spine"), ("Head", "Neck"), ("LeftArm", "Spine"), ("LeftForeArm", "LeftArm"),
            ("LeftHand", "LeftForeArm"), ("RightArm", "Spine"), ("RightForeArm", "RightArm"), ("RightHand", "RightForeArm")]);
        var mapping = Gta6BoneMap.Map(bones);
        Assert.False(mapping.Usable);
        Assert.Contains("L.thigh", mapping.Missing);
        Assert.Contains("R.foot", mapping.Missing);
    }
}
