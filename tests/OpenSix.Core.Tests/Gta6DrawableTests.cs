using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public class Gta6DrawableTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6ModelsFactAttribute : FactAttribute
    {
        public Gta6ModelsFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "levels.rpf")) || !File.Exists(Path.Combine(Gta6Folder, "packs.rpf")) ||
                !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    static Rpf9Keys? keys;
    static Rpf9Keys Keys => keys ??= Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;

    // Entries are found by the hash of their path, so the tests don't need the user's name list. Paths are hashed without
    // their extension, so a nested archive and the .psin manifest beside it share one; the archive is the one wanted. Ped
    // parts share theirs with a metadata resource, so a drawable comes first.
    static Rpf9Entry Find(Rpf9Archive archive, string path) =>
        archive.Entries.Where(entry => entry.NameHash == Rpf9Names.Hash(path)).OrderByDescending(entry => entry.IsArchive || entry.IsResource)
            .ThenByDescending(entry => entry.IsResource && Gta6DrawableFile.IsDrawableKind(entry.Flags)).First();

    static Gta6DrawableFile Load(string archiveFile, string nestedArchive, string entryName)
    {
        using var top = Rpf9Archive.Open(Path.Combine(Gta6Folder, archiveFile), Keys);
        using var nested = top.OpenNested(Find(top, nestedArchive));
        var entry = Find(nested, entryName);
        Assert.True(entry.IsResource && Gta6DrawableFile.IsDrawableKind(entry.Flags));
        return Gta6DrawableFile.Load(nested.Extract(entry), entry.ResourceFlags!.Value, entry.Flags);
    }

    // The name column follows the table's index list, not the record order: in an archive of resources and one plain
    // file, the file's name comes after the resources'. Read in record order, every model got the next one's name.
    [Gta6ModelsFact]
    public void NamesEachModelAfterTheDrawableItHolds()
    {
        using var top = Rpf9Archive.Open(Path.Combine(Gta6Folder, "levels.rpf"), Keys);
        using var cars = top.OpenNested(Find(top, "levels/americas/vehicles/vehicles_cars_luxury"));
        Assert.False(Find(cars, "vehicles_cars_luxury").IsResource);
        foreach (string name in (string[])["jubilee", "jubilee_bonnet_01", "jubilee_bonnet_01_hi", "jubilee_hi"])
        {
            var entry = Find(cars, name);
            var file = Gta6DrawableFile.Load(cars.Extract(entry), entry.ResourceFlags!.Value, entry.Flags);
            Assert.Equal(name, file.Drawables[0].Name);
        }
    }

    // Every vertex lies in its geometry's bounding box (the decoded fixed-point positions agree with the stored boxes), every
    // index addresses a vertex, and normals are unit length.
    static void AssertGeometry(Gta6Drawable drawable)
    {
        for (int lod = 0; lod < drawable.Model.Lods.Length; lod++)
        {
            Assert.Equal(drawable.Model.Lods[lod].Count, drawable.GeometryBounds[lod].Count);
            for (int i = 0; i < drawable.Model.Lods[lod].Count; i++)
            {
                var geometry = drawable.Model.Lods[lod][i];
                var (minimum, maximum) = drawable.GeometryBounds[lod][i];
                var tolerance = (maximum - minimum) * 0.01f + new Vector3(1e-3f);
                Assert.True(geometry.LayoutMatchesStride());
                Assert.True(geometry.Indices.Length > 0 && geometry.Indices.Length % 3 == 0);
                Assert.All(geometry.Indices, index => Assert.True(index < geometry.VertexCount));
                Assert.All(geometry.Positions(), position => Assert.True(
                    Vector3.Min(position, minimum - tolerance) == minimum - tolerance &&
                    Vector3.Max(position, maximum + tolerance) == maximum + tolerance, $"{position} is outside {minimum} to {maximum}"));
                if (geometry.Normals() is { } normals)
                    Assert.All(normals, normal => Assert.Equal(1, normal.Length(), 1e-3));
            }
        }
    }

    [Gta6ModelsFact]
    public void ReadsAPropWithItsBoneAndMeshlets()
    {
        var file = Load("levels.rpf", "levels/americas/props/tools/am_tools", "prop_am_tool_rasp_01c");
        var drawable = Assert.Single(file.Drawables);
        Assert.Empty(file.Issues);
        Assert.Equal("prop_am_tool_rasp_01c", drawable.Name);
        var bone = Assert.Single(drawable.Skeleton!.Bones);
        Assert.Equal(("Prop_Am_Tool_Rasp_01c", 0x08DF44ACu, -1), (bone.Name, bone.Id, bone.Parent));

        // Two LODs of one geometry each: 121 vertices and 126 triangles, then 77 and 62.
        var model = drawable.Model;
        Assert.Equal(new[] { (121, 126), (77, 62) }, model.Lods.Where(lod => lod.Count > 0)
            .Select(lod => (Assert.Single(lod).VertexCount, lod[0].Indices.Length / 3)));
        AssertGeometry(drawable);
        Assert.NotNull(model.Lods[0][0].TexCoords());

        // The shader is STANDARD; its DiffuseTex names the texture by hash only.
        var shader = Assert.Single(drawable.Shaders);
        Assert.Equal(GtaHash.Joaat("STANDARD"), shader.NameHash);
        Assert.Equal(0x8727E864u, shader.Textures[Gta6Shader.DiffuseTexture]);
        Assert.Equal("0x8727E864", Assert.Single(model.Shaders).DiffuseTexture);
    }

    [Gta6ModelsFact]
    public void ReadsAVehicleFragmentWithItsSkeleton()
    {
        var file = Load("levels.rpf", "levels/americas/vehicles/vehicles_cars_hyper", "zorrusso_hi");
        Assert.Equal(Gta6DrawableFile.FragmentKind, file.Kind);
        Assert.Empty(file.Issues);
        var drawable = Assert.Single(file.Drawables);
        Assert.Equal("zorrusso_hi", drawable.Name);

        var skeleton = drawable.Skeleton!;
        Assert.Equal(320, skeleton.Bones.Count);
        Assert.Equal("chassis", skeleton.Bones[0].Name);
        Assert.All(skeleton.Bones, bone =>
        {
            Assert.Equal(GtaHash.Joaat(bone.Name), bone.Id);
            Assert.True(bone.Parent < bone.Index);
        });
        // Clip dictionaries address bones by these ids.
        var names = file.BoneNames();
        Assert.Equal(320, names.Count);
        Assert.Equal("chassis", names[GtaHash.Joaat("chassis")]);
        Assert.Equal(skeleton.Bones.Select(bone => bone.Tag), drawable.Model.Skeleton!.Bones.Select(bone => bone.Tag));

        // The body is skinned to the skeleton in its bind pose: 31 geometries, 172,735 triangles.
        Assert.Equal(31, drawable.Model.Lods[0].Count);
        Assert.Equal(172_735, drawable.Model.Lods[0].Sum(geometry => geometry.Indices.Length / 3));
        Assert.Equal(21, drawable.Model.Shaders.Count);
        AssertGeometry(drawable);
    }

    [Gta6ModelsFact]
    public void ReadsPedDrawableDictionaries()
    {
        var hand = Load("packs.rpf", "packs/base/models/metapeds_hand", "hand_mk1_000_nude_cull");
        Assert.Equal(Gta6DrawableFile.DictionaryKind, hand.Kind);
        var drawable = Assert.Single(hand.Drawables);
        Assert.Equal(("hand_mk1_000_nude_cull", GtaHash.Joaat("hand_mk1_000_nude_cull")), (drawable.Name, drawable.DictionaryHash));
        Assert.Null(drawable.Skeleton);
        Assert.Equal(new[] { 4758, 1900 }, drawable.Model.Lods.Where(lod => lod.Count > 0).Select(lod => Assert.Single(lod).Indices.Length / 3));
        AssertGeometry(drawable);

        // Clothing carries its own garment bones.
        var overalls = Assert.Single(Load("packs.rpf", "packs/base/models/metapeds_f", "fullbodyoveralls_mr1_001_regular_ws00_full").Drawables);
        Assert.Equal(16, overalls.Skeleton!.Bones.Count);
        Assert.All(overalls.Skeleton.Bones, bone => Assert.StartsWith("GM_", bone.Name));
        AssertGeometry(overalls);
    }

    // Fraction of LOD 0's vertices whose normal is within 60 degrees of the sum of their triangles' face normals, and the
    // number of triangles that face away from the sum of their vertices' normals.
    static (double Agreeing, int Reversed) NormalAgreement(Gta6Drawable drawable)
    {
        int vertices = 0, agreeing = 0, reversed = 0;
        foreach (var geometry in drawable.Model.Lods[0])
        {
            if (geometry.Normals() is not { } normals)
                continue;
            var positions = geometry.Positions();
            var faces = new Vector3[positions.Length];
            for (int i = 0; i < geometry.Indices.Length; i += 3)
            {
                int a = geometry.Indices[i], b = geometry.Indices[i + 1], c = geometry.Indices[i + 2];
                var face = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
                faces[a] += face;
                faces[b] += face;
                faces[c] += face;
                if (Vector3.Dot(face, normals[a] + normals[b] + normals[c]) < 0)
                    reversed++;
            }
            for (int i = 0; i < positions.Length; i++)
            {
                if (faces[i].LengthSquared() == 0)
                    continue;
                vertices++;
                if (Vector3.Dot(Vector3.Normalize(faces[i]), normals[i]) > 0.5f)
                    agreeing++;
            }
        }
        return ((double)agreeing / vertices, reversed);
    }

    // Packed normals come in two layouts, picked by bit 31: 10-bit octahedral x and y, or 8-bit x and y followed by a 7:7
    // octahedral tangent. Half of a ped head's vertices use the second; read as the first, a quarter of the head's normals
    // pointed away from its surface. Cars use it on a few hundred vertices.
    [Gta6ModelsFact]
    public void ReadsNormalsInBothPackedLayouts()
    {
        var head = Assert.Single(Load("packs.rpf", "packs/base/models/metapeds_animals", "a_head_base_fb1_cau_000_m_full").Drawables);
        var geometry = Assert.Single(head.Model.Lods[0]);
        Assert.Equal((2958, 3362), (geometry.VertexCount, geometry.Indices.Length / 3));
        var (agreeing, reversed) = NormalAgreement(head);
        Assert.True(agreeing > 0.95, $"{agreeing:P1} of the head's normals agree with its faces");
        Assert.True(reversed < 10, $"{reversed} of the head's triangles face against their normals");

        var car = Load("levels.rpf", "levels/americas/vehicles/vehicles_cars_luxury", "jubilee_hi").Drawables[0];
        (agreeing, _) = NormalAgreement(car);
        Assert.True(agreeing > 0.95, $"{agreeing:P1} of the car's normals agree with its faces");
    }

    [Gta6ModelsFact]
    public void ReadsTheDrawablesOfArchivesAcrossTheGame()
    {
        int archives = 0, drawables = 0, skeletons = 0;
        long triangles = 0;
        var kinds = new HashSet<uint>();
        foreach (string archiveFile in (string[])["levels.rpf", "packs.rpf", "data.rpf"])
        {
            using var top = Rpf9Archive.Open(Path.Combine(Gta6Folder, archiveFile), Keys);
            // Every 40th nested archive, and up to 12 drawables spread over each.
            foreach (var nestedEntry in top.Entries.Where(entry => entry.IsArchive).Where((_, index) => index % 40 == 0))
            {
                using var nested = top.OpenNested(nestedEntry);
                var entries = nested.Entries.Where(entry => entry.IsResource && Gta6DrawableFile.IsDrawableKind(entry.Flags)).ToArray();
                if (entries.Length == 0)
                    continue;
                archives++;
                foreach (var entry in entries.Where((_, index) => index % Math.Max(1, entries.Length / 12) == 0).Take(12))
                {
                    var file = Gta6DrawableFile.Load(nested.Extract(entry), entry.ResourceFlags!.Value, entry.Flags);
                    Assert.Empty(file.Issues);
                    kinds.Add(file.Kind);
                    foreach (var drawable in file.Drawables)
                    {
                        drawables++;
                        skeletons += drawable.Skeleton != null ? 1 : 0;
                        triangles += drawable.Model.Lods.Sum(lod => lod.Sum(geometry => geometry.Indices.Length / 3));
                        AssertGeometry(drawable);
                    }
                }
            }
        }
        Assert.Equal(new[] { 2u, 3u, 4u }, kinds.Order());
        Assert.True(archives > 20, $"only {archives} archives");
        Assert.True(drawables > 200 && skeletons > 20 && triangles > 1_000_000, $"{drawables} drawables, {skeletons} skeletons, {triangles} triangles");
    }
}
