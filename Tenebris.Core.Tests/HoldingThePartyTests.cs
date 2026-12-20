using System.Text.Json;
using Tenebris.Core.Api;
using Tenebris.Core.Drafting;
using Tenebris.Core.Jobs;
using Tenebris.Core.Model;
using Tenebris.Core.Reconciliation;

namespace Tenebris.Core.Tests;

/// <summary>Opening a recruitment with the seats a listing leaves out held for the rest of the party.</summary>
public class StandardHoldsTests
{
    private const ulong LeaderId = 0xAAAA;

    private static readonly IReadOnlyList<Character> Claimed = [new Character { Id = 3, Name = "Clarissa Fenwood", World = "Twintania" }];
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-05T17:00:00+00:00");

    /// <summary>The leader on SCH and one melee seat open: the rest of a scheduled party isn't online yet.</summary>
    private static RecruitmentDraft OneMeleeShort()
    {
        var listing = new ListingSnapshot(
        [
            new ListingSeat(0, PartyFinderSlotMask.ForJobs(["SCH"]), LeaderId),
            new ListingSeat(1, PartyFinderSlotMask.ForJobs(TestData.Melee), 0),
            .. Enumerable.Range(2, 6).Select(i => new ListingSeat(i, PartyFinderSlotMask.Omitted, 0)),
        ], "P3 enrage");
        var self = new SeatedMember("Clarissa Fenwood", "Twintania", "SCH", LeaderId, IsLocalPlayer: true);
        return RecruitmentDraftBuilder.Build(listing, [self], new ResolvedDuty(1238, "Dancing Mad (Ultimate)", "ContentFinderCondition 1238."));
    }

    [Fact]
    public void TheSeatsTheListingLeavesOutAreTheStandardSetupsMissingOnes()
    {
        var held = StandardHolds.Missing([["SCH"], TestData.Melee], 8);

        Assert.Equal([Positions.MT, Positions.OT, Positions.H1, Positions.M2, Positions.R1, Positions.R2], held.Select(h => h.Standard));
        Assert.Equal(TestData.Tanks, held[0].Jobs);
        Assert.Equal("2 tanks, a pure healer, a melee, a physical ranged and a caster", StandardHolds.Describe(held));
    }

    [Fact]
    public void ASlotTakingSeveralRolesStandsForOneOfThem()
        => Assert.Equal(7, StandardHolds.Missing([[.. TestData.Melee, .. TestData.Ranged, .. TestData.Casters]], 8).Count);

    [Theory]
    [InlineData(4)]
    [InlineData(null)]
    public void OnlyAnEightSeatPartyIsOffered(int? partySize)
        => Assert.Empty(StandardHolds.Missing([["SCH"]], partySize));

    [Fact]
    public void NothingIsOfferedWhenASlotHasNoStandardSeatLeft()
        => Assert.Empty(StandardHolds.Missing([TestData.Healers, TestData.Healers, TestData.Healers], 8));

    [Fact]
    public void TheLeaderIsAskedBeforeOpening()
    {
        var draft = OneMeleeShort();

        Assert.Equal(6, draft.HeldSlots.Count);
        Assert.Contains("Say whether to hold the seats your listing leaves out (2 tanks, a pure healer, a melee, a physical ranged and a caster) for the rest of your party.",
            draft.Problems(Now, Claimed));
    }

    [Fact]
    public void HoldingThemSendsThemAsHeldSlotsWithGuessedPositions()
    {
        var draft = OneMeleeShort();
        draft.HoldRest = true;

        var request = draft.ToRequest(Now, Claimed);

        Assert.Equal(
            [("SCH", "H2", false), ("MNK", null, false), ("PLD", null, true), ("PLD", null, true), ("WHM", "H1", true), ("MNK", null, true), ("BRD", "R1", true), ("BLM", "R2", true)],
            request.Slots.Select(s => (s.Jobs[0], s.Label, s.Held)));
        var json = JsonSerializer.Serialize(request.Slots.Take(3), TenebrisJson.Options);
        Assert.Equal("""[{"jobs":["SCH"],"label":"H2"},{"jobs":["MNK","DRG","NIN","SAM","RPR","VPR"],"label":null},{"jobs":["PLD","WAR","DRK","GNB"],"label":null,"held":true}]""", json);
    }

    [Fact]
    public void DecliningOpensItAsItIs()
    {
        var draft = OneMeleeShort();
        draft.HoldRest = false;

        Assert.Empty(draft.Problems(Now, Claimed));
        Assert.Equal(2, draft.ToRequest(Now, Claimed).Slots.Count);
    }

    [Fact]
    public void APositionGivenToAHeldSlotOnlyCountsWhileTheyreHeld()
    {
        var draft = OneMeleeShort();
        draft.HoldRest = true;

        Assert.True(draft.TrySetHeldLabel(0, Positions.MT));
        Assert.False(draft.IsLabelFree(Positions.MT, 0));
        draft.HoldRest = false;
        Assert.True(draft.TrySetSlotLabel(1, Positions.MT));
        Assert.Empty(draft.Problems(Now, Claimed));
    }

    [Fact]
    public void TheWebsitesFormGetsThemHeldUnlessTheLeaderDeclined()
    {
        var draft = OneMeleeShort();
        Assert.Equal(8, draft.ToPrefill().Slots.Count);

        draft.HoldRest = false;
        Assert.Equal(2, draft.ToPrefill().Slots.Count);
    }
}

