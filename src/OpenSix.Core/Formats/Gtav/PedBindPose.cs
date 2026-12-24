using System.Numerics;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>
/// The bind pose GTA V's human peds share: where each main bone stands in the ped's own space. The freemode men and women
/// and the three protagonists have the same main bones in the same places (measured on their skeletons), so a garment can
/// be placed on the body without the ped it was made for. A garment's own <c>.ydd</c> skeleton names only the bones it is
/// skinned to, hung straight from the root, so their places in it are not where they stand.
/// </summary>
public static class PedBindPose
{
    static readonly (string Name, ushort Tag, string Parent, Vector3 Position, Quaternion Rotation)[] Bones =
    [
        ("SKEL_ROOT", 0, "", new(0f, 0.0071f, -0.0187f), new(0f, 0f, 1f, 0f)),
        ("SKEL_Pelvis", 11816, "SKEL_ROOT", new(0f, 0.0071f, -0.0187f), new(-0.7071f, 0f, 0.7071f, 0f)),
        ("SKEL_L_Thigh", 58271, "SKEL_Pelvis", new(0.0961f, 0.0073f, -0.0922f), new(0.7339f, 0.0285f, -0.6787f, 0.0002f)),
        ("SKEL_L_Calf", 63931, "SKEL_L_Thigh", new(0.1274f, 0.0242f, -0.4972f), new(0.7331f, 0.0439f, -0.6786f, -0.014f)),
        ("SKEL_L_Foot", 14201, "SKEL_L_Calf", new(0.1585f, 0.0587f, -0.9075f), new(0.5804f, -0.4039f, -0.5641f, 0.4263f)),
        ("SKEL_L_Toe0", 2108, "SKEL_L_Foot", new(0.1645f, -0.0948f, -0.9577f), new(-0.5192f, 0.4801f, -0.5f, 0.5f)),
        ("SKEL_R_Thigh", 51826, "SKEL_Pelvis", new(-0.0961f, 0.0073f, -0.0922f), new(-0.6787f, 0.0002f, 0.7339f, 0.0285f)),
        ("SKEL_R_Calf", 36864, "SKEL_R_Thigh", new(-0.1274f, 0.0242f, -0.4972f), new(-0.6786f, -0.014f, 0.7331f, 0.0439f)),
        ("SKEL_R_Foot", 52301, "SKEL_R_Calf", new(-0.1585f, 0.0587f, -0.9075f), new(-0.5641f, 0.4263f, 0.5804f, -0.4039f)),
        ("SKEL_R_Toe0", 20781, "SKEL_R_Foot", new(-0.1645f, -0.0948f, -0.9577f), new(0.5f, -0.5f, 0.5192f, -0.4801f)),
        ("SKEL_Spine_Root", 57597, "SKEL_ROOT", new(0f, 0.0071f, -0.0187f), new(0.7071f, 0f, 0.7071f, 0f)),
        ("SKEL_Spine0", 23553, "SKEL_Spine_Root", new(0f, 0.0172f, 0f), new(0.7063f, 0.0337f, 0.7063f, 0.0337f)),
        ("SKEL_Spine1", 24816, "SKEL_Spine0", new(0f, 0.0252f, 0.0845f), new(0.7071f, 0.0023f, 0.7071f, 0.0023f)),
        ("SKEL_Spine2", 24817, "SKEL_Spine1", new(0f, 0.0258f, 0.1704f), new(0.7068f, 0.0191f, 0.7068f, 0.0191f)),
        ("SKEL_Spine3", 24818, "SKEL_Spine2", new(0f, 0.0319f, 0.2831f), new(0.7071f, -0.0044f, 0.7071f, -0.0044f)),
        ("SKEL_L_Clavicle", 64729, "SKEL_Spine3", new(0.0319f, -0.0072f, 0.5007f), new(0.9801f, 0.1566f, -0.1206f, -0.0193f)),
        ("SKEL_L_UpperArm", 45509, "SKEL_L_Clavicle", new(0.1996f, 0.0494f, 0.4588f), new(0.8787f, 0.0105f, -0.4773f, -0.0057f)),
        ("SKEL_L_Forearm", 61163, "SKEL_L_UpperArm", new(0.3488f, 0.056f, 0.2289f), new(0.8784f, -0.0242f, -0.4772f, 0.0131f)),
        ("SKEL_L_Hand", 18905, "SKEL_L_Forearm", new(0.4896f, 0.0418f, 0.0118f), new(0.8784f, -0.0242f, -0.4772f, 0.0131f)),
        ("SKEL_L_Finger00", 26610, "SKEL_L_Hand", new(0.5025f, 0.0176f, -0.0092f), new(0.7575f, -0.2194f, -0.5906f, 0.1711f)),
        ("SKEL_L_Finger01", 4089, "SKEL_L_Finger00", new(0.5141f, -0.0125f, -0.0554f), new(0.7891f, -0.1091f, -0.5988f, 0.0828f)),
        ("SKEL_L_Finger02", 4090, "SKEL_L_Finger01", new(0.5234f, -0.0222f, -0.0887f), new(0.8025f, -0.0174f, -0.5963f, 0.0129f)),
        ("SKEL_L_Finger10", 26611, "SKEL_L_Hand", new(0.5645f, 0.0068f, -0.0648f), new(0.6329f, 0.3175f, -0.4312f, 0.5592f)),
        ("SKEL_L_Finger11", 4169, "SKEL_L_Finger10", new(0.5846f, 0.003f, -0.1074f), new(-0.5135f, -0.4515f, 0.5683f, -0.4576f)),
        ("SKEL_L_Finger12", 4170, "SKEL_L_Finger11", new(0.5833f, 0.0016f, -0.1314f), new(-0.4392f, -0.5155f, 0.6276f, -0.3841f)),
        ("SKEL_L_Finger20", 26612, "SKEL_L_Hand", new(0.5664f, 0.0308f, -0.0647f), new(0.5553f, 0.4271f, -0.4377f, 0.5635f)),
        ("SKEL_L_Finger21", 4185, "SKEL_L_Finger20", new(0.5794f, 0.0298f, -0.1148f), new(-0.4455f, -0.5261f, 0.5491f, -0.4725f)),
        ("SKEL_L_Finger22", 4186, "SKEL_L_Finger21", new(0.5743f, 0.0282f, -0.1472f), new(-0.3056f, -0.6008f, 0.6377f, -0.3728f)),
        ("SKEL_L_Finger30", 26613, "SKEL_L_Hand", new(0.5558f, 0.0538f, -0.0657f), new(0.509f, 0.4859f, -0.3345f, 0.6268f)),
        ("SKEL_L_Finger31", 4137, "SKEL_L_Finger30", new(0.5693f, 0.0571f, -0.108f), new(0.372f, 0.5963f, -0.4821f, 0.5231f)),
        ("SKEL_L_Finger32", 4138, "SKEL_L_Finger31", new(0.5639f, 0.0552f, -0.1382f), new(0.2111f, 0.6751f, -0.573f, 0.4139f)),
        ("SKEL_L_Finger40", 26614, "SKEL_L_Hand", new(0.5402f, 0.0705f, -0.0692f), new(0.4962f, 0.4866f, -0.215f, 0.6861f)),
        ("SKEL_L_Finger41", 4153, "SKEL_L_Finger40", new(0.5568f, 0.0777f, -0.1029f), new(0.2911f, 0.6117f, -0.455f, 0.578f)),
        ("SKEL_L_Finger42", 4154, "SKEL_L_Finger41", new(0.5531f, 0.0738f, -0.1251f), new(0.2102f, 0.6431f, -0.5024f, 0.5383f)),
        ("SKEL_R_Clavicle", 10706, "SKEL_Spine3", new(-0.0319f, -0.0072f, 0.5007f), new(-0.1206f, -0.0193f, 0.9801f, 0.1566f)),
        ("SKEL_R_UpperArm", 40269, "SKEL_R_Clavicle", new(-0.1996f, 0.0494f, 0.4588f), new(-0.4773f, -0.0057f, 0.8786f, 0.0105f)),
        ("SKEL_R_Forearm", 28252, "SKEL_R_UpperArm", new(-0.3488f, 0.056f, 0.2289f), new(-0.4772f, 0.0131f, 0.8784f, -0.0242f)),
        ("SKEL_R_Hand", 57005, "SKEL_R_Forearm", new(-0.4896f, 0.0418f, 0.0118f), new(-0.4772f, 0.0131f, 0.8784f, -0.0242f)),
        ("SKEL_R_Finger00", 58866, "SKEL_R_Hand", new(-0.5025f, 0.0176f, -0.0092f), new(-0.5906f, 0.1711f, 0.7575f, -0.2194f)),
        ("SKEL_R_Finger01", 64016, "SKEL_R_Finger00", new(-0.5141f, -0.0125f, -0.0554f), new(-0.5988f, 0.0828f, 0.7891f, -0.1091f)),
        ("SKEL_R_Finger02", 64017, "SKEL_R_Finger01", new(-0.5234f, -0.0222f, -0.0887f), new(-0.5963f, 0.0129f, 0.8025f, -0.0174f)),
        ("SKEL_R_Finger10", 58867, "SKEL_R_Hand", new(-0.5645f, 0.0068f, -0.0648f), new(0.3175f, 0.6329f, -0.5592f, 0.4312f)),
        ("SKEL_R_Finger11", 64096, "SKEL_R_Finger10", new(-0.5846f, 0.003f, -0.1074f), new(0.4515f, 0.5135f, -0.4576f, 0.5683f)),
        ("SKEL_R_Finger12", 64097, "SKEL_R_Finger11", new(-0.5833f, 0.0016f, -0.1314f), new(0.5155f, 0.4392f, -0.3841f, 0.6276f)),
        ("SKEL_R_Finger20", 58868, "SKEL_R_Hand", new(-0.5664f, 0.0308f, -0.0647f), new(-0.4271f, -0.5553f, 0.5635f, -0.4377f)),
        ("SKEL_R_Finger21", 64112, "SKEL_R_Finger20", new(-0.5794f, 0.0298f, -0.1148f), new(0.5261f, 0.4455f, -0.4725f, 0.5491f)),
        ("SKEL_R_Finger22", 64113, "SKEL_R_Finger21", new(-0.5743f, 0.0282f, -0.1472f), new(0.6008f, 0.3056f, -0.3728f, 0.6377f)),
        ("SKEL_R_Finger30", 58869, "SKEL_R_Hand", new(-0.5558f, 0.0538f, -0.0657f), new(-0.4859f, -0.509f, 0.6268f, -0.3345f)),
        ("SKEL_R_Finger31", 64064, "SKEL_R_Finger30", new(-0.5693f, 0.0571f, -0.108f), new(0.5963f, 0.372f, -0.5231f, 0.4821f)),
        ("SKEL_R_Finger32", 64065, "SKEL_R_Finger31", new(-0.5639f, 0.0552f, -0.1382f), new(0.6751f, 0.2111f, -0.4139f, 0.573f)),
        ("SKEL_R_Finger40", 58870, "SKEL_R_Hand", new(-0.5402f, 0.0705f, -0.0692f), new(-0.4866f, -0.4962f, 0.6861f, -0.215f)),
        ("SKEL_R_Finger41", 64080, "SKEL_R_Finger40", new(-0.5568f, 0.0777f, -0.1029f), new(0.6117f, 0.2911f, -0.578f, 0.455f)),
        ("SKEL_R_Finger42", 64081, "SKEL_R_Finger41", new(-0.5531f, 0.0738f, -0.1251f), new(0.6431f, 0.2102f, -0.5383f, 0.5024f)),
        ("SKEL_Neck_1", 39317, "SKEL_Spine3", new(0f, 0.0288f, 0.5316f), new(0.7024f, -0.0815f, 0.7024f, -0.0815f)),
        ("SKEL_Head", 31086, "SKEL_Neck_1", new(0f, 0.0029f, 0.6417f), new(0.7071f, 0.0031f, 0.7071f, 0.0031f)),
    ];

