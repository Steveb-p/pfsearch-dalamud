using PfSearch.Core.Drafting;
using PfSearch.Core.Jobs;
using PfSearch.Core.Model;

namespace PfSearch.Core.Tests;

/// <summary>Planning a recruitment for a duty picked from the game's, without a listing.</summary>
public class PlanAnyDutyTests
{
    private static readonly IReadOnlyList<Character> Claimed = [new Character { Id = 3, Name = "Clarissa Fenwood", World = "Twintania" }];
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-05T17:00:00+00:00");
    private static readonly PartyMakeup Light = new(4, 1, 1, 2);

    private static readonly PlannableDuty DancingMad = new(1094, "Dancing Mad (Ultimate)", "High-end Duty", 100, true, PartyMakeup.Full);
    private static readonly PlannableDuty HeavyweightM4 = new(1075, "AAC Heavyweight M4 (Savage)", "High-end Duty", 100, true, PartyMakeup.Full);
    private static readonly PlannableDuty Mistwake = new(1064, "Mistwake", "Dungeons", 100, false, Light);
    private static readonly PlannableDuty Alexander = new(694, "The Epic of Alexander (Ultimate)", "High-end Duty", 80, true, PartyMakeup.Full);
    private static readonly PlannableDuty Windurst = new(1058, "Windurst: The Third Walk", "Raids", 100, false, new PartyMakeup(8, 1, 2, 5));
    private static readonly PlannableDuty Occult = new(1018, "The Occult Crescent: South Horn", "Field Operations", 100, false, new PartyMakeup(8, 0, 0, 0));

    private static SeatedMember Self(string? job = "SGE") => new("Clarissa Fenwood", "Twintania", job, 0xAAAA, IsLocalPlayer: true);

    private static RecruitmentDraft Plan(PlannableDuty? duty, string? job = "SGE")
    {
        var draft = RecruitmentDraftBuilder.Plan(Self(job), duty);
        draft.EarliestStart = Now.AddDays(1);
        return draft;
    }

    [Fact]
    public void AFullPartyHasTheStandardSeatsAndNoListing()
    {
        var draft = Plan(DancingMad);

        Assert.Empty(draft.Problems(Now, Claimed));
        var request = draft.ToRequest(Now, Claimed);
        Assert.Equal((1094, "Dancing Mad (Ultimate)", false, null), (request.DutyExternalId, request.Title, request.Live, request.ListingId));
        Assert.Equal([["SGE"], TestData.Tanks, TestData.Tanks, TestData.PureHealers, TestData.Melee, TestData.Melee, TestData.Ranged, TestData.Casters], request.Slots.Select(s => s.Jobs));
        Assert.Empty(request.Occupants);
    }

    [Theory]
    [InlineData("SGE", new[] { "a tank", "a DPS", "a DPS" })]
    [InlineData("WAR", new[] { "a healer", "a DPS", "a DPS" })]
    [InlineData("PCT", new[] { "a tank", "a healer", "a DPS" })]
    public void ALightPartyHasOneSeatForEachRoleLeft(string job, string[] seats)
        => Assert.Equal(seats, Plan(Mistwake, job).HeldSlots.Select(h => h.Describe()));

    [Fact]
    public void AnAllianceHasOneTank()
        => Assert.Equal(["a tank", "a healer", "a DPS", "a DPS", "a DPS", "a DPS", "a DPS"], Plan(Windurst).HeldSlots.Select(h => h.Describe()));

    [Fact]
    public void SeatsTakeAnyJobWhereTheGameNamesNoRoles()
    {
        var seats = Plan(Occult).HeldSlots;

        Assert.Equal(7, seats.Count);
        Assert.All(seats, s => Assert.Equal(JobCatalog.PfSearchJobCodes, s.Jobs));
    }

