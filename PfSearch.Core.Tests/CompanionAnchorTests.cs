using PfSearch.Core.Ui;

namespace PfSearch.Core.Tests;

public class CompanionAnchorTests
{
    private static readonly DateTimeOffset Earlier = DateTimeOffset.Parse("2026-11-11T20:00:00+00:00");
    private static readonly DateTimeOffset Later = Earlier.AddSeconds(5);

    [Fact]
    public void TheListOnItsOwnGetsNoPanel()
        => Assert.Equal(CompanionAnchorKind.None, CompanionAnchor.Choose(false, false, false, null, null));

    [Fact]
    public void RecruitmentCriteriaGetThePanel()
        => Assert.Equal(CompanionAnchorKind.Criteria, CompanionAnchor.Choose(true, false, false, Earlier, null));

    [Fact]
    public void ThePartyLeadersListingsDetailsGetThePanel()
        => Assert.Equal(CompanionAnchorKind.Details, CompanionAnchor.Choose(false, true, true, null, Earlier));

    [Fact]
    public void AnotherPartysDetailsDontCount()
    {
        Assert.Equal(CompanionAnchorKind.None, CompanionAnchor.Choose(false, true, false, null, Later));
        Assert.Equal(CompanionAnchorKind.Criteria, CompanionAnchor.Choose(true, true, false, Earlier, Later));
    }

    [Fact]
    public void WithBothOpenTheOneOpenedLastWins()
    {
        Assert.Equal(CompanionAnchorKind.Details, CompanionAnchor.Choose(true, true, true, Earlier, Later));
        Assert.Equal(CompanionAnchorKind.Criteria, CompanionAnchor.Choose(true, true, true, Later, Earlier));
    }

    [Fact]
    public void ATieOrUnknownTimesGoToRecruitmentCriteria()
    {
        Assert.Equal(CompanionAnchorKind.Criteria, CompanionAnchor.Choose(true, true, true, Earlier, Earlier));
        Assert.Equal(CompanionAnchorKind.Criteria, CompanionAnchor.Choose(true, true, true, null, null));
    }

    [Theory]
    [InlineData(true, true, CompanionAnchorKind.None, true)]
    [InlineData(true, false, CompanionAnchorKind.None, true)]
    [InlineData(false, true, CompanionAnchorKind.Criteria, true)]
    [InlineData(false, true, CompanionAnchorKind.Details, true)]
    [InlineData(false, true, CompanionAnchorKind.None, false)]
    [InlineData(false, false, CompanionAnchorKind.Criteria, false)]
    public void DetachedItShowsWithoutThePartyFinderWindowsDockedOnlyBesideThem(bool detached, bool showNextToPartyFinder, CompanionAnchorKind anchor, bool shows)
        => Assert.Equal(shows, CompanionAnchor.Shows(detached, showNextToPartyFinder, anchor));

    [Theory]
    [InlineData(0, "pfsear.ch")]
    [InlineData(2, "pfsear.ch · 2 pending")]
    public void TheTitleCountsPendingRegistrationsForACollapsedPanel(int pending, string title)
        => Assert.Equal(title, CompanionAnchor.Title(pending));
}
