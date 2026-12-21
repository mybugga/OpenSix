using System.Text;
using System.Text.RegularExpressions;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>A bone of a model's skeleton as the porter's Blender import lists it: its parent (-1 for none) and how much skin weight it carries.</summary>
public sealed record Gta6RigBone(string Name, int Parent, double Weight);

/// <summary>What <see cref="Gta6BoneMap.Map"/> found: the GTA V name each mapped bone takes, and the main bones it could not find.</summary>
public sealed record Gta6BoneMapping(IReadOnlyDictionary<int, string> Names, IReadOnlyList<string> Missing)
{
    /// <summary>Every main bone was found: the model can be ported on its own skeleton.</summary>
    public bool Usable => Missing.Count == 0;
}

/// <summary>
/// Matches a model's bones to GTA V's main bones by name, so the porter (which knows GTA V's skeleton) can build any rigged
/// model: Mixamo, Unreal, Unity / VRM / VRoid, Character Creator, Daz, Blender Rigify and Meshy, 3ds Max Biped, Source, MMD
/// (Japanese names) and GTA V / GTA VI rigs. The bones between the hips and the neck become GTA V's spine (<c>SKEL_Spine0</c>
/// up), fingers GTA V's three joints each (a palm bone stays as it is, so its weight goes to the hand). Ported from VicePeds'
/// importer (src/bonemap.js, MIT, (c) 2026 FrosttysBots).
/// </summary>
public static class Gta6BoneMap
{
    static readonly string[] Fingers = ["thumb", "index", "middle", "ring", "pinky"];

    static readonly (string Part, Regex Pattern)[] Parts =
    [
        ("upperArm", new(@"^(upperarm|uparm|arm|shldrbend|shldr)$")),
        ("forearm", new(@"^(forearm|lowerarm|lowarm|forearmbend|elbow)$")),
        ("hand", new(@"^(hand|wrist)$")),
        ("clavicle", new(@"^(shoulder|clavicle|clav|collar|collarbone)$")),
        ("thigh", new(@"^(upleg|upperleg|thigh|thighbend|hip)$")),
        ("calf", new(@"^(leg|lowerleg|lowleg|calf|shin|knee)$")),
        ("foot", new(@"^(foot|ankle)$")),
        ("toe", new(@"^(toebase|toes?|ball|toe0)$")),
    ];

    static readonly Dictionary<string, string> GtavParts = new()
    {
        ["upperArm"] = "UpperArm", ["forearm"] = "Forearm", ["hand"] = "Hand", ["clavicle"] = "Clavicle",
        ["thigh"] = "Thigh", ["calf"] = "Calf", ["foot"] = "Foot", ["toe"] = "Toe0",
    };

    static readonly string[] Required = ["hips", "neck", "head", .. new[] { "L", "R" }.SelectMany(s =>
        new[] { "upperArm", "forearm", "hand", "thigh", "calf", "foot" }.Select(p => $"{s}.{p}"))];

    static readonly Regex Skip = new(@"(twist|roll|ik|pole|ctrl|control|target|helper|mch|socket|attach|prop|weapon|nub|tip$|(?<!b)end$|share|corrective)");
    static readonly Regex Numbered = new(@"_0\d+$");
    static readonly Regex NumberedFinger = new(@"finger\d*_0\d+$", RegexOptions.IgnoreCase);
    static readonly Regex Bip = new(@"^bip_", RegexOptions.IgnoreCase);
    static readonly Regex GtavSpine = new(@"^SKEL_Spine(_Root|\d)$", RegexOptions.IgnoreCase);
    static readonly Regex Gta6Finger = new(@"^SKEL_[LR]_Finger[1-4]3$", RegexOptions.IgnoreCase);

    // MMD names can use full-width digits and Japanese side prefixes.
    static readonly Dictionary<string, string> Mmd = new()
    {
        ["下半身"] = "hips", ["首"] = "neck", ["頭"] = "head", ["肩"] = "shoulder", ["腕"] = "upperarm", ["ひじ"] = "elbow", ["肘"] = "elbow",
        ["手首"] = "wrist", ["足"] = "thigh", ["ひざ"] = "knee", ["膝"] = "knee", ["足首"] = "ankle", ["つま先"] = "toe", ["親指"] = "thumb",
        ["人指"] = "index", ["人差指"] = "index", ["中指"] = "middle", ["薬指"] = "ring", ["小指"] = "little",
    };

