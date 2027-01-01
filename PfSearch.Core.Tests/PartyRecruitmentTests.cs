using PfSearch.Core.Model;

namespace PfSearch.Core.Tests;

/// <summary>Which recruitment the party is for, and the search over all of them.</summary>
public class PartyRecruitmentTests
{
    private const string Listing = "9000000000000000001";
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 18, 0, 0, TimeSpan.Zero);
    private static readonly LedRecruitment On = Led("On now", null);
    private static readonly LedRecruitment Later = Led("Later", 1);
    private static readonly LedRecruitment Latest = Led("Latest", 2);

    [Fact]
    public void TheOneOnNowIsKept()
        => Assert.Null(Choose([On, Later], On.Id));

    [Fact]
    public void OneOnNowTakesOverFromAPlannedOne()
        => Assert.Equal(On.Id, Choose([On, Later], Later.Id));

    [Fact]
    public void ThePartysListingDecidesBetweenThem()
        => Assert.Equal(Later.Id, Choose([On, Later with { Live = true, ListingId = Listing }], On.Id, listingId: Listing));

    [Fact]
    public void AListingRecordedForAPlannedOneDoesNot()
        => Assert.Null(Choose([On, Later with { ListingId = Listing }], On.Id, listingId: Listing));

    [Fact]
    public void AnotherLiveOneIsInTheWayOfStartingAPlannedOne()
    {
        Assert.Equal(On, PartyRecruitment.InTheWayOf(Later.Id, [Latest, On, Later]));
        Assert.Null(PartyRecruitment.InTheWayOf(Later.Id, [Later, Latest]));
        Assert.Null(PartyRecruitment.InTheWayOf(On.Id, [On, Later]));
    }

    [Fact]
    public void ALiveOneIsInTheWayOfANewLiveOne()
    {
        Assert.Equal(On, PartyRecruitment.InTheWayOf(null, [Later, On]));
        Assert.Null(PartyRecruitment.InTheWayOf(null, [Later, Latest]));
    }

    [Fact]
    public void AnotherListingDoesNot()
        => Assert.Null(Choose([On, Later with { ListingId = "9000000000000000002" }], On.Id, listingId: Listing));

    [Fact]
    public void WhatTheLeaderSaidGoesBeforeTheListing()
        => Assert.Equal(Latest.Id, Choose([On with { ListingId = Listing }, Later, Latest], On.Id, chosen: Latest.Id, listingId: Listing));

    [Fact]
    public void WhatTheLeaderSaidNoLongerCountsOnceItsClosed()
        => Assert.Equal(On.Id, Choose([On, Later], Later.Id, chosen: Latest.Id));

    [Fact]
    public void WithOnlyPlannedOnesNothingChanges()
        => Assert.Null(Choose([Later, Latest], Later.Id));

    [Fact]
    public void AListWithoutTheOneFollowedIsOutOfDate()
        => Assert.Null(Choose([On], Later.Id));

    [Theory]
    [InlineData("", 3)]
    [InlineData("  ", 3)]
    [InlineData("LATE", 2)]
    [InlineData("futures later", 1)]
    [InlineData("savage", 0)]
    public void TheSearchTakesEveryWordFromTitleOrDuty(string search, int found)
        => Assert.Equal(found, PartyRecruitment.Search([On, Later with { Duty = new Duty { Name = "Futures Rewritten (Ultimate)" } }, Latest], search).Count);

    private static Guid? Choose(IReadOnlyList<LedRecruitment> led, Guid current, Guid? chosen = null, string? listingId = null)
        => PartyRecruitment.Choose(led, current, chosen, listingId);

    private static LedRecruitment Led(string title, int? inDays)
        => new() { Id = Guid.NewGuid(), Title = title, Live = inDays == null, EarliestStart = inDays is { } days ? Now.AddDays(days) : null };
}
