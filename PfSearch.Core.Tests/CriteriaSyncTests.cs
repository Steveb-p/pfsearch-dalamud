using PfSearch.Core.Drafting;
using PfSearch.Core.Jobs;
using PfSearch.Core.Model;

namespace PfSearch.Core.Tests;

/// <summary>
/// The owner's session (dalamud.log, 22:35): a member's client held the party's Recruitment Criteria with five people
/// seated, but the party had seven by then (two tanks had joined).
/// </summary>
public class CriteriaSyncTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-11T21:40:00+00:00");

    // Names and content ids are made up.
    private static readonly SeatedMember Clarissa = new("Clarissa Fenwood", "Twintania", "SGE", 0x40000000000001, IsPartyLeader: true);
    private static readonly SeatedMember Morwen = new("Morwen Ka'lir", "Twintania", "VPR", 0x40000000000002, IsLocalPlayer: true);
    private static readonly SeatedMember Corinna = new("Corinna Wexley", "Louisoix", "SAM", 0x40000000000003);
    private static readonly SeatedMember Mopsy = new("Mopsy Mopsy", "Omega", "DNC", 0x40000000000004);
    private static readonly SeatedMember Tilda = new("Tilda Waterford", "Omega", "SMN", 0x40000000000005);
    private static readonly SeatedMember Godric = new("Godric Whitlock", "Spriggan", "DRK", 0x40000000000006);
    private static readonly SeatedMember Sabrin = new("Sabrin Xanthos", "Zodiark", "GNB", 0x40000000000007);

    private static readonly IReadOnlyList<SeatedMember> PartyOfSeven = [Clarissa, Morwen, Corinna, Mopsy, Tilda, Godric, Sabrin];

    private static ListingSeat Seat(int index, ulong mask, ulong member) => new(index, mask, member);

    /// <summary>The dump, seat for seat.</summary>
    private static CriteriaSnapshot TheDump(bool windowOpen = true, DateTimeOffset? seenAt = null) => new(
    [
        Seat(0, 0x20000000, 0x40000000000001), // SGE
        Seat(1, 0x40000000, 0x40000000000002), // VPR
        Seat(2, 0x00800000, 0x40000000000003), // SAM
        Seat(3, 0x08101000, 0x40000000000004), // BRD/MCH/DNC
        Seat(4, 0x81014000, 0x40000000000005), // BLM/SMN/RDM/PCT
        Seat(5, 0x04200500, 0), // PLD/WAR/DRK/GNB
        Seat(6, 0x04200500, 0), // PLD/WAR/DRK/GNB
        Seat(7, 0x00402000, 0), // WHM/AST
    ], seenAt ?? Now, windowOpen);

    /// <summary>The same criteria after the two tanks joined: they sit in the two tank seats.</summary>
    private static CriteriaSnapshot ConsistentVersion(bool windowOpen = true, DateTimeOffset? seenAt = null)
    {
        var dump = TheDump(windowOpen, seenAt);
        var seats = dump.Seats.ToList();
        seats[5] = Seat(5, PartyFinderSlotMask.ForJob("DRK"), Godric.ContentId);
        seats[6] = Seat(6, PartyFinderSlotMask.ForJob("GNB"), Sabrin.ContentId);
        return dump with { Seats = seats };
    }

    [Fact]
    public void TheDumpFromTheLogIsRefusedNamingTheTwoTanks()
    {
        var check = CriteriaCheck.Evaluate(TheDump(), PartyOfSeven, Now);

        Assert.False(check.Usable);
        Assert.True(check.BelongsToParty);
        Assert.Equal([Godric, Sabrin], check.Unseated);
        Assert.Contains("Godric Whitlock@Spriggan, Sabrin Xanthos@Zodiark aren't seated", check.Reason);
        Assert.Contains("Reopen Recruitment Criteria", check.Reason);

        var draft = CriteriaSyncBuilder.Build(TheDump(), PartyOfSeven, 0, Now);
        Assert.False(draft.CanSend);
        Assert.Empty(draft.Seats);
    }

    [Fact]
    public void AConsistentVersionMapsSeatsByContentId()
    {
        var draft = CriteriaSyncBuilder.Build(ConsistentVersion(), PartyOfSeven, 0, Now);

        Assert.True(draft.CanSend, string.Join(" ", draft.Blockers));
        Assert.Equal(8, draft.Seats.Count);
        Assert.Equal(new Occupant("Clarissa Fenwood", "Twintania", "SGE"), draft.Seats[0].Occupant);
        Assert.Equal(new Occupant("Morwen Ka'lir", "Twintania", "VPR"), draft.Seats[1].Occupant);
        Assert.Equal(new Occupant("Mopsy Mopsy", "Omega", "DNC"), draft.Seats[3].Occupant); // the member's job, not the seat's BRD/MCH/DNC
        Assert.Equal(new Occupant("Godric Whitlock", "Spriggan", "DRK"), draft.Seats[5].Occupant);
        Assert.Equal(new Occupant("Sabrin Xanthos", "Zodiark", "GNB"), draft.Seats[6].Occupant);
        Assert.Equal(["WHM", "AST"], draft.Seats[7].Open);
    }

    [Fact]
    public void OccupantsAreMatchedByContentIdAndKeepTheJobTheirSeatRecords()
    {
        // Clarissa switched to WHM after the criteria were stored: content ids still place her, and her seat says SGE.
        var party = PartyOfSeven.Select(m => m == Clarissa ? m with { JobCode = "WHM" } : m).ToList();

        var draft = CriteriaSyncBuilder.Build(ConsistentVersion(), party, 0, Now);

        Assert.Equal(new Occupant("Clarissa Fenwood", "Twintania", "SGE"), draft.Seats[0].Occupant);
        Assert.Equal("registered SGE, now on WHM", draft.SeatJobs![0]!.Describe());
        Assert.Equal("H2", draft.Seats[0].Label);
    }

    [Fact]
    public void ASeatTakingSeveralJobsFallsBackToTheMembersCurrentJob()
    {
        // Mopsy's seat takes BRD/MCH/DNC: his current job goes out.
        var draft = CriteriaSyncBuilder.Build(ConsistentVersion(), PartyOfSeven, 0, Now);

        Assert.Equal(new Occupant("Mopsy Mopsy", "Omega", "DNC"), draft.Seats[3].Occupant);
        Assert.Equal("DNC (current job)", draft.SeatJobs![3]!.Describe());
    }

    [Fact]
    public void CriteriaOfAnotherPartyAreRefused()
    {
        // Seat 1 is the local player's, not the party leader's: the client's own old criteria.
        var party = PartyOfSeven.Select(m => m == Clarissa ? m with { IsPartyLeader = false } : m == Mopsy ? m with { IsPartyLeader = true } : m).ToList();

        var check = CriteriaCheck.Evaluate(ConsistentVersion(), party, Now);

        Assert.False(check.Usable);
        Assert.False(check.BelongsToParty);
        Assert.Contains("'s party's. Open Recruitment Criteria", check.Reason);
    }

    [Fact]
    public void AStrangersContentIdInASeatIsRefused()
    {
        var criteria = ConsistentVersion();
        var seats = criteria.Seats.ToList();
        seats[7] = Seat(7, PartyFinderSlotMask.ForJob("WHM"), 0x400000000000FF);
        var check = CriteriaCheck.Evaluate(criteria with { Seats = seats }, PartyOfSeven, Now);

        Assert.False(check.Usable);
        Assert.Equal([7], check.StrangerSeats);
        Assert.Contains("one seat holds someone who isn't in the party", check.Reason);
    }

    [Fact]
    public void SomeoneInTwoSeatsIsRefused()
    {
        var criteria = ConsistentVersion();
        var seats = criteria.Seats.ToList();
        seats[7] = Seat(7, PartyFinderSlotMask.ForJob("SMN"), Tilda.ContentId);

        Assert.False(CriteriaCheck.Evaluate(criteria with { Seats = seats }, PartyOfSeven, Now).Usable);
    }

    [Fact]
    public void OmittedSeatsAreSkipped()
    {
        var party = new[] { Clarissa, Morwen };
        var criteria = new CriteriaSnapshot(
        [
            Seat(0, PartyFinderSlotMask.ForJob("SGE"), Clarissa.ContentId),
            Seat(1, PartyFinderSlotMask.ForJob("VPR"), Morwen.ContentId),
            Seat(2, PartyFinderSlotMask.ForJobs(["WHM", "AST"]), 0),
            Seat(3, PartyFinderSlotMask.Omitted, 0),
            Seat(4, PartyFinderSlotMask.Omitted, 0),
        ], Now, true);

        var draft = CriteriaSyncBuilder.Build(criteria, party, 0, Now);

        Assert.True(draft.CanSend);
        Assert.Equal(3, draft.Seats.Count);
        Assert.Equal(["WHM", "AST"], draft.Seats[2].Open);
    }

    [Fact]
    public void FreshWhileTheWindowIsOpenOrWithinFiveMinutes()
    {
        Assert.True(CriteriaCheck.Evaluate(ConsistentVersion(windowOpen: true, seenAt: Now.AddHours(-1)), PartyOfSeven, Now).Usable);
        Assert.True(CriteriaCheck.Evaluate(ConsistentVersion(windowOpen: false, seenAt: Now.AddMinutes(-4)), PartyOfSeven, Now).Usable);

        var stale = CriteriaCheck.Evaluate(ConsistentVersion(windowOpen: false, seenAt: Now.AddMinutes(-6)), PartyOfSeven, Now);
        Assert.False(stale.Usable);
        Assert.False(stale.Fresh);
        Assert.Contains("last open 6 min ago", stale.Reason);
    }

    [Fact]
    public void TheSharedChecksStillApply()
    {
        var party = PartyOfSeven.Select(m => m == Mopsy ? m with { JobCode = "BLU" } : m).ToList();
        Assert.Contains(CriteriaSyncBuilder.Build(ConsistentVersion(), party, 0, Now).Blockers, b => b.Contains("Mopsy Mopsy@Omega is on BLU"));
        Assert.Contains(CriteriaSyncBuilder.Build(ConsistentVersion(), PartyOfSeven, 1, Now).Blockers, b => b.Contains("make 9"));
    }
}