    /// <summary>A bone name split into side and part: <c>mixamorig:LeftForeArm</c> is the left forearm.</summary>
    public sealed record Kind(string? Side, string? Part, string Key, int Finger = -1, bool Metacarpal = false);

    /// <summary>The GTA V names of the main bones, by slot (<c>hips</c>, <c>L.upperArm</c>, <c>R.index2</c>...).</summary>
    public static string? GtavName(string slot)
    {
        switch (slot)
        {
            case "hips": return "SKEL_Pelvis";
            case "neck": return "SKEL_Neck_1";
            case "head": return "SKEL_Head";
        }
        string side = slot[..1], part = slot[2..];
        if (GtavParts.TryGetValue(part, out var name))
            return $"SKEL_{side}_{name}";
        int finger = Array.FindIndex(Fingers, f => part.StartsWith(f, StringComparison.Ordinal));
        int joint = finger >= 0 ? part[^1] - '0' : 0;
        // GTA V's fingers have three joints (Finger{n}0-2): a palm bone (joint 0) has none.
        return finger >= 0 && joint >= 1 ? $"SKEL_{side}_Finger{finger}{joint - 1}" : null;
    }

    public static Kind Classify(string name)
    {
        string raw = Regex.Replace(name.Split(':', '|')[^1], @"^mixamorig\d*_?", "", RegexOptions.IgnoreCase);
        var jp = Regex.Match(raw.Normalize(NormalizationForm.FormKC), @"^([左右]?)(\D+?)(\d*)$");
        if (jp.Success && Mmd.TryGetValue(jp.Groups[2].Value, out var mmd))
            raw = (jp.Groups[1].Value == "左" ? "L_" : jp.Groups[1].Value == "右" ? "R_" : "") + mmd + jp.Groups[3].Value;
        // Bip_Thumb_0_L_08 has a digit for the joint and a separate export index.
        if (Bip.IsMatch(raw))
            raw = Regex.Replace(raw, @"_0\d+$", "")[4..];
        string? side = null;
        var tail = Regex.Match(raw, @"^(.*[a-z0-9])([LR])$");   // Rigify with the dot gone: upper_armL, thumb01R
        if (tail.Success && !Regex.IsMatch(raw, @"(^|[_\s.-])[LR]$"))
            (side, raw) = (tail.Groups[2].Value, tail.Groups[1].Value);
        var daz = side == null ? Regex.Match(raw, @"^([lr])([A-Z].*)$") : Match.Empty;   // Daz: lShldrBend, rForearmBend
        if (daz.Success)
            (side, raw) = (daz.Groups[1].Value.ToUpperInvariant(), daz.Groups[2].Value);
        string s = Regex.Replace(raw.ToLowerInvariant(), @"^valvebiped\.?", "");
        s = Regex.Replace(s, @"^(cc_base_|bip0*1[ _]?|def[-_]|org[-_]|j_bip_|skel_|bn_|b_|jnt_|jt_)", "");
        var tokens = new List<string>();
        foreach (string t in Regex.Split(s, @"[\s_.\-]+").Where(t => t.Length > 0))
        {
            if (side == null && t is "l" or "left")
                side = "L";
            else if (side == null && t is "r" or "right")
                side = "R";
            else if (t != "c")
                tokens.Add(t);
        }
        string j = string.Concat(tokens);
        if (side == null)
        {
            var m = Regex.Match(j, @"^(left|right)(.+)$");
            if (!m.Success)
                m = Regex.Match(j, @"^(.+?)(left|right)$");
            if (m.Success)
            {
                bool first = m.Groups[1].Value is "left" or "right";
                string word = first ? m.Groups[1].Value : m.Groups[2].Value;
                side = word == "left" ? "L" : "R";
                j = first ? m.Groups[2].Value : m.Groups[1].Value;
            }
        }
        if (side == null && Regex.IsMatch(j, @"^neck(twist|lower|upper)?\d*$"))
            return new(null, "neck", j);
        if (Skip.IsMatch(j))
            return new(side, null, j);
        if (side == null)
            return new(null, Regex.IsMatch(j, @"^(hips?|pelvis)$") ? "hips" : Regex.IsMatch(j, @"^head0?1?$") ? "head" : null, j);   // Source: Bip01_Head1
        foreach (var (part, pattern) in Parts)
            if (pattern.IsMatch(j))
                return new(side, part, j);
        string bare = Regex.Replace(Regex.Replace(j, "^hand", ""), "^f(?=index|middle|ring|pinky)", "");
        var f = Regex.Match(bare, @"^(thumb|index|middle|mid|ring|pinky|pinkie|little|finger)(?:finger)?(proximal|intermediate|distal|metacarpal|\d+)?$");
        if (!f.Success)
            return new(side, null, j);
        int finger;
        if (f.Groups[1].Value == "finger")
        {
            if (!f.Groups[2].Success || !char.IsAsciiDigit(f.Groups[2].Value[0]))
                return new(side, null, j);
            finger = f.Groups[2].Value[0] - '0';
            if (finger > 4)
                return new(side, null, j);
        }
        else
            finger = f.Groups[1].Value switch { "thumb" => 0, "index" => 1, "middle" or "mid" => 2, "ring" => 3, _ => 4 };
        return new(side, "finger", j, finger, f.Groups[2].Value == "metacarpal");
    }

