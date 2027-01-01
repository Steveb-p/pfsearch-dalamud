using PfSearch.Core.Reconciliation;

namespace PfSearch.Core.Tests;

public class ListingStateRuleTests
{
    private static readonly DateTimeOffset T0 = new(2027, 1, 1, 20, 0, 0, TimeSpan.Zero);

    private readonly ListingStateRule rule = new();

    private ListingState? Observe(double seconds, bool isUp, bool isFilled = false, bool isSyncing = false)
    {
        this.rule.Observe(TestData.RecruitmentId, isUp, isFilled, isSyncing, T0.AddSeconds(seconds));
        return this.rule.Current?.State;
    }

    [Fact]
    public void UpIsToldAtOnce()
    {
        Assert.Equal(ListingState.Up, this.Observe(0, isUp: true));
        Assert.Equal(TestData.RecruitmentId, this.rule.Current!.RecruitmentId);
    }

    [Fact]
    public void DownIsToldOnlyAfterTwoMinutes()
    {
        this.Observe(0, isUp: true);
        Assert.Null(this.Observe(1, isUp: false));
        Assert.Null(this.Observe(120, isUp: false));
        Assert.Equal(ListingState.Down, this.Observe(121, isUp: false));
        Assert.Equal(ListingState.Up, this.Observe(122, isUp: true));
    }

    [Fact]
    public void PostedAgainInTimeStartsTheWaitOver()
    {
        this.Observe(0, isUp: false);
        Assert.Equal(ListingState.Up, this.Observe(100, isUp: true));
        Assert.Null(this.Observe(101, isUp: false));
        Assert.Null(this.Observe(220, isUp: false));
        Assert.Equal(ListingState.Down, this.Observe(221, isUp: false));
    }

    [Fact]
    public void FilledIsToldOnceTheJoinIsRecorded()
    {
        this.Observe(0, isUp: true);
        Assert.Null(this.Observe(1, isUp: false, isFilled: true, isSyncing: true));
        Assert.Equal(ListingState.Filled, this.Observe(6, isUp: false, isFilled: true));
    }

    [Fact]
    public void SomeoneLeavingAFilledPartyTurnsItDownAfterTwoMinutes()
    {
        this.Observe(0, isUp: false, isFilled: true);
        Assert.Null(this.Observe(600, isUp: false));
        Assert.Equal(ListingState.Down, this.Observe(720, isUp: false));
    }

    [Fact]
    public void AListingStillUpIsUpEvenWithEveryoneIn()
        => Assert.Equal(ListingState.Up, this.Observe(0, isUp: true, isFilled: true));

    [Fact]
    public void NothingIsToldOfSomeoneElsesListing()
    {
        this.Observe(0, isUp: true);
        this.rule.Observe(null, true, false, false, T0.AddSeconds(1));
        Assert.Null(this.rule.Current);
    }

    [Fact]
    public void AnotherRecruitmentStartsTheWaitOver()
    {
        this.Observe(0, isUp: false);
        this.rule.Observe(TestData.OtherRecruitmentId, false, false, false, T0.AddSeconds(130));
        Assert.Null(this.rule.Current);
    }
}
