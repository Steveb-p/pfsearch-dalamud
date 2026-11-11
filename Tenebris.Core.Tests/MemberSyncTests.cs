using Tenebris.Core.Drafting;
using Tenebris.Core.Jobs;
using Tenebris.Core.Model;

namespace Tenebris.Core.Tests;

/// <summary>
/// The owner's case: they co-lead on tenebris and sit in the party, but Party Leader (PLD) owns the listing.
/// </summary>
public class MemberSyncBuilderTests
{
    private const uint Pld = 19, Sam = 34, Whm = 24, Ast = 33, Blm = 25, Crp = 8;
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-11T20:00:00+00:00");

    private static readonly SeatedMember PartyLeader = new("Party Leader", "Twintania", "PLD", 0xAAAA, IsPartyLeader: true);
    private static readonly SeatedMember Me = new("Co Leader", "Omega", "SAM", 0xBBBB, IsLocalPlayer: true);
    private static readonly SeatedMember OtherSam = new("Other Sam", "Lich", "SAM", 0xCCCC);

    private static ulong Mask(params string[] codes) => PartyFinderSlotMask.ForJobs(codes);

    private static CapturedListing Listing(int slotsAvailable, int slotsFilled, params CapturedSeat[] seats)
    {
        var all = seats.Concat(Enumerable.Repeat(new CapturedSeat(0, 0), 8 - seats.Length)).ToList();
        return new CapturedListing(1234, "Party Leader", "Twintania", 0xAAAA, all, slotsAvailable, slotsFilled, 1, Now.AddSeconds(-30));
    }

    /// <summary>PLD leader and a SAM in, one WHM/AST seat open; the other five omitted (beyond the 3 shown).</summary>
    private static CapturedListing OwnersListing() => Listing(3, 2,
        new CapturedSeat(Mask("PLD"), Pld),
        new CapturedSeat(Mask("SAM"), Sam),
        new CapturedSeat(Mask("WHM", "AST"), 0));

    [Fact]
    public void FilledSeatsBecomeOccupantsAndOpenSeatsOpenInListingOrder()
    {
        var draft = MemberSyncBuilder.Build(OwnersListing(), [PartyLeader, Me], 0, Now);

        Assert.True(draft.CanSend, string.Join(" ", draft.Blockers));
        Assert.Equal(new Occupant("Party Leader", "Twintania", "PLD"), draft.Seats[0].Occupant);
        Assert.Equal(new Occupant("Co Leader", "Omega", "SAM"), draft.Seats[1].Occupant);
        Assert.Equal(["WHM", "AST"], draft.Seats[2].Open);
        Assert.Equal(3, draft.Seats.Count); // the omitted seats aren't sent
        Assert.Empty(draft.Warnings);
    }

    [Fact]
    public void SeatsBeyondSlotsAvailableOrWithNoJobsAreOmitted()
    {
        var listing = Listing(4, 1,
            new CapturedSeat(Mask("PLD"), Pld),
            new CapturedSeat(Mask("BLM"), 0),
            new CapturedSeat(0, 0), // within the count but empty: treated as omitted
            new CapturedSeat(Mask("WHM"), 0),
            new CapturedSeat(Mask("SAM"), 0)); // beyond the 4 shown

        var draft = MemberSyncBuilder.Build(listing, [PartyLeader], 0, Now);

        Assert.Equal(3, draft.Seats.Count);
        Assert.Equal(["BLM"], draft.Seats[1].Open);
        Assert.Equal(["WHM"], draft.Seats[2].Open);
    }

    [Fact]
    public void TwoMembersOnTheSameJobFillSeatsInPartyOrder()
    {
        var listing = Listing(4, 3,
            new CapturedSeat(Mask("PLD"), Pld),
            new CapturedSeat(Mask("SAM"), Sam),
            new CapturedSeat(Mask("SAM"), Sam),
            new CapturedSeat(Mask("BLM"), 0));

        var draft = MemberSyncBuilder.Build(listing, [PartyLeader, OtherSam, Me], 0, Now);

        Assert.True(draft.CanSend);
        Assert.Equal("Other Sam", draft.Seats[1].Occupant!.Name);
        Assert.Equal("Co Leader", draft.Seats[2].Occupant!.Name);
    }

    [Fact]
    public void AJobNobodyInThePartyIsOnRefuses()
    {
        var listing = Listing(3, 2,
            new CapturedSeat(Mask("PLD"), Pld),
            new CapturedSeat(Mask("BLM"), Blm), // someone on BLM, but the party's other member is a SAM
            new CapturedSeat(Mask("WHM"), 0));

        var draft = MemberSyncBuilder.Build(listing, [PartyLeader, Me], 0, Now);

        Assert.False(draft.CanSend);
        Assert.Empty(draft.Seats);
        Assert.Contains(draft.Blockers, b => b.Contains("Seat 2 shows someone on BLM") && b.Contains("out of date"));
    }

    [Fact]
    public void SeatOneMustBeThePartyLeader()
    {
        var listing = Listing(2, 2, new CapturedSeat(Mask("SAM"), Sam), new CapturedSeat(Mask("PLD"), Pld));

        var draft = MemberSyncBuilder.Build(listing, [PartyLeader, Me], 0, Now);

        Assert.Contains(draft.Blockers, b => b.Contains("Seat 1") && b.Contains("party leader isn't"));
    }

    [Fact]
    public void ADifferentNumberOfPeopleRefuses()
    {
        var draft = MemberSyncBuilder.Build(OwnersListing(), [PartyLeader, Me, OtherSam], 0, Now);

        Assert.False(draft.CanSend);
        Assert.Contains(draft.Blockers, b => b.Contains("shows 2 people") && b.Contains("has 3"));
    }

