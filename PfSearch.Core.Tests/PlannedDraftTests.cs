using PfSearch.Core.Drafting;
using PfSearch.Core.Jobs;
using PfSearch.Core.Model;

namespace PfSearch.Core.Tests;

/// <summary>Planning a recruitment from a listing: every seat but the leader's is free to hold, whoever is in the party now.</summary>
public class PlannedDraftTests
{
    private const ulong LeaderId = 0xAAAA;
    private const ulong MemberId = 0xBBBB;

    private static readonly IReadOnlyList<Character> Claimed = [new Character { Id = 3, Name = "Clarissa Fenwood", World = "Twintania" }];
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-05T17:00:00+00:00");
    private static readonly ResolvedDuty Duty = new(1238, "Dancing Mad (Ultimate)", "ContentFinderCondition 1238.");

    private static readonly SavedPartyMember Clarissa = new() { Id = 1, Name = "Clarissa Fenwood", World = "Twintania", Jobs = ["SGE"], You = true };
    private static readonly SavedPartyMember Samurai = new() { Id = 2, Name = "Cora Winter", World = "Louisoix", Jobs = ["SAM"] };
    private static readonly SavedPartyMember Viper = new() { Id = 3, Name = "Moss Kotei", World = "Twintania", Jobs = ["VPR"] };
    private static readonly SavedPartyMember Avis = new() { Id = 4, Name = "Avis Nim", World = "Shiva", Jobs = ["MCH"] };

    private static readonly SavedParty Static = new() { Id = 7, Name = "Static", Role = "owner", Members = [Clarissa, Samurai, Viper, Avis] };

    /// <summary>The leader on SGE and Avis in, two melee seats open.</summary>
    private static RecruitmentDraft Listed(int seats = 8)
    {
        var listing = new ListingSnapshot(
        [
            new ListingSeat(0, PartyFinderSlotMask.ForJobs(["SGE"]), LeaderId),
            new ListingSeat(1, PartyFinderSlotMask.ForJobs(["MCH"]), MemberId),
            new ListingSeat(2, PartyFinderSlotMask.ForJobs(TestData.Melee), 0),
            new ListingSeat(3, PartyFinderSlotMask.ForJobs(TestData.Melee), 0),
            .. Enumerable.Range(4, seats - 4).Select(i => new ListingSeat(i, PartyFinderSlotMask.Omitted, 0)),
        ], "P4 kill");
        return RecruitmentDraftBuilder.Build(listing,
            [new SeatedMember("Clarissa Fenwood", "Twintania", "SGE", LeaderId, IsLocalPlayer: true), new SeatedMember("Avis Nim", "Shiva", "MCH", MemberId)], Duty);
    }

    private static RecruitmentDraft Planned(int seats = 8)
    {
        var draft = Listed(seats).ForLater();
        draft.EarliestStart = Now.AddDays(1);
        return draft;
    }

    [Fact]
    public void OnlyTheLeaderIsInItAndEverySeatIsOpenWithNothingToAnswer()
    {
        var draft = Planned();

        Assert.Empty(draft.Problems(Now, Claimed));
        var request = draft.ToRequest(Now, Claimed);
        Assert.False(request.Live);
        Assert.Empty(request.Occupants);
        Assert.Equal([["SGE"], TestData.Tanks, TestData.Tanks, TestData.PureHealers, TestData.Melee, TestData.Melee, TestData.Ranged, TestData.Casters], request.Slots.Select(s => s.Jobs));
        Assert.All(request.Slots, s => Assert.False(s.Held));
    }

    [Fact]
    public void ASavedPartyGetsTheSeatsTheListingHasOpenToo()
    {
        var draft = Planned();

        draft.HoldFor(Static);

        Assert.Empty(draft.Placement.Unplaced);
        Assert.Equal(
            [(Positions.MT, null), (Positions.OT, null), (Positions.H1, null), (Positions.M1, "Moss Kotei"), (Positions.M2, "Cora Winter"), (Positions.R1, "Avis Nim"), (Positions.R2, null)],
            draft.HeldSlots.Select((h, i) => (h.Standard, draft.HolderOf(i)?.Name)));
        Assert.Equal([false, false, false, false, true, true, true, false], draft.ToRequest(Now, Claimed).Slots.Select(s => s.Held));
    }

    [Fact]
    public void OneHeldByJobAloneStaysHeld()
    {
        var draft = Planned();

        draft.PickHolder(0, null, null, ["WAR"]);

        Assert.Equal((true, null), (draft.ToRequest(Now, Claimed).Slots[1].Held, draft.HolderOf(0)?.Name));
    }

    [Fact]
    public void ASeatCanBeOpenedToAnyoneAgain()
    {
        var draft = Planned();
        draft.HoldFor(Static);
        draft.PickHolder(0, "Myrtle Bexley", "Twintania", ["WAR"]);

        draft.OpenSeat(0);
        draft.OpenSeat(4);

        Assert.Null(draft.HolderOf(0));
        Assert.Null(draft.HolderOf(4));
        Assert.DoesNotContain(Samurai.Id, draft.Coming);
        Assert.Equal("Moss Kotei", draft.HolderOf(3)?.Name);
    }

    [Fact]
    public void AGuestsSeatStaysHeld()
    {
        var draft = Planned();

        draft.HoldFor(Static, [Viper.Id, Avis.Id], guests: [Samurai.Id]);

        Assert.Equal(2, draft.HeldSlots.Where((h, i) => h.Jobs.Contains("SAM") && draft.HolderOf(i) != null).Count());
    }

    [Fact]
    public void WhoItsForIsKeptWhenSwitchingBetweenNowAndLater()
    {
        var now = Listed();
        now.HoldFor(Static, [Viper.Id]);

        var later = now.ForLater();
        later.KeepHolders(now);

        Assert.Equal([Viper.Id, Avis.Id], later.Coming.Order());
        var back = Listed();
        back.KeepHolders(later);
        Assert.Equal([Viper.Id], back.Coming);
        Assert.Null(back.HoldRest);
    }

    [Fact]
    public void OneOfAnotherSizeHasTheListingsSeats()
    {
        var draft = Planned(4);

        Assert.Equal([TestData.Melee, TestData.Melee, TestData.Ranged], draft.HeldSlots.Select(h => h.Jobs));
        draft.PickHolder(1, "Moss Kotei", "Twintania", ["VPR"]);
        Assert.Equal([null, "Moss Kotei", null], draft.HeldSlots.Select((_, i) => draft.HolderOf(i)?.Name));
    }

    [Fact]
    public void AsksThoseSeatsAreHeldForInsteadOfSharingIt()
    {
        var draft = Planned();
        draft.HoldFor(Static);
        draft.AskFirst = true;
        draft.Audience = new Audience { Private = true };

        var request = draft.ToRequest(Now, Claimed);

        Assert.True(request.AskFirst);
        Assert.Null(request.Audience);
    }

    [Fact]
    public void AskingNeedsSomeoneASeatIsHeldFor()
    {
        var draft = Planned();
        Assert.False(draft.HasAnyoneToAsk);
        draft.HoldFor(Static);
        Assert.True(draft.HasAnyoneToAsk);
        draft.AskFirst = true;

        draft.HoldFor(null);

        Assert.StartsWith("There's nobody to ask first", Assert.Single(draft.Problems(Now, Claimed)));
    }

    [Fact]
    public void OneForNowAsksNobody()
    {
        var draft = Listed();
        draft.HoldRest = false;
        draft.AskFirst = true;

        Assert.False(draft.ToRequest(Now, Claimed).AskFirst);
    }
}
