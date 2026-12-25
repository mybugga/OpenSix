using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

// What works on a whole ped at a time.
public sealed partial record Gta6AnimationEdit
{
    Gta6EditResult ApplyMirror(Gta6AnimationProject project, Gta6ScenePed ped, Gta6SceneAssets assets)
    {
        if (Frame is { } pose)
        {
            if (From != null || To != null)
                throw new ArgumentException("Give frame for one pose, or from and to for all from one frame to another.");
            Gta6Mirror.ApplyPose(project, ped, FrameOf(project, pose, "frame"), assets);
            return new Gta6EditResult($"swapped left and right in {ped.Name}'s pose at frame {pose}", ped.Name, null, pose);
        }
        var (from, to) = Range(project);
        Gta6Mirror.Apply(project, ped, from, to, assets);
        return new Gta6EditResult($"swapped {ped.Name}'s left and right" + (From == null && To == null ? "" : $" from frame {from} to {to}"), ped.Name, null, from);
    }

    Gta6EditResult ApplyLook(Gta6AnimationProject project, Gta6ScenePed ped, Gta6SceneAssets assets)
    {
        string wanted = LookAt ?? throw new ArgumentException("Say what to look at (lookAt): someone or something in the scene, a bone or part of it, or a point x,y,z.");
        var (from, to) = Range(project);
        Gta6Look look;
        if (wanted.Contains(','))
            look = new Gta6Look(from, to, null, null, ReadThree(wanted, "lookAt") + Gta6Scene.OnGround);
        else
        {
            var (part, spot) = FindSpot(project, wanted, assets);
            if (part == ped && (spot == null || Gta6HeadLook.Bones.Contains(spot)))
                throw new ArgumentException($"{ped.Name} can't look at their own head.");
            // Says so when there is no such spot.
            new Gta6Scene(project, assets).Middle(part, spot, from);
            look = new Gta6Look(from, to, part.Name, spot, Vector3.Zero);
        }
        ped.Look(look);
        return new Gta6EditResult($"{ped.Name} looks at {look.At} from frame {from} to {to}", ped.Name, Gta6HeadLook.Head, from);
    }

    // From the start on and to the end when it isn't said.
    (int From, int To) Range(Gta6AnimationProject project)
    {
        int from = FrameOf(project, From ?? 0, "from"), to = FrameOf(project, To ?? project.LastFrame, "to");
        return to >= from ? (from, to) : throw new ArgumentException($"Frame {to} comes before frame {from}.");
    }
}