/// <summary>Syncing a private listing: its open seats are for whoever has the password, so tenebris holds them.</summary>
public class PrivateListingSyncTests
{
    private const ulong LeaderId = 0xAAAA;
    private const ulong MemberId = 0xBBBB;

    private static readonly SeatedMember Leader = new("Clarissa Fenwood", "Twintania", "SGE", LeaderId, IsLocalPlayer: true);
    private static readonly SeatedMember Member = new("Greta Thorne", "Raiden", "RPR", MemberId);

    /// <summary>Leader and a melee in, the six other standard seats open.</summary>
    private static ListingSnapshot PrivateListing() => new(
    [
        new ListingSeat(0, PartyFinderSlotMask.ForJobs(["SGE"]), LeaderId),
        new ListingSeat(1, PartyFinderSlotMask.ForJobs(["RPR"]), MemberId),
        new ListingSeat(2, PartyFinderSlotMask.ForJobs(TestData.Tanks), 0),
        new ListingSeat(3, PartyFinderSlotMask.ForJobs(TestData.Tanks), 0),
        new ListingSeat(4, PartyFinderSlotMask.ForJobs(TestData.PureHealers), 0),
        new ListingSeat(5, PartyFinderSlotMask.ForJobs(TestData.Melee), 0),
        new ListingSeat(6, PartyFinderSlotMask.ForJobs(TestData.Ranged), 0),
        new ListingSeat(7, PartyFinderSlotMask.ForJobs(TestData.Casters), 0),
    ], "");

    [Fact]
    public void ItsOpenSeatsAreSentAsHeld()
    {
        var draft = SyncDraftBuilder.Build(PrivateListing(), [Leader, Member], 0, privateListing: true);

        Assert.True(draft.CanSend);
        Assert.Equal(2, draft.Seats.Count(s => s.Occupant != null));
        Assert.All(draft.Seats.Skip(2), s => Assert.Null(s.Open));
        Assert.Equal([TestData.Tanks, TestData.Tanks, TestData.PureHealers, TestData.Melee, TestData.Ranged, TestData.Casters], draft.Seats.Skip(2).Select(s => s.Held!));
        Assert.Equal(
            """{"held":["WHM","AST"],"label":"H1"}""",
            JsonSerializer.Serialize(draft.Seats[4], TenebrisJson.Options));
    }

    [Fact]
    public void ThoseOpenForSomeoneTenebrisKeepsAreLeftOutWhateverTheCount()
    {
        var draft = SyncDraftBuilder.Build(PrivateListing(), [Leader, Member], 1, reservedJobs: [PartyFinderSlotMask.ForJobs(["WAR"])], privateListing: true);

        Assert.True(draft.CanSend);
        Assert.Equal(7, draft.Seats.Count);
        Assert.Equal(1, draft.Seats.Count(s => s.Held is ["PLD", "WAR", "DRK", "GNB"]));
    }

    [Fact]
    public void APublicListingsSeatsStayOpen()
        => Assert.All(SyncDraftBuilder.Build(PrivateListing(), [Leader, Member], 0).Seats.Skip(2), s => Assert.Null(s.Held));

    [Fact]
    public void TenebrisIsOutOfDateWhileItHasSlotsOpenThatAPrivateListingHolds()
    {
        var recruitment = TestData.OpenRecruitment();
        var party = new List<PartyMember> { TestData.LeaderInParty() };
        var result = Reconciler.Compute(recruitment, party);

        var stale = TenebrisFreshness.Compare(recruitment, result, heldListing: true).Changes;

        Assert.Equal(7, stale.Count(c => c.Kind == StaleKind.OpenInPrivateListing));
        Assert.Equal("slot 3 (WHM/AST) is open for anyone on pfsear.ch, but your listing is private: a sync holds it for whoever has the password",
            stale.First(c => c.Position == 2).Description);
        Assert.DoesNotContain(TenebrisFreshness.Compare(recruitment, result).Changes, c => c.Kind == StaleKind.OpenInPrivateListing);
    }

    [Fact]
    public void OnceHeldOnlyTheirSeatsAreLeftToJoinThroughThePrivateListing()
    {
        var held = new[] { TestData.Tanks, TestData.Tanks, TestData.PureHealers, TestData.Melee, TestData.Ranged, TestData.Casters };
        var recruitment = TestData.OpenRecruitment() with
        {
            Slots =
            [
                TestData.TakenSlot(0, ["SGE"], TestData.Accepted(1, 0, TestData.Leader, "SGE")),
                new Slot { Position = 1, AcceptedJobs = ["RPR"], Occupant = new Occupant("Greta Thorne", "Raiden", "RPR", InParty: true) },
                .. held.Select((jobs, i) => new Slot { Position = 2 + i, AcceptedJobs = jobs, Occupant = new Occupant(null, null, jobs[0], Held: true, FlexJobs: jobs[1..]) }),
            ],
        };

        var result = Reconciler.Compute(recruitment, [TestData.LeaderInParty("SGE"), new PartyMember("Greta Thorne", "Raiden", "RPR")]);

        Assert.True(result.LetInReserved);
        Assert.Equal(held.Select(PartyFinderSlotMask.ForJobs), result.Slots.Where(s => s.IsLetIn).Select(s => s.Mask));
        Assert.DoesNotContain(TenebrisFreshness.Compare(recruitment, result, heldListing: true).Changes, c => c.Kind == StaleKind.OpenInPrivateListing);
    }
}
