using Tenebris.Core.Model;

namespace Tenebris.Core.Tests;

public class PlannedDurationTests
{
    [Theory]
    [InlineData(45, "45 min")]
    [InlineData(60, "1 h")]
    [InlineData(90, "1 h 30 min")]
    [InlineData(720, "12 h")]
    public void ItsNamedAsOnTheWebsite(int minutes, string label) => Assert.Equal(label, PlannedDuration.Label(minutes));

    [Fact]
    public void ItFollowsTheStartOnlyWhenSet()
    {
        Assert.Equal("Sat 26 Dec 20:00, for about 3 h", PlannedDuration.After("Sat 26 Dec 20:00", 180));
        Assert.Equal("Sat 26 Dec 20:00", PlannedDuration.After("Sat 26 Dec 20:00", null));
        Assert.Null(PlannedDuration.About(null));
    }
}