    [Fact]
    public void AStaleListingRefuses()
    {
        var stale = OwnersListing() with { SeenAt = Now.AddMinutes(-6) };

        var draft = MemberSyncBuilder.Build(stale, [PartyLeader, Me], 0, Now);

        Assert.False(draft.CanSend);
        Assert.Contains(draft.Blockers, b => b.Contains("last seen 6 min ago"));
        Assert.True(OwnersListing().IsFresh(Now));
        Assert.False(stale.IsFresh(Now));
    }

    [Fact]
    public void TheSameChecksAsTheLeadersSyncApply()
    {
        var crafter = MemberSyncBuilder.Build(
            Listing(2, 2, new CapturedSeat(Mask("PLD"), Pld), new CapturedSeat(0, Crp)),
            [PartyLeader, Me with { JobCode = null }], 0, Now);
        Assert.Contains(crafter.Blockers, b => b.Contains("Co Leader@Omega is on a non-combat job"));

        var noJob = MemberSyncBuilder.Build(Listing(2, 1, new CapturedSeat(Mask("PLD"), Pld), new CapturedSeat(Mask("GLA", "BLU"), 0)), [PartyLeader], 0, Now);
        Assert.Contains(noJob.Blockers, b => b.Contains("Seat 2 only takes GLA/BLU"));

        var full = Listing(8, 1, [new CapturedSeat(Mask("PLD"), Pld), .. Enumerable.Repeat(new CapturedSeat(Mask("BLM"), 0), 7)]);
        Assert.True(MemberSyncBuilder.Build(full, [PartyLeader], 0, Now).CanSend);
        Assert.Contains(MemberSyncBuilder.Build(full, [PartyLeader], 1, Now).Blockers, b => b.Contains("make 9"));
    }

    [Fact]
    public void AnAllianceListingRefuses()
    {
        var draft = MemberSyncBuilder.Build(OwnersListing() with { Parties = 3 }, [PartyLeader, Me], 0, Now);
        Assert.Contains(draft.Blockers, b => b.Contains("alliance"));
    }

    [Fact]
    public void AFilledCountThatDisagreesIsOnlyAWarning()
    {
        var draft = MemberSyncBuilder.Build(OwnersListing() with { SlotsFilled = 3 }, [PartyLeader, Me], 0, Now);
        Assert.True(draft.CanSend);
        Assert.Contains(draft.Warnings, w => w.Contains("says 3"));
    }

    [Theory]
    [InlineData(0xAAAAUL, "Someone Else", "Elsewhere", true)] // same content id wins
    [InlineData(0xDDDDUL, "Party Leader", "Twintania", false)] // a different content id: someone else
    [InlineData(0UL, "party leader", "TWINTANIA", true)] // no content id: name and home world
    [InlineData(0UL, "Party Leader", "Omega", false)]
    public void TheListingIsMatchedToThePartyLeader(ulong contentId, string name, string world, bool expected)
    {
        var listing = OwnersListing() with { RecruiterContentId = contentId, RecruiterName = name, RecruiterHomeWorld = world };
        Assert.Equal(expected, listing.IsListingOf(PartyLeader));
    }
}

public class SyncSourceTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-11T20:00:00+00:00");
    private static readonly SeatedMember PartyLeader = new("Party Leader", "Twintania", "PLD", 0xAAAA, IsPartyLeader: true);

    private static CapturedListing Captured(DateTimeOffset seenAt, ulong recruiter = 0xAAAA)
        => new(1, "Party Leader", "Twintania", recruiter, [], 0, 0, 1, seenAt);

    [Fact]
    public void ThePartyLeaderWithTheirListingUpUsesTheirOwnListing()
    {
        var source = SyncSource.Choose(true, true, PartyLeader, Captured(Now), Now);
        Assert.Equal(SyncSourceKind.OwnListing, source.Kind);
    }

    [Fact]
    public void ThePartyLeaderWithoutAListingCantSync()
    {
        var source = SyncSource.Choose(true, false, PartyLeader, null, Now);
        Assert.Equal(SyncSourceKind.None, source.Kind);
        Assert.Contains("listing up first", source.Reason);
    }

    [Fact]
    public void AMemberWithAFreshCapturedListingUsesIt()
    {
        var source = SyncSource.Choose(false, false, PartyLeader, Captured(Now.AddMinutes(-2)), Now);
        Assert.Equal(SyncSourceKind.CapturedListing, source.Kind);
        Assert.Contains("Party Leader@Twintania's listing", source.Reason);
        Assert.Contains("2 min ago", source.Reason);
    }

    [Fact]
    public void AMemberWithAStaleListingIsToldToLookAgain()
    {
        var source = SyncSource.Choose(false, false, PartyLeader, Captured(Now.AddMinutes(-7)), Now);
        Assert.Equal(SyncSourceKind.None, source.Kind);
        Assert.Contains("last seen 7 min ago", source.Reason);
        Assert.Contains("Open the Party Finder", source.Reason);
    }

    [Fact]
    public void AMemberWithoutTheirLeadersListingIsToldToFindIt()
    {
        Assert.Equal(SyncSourceKind.None, SyncSource.Choose(false, false, PartyLeader, null, Now).Kind);
        var someoneElses = SyncSource.Choose(false, false, PartyLeader, Captured(Now, recruiter: 0xEEEE), Now);
        Assert.Equal(SyncSourceKind.None, someoneElses.Kind);
        Assert.Contains("find their listing", someoneElses.Reason);
    }

    [Fact]
    public void WithoutAPartyThereIsNothingToSync()
        => Assert.Equal(SyncSourceKind.None, SyncSource.Choose(false, false, null, Captured(Now), Now).Kind);
}
