using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenSix.Core.Formats.Gta6.Port;

namespace OpenSix.Core.Tests;

/// <summary>The port windows' options and texts, against the command line's and the porters' own.</summary>
public sealed class Gta6PortKindTests
{
    static readonly string Source = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Here())!, "..", "..", "src"));
    static readonly Dictionary<string, string> Texts =
        JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(Source, "OpenSix.App", "Localization", "en.json")))!;

    static string Here([CallerFilePath] string file = "") => file;

    static string? Text(Gta6PortKind kind, string key) => Texts.GetValueOrDefault($"Ui.Port.{kind.Id}.{key}") ?? Texts.GetValueOrDefault($"Ui.Port.{key}");

    static IEnumerable<string> OptionsOf(Gta6PortKind kind) =>
        kind.Fields.SelectMany(field => field.Input == Gta6PortInput.OneFlag ? field.Values : [field.Option]).Append(kind.Pick.Option);

    static Gta6PortSetup Setup(params (string Option, string Value)[] options) => new(@"C:\Mods\0a1b2c-Loose Shirt.rar", options.ToDictionary(o => o.Option, o => o.Value));

    // Those the window leaves out are about where things go and whether they are installed, which its buttons say.
    [Fact]
    public void TheWindowsHaveTheCommandLinesOptions()
    {
        string code = File.ReadAllText(Path.Combine(Source, "OpenSix.Cli", "CommandLine.Options.cs"));
        foreach (var kind in Gta6PortKind.All)
        {
            var known = Regex.Match(code, $@"\[""gta6 {kind.Command}""\] = ""(?<options>[^""]*)""").Groups["options"].Value.Split(' ');
            Assert.Equal(known.Except(["dry-run", "game", "install", "mods", "pack-only", "work"]).Order(), OptionsOf(kind).Order());
        }
    }

    [Fact]
    public void EveryOptionAndTextOfTheWindowsIsThere()
    {
        string window = Path.Combine(Source, "OpenSix.App", "Tools", "PortWindow.xaml");
        var keys = Regex.Matches(File.ReadAllText(window), @"DynamicResource Ui\.Port\.(?<key>\w+)")
            .Concat(Regex.Matches(File.ReadAllText(window + ".cs"), @"(?<!\w)Text\((?:[^()""]*\? )?""(?<key>\w+)""(?: : ""(?<key>\w+)"")?")).SelectMany(m => m.Groups["key"].Captures).Select(c => c.Value).ToHashSet();
        Assert.True(keys.Count > 40, $"only {keys.Count} texts found");
        foreach (var kind in Gta6PortKind.All)
        {
            var needed = keys.Concat(OptionsOf(kind)).Concat(kind.Fields.Select(field => field.Option)).Concat(kind.Fields.SelectMany(field => field.Input switch
            {
                Gta6PortInput.Text or Gta6PortInput.Suggestion or Gta6PortInput.Folder => [field.Option + ".Hint"],
                Gta6PortInput.Choice or Gta6PortInput.OneFlag => new[] { field.Option + ".Auto" },
                _ => [],
            }));
            Assert.Empty(needed.Where(key => Text(kind, key) == null).Select(key => $"{kind.Id}: {key}"));
        }
        Assert.Contains("Ui.Main.PortOutfit", Texts.Keys);
        Assert.Contains("Ui.Main.PortWeapon", Texts.Keys);
        Assert.Contains("Ui.Main.PortObject", Texts.Keys);
    }

    // A porter that names an option names it as the window does.
    [Fact]
    public void WhatThePortersSayNamesNoCommandLineOption()
    {
        string folder = Path.Combine(Source, "OpenSix.Core", "Formats", "Gta6", "Port");
        int said = 0;
        foreach (var kind in Gta6PortKind.All)
            foreach (string file in Directory.GetFiles(folder, $"Gta6{kind.Id}*.cs"))
                foreach (string line in File.ReadLines(file).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal) && Regex.IsMatch(line, "\"[^\"]*--[a-z]")))
                {
                    said++;
                    Assert.DoesNotMatch("--[a-z]", Gta6PortKind.Plain(line, option => Text(kind, option)));
                }
        Assert.True(said > 15, $"only {said} lines found");
        Assert.Equal("Port it under another name (“Name”), or take the installed one out first.",
            Gta6PortKind.Plain("Port it under another name (--name), or take the installed one out first (pack-uninstall loose_shirt).", option => Text(Gta6PortKind.Clothing, option)));
    }

    [Theory]
    [InlineData("lowr_000_r: look at this: the mod doesn't say whom it is made for: fitted to Jason as a guess (--for lucia if it is a woman's).", true)]
    [InlineData("goat_statue: neither the mod nor GTA V says whether it moves, so it stays where it is put; --movable makes it fall and be pushed.", true)]
    [InlineData("uppr_000_u: no colour file; left out.", true)]
    [InlineData("jeans__lowr_000_r: 920 vertices pushed out of the body's skin.", false)]
    [InlineData("goat_statue: 7,468 triangles, 22.2 MB.", false)]
    [InlineData("lowr_000_r: covers 95% of the skin the donor covers; its marks for covered skin are taken over (--donor-masks and --no-donor-masks decide it).", false)]
    public void WhatIsToBeDecidedComesBeforeTheMeasurements(string line, bool matters) => Assert.Equal(matters, Gta6PortKind.Clothing.Matters(line));

    [Fact]
    public void ClothingOptionsMeanWhatTheyDoOnTheCommandLine()
    {
        var plain = Gta6PortKind.ClothingKind.Options(Setup());
        Assert.Equal("loose_shirt", plain.Name);
        Assert.Null(plain.Label);
        Assert.Null(plain.Wearer);
        Assert.Null(plain.Kind);
        Assert.Null(plain.Donor);
        Assert.Null(plain.Replace);
        Assert.Null(plain.DonorMasks);
        Assert.Empty(plain.Only);
        Assert.False(plain.KeepSkin);

        var full = Gta6PortKind.ClothingKind.Options(Setup(("name", "My Shirt"), ("for", "lucia"), ("as", "top"), ("replace", "Worn"), ("only", "uppr_000_u, uppr_001_u"),
            ("keep-skin", ""), ("no-donor-masks", "")));
        Assert.Equal(("my_shirt", "lucia", "top", ""), (full.Name, full.Wearer, full.Kind, full.Replace));
        Assert.Equal(["uppr_000_u", "uppr_001_u"], full.Only);
        Assert.True(full.KeepSkin);
        Assert.False(full.DonorMasks);
        Assert.True(Gta6PortKind.ClothingKind.Options(Setup(("donor-masks", ""))).DonorMasks);
        Assert.Equal("some_part", Gta6PortKind.ClothingKind.Options(Setup(("replace", "some_part"))).Replace);
    }

    [Fact]
    public void ASetupIsTheSameOnlyWithTheSameChoices()
    {
        Assert.Equal(Setup(("name", "a"), ("as", "top")).Choices, Setup(("as", "top"), ("name", "a")).Choices);
        Assert.NotEqual(Setup(("name", "a")).Choices, Setup(("name", "b")).Choices);
        Assert.NotEqual(Setup().Choices, Setup(("keep-skin", "")).Choices);
        Assert.NotEqual(Setup().Choices, new Gta6PortSetup(@"C:\Mods\other.rar", new Dictionary<string, string>()).Choices);
    }

    // Cancelled there, the installed packs would be listed and yet missing in the game.
    [Fact]
    public void AnInstallThatRebuildsEverythingCannotBeCancelled()
    {
        string mods = Directory.CreateTempSubdirectory("opensix-test-").FullName;
        try
        {
            Assert.All(Gta6PortKind.All, kind => Assert.False(kind.Cancellable(mods)));
        }
        finally
        {
            Directory.Delete(mods, recursive: true);
        }
    }

    [Fact]
    public void AModsFolderThatIsNotThereYetHasNothingInstalled()
    {
        string mods = Path.Combine(Path.GetTempPath(), "opensix-no-mods-" + Guid.NewGuid().ToString("N"));
        Assert.All(Gta6PortKind.All, kind =>
        {
            Assert.Empty(kind.Installed(mods));
            Assert.Empty(kind.InstalledFrom(Setup(), mods));
            Assert.False(kind.Cancellable(mods));
        });
        Assert.False(Directory.Exists(mods));
    }

    // What a window says after an install: what came from this mod, under the names the game's console takes.
    [Fact]
    public void WhatIsInstalledIsToldByTheNamesTheConsoleTakes()
    {
        string mods = Directory.CreateTempSubdirectory("opensix-test-").FullName;
        try
        {
            void State(string file, object state)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(mods, file))!);
                File.WriteAllText(Path.Combine(mods, file), JsonSerializer.Serialize(state, Gta6PortOptions.Json));
            }
            void Pack(string name, string? replaces) => Gta6ModelPack.Write(Path.Combine(mods, name + Gta6ModelPack.Extension), new Gta6PackManifest
            {
                Name = name,
                Garments = [new Gta6PackGarment("part", "Shirt", "top", "male", "donor", replaces, [new($"{name}_a", "Shirt A", "a", null), new($"{name}_b", "Shirt B", "b", null)])],
            }, new Dictionary<string, byte[]>());
            Pack("loose_shirt", null);
            Pack("worn_shirt", "some_part");
            State(Gta6AddonInstaller.StateFile, new Gta6AddonState { Packs = [new("loose_shirt", "", "loose_shirt.o6ped"), new("worn_shirt", "", "worn_shirt.o6ped")] });
            string mod = "0a1b2c-Loose Shirt.rar";
            State(Gta6ModsPaths.ObjectState, new Gta6ObjectAddonState
            {
                Objects = [new() { Name = "statue", Source = mod }, new() { Name = "bench", Source = mod, Replaces = "game_bench" }, new() { Name = "sign", Source = "signs" }],
            });

            Assert.Equal([("loose_shirt", "top, 2 colours", "loose_shirt_a loose_shirt_b")], Told(Gta6PortKind.Clothing, Setup()));
            Assert.Equal([("worn_shirt", "top, 2 colours, in place of the game's", "")], Told(Gta6PortKind.Clothing, Setup(("name", "worn_shirt"))));
            Assert.Equal([("statue", "stays where it is put", "statue"), ("bench", "instead of game_bench", "")], Told(Gta6PortKind.Object, Setup()));

            IEnumerable<(string, string, string)> Told(Gta6PortKind kind, Gta6PortSetup setup) =>
                kind.InstalledFrom(setup, mods).Select(item => (item.Name, item.What, string.Join(' ', item.Uses)));
        }
        finally
        {
            Directory.Delete(mods, recursive: true);
        }
    }

    [Fact]
    public void AChangedFileOfTheModIsNoticed()
    {
        string folder = Directory.CreateTempSubdirectory("opensix-test-").FullName;
        try
        {
            string model = Path.Combine(folder, "chair.ydr"), textures = Path.Combine(folder, "chair.ytd");
            File.WriteAllText(model, "model");
            File.WriteAllText(textures, "textures");
            foreach (string source in new[] { folder, model })
            {
                var setup = new Gta6PortSetup(source, new Dictionary<string, string>());
                string before = setup.Files();
                Assert.Equal(before, setup.Files());
                File.AppendAllText(textures, "!");
                Assert.NotEqual(before, setup.Files());
            }
            // Other files beside a loose model aren't the mod's.
            var loose = new Gta6PortSetup(model, new Dictionary<string, string>());
            string files = loose.Files();
            File.WriteAllText(Path.Combine(folder, "notes.txt"), "notes");
            Assert.Equal(files, loose.Files());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
