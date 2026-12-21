using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>An armature of an imported model: its bones and the roles a file declares for some (VRM), by bone name.</summary>
public sealed record Gta6RigArmature(string Name, IReadOnlyList<Gta6RigBone> Bones, IReadOnlyDictionary<string, string> Humanoid);

/// <summary>A mesh of an imported model: its vertices and triangles (<see cref="Gta6RigMesh"/>) and the armature that moves it (-1 for none).</summary>
public sealed record Gta6RigSceneMesh(Gta6RigMesh Mesh, int Armature);

/// <summary>An imported model as the porter's Blender import lists it: <c>&lt;stem&gt;_scene.json</c> and <c>.bin</c>.</summary>
public sealed record Gta6RigScene(IReadOnlyList<Gta6RigArmature> Armatures, IReadOnlyList<Gta6RigSceneMesh> Meshes);

/// <summary>
/// The skeleton step of a model file's import, between Blender's two runs: import_any.py lists the model
/// (<see cref="ReadScene"/>), this decides how it gets GTA V's skeleton and writes the plan (<c>&lt;stem&gt;_rig.json</c>,
/// <c>.bin</c>), and apply_rig.py carries it out. Its own skeleton's bones are renamed (<see cref="Gta6BoneMap"/>) when its
/// main bones are found, else it gets a new one (<see cref="Gta6AutoRig"/>), as <see cref="Gta6PortRigOptions"/> say.
/// </summary>
public static class Gta6ModelRigging
{
    public static string ScenePath(string stem) => stem + "_scene.json";
    public static string PlanPath(string stem) => stem + "_rig.json";