    [Fact]
    public void WithoutADutyItNeedsATitle()
    {
        var draft = Plan(null);
        Assert.Equal(["Pick a duty, or give it a title."], draft.Problems(Now, Claimed));

        draft.Title = "Treasure maps";

        Assert.Empty(draft.Problems(Now, Claimed));
        var request = draft.ToRequest(Now, Claimed);
        Assert.Null(request.DutyExternalId);
        Assert.Equal(8, request.Slots.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("CRP")]
    public void OnACrafterTheJobHasToBePicked(string? job)
    {
        var draft = Plan(DancingMad, job);

        Assert.Contains("Pick the job you'll play", Assert.Single(draft.Problems(Now, Claimed)));
        Assert.Equal(7, draft.HeldSlots.Count);
    }

    [Fact]
    public void LoggedOutItSaysSo()
        => Assert.Contains("Log in to a character first.", RecruitmentDraftBuilder.Plan(null, DancingMad).Blockers);

    [Fact]
    public void AnotherDutyKeepsWhatWasFilledInAndBringsItsOwnTitle()
    {
        var earlier = Plan(HeavyweightM4);
        earlier.Notes = "Bring food";
        earlier.Duration = 120;
        earlier.PickHolder(0, "Cora Winter", "Louisoix", ["WAR"]);

        var draft = Plan(DancingMad);
        draft.EarliestStart = null;
        draft.KeepDetails(earlier);

        Assert.Equal(("Dancing Mad (Ultimate)", "Bring food", 120, Now.AddDays(1)), (draft.Title, draft.Notes, draft.Duration, draft.EarliestStart));
        Assert.Equal("Cora Winter", draft.HolderOf(0)?.Name);
    }

    [Fact]
    public void ATitleOfYourOwnStays()
    {
        var earlier = Plan(null);
        earlier.Title = "Static night";

        var draft = Plan(DancingMad);
        draft.KeepDetails(earlier);

        Assert.Equal("Static night", draft.Title);
    }

    [Fact]
    public void WhoASeatIsHeldForNeverEndsUpOnAnotherRolesSeat()
    {
        var earlier = Plan(DancingMad);
        earlier.PickHolder(0, "Cora Winter", "Louisoix", ["WAR"]);

        var draft = Plan(Mistwake);
        draft.KeepDetails(earlier);

        Assert.All(Enumerable.Range(0, 3), i => Assert.Null(draft.HolderOf(i)));
    }

    [Fact]
    public void HighEndDutiesComeFirstThenTheNewest()
    {
        var old = Mistwake with { Id = 4, Level = 15, Name = "Sastasha" };
        var solo = Mistwake with { Id = 9000, Makeup = new PartyMakeup(1, 0, 0, 0), Name = "Air Force One" };
        var repeated = Mistwake with { Id = 900 };

        Assert.Equal([DancingMad, HeavyweightM4, Alexander, Mistwake, old], PlannableDuty.Sort([old, repeated, Mistwake, solo, Alexander, HeavyweightM4, DancingMad]));
    }

    [Theory]
    [InlineData("dmu", "Dancing Mad (Ultimate)")]
    [InlineData("M4S", "AAC Heavyweight M4 (Savage)")]
    [InlineData("savage m4", "AAC Heavyweight M4 (Savage)")]
    [InlineData("tea", "The Epic of Alexander (Ultimate)")]
    [InlineData("mist", "Mistwake")]
    public void ADutyIsFoundByItsWordsOrInitials(string search, string name)
        => Assert.Equal(name, PlannableDuty.Search([DancingMad, HeavyweightM4, Alexander, Mistwake], search)[0].Name);

    [Fact]
    public void ASearchNothingMatchesFindsNone()
        => Assert.Empty(PlannableDuty.Search([DancingMad, Mistwake], "ultimate savage"));

    [Fact]
    public void AnEmptySearchListsThemAll()
        => Assert.Equal(2, PlannableDuty.Search([DancingMad, Mistwake], " ").Count);
}
