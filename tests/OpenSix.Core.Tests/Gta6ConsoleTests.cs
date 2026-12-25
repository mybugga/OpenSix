using OpenSix.Core.Mods;

namespace OpenSix.Core.Tests;

public class Gta6ConsoleTests
{
    [Fact]
    public void KeyIsWrittenAndReadBackAsThePluginReadsIt()
    {
        var mods = Directory.CreateTempSubdirectory("opensix-mods-").FullName;
        Assert.False(Gta6Console.IsSet(mods));
        Assert.Null(Gta6Console.ReadKey(mods));

        Gta6Console.WriteKey(mods, "tilde");
        Assert.True(Gta6Console.IsSet(mods));
        Assert.Equal("TILDE", Gta6Console.ReadKey(mods));
        Assert.Contains("key = TILDE", File.ReadAllText(Path.Combine(mods, "opensix", "console", "console.ini")));

        Gta6Console.WriteKey(mods, null);
        Assert.True(Gta6Console.IsSet(mods));
        Assert.Null(Gta6Console.ReadKey(mods));
        Assert.Throws<ArgumentException>(() => Gta6Console.WriteKey(mods, "F25"));
    }

    [Fact]
    public void KeyNamesMatchThePlugin()
    {
        Assert.Equal("TILDE", Gta6Console.KeyName(0xC0));
        Assert.Equal("F7", Gta6Console.KeyName(0x76));
        Assert.Equal("NUMPAD5", Gta6Console.KeyName(0x65));
        Assert.Equal("A", Gta6Console.KeyName('A'));
        Assert.Null(Gta6Console.KeyName(0x10));
        Assert.True(Gta6Console.IsKeyName("pageup"));
        Assert.False(Gta6Console.IsKeyName("off"));
        Assert.Equal("` (TILDE)", Gta6Console.Display("TILDE"));
    }

    [Fact]
    public void ItsNamesAreWrittenAKindAtATime()
    {
        var mods = Directory.CreateTempSubdirectory("opensix-mods-").FullName;
        Assert.False(Gta6Console.HasNames(mods, "object"));
        Gta6Console.WriteNames(mods, "object", ["prop_b", "prop_a"]);
        string names = Path.Combine(mods, "opensix", "console", "names.txt");
        Assert.Equal(["object prop_a", "object prop_b"], File.ReadAllLines(names));

        File.AppendAllLines(names, ["# mine", "Particle old_fx old_effect"]);
        Assert.True(Gta6Console.HasNames(mods, "particle"));
        Assert.False(Gta6Console.HasNames(mods, "vehicle"));
        Gta6Console.WriteNames(mods, "particle", ["core spark"]);
        Assert.Equal(["object prop_a", "object prop_b", "# mine", "particle core spark"], File.ReadAllLines(names));
    }

    [Fact]
    public void KeysVodkaUsesAreFlagged()
    {
        var runner = Directory.CreateTempSubdirectory("opensix-vodka-").FullName;
        File.WriteAllText(Path.Combine(runner, "vodka.exe"), "");
        Assert.NotNull(Gta6Console.Clash("F8", runner));
        Assert.Null(Gta6Console.Clash("F8", null));
        Assert.Null(Gta6Console.Clash("TILDE", runner));
        Assert.NotNull(Gta6Console.Clash("W", null));
    }
}