    public static Gta6RigScene ReadScene(string stem)
    {
        var root = JsonNode.Parse(File.ReadAllText(ScenePath(stem))) as JsonObject ?? throw new InvalidDataException($"{ScenePath(stem)} is not a JSON object.");
        var data = File.ReadAllBytes(stem + "_scene.bin");
        var armatures = new List<Gta6RigArmature>();
        foreach (var armature in (root["armatures"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var bones = (armature["bones"] as JsonArray ?? []).OfType<JsonObject>()
                .Select(b => new Gta6RigBone((string?)b["name"] ?? "", (int?)b["parent"] ?? -1, (double?)b["weight"] ?? 0)).ToList();
            var humanoid = (armature["humanoid"] as JsonObject ?? []).ToDictionary(p => p.Key, p => (string?)p.Value ?? "");
            armatures.Add(new Gta6RigArmature((string?)armature["name"] ?? "", bones, humanoid));
        }
        var meshes = new List<Gta6RigSceneMesh>();
        foreach (var mesh in (root["meshes"] as JsonArray ?? []).OfType<JsonObject>())
        {
            int offset = (int?)mesh["offset"] ?? 0, vertices = (int?)mesh["vertices"] ?? 0, triangles = (int?)mesh["triangles"] ?? 0;
            if (offset < 0 || offset + (vertices + triangles) * 12L > data.Length)
                throw new InvalidDataException($"{stem}_scene.bin is shorter than its list says.");
            var positions = new float[vertices * 3];
            var indices = new int[triangles * 3];
            Buffer.BlockCopy(data, offset, positions, 0, positions.Length * 4);
            Buffer.BlockCopy(data, offset + positions.Length * 4, indices, 0, indices.Length * 4);
            meshes.Add(new Gta6RigSceneMesh(new Gta6RigMesh((string?)mesh["name"] ?? "", positions, indices), (int?)mesh["armature"] ?? -1));
        }
        return new Gta6RigScene(armatures, meshes);
    }

    /// <summary>Decides how the model at <paramref name="stem"/> gets its skeleton and writes the plan for apply_rig.py; gives what it did, for the log.</summary>
    public static IReadOnlyList<string> Plan(string stem, Gta6PortRigOptions options)
    {
        var scene = ReadScene(stem);
        var log = new List<string>();
        var plan = new JsonObject();
        if (scene.Meshes.Count == 0)
            throw new InvalidDataException("The model has no meshes.");

        // The model's skeleton: of the armatures whose main bones are found, the one that moves the most vertices (a GTA V
        // ped's file has a whole skeleton for each part and a small one for its hair); with none of those, any.
        var moved = new long[scene.Armatures.Count];
        foreach (var mesh in scene.Meshes.Where(m => m.Armature >= 0 && m.Armature < moved.Length))
            moved[mesh.Armature] += mesh.Mesh.Positions.Length / 3;
        var mappings = scene.Armatures.Select(Map).ToList();
        int main = Enumerable.Range(0, moved.Length).OrderByDescending(a => mappings[a].Usable).ThenByDescending(a => moved[a]).DefaultIfEmpty(-1).First();
        bool rig = options.Mode switch
        {
            Gta6PortRigMode.Always => true,
            Gta6PortRigMode.Never => false,
            _ => main < 0 || !mappings[main].Usable,
        };
        if (!rig && main < 0)
            throw new InvalidDataException("The model has no skeleton, and making one is switched off (rig mode never).");

        if (!rig)
        {
            if (!mappings[main].Usable)
                log.Add($"Its skeleton lacks {Missing(mappings[main])}: it is kept as it is (rig mode never); those parts won't move.");
            var renames = new JsonObject();
            for (int a = 0; a < scene.Armatures.Count; a++)
            {
                if (a != main && !mappings[a].Usable)
                    continue;
                var names = new JsonObject();
                foreach (var (bone, name) in mappings[a].Names)
                    if (scene.Armatures[a].Bones[bone].Name != name)
                        names[scene.Armatures[a].Bones[bone].Name] = name;
                renames[scene.Armatures[a].Name] = names;
            }
            plan["mode"] = "rename";
            plan["main"] = scene.Armatures[main].Name;
            plan["renames"] = renames;
            int renamed = mappings[main].Names.Count(n => scene.Armatures[main].Bones[n.Key].Name != n.Value);
            log.Add($"Its own skeleton ({scene.Armatures[main].Name}, {scene.Armatures[main].Bones.Count} bones) is kept: " +
                (renamed == 0 ? "its main bones have GTA V's names already." : $"{renamed} bones take GTA V's names."));
        }
        else
        {
            if (main >= 0)
                log.Add(options.Mode == Gta6PortRigMode.Always ? "Its own skeleton is left out (rig mode always): it gets a new one."
                    : $"Its skeleton lacks {Missing(mappings[main])}: it gets a new one instead.");
            else
                log.Add("It has no skeleton: it gets a new one.");
            var markers = options.Markers?.ToDictionary(m => m.Key, m => m.Value is [var x, var y, var z] ? new Vector3(x, y, z)
                : throw new ArgumentException($"The marker {m.Key} needs three numbers, x, y and z."));
            var result = Gta6AutoRig.Rig([.. scene.Meshes.Select(m => m.Mesh)], options.Stiff, markers);
            WriteRig(stem, plan, scene, result);
            log.Add("Markers it used (x, y, z; give any of them in the rig options' markers to move it): " +
                string.Join(", ", result.Markers.Select(m => $"{m.Key} {m.Value.X:0.###} {m.Value.Y:0.###} {m.Value.Z:0.###}")));
        }
        File.WriteAllText(PlanPath(stem), plan.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return log;
    }

    static Gta6BoneMapping Map(Gta6RigArmature armature)
    {
        var humanoid = new Dictionary<int, string>();
        for (int i = 0; i < armature.Bones.Count; i++)
            if (armature.Humanoid.TryGetValue(armature.Bones[i].Name, out var role))
                humanoid[i] = role;
        return Gta6BoneMap.Map(armature.Bones, humanoid.Count > 0 ? humanoid : null);
    }

    static string Missing(Gta6BoneMapping mapping) => string.Join(", ", mapping.Missing);

    // The new skeleton in the plan, and each mesh's skin in <stem>_rig.bin: four bone indices (u16) and four weights (f32) a vertex.
    static void WriteRig(string stem, JsonObject plan, Gta6RigScene scene, Gta6AutoRigResult result)
    {
        plan["mode"] = "rig";
        plan["bones"] = new JsonArray([.. result.Bones.Select(b => (JsonNode)new JsonObject
        {
            ["name"] = b.Name,
            ["parent"] = b.Parent,
            ["head"] = new JsonArray(b.Head.X, b.Head.Y, b.Head.Z),
        })]);
        var meshes = new JsonArray();
        using var output = File.Create(stem + "_rig.bin");
        using var writer = new BinaryWriter(output);
        for (int m = 0; m < scene.Meshes.Count; m++)
        {
            var skin = result.Skins[m];
            meshes.Add(new JsonObject { ["name"] = scene.Meshes[m].Mesh.Name, ["offset"] = output.Position, ["vertices"] = skin.Bones.Length / 4 });
            foreach (ushort bone in skin.Bones)
                writer.Write(bone);
            foreach (float weight in skin.Weights)
                writer.Write(weight);
        }
        plan["meshes"] = meshes;
    }
}
