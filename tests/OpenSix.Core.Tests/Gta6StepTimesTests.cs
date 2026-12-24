using System.Globalization;
using System.Text.RegularExpressions;
using OpenSix.Core.Formats.Gta6.Port;

namespace OpenSix.Core.Tests;

public class Gta6StepTimesTests
{
    [Fact]
    public void StepsAreListedOnceInTheirOrderAndMakeUpTheWhole()
    {
        var times = new Gta6StepTimes();
        times.Done("reading");
        for (int i = 0; i < 3; i++)
        {
            Thread.Sleep(60);
            times.Done("compressing");
            times.Done("writing");
        }
        var found = Regex.Match(times.ToString(), @"^Took (\d+\.\d) s: reading (\d+\.\d), compressing (\d+\.\d), writing (\d+\.\d)\.$");
        Assert.True(found.Success, times.ToString());
        double[] seconds = [.. found.Groups.Values.Skip(1).Select(g => double.Parse(g.Value, CultureInfo.InvariantCulture))];
        Assert.True(seconds[2] >= 0.1);
        // (Each is rounded.)
        Assert.InRange(seconds[0] - seconds[1..].Sum(), -0.21, 0.21);
    }
}