    /// <summary>
    /// The GTA V name of each of <paramref name="bones"/> that stands for one of GTA V's main bones, the spine between the
    /// hips and the neck, and the fingers. <paramref name="humanoid"/>: roles a file declares (VRM), by bone index.
    /// </summary>
    public static Gta6BoneMapping Map(IReadOnlyList<Gta6RigBone> bones, IReadOnlyDictionary<int, string>? humanoid = null)
    {
        int n = bones.Count;
        var depth = new int[n];
        var children = new int[n];
        for (int i = 0; i < n; i++)
        {
            for (int p = bones[i].Parent, guard = 0; p >= 0 && p < n && guard < n; p = bones[p].Parent, guard++)
                depth[i]++;
            if (bones[i].Parent >= 0 && bones[i].Parent < n)
                children[bones[i].Parent]++;
        }
        var slots = new Dictionary<string, int>(StringComparer.Ordinal);

        // A rig that already uses GTA V's names maps one to one. GTA VI's fingers have a palm joint more (its Finger10 is
        // GTA V's palm, not the first joint): on its rigs they are matched by their order instead.
        bool gta6 = bones.Any(b => Gta6Finger.IsMatch(b.Name.Split(':', '|')[^1]));
        var gtavSlots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string slot in AllSlots())
            if (GtavName(slot) is { } gtav && !(gta6 && gtav.Contains("_Finger", StringComparison.Ordinal)))
                gtavSlots.TryAdd(gtav, slot);
        for (int i = 0; i < n; i++)
            if (gtavSlots.TryGetValue(bones[i].Name.Split(':', '|')[^1], out var slot))
                slots.TryAdd(slot, i);

        // Some exporters append _01, _02, ... _010 to every joint: only on such rigs is a trailing index stripped (Toe0 and Head1 stay).
        bool indexed = bones.Count(b => Numbered.IsMatch(b.Name)) >= Math.Max(4, n / 2.0);
        var info = new Kind[n];
        for (int i = 0; i < n; i++)
        {
            string name = bones[i].Name;
            bool declared = humanoid != null && humanoid.ContainsKey(i);
            var kind = Classify(declared ? humanoid![i] : name);
            if (!declared && !Bip.IsMatch(name) && indexed && Numbered.IsMatch(name))
            {
                var stripped = Classify(Numbered.Replace(name, ""));
                // A generic Finger_013 is no sign that this is the thumb's joint 0.
                kind = NumberedFinger.IsMatch(name) ? stripped with { Part = null } : stripped.Part != null ? stripped : kind;
            }
            info[i] = kind;
        }
        var byDepth = Enumerable.Range(0, n).OrderBy(i => depth[i]).ToList();
        // Declared VRM roles first, then Bip joints over Bn helper copies, then bones that carry weight over those that
        // don't (Rigify's DEF- bones over its ORG- ones: only the bone that moves the skin is worth the GTA V name).
        int Priority(int i) => humanoid != null && humanoid.ContainsKey(i) ? 0 : Bip.IsMatch(bones[i].Name) ? 1 : bones[i].Weight > 0 ? 2 : 3;
        var candidates = byDepth.OrderBy(Priority).ToList();
        void Take(string slot, Func<Kind, bool> test)
        {
            if (slots.ContainsKey(slot))
                return;
            int found = candidates.FirstOrDefault(k => test(info[k]) && !slots.ContainsValue(k), -1);
            if (found >= 0)
                slots[slot] = found;
        }
        Take("hips", c => c.Part == "hips");
        Take("neck", c => c.Part == "neck");
        Take("head", c => c.Part == "head");
        foreach (string s in new[] { "L", "R" })
            foreach (var (part, _) in Parts)
                Take($"{s}.{part}", c => c.Side == s && c.Part == part);