    // The other bones of the freemode peds but their faces' (rolls, bulges, targets), which clothes are skinned to as well.
    static readonly (string Name, ushort Tag, string Parent, Vector3 Position, Quaternion Rotation)[] Helpers =
    [
        ("IK_L_Foot", 65245, "SKEL_L_Foot", new(0.1615f, -0.0181f, -1f), new(0f, 0f, 0f, 1f)),
        ("PH_L_Foot", 57717, "SKEL_L_Foot", new(0.1615f, -0.0181f, -1f), new(0f, 0f, 0f, 1f)),
        ("EO_L_Foot", 64157, "SKEL_L_Foot", new(0.1585f, 0.0587f, -0.9075f), new(0.6827f, -0.2077f, -0.6677f, 0.2123f)),
        ("EO_L_Toe", 60734, "EO_L_Foot", new(0.1622f, -0.0354f, -1.0442f), new(-0.501f, 0.5047f, -0.4992f, 0.495f)),
        ("MH_L_CalfBack", 4115, "SKEL_L_Calf", new(0.1282f, 0.1257f, -0.5571f), new(0.7339f, 0.0285f, -0.6787f, 0.0002f)),
        ("MH_L_Knee", 46078, "SKEL_L_Thigh", new(0.1269f, 0.024f, -0.4907f), new(0.7339f, 0.0285f, -0.6787f, 0.0002f)),
        ("SM_L_Skirt", 50201, "SKEL_L_Thigh", new(0.1889f, 0.0038f, -0.1137f), new(0.7339f, 0.0285f, -0.6787f, 0.0002f)),
        ("MH_L_ThighBack", 24589, "SKEL_L_Thigh", new(0.1185f, 0.1205f, -0.4321f), new(0.7339f, 0.0285f, -0.6787f, 0.0002f)),
        ("IK_R_Foot", 35502, "SKEL_R_Foot", new(-0.1615f, -0.0181f, -1f), new(0f, 0f, 0f, 1f)),
        ("PH_R_Foot", 24806, "SKEL_R_Foot", new(-0.1615f, -0.0181f, -1f), new(0f, 0f, 0f, 1f)),
        ("EO_R_Foot", 34414, "SKEL_R_Foot", new(-0.1585f, 0.0587f, -0.9075f), new(-0.668f, 0.2112f, 0.683f, -0.2066f)),
        ("EO_R_Toe", 62948, "EO_R_Foot", new(-0.1622f, -0.0351f, -1.0446f), new(-0.5044f, 0.5299f, -0.4933f, 0.4705f)),
        ("MH_R_CalfBack", 45075, "SKEL_R_Calf", new(-0.1278f, 0.1281f, -0.5528f), new(-0.6786f, -0.014f, 0.7331f, 0.0439f)),
        ("MH_R_Knee", 16335, "SKEL_R_Thigh", new(-0.1269f, 0.024f, -0.4907f), new(-0.6787f, 0.0002f, 0.7339f, 0.0285f)),
        ("SM_R_Skirt", 30482, "SKEL_R_Thigh", new(-0.1889f, 0.0038f, -0.1137f), new(-0.6787f, 0.0002f, 0.7339f, 0.0285f)),
        ("MH_R_ThighBack", 20899, "SKEL_R_Thigh", new(-0.1185f, 0.1205f, -0.4321f), new(-0.6787f, 0.0002f, 0.7339f, 0.0285f)),
        ("RB_L_ThighRoll", 23639, "SKEL_Pelvis", new(0.0961f, 0.0073f, -0.0922f), new(0.7339f, 0.0285f, -0.6787f, 0.0002f)),
        ("RB_R_ThighRoll", 6442, "SKEL_Pelvis", new(-0.0961f, 0.0073f, -0.0922f), new(-0.6787f, 0.0002f, 0.7339f, 0.0285f)),
        ("SM_M_BackSkirtRoll", 3515, "SKEL_Pelvis", new(0f, 0.109f, -0.0236f), new(-0.7071f, 0f, 0.7071f, 0f)),
        ("SM_L_BackSkirtRoll", 16562, "SM_M_BackSkirtRoll", new(0.0961f, 0.109f, -0.0236f), new(0.7339f, 0.0285f, -0.6787f, 0.0002f)),
        ("SM_R_BackSkirtRoll", 49473, "SM_M_BackSkirtRoll", new(-0.0961f, 0.109f, -0.0236f), new(-0.6787f, 0.0002f, 0.7339f, 0.0285f)),
        ("SM_M_FrontSkirtRoll", 52667, "SKEL_Pelvis", new(0f, -0.1114f, 0.0011f), new(-0.7071f, 0f, 0.7071f, 0f)),
        ("SM_L_FrontSkirtRoll", 39785, "SM_M_FrontSkirtRoll", new(0.0961f, -0.1114f, 0.0011f), new(0.7339f, 0.0285f, -0.6787f, 0.0002f)),
        ("SM_R_FrontSkirtRoll", 34545, "SM_M_FrontSkirtRoll", new(-0.0961f, -0.1114f, 0.0011f), new(-0.6787f, 0.0002f, 0.7339f, 0.0285f)),
        ("MH_L_Finger00", 35939, "SKEL_L_Finger01", new(0.521f, -0.0145f, -0.0798f), new(0.7891f, -0.1091f, -0.5988f, 0.0828f)),
        ("MH_L_FingerBulge00", 24504, "SKEL_L_Finger00", new(0.5102f, 0.0154f, -0.0578f), new(0.7575f, -0.2194f, -0.5906f, 0.1711f)),
        ("MH_L_Finger10", 35923, "SKEL_L_Finger10", new(0.5692f, 0.006f, -0.0978f), new(0.6329f, 0.3175f, -0.4312f, 0.5592f)),
        ("PH_L_Hand", 60309, "SKEL_L_Hand", new(0.5192f, 0.0388f, -0.0338f), new(0.8784f, -0.0242f, -0.4772f, 0.0131f)),
        ("IK_L_Hand", 36029, "SKEL_L_Hand", new(0.5192f, 0.0388f, -0.0338f), new(0.8784f, -0.0242f, -0.4772f, 0.0131f)),
        ("MH_L_FingerTop00", 41540, "SKEL_L_Hand", new(0.5395f, -0.0047f, -0.0481f), new(0.7448f, 0.0137f, -0.5957f, 0.3003f)),
        ("MH_L_HandSide", 51082, "SKEL_L_Hand", new(0.5084f, 0.0725f, -0.039f), new(0.4962f, 0.4866f, -0.215f, 0.6861f)),
        ("RB_L_ForeArmRoll", 61007, "SKEL_L_Forearm", new(0.4192f, 0.0489f, 0.1203f), new(0.8784f, -0.0242f, -0.4772f, 0.0131f)),
        ("RB_L_ArmRoll", 5232, "SKEL_L_UpperArm", new(0.1996f, 0.0494f, 0.4588f), new(0.8787f, 0.0105f, -0.4773f, -0.0057f)),
        ("MH_L_Elbow", 22711, "SKEL_L_UpperArm", new(0.3492f, 0.056f, 0.2282f), new(0.8787f, 0.0105f, -0.4773f, -0.0057f)),
        ("MH_R_Finger00", 11363, "SKEL_R_Finger01", new(-0.521f, -0.0145f, -0.0798f), new(-0.5988f, 0.0828f, 0.7891f, -0.1091f)),
        ("MH_R_FingerBulge00", 27064, "SKEL_R_Finger00", new(-0.5102f, 0.0154f, -0.0578f), new(-0.5906f, 0.1711f, 0.7575f, -0.2194f)),
        ("MH_R_Finger10", 11347, "SKEL_R_Finger10", new(-0.5692f, 0.006f, -0.0978f), new(0.3175f, 0.6329f, -0.5592f, 0.4312f)),
        ("PH_R_Hand", 28422, "SKEL_R_Hand", new(-0.5192f, 0.0388f, -0.0338f), new(-0.4772f, 0.0131f, 0.8784f, -0.0242f)),
        ("IK_R_Hand", 6286, "SKEL_R_Hand", new(-0.5192f, 0.0388f, -0.0338f), new(-0.4772f, 0.0131f, 0.8784f, -0.0242f)),
        ("MH_R_FingerTop00", 61259, "SKEL_R_Hand", new(-0.5395f, -0.0047f, -0.0481f), new(-0.5957f, 0.3003f, 0.7448f, 0.0137f)),
        ("MH_R_HandSide", 26875, "SKEL_R_Hand", new(-0.5084f, 0.0725f, -0.039f), new(-0.4866f, -0.4962f, 0.6861f, -0.215f)),
        ("RB_R_ForeArmRoll", 43810, "SKEL_R_Forearm", new(-0.4192f, 0.0489f, 0.1203f), new(-0.4772f, 0.0131f, 0.8784f, -0.0242f)),
        ("RB_R_ArmRoll", 37119, "SKEL_R_UpperArm", new(-0.1996f, 0.0494f, 0.4588f), new(-0.4773f, -0.0057f, 0.8787f, 0.0105f)),
        ("MH_R_Elbow", 2992, "SKEL_R_UpperArm", new(-0.3492f, 0.056f, 0.2282f), new(-0.4773f, -0.0057f, 0.8787f, 0.0105f)),
        ("IK_Head", 12844, "SKEL_Head", new(0f, 0.0029f, 0.6417f), new(0.7071f, 0.0031f, 0.7071f, 0.0031f)),
        ("MH_Hair_Scale", 50788, "SKEL_Head", new(0f, 0.0037f, 0.7347f), new(0.7071f, 0.0031f, 0.7071f, 0.0031f)),
        ("MH_Hair_Crown", 5749, "SKEL_Head", new(0f, 0.0037f, 0.7347f), new(0.7071f, 0.0031f, 0.7071f, 0.0031f)),
        ("FACIAL_facialRoot", 65068, "SKEL_Head", new(0f, 0.0029f, 0.6417f), new(0.7071f, 0.0031f, 0.7071f, 0.0031f)),
        ("RB_Neck_1", 35731, "SKEL_Neck_1", new(0f, 0.0159f, 0.5866f), new(0.7024f, -0.0815f, 0.7024f, -0.0815f)),
        ("SPR_L_Breast", 64654, "SKEL_Spine3", new(0.0945f, -0.1548f, 0.2806f), new(-0.0086f, 0f, 0f, 1f)),
        ("SPR_R_Breast", 34911, "SKEL_Spine3", new(-0.0945f, -0.1548f, 0.2806f), new(-0.0086f, 0f, 0f, 1f)),
        ("IK_Root", 56604, "SKEL_ROOT", new(0f, 0.0071f, -0.0187f), new(0f, 0f, 1f, 0f)),
    ];

