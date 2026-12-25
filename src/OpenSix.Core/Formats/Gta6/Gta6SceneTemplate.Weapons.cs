namespace OpenSix.Core.Formats.Gta6;

// Scenes with a weapon.
public sealed partial class Gta6SceneTemplate
{
    const string Pistol = "weapon_pistol_service", Rifle = "weapon_autorifle_carbine";

    static void ShootPistol(Gta6AnimationProject project, Gta6SceneAssets assets) => Shoot(project, assets, Pistol, "hold-pistol", "aim-pistol-2h", (30, 3, 14));

    static void ShootRifle(Gta6AnimationProject project, Gta6SceneAssets assets) => Shoot(project, assets, Rifle, "hold-rifle", "aim-rifle", (30, 3, null), (52, 4, null));

    // Raises a weapon that is held low, shoots, and lowers it again.
    static void Shoot(Gta6AnimationProject project, Gta6SceneAssets assets, string weapon, string low, string aiming, params (int From, int Shots, int? Every)[] bursts)
    {
        const int Raise = 8, Aimed = 20, Lower = 74, Lowered = 88;
        project.LastFrame = 100;
        var ped = project.Peds[0];
        foreach (var (pose, frame) in new[] { (low, 0), (low, Raise), (aiming, Aimed), (aiming, Lower), (low, Lowered) })
            Pose(project, ped, pose, frame, assets);
        var gun = new Gta6AnimationEdit { Op = Gta6EditKind.Add, What = Gta6SceneThing.Weapon, Model = weapon, On = ped.Name, Spot = RightHand }.Apply(project, assets).Who;
        new Gta6AnimationEdit { Op = Gta6EditKind.Hold, Who = ped.Name, Bone = LeftHand, On = gun, From = 0 }.Apply(project, assets);
        foreach (var (from, shots, every) in bursts)
            new Gta6AnimationEdit { Op = Gta6EditKind.Shoot, Who = gun, Frame = from, Times = shots, Every = every }.Apply(project, assets);
    }
}