public class SyncSourceTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-11T20:00:00+00:00");
    private static readonly SeatedMember PartyLeader = new("Party Leader", "Twintania", "PLD", 0xAAAA, IsPartyLeader: true);

    private static readonly CriteriaCheck Usable = new(true, "Uses the Recruitment Criteria window, open now.", true, true, [], []);
    private static readonly CriteriaCheck OutOfDate = new(false, "The Recruitment Criteria this client has are out of date: X isn't seated in them yet.", true, true, [], []);

    private static CapturedListing Captured(DateTimeOffset seenAt, ulong recruiter = 0xAAAA)
        => new(1, "Party Leader", "Twintania", recruiter, [], 0, 0, 1, seenAt);

    [Fact]
    public void ThePartyLeaderWithTheirListingUpUsesTheirOwnListing()
        => Assert.Equal(SyncSourceKind.OwnListing, SyncSource.Choose(true, true, PartyLeader, Usable, Captured(Now), Now).Kind);

    [Fact]
    public void ThePartyLeaderWithoutAListingCantSync()
    {
        var source = SyncSource.Choose(true, false, PartyLeader, Usable, Captured(Now), Now);
        Assert.Equal(SyncSourceKind.None, source.Kind);
        Assert.Contains("listing up first", source.Reason);
    }

    [Fact]
    public void AMembersUsableCriteriaComeBeforeAReceivedListing()
    {
        var source = SyncSource.Choose(false, false, PartyLeader, Usable, Captured(Now), Now);
        Assert.Equal(SyncSourceKind.Criteria, source.Kind);
        Assert.Contains("Recruitment Criteria", source.Reason);
    }

    [Fact]
    public void OutOfDateCriteriaFallBackToAFreshReceivedListing()
    {
        var source = SyncSource.Choose(false, false, PartyLeader, OutOfDate, Captured(Now.AddMinutes(-2)), Now);
        Assert.Equal(SyncSourceKind.CapturedListing, source.Kind);
        Assert.Contains("Party Leader@Twintania's listing", source.Reason);
        Assert.Contains("2 min ago", source.Reason);
    }

    [Fact]
    public void WithNeitherUsableTheReasonSaysWhyForBoth()
    {
        var source = SyncSource.Choose(false, false, PartyLeader, OutOfDate, Captured(Now.AddMinutes(-7)), Now);
        Assert.Equal(SyncSourceKind.None, source.Kind);
        Assert.Contains("out of date", source.Reason);
        Assert.Contains("last seen 7 min ago", source.Reason);
    }

    [Fact]
    public void WithNothingSeenTheMemberIsToldWhereToLook()
    {
        var source = SyncSource.Choose(false, false, PartyLeader, null, null, Now);
        Assert.Equal(SyncSourceKind.None, source.Kind);
        Assert.Contains("Open Recruitment Criteria for your party, or find Party Leader@Twintania's listing", source.Reason);

        var someoneElses = SyncSource.Choose(false, false, PartyLeader, null, Captured(Now, recruiter: 0xEEEE), Now);
        Assert.Equal(SyncSourceKind.None, someoneElses.Kind);
    }

    [Fact]
    public void WithoutAPartyThereIsNothingToSync()
        => Assert.Equal(SyncSourceKind.None, SyncSource.Choose(false, false, null, Usable, Captured(Now), Now).Kind);

    [Fact]
    public void ThePartyLeaderOfAFullPartyWhoseListingClosedUsesTheParty()
    {
        var source = SyncSource.Choose(true, false, PartyLeader, null, null, Now, partyFull: true);
        Assert.Equal(SyncSourceKind.Party, source.Kind);
        Assert.Contains("the job they're on now", source.Reason);
    }

    [Fact]
    public void ThePartyLeadersListingStillUpComesBeforeTheFullParty()
        => Assert.Equal(SyncSourceKind.OwnListing, SyncSource.Choose(true, true, PartyLeader, null, null, Now, partyFull: true).Kind);

    [Fact]
    public void AMemberOfAFullPartyUsesThePartyOverAReceivedListing()
        => Assert.Equal(SyncSourceKind.Party, SyncSource.Choose(false, false, PartyLeader, OutOfDate, Captured(Now), Now, partyFull: true).Kind);

    [Fact]
    public void AMembersUsableCriteriaComeBeforeTheFullParty()
        => Assert.Equal(SyncSourceKind.Criteria, SyncSource.Choose(false, false, PartyLeader, Usable, null, Now, partyFull: true).Kind);
}