    // The bones of mp_m_freemode_01 and mp_f_freemode_01 in the order of their skeletons, the same for both but for
    // the names of the face's, which stand in the head here. A garment without a skeleton of its own numbers its bones by it.
    const string FacePrefix = "FACIAL_";
    static readonly string[] FreemodeOrder =
    [
        "SKEL_ROOT", "SKEL_Pelvis", "SKEL_L_Thigh", "SKEL_L_Calf", "SKEL_L_Foot", "SKEL_L_Toe0", "IK_L_Foot", "PH_L_Foot", "EO_L_Foot", "EO_L_Toe",
        "MH_L_CalfBack", "MH_L_Knee", "SM_L_Skirt", "MH_L_ThighBack", "SKEL_R_Thigh", "SKEL_R_Calf", "SKEL_R_Foot", "SKEL_R_Toe0", "IK_R_Foot",
        "PH_R_Foot", "EO_R_Foot", "EO_R_Toe", "MH_R_CalfBack", "MH_R_Knee", "SM_R_Skirt", "MH_R_ThighBack", "RB_L_ThighRoll", "RB_R_ThighRoll",
        "SM_M_BackSkirtRoll", "SM_L_BackSkirtRoll", "SM_R_BackSkirtRoll", "SM_M_FrontSkirtRoll", "SM_L_FrontSkirtRoll", "SM_R_FrontSkirtRoll",
        "SKEL_Spine_Root", "SKEL_Spine0", "SKEL_Spine1", "SKEL_Spine2", "SKEL_Spine3", "SKEL_L_Clavicle", "SKEL_L_UpperArm", "SKEL_L_Forearm",
        "SKEL_L_Hand", "SKEL_L_Finger00", "SKEL_L_Finger01", "SKEL_L_Finger02", "MH_L_Finger00", "MH_L_FingerBulge00", "SKEL_L_Finger10",
        "SKEL_L_Finger11", "SKEL_L_Finger12", "MH_L_Finger10", "SKEL_L_Finger20", "SKEL_L_Finger21", "SKEL_L_Finger22", "SKEL_L_Finger30",
        "SKEL_L_Finger31", "SKEL_L_Finger32", "SKEL_L_Finger40", "SKEL_L_Finger41", "SKEL_L_Finger42", "PH_L_Hand", "IK_L_Hand", "MH_L_FingerTop00",
        "MH_L_HandSide", "RB_L_ForeArmRoll", "RB_L_ArmRoll", "MH_L_Elbow", "SKEL_R_Clavicle", "SKEL_R_UpperArm", "SKEL_R_Forearm", "SKEL_R_Hand",
        "SKEL_R_Finger00", "SKEL_R_Finger01", "SKEL_R_Finger02", "MH_R_Finger00", "MH_R_FingerBulge00", "SKEL_R_Finger10", "SKEL_R_Finger11",
        "SKEL_R_Finger12", "MH_R_Finger10", "SKEL_R_Finger20", "SKEL_R_Finger21", "SKEL_R_Finger22", "SKEL_R_Finger30", "SKEL_R_Finger31",
        "SKEL_R_Finger32", "SKEL_R_Finger40", "SKEL_R_Finger41", "SKEL_R_Finger42", "PH_R_Hand", "IK_R_Hand", "MH_R_FingerTop00", "MH_R_HandSide",
        "RB_R_ForeArmRoll", "RB_R_ArmRoll", "MH_R_Elbow", "SKEL_Neck_1", "SKEL_Head", "IK_Head", "MH_Hair_Scale", "MH_Hair_Crown",
        "FACIAL_facialRoot",
        .. Enumerable.Range(0, 21).Select(i => $"{FacePrefix}{i}"),
        "RB_Neck_1", "SPR_L_Breast", "SPR_R_Breast", "IK_Root",
    ];

