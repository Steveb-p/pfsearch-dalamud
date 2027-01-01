using PfSearch.Core.Ui;

namespace PfSearch.Core.Tests;

public class PartyFinderShortcutTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void NothingToOpenWhileThePartysWindowIsOpenAlready(bool criteriaOpen, bool partyDetailsOpen)
        => Assert.Equal(PartyFinderShortcutKind.None, PartyFinderShortcut.Choose(criteriaOpen, partyDetailsOpen, leads: true, recruiting: true));

    [Fact]
    public void TheLeaderWithTheListingUpGetsTheirListing()
    {
        var kind = PartyFinderShortcut.Choose(false, false, leads: true, recruiting: true);

        Assert.Equal(PartyFinderShortcutKind.OwnListing, kind);
        Assert.Equal("Open your listing", PartyFinderShortcut.Label(kind));
    }

    [Fact]
    public void TheLeaderWithoutAListingGetsRecruitmentCriteria()
        => Assert.Equal(PartyFinderShortcutKind.RecruitmentCriteria, PartyFinderShortcut.Choose(false, false, leads: true, recruiting: false));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMemberGetsThePartysRecruitmentCriteria(bool recruiting)
    {
        var kind = PartyFinderShortcut.Choose(false, false, leads: false, recruiting);

        Assert.Equal(PartyFinderShortcutKind.RecruitmentCriteria, kind);
        Assert.Equal("Open Recruitment Criteria", PartyFinderShortcut.Label(kind));
    }
}