        // A spine of numbered bones with no other names (Blender Rigify, Meshy): the first is the hips, the last the head,
        // and the first above the shoulders the neck. Rigify has spine.004 to .006 there, Meshy spine004 and 005.
        var spine = byDepth.Where(k => info[k].Side == null && Regex.IsMatch(info[k].Key, @"^spine\d*$")).ToList();
        int armTop = slots.TryGetValue("L.clavicle", out var clavicle) ? clavicle : slots.TryGetValue("L.upperArm", out var upper) ? upper : -1;
        int chest = armTop >= 0 ? bones[armTop].Parent : -1;
        if (!slots.ContainsKey("hips") && !slots.ContainsKey("head") && spine.Contains(chest) && chest != spine[0])
        {
            var above = spine.Skip(spine.IndexOf(chest) + 1).ToList();
            if (above.Count > 0)
            {
                slots["hips"] = spine[0];
                slots["head"] = above[^1];
                if (!slots.ContainsKey("neck") && above.Count > 1)
                    slots["neck"] = above[0];
            }
        }

        // Fingers: each finger's bones in order down the hierarchy, without unweighted end bones.
        foreach (string s in new[] { "L", "R" })
            for (int fi = 0; fi < 5; fi++)
            {
                string prefix = $"{s}.{Fingers[fi]}";
                if (slots.Keys.Any(k => k.StartsWith(prefix, StringComparison.Ordinal)))
                    continue;
                var chain = byDepth.Where(k => info[k].Side == s && info[k].Part == "finger" && info[k].Finger == fi).ToList();
                // Joints named for what they are stay even when a rigid model gives the tip no weight of its own.
                if (chain.Count > 1)
                    chain = [.. chain.Where(k => (humanoid != null && humanoid.ContainsKey(k)) || Bip.IsMatch(bones[k].Name) || !(children[k] == 0 && bones[k].Weight <= 1e-6))];
                if (chain.Count == 0)
                    continue;
                if (fi == 0)
                    for (int j = 0; j < Math.Min(3, chain.Count); j++)
                        slots[$"{prefix}{j + 1}"] = chain[j];
                else
                {
                    bool palm = chain.Count >= 4 || info[chain[0]].Metacarpal;
                    for (int j = 0; j < Math.Min(4, chain.Count); j++)
                        slots[$"{prefix}{(palm ? j : j + 1)}"] = chain[j];
                }
            }

        var names = new Dictionary<int, string>();
        foreach (var (slot, bone) in slots)
            if (GtavName(slot) is { } gtav)
                names[bone] = gtav;

        // The spine: the bones from the hips up to the neck. A rig with GTA's own spine names keeps them.
        if (slots.TryGetValue("hips", out int hips) && slots.TryGetValue("neck", out int neck))
        {
            var between = new List<int>();
            int p = bones[neck].Parent;
            for (int guard = 0; p >= 0 && p != hips && guard < n; p = bones[p].Parent, guard++)
                between.Add(p);
            between.Reverse();
            if (p == hips && !between.All(b => GtavSpine.IsMatch(bones[b].Name)))
                for (int i = 0; i < between.Count; i++)
                    names[between[i]] = $"SKEL_Spine{i}";
        }
        return new Gta6BoneMapping(names, [.. Required.Where(slot => !slots.ContainsKey(slot))]);
    }

    static IEnumerable<string> AllSlots()
    {
        yield return "hips";
        yield return "neck";
        yield return "head";
        foreach (string s in new[] { "L", "R" })
        {
            foreach (var (part, _) in Parts)
                yield return $"{s}.{part}";
            for (int fi = 0; fi < 5; fi++)
                for (int j = fi == 0 ? 1 : 0; j <= 3; j++)
                    yield return $"{s}.{Fingers[fi]}{j}";
        }
    }
}