    /// <summary>
    /// The full bind pose behind a garment's own skeleton: its bones first and in their order (its vertices refer to them by
    /// index), the main ones in their places, then the main bones it leaves out. With none, the freemode peds' skeleton,
    /// which a garment made for them refers to by index. A mod can bring a ped with a skeleton of its own
    /// (<paramref name="ped"/>): a garment without one is numbered by it, and when that ped is modelled in another pose
    /// (<see cref="HasOwnPose"/>) the bones stand where it has them.
    /// </summary>
    public static Skeleton Complete(Skeleton? own, Skeleton? ped = null)
    {
        var result = new Skeleton();
        if (own is not { Bones.Count: > 0 } && ped is { Bones.Count: > 0 })
        {
            foreach (var bone in ped.Bones)
                result.Bones.Add(bone with { });
            AddMissing(result);
            return result;
        }
        var posed = ped != null && HasOwnPose(ped) ? ped : null;
        if (own is not { Bones.Count: > 0 })
        {
            foreach (string bone in FreemodeOrder)
            {
                var (name, tag, parent, position, rotation) = Bones.Concat(Helpers).FirstOrDefault(b => b.Name == bone);
                if (name == null)
                    (name, parent, position, rotation) = (bone, "SKEL_Head", Of("SKEL_Head").Translation, Quaternion.Identity);
                var place = Place(position, rotation);
                result.Bones.Add(new Bone(name, tag, result.Bones.FindIndex(b => b.Name == parent), place) { Global = place });
            }
            return result;
        }
        foreach (var bone in own.Bones)
        {
            // By its name first: exporters renumber tags more often than they rename bones.
            var known = Bones.FirstOrDefault(b => string.Equals(b.Name, bone.Name, StringComparison.OrdinalIgnoreCase));
            if (known.Name == null)
                known = Bones.FirstOrDefault(b => b.Tag == bone.Tag && bone.Name.Length == 0);
            var added = known.Name == null ? bone with { } : bone with { Name = known.Name };
            var parent = bone.Parent >= 0 && bone.Parent < result.Bones.Count ? result.Bones[bone.Parent].Global : Matrix4x4.Identity;
            added.Global = posed?.FindByName(added.Name)?.Global ?? (known.Name == null ? bone.Local * parent : Place(known.Position, known.Rotation));
            result.Bones.Add(added);
        }
        AddMissing(result, posed);
        return result;
    }

