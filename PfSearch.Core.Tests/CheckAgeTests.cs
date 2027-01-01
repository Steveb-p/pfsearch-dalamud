using PfSearch.Core.Model;

namespace PfSearch.Core.Tests;

public class CheckAgeTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-25T20:00:00+00:00");

    [Theory]
    [InlineData(4, 30, CheckState.Fresh)]
    [InlineData(6, 30, CheckState.Old)]
    [InlineData(9, 300, CheckState.Fresh)]
    [InlineData(11, 300, CheckState.Old)]
    public void IsOldAfterFiveMinutesOrTwoIntervals(int minutesAgo, int intervalSeconds, CheckState expected)
        => Assert.Equal(expected, CheckAge.Of(Now.AddMinutes(-minutesAgo), false, TimeSpan.FromSeconds(intervalSeconds), false, Now));

    [Fact]
    public void AFailureCountsHoweverRecentTheLastCheck()
        => Assert.Equal(CheckState.Failed, CheckAge.Of(Now, true, TimeSpan.FromSeconds(30), false, Now));

    [Fact]
    public void NothingCheckedYetIsNeitherOldNorFresh()
        => Assert.Equal(CheckState.Never, CheckAge.Of(null, false, TimeSpan.FromSeconds(30), false, Now));

    [Fact]
    public void NothingGetsOldWhileChangesAreHeardOfAsTheyHappen()
    {
        Assert.Equal(CheckState.Fresh, CheckAge.Of(Now.AddMinutes(-20), false, TimeSpan.FromSeconds(30), true, Now));
        Assert.Equal(CheckState.Failed, CheckAge.Of(Now, true, TimeSpan.FromSeconds(30), true, Now));
        Assert.Equal(CheckState.Never, CheckAge.Of(null, false, TimeSpan.FromSeconds(30), true, Now));
    }
}