    // The main bones a skeleton leaves out: where the ped has them, else as far from their parent as in the bind pose.
    static void AddMissing(Skeleton skeleton, Skeleton? posed = null)
    {
        foreach (var (name, tag, parent, position, rotation) in Bones)
        {
            if (skeleton.FindByName(name) != null)
                continue;
            int above = skeleton.Bones.FindIndex(b => string.Equals(b.Name, parent, StringComparison.OrdinalIgnoreCase));
            var place = posed?.FindByName(name)?.Global ?? Place(position, rotation);
            if (above >= 0 && posed == null && Find(parent) is { } usual && Matrix4x4.Invert(usual, out var back) && Apart(skeleton.Bones[above].Global, usual))
                place = place * back * skeleton.Bones[above].Global;
            skeleton.Bones.Add(new Bone(name, tag, above, place) { Global = place });
        }
    }

    /// <summary>
    /// Whether a ped's skeleton stands otherwise than GTA V's own: some add-on peds are modelled in the middle of a movement,
    /// or on a smaller body.
    /// </summary>
    public static bool HasOwnPose(Skeleton ped) => Bones.Any(b => ped.FindByName(b.Name) is { } bone && Apart(bone.Global, Place(b.Position, b.Rotation)));

    static bool Apart(Matrix4x4 a, Matrix4x4 b) => Vector3.Distance(a.Translation, b.Translation) > 0.02f;

    /// <summary>A main bone's place in the bind pose; null for any other bone.</summary>
    public static Matrix4x4? Find(string name)
    {
        var bone = Bones.FirstOrDefault(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));
        return bone.Name == null ? null : Place(bone.Position, bone.Rotation);
    }

    /// <summary>A main bone's place in the bind pose.</summary>
    public static Matrix4x4 Of(string name) => Bones.First(b => b.Name == name) is var bone ? Place(bone.Position, bone.Rotation) : default;

    static Matrix4x4 Place(Vector3 position, Quaternion rotation) =>
        Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation)) * Matrix4x4.CreateTranslation(position);
}
