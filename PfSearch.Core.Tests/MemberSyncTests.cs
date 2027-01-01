using PfSearch.Core.Drafting;
using PfSearch.Core.Jobs;
using PfSearch.Core.Model;

namespace PfSearch.Core.Tests;

/// <summary>
/// The owner's case: they co-lead on pfsear.ch and sit in the party, but Party Leader (PLD) owns the listing.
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
        Assert.Contains(draft.Blockers, b => b.Contains("A seat is registered as BLM, but nobody else in your party is on that job now") && b.Contains("out of date"));
    }

    [Fact]
    public void AMemberWhoSwitchedJobSinceJoiningIsRefusedPointingAtTheSourcesThatPlaceByWho()
    {
        // No content ids in a received listing: seat 2 says SAM, and the only candidate is on DRG now.
        var draft = MemberSyncBuilder.Build(OwnersListing(), [PartyLeader, Me with { JobCode = "DRG" }], 0, Now);

        Assert.False(draft.CanSend);
        Assert.Empty(draft.Seats);
        var blocker = Assert.Single(draft.Blockers);
        Assert.Contains("A seat is registered as SAM", blocker);
        Assert.Contains("switched job since joining", blocker);
        Assert.Contains("Open Recruitment Criteria, or your party's listing's details", blocker);
    }

    [Fact]
    public void APartyLeaderWhoSwitchedJobIsRefusedToo()
    {
        var draft = MemberSyncBuilder.Build(OwnersListing(), [PartyLeader with { JobCode = "WAR" }, Me], 0, Now);

        Assert.Contains(draft.Blockers, b => b.Contains("The party leader's seat is registered as PLD, but they aren't on that job now"));
    }

    [Fact]
    public void SeatOneMustBeThePartyLeader()
    {
        var listing = Listing(2, 2, new CapturedSeat(Mask("SAM"), Sam), new CapturedSeat(Mask("PLD"), Pld));

        var draft = MemberSyncBuilder.Build(listing, [PartyLeader, Me], 0, Now);

        Assert.Contains(draft.Blockers, b => b.Contains("The party leader's seat"));
    }

    [Fact]
    public void ADifferentNumberOfPeopleRefuses()
    {
        var draft = MemberSyncBuilder.Build(OwnersListing(), [PartyLeader, Me, OtherSam], 0, Now);

        Assert.False(draft.CanSend);
        Assert.Contains(draft.Blockers, b => b.Contains("shows 2 people") && b.Contains("has 3"));
    }

    [Fact]
    public void WhoeverJoinedSinceTakesTheOpenSeatForTheirJob()
    {
        // The game doesn't send the listing again: it still shows the party leader and a SAM, with two melee seats open.
        var melee = Mask("MNK", "DRG", "NIN", "SAM", "RPR", "VPR");
        var listing = Listing(5, 2,
            new CapturedSeat(Mask("PLD"), Pld, 0xAAAA),
            new CapturedSeat(Mask("SAM"), Sam, 0xBBBB),
            new CapturedSeat(Mask("WHM", "AST"), 0),
            new CapturedSeat(melee, 0),
            new CapturedSeat(melee, 0));
        var dragoon = new SeatedMember("New Dragoon", "Odin", "DRG", 0xDDDD);

        var draft = MemberSyncBuilder.Build(listing, [PartyLeader, Me, dragoon], 0, Now);

        Assert.True(draft.CanSend, string.Join(" ", draft.Blockers));
        Assert.Empty(draft.Warnings);
        Assert.Equal(new Occupant("New Dragoon", "Odin", "DRG"), draft.Seats[3].Occupant);
        Assert.Equal(["WHM", "AST"], draft.Seats[2].Open);
        Assert.NotNull(draft.Seats[4].Open);
    }

    [Fact]
    public void WhoeverJoinedSinceIsFoundByJobWithoutContentIds()
    {
        var healer = new SeatedMember("New Healer", "Odin", "AST", 0xDDDD);

        var draft = MemberSyncBuilder.Build(OwnersListing(), [PartyLeader, Me, healer], 0, Now);

        Assert.True(draft.CanSend, string.Join(" ", draft.Blockers));
        Assert.Equal("New Healer", draft.Seats[2].Occupant!.Name);
    }

    [Fact]
    public void ASeatThatCantBeToldIsNotGuessed()
    {
        var listing = Listing(4, 2,
            new CapturedSeat(Mask("PLD"), Pld, 0xAAAA),
            new CapturedSeat(Mask("SAM"), Sam, 0xBBBB),
            new CapturedSeat(Mask("DRG", "SAM"), 0),
            new CapturedSeat(Mask("DRG", "BLM"), 0));
        var dragoon = new SeatedMember("New Dragoon", "Odin", "DRG", 0xDDDD);
        SeatedMember[] party = [PartyLeader, Me, dragoon];

        Assert.False(MemberSyncBuilder.Build(listing, party, 0, Now).CanSend);
        Assert.False(JoinedSince.LinesUp(listing, party));

        // With a BLM joining too, both seats are taken whichever way round it went.
        Assert.True(MemberSyncBuilder.Build(listing, [.. party, new SeatedMember("New Mage", "Odin", "BLM", 0xEEEE)], 0, Now).CanSend);
    }

    [Fact]
    public void SomeoneWhoLeftIsNotCaughtUpWith()
    {
        var listing = Listing(4, 2,
            new CapturedSeat(Mask("PLD"), Pld, 0xAAAA),
            new CapturedSeat(Mask("SAM"), Sam, 0xCCCC), // Other Sam, who left
            new CapturedSeat(Mask("WHM"), 0),
            new CapturedSeat(Mask("DRG"), 0));
        SeatedMember[] party = [PartyLeader, new("New Healer", "Odin", "WHM", 0xDDDD), new("New Dragoon", "Odin", "DRG", 0xEEEE)];

        Assert.Same(listing, JoinedSince.Seat(listing, party));
        Assert.False(MemberSyncBuilder.Build(listing, party, 0, Now).CanSend);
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
        Assert.Contains(noJob.Blockers, b => b.Contains("A seat only takes GLA/BLU"));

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


public class ListingDetailsTests
{
    private const uint Pld = 19, Sam = 34;
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-11T20:00:00+00:00");

    private static readonly SeatedMember PartyLeader = new("Party Leader", "Twintania", "PLD", 0xAAAA, IsPartyLeader: true);
    private static readonly SeatedMember Me = new("Co Leader", "Omega", "SAM", 0xBBBB, IsLocalPlayer: true);
    private static readonly SeatedMember OtherSam = new("Other Sam", "Lich", "SAM", 0xCCCC);

    private static CapturedListing Details(params CapturedSeat[] seats)
        => new(1, "Party Leader", "Twintania", 0xAAAA, seats, seats.Length, seats.Count(s => s.IsFilled), 1, Now, FromDetails: true);

    [Fact]
    public void ContentIdsFromAListingsDetailsPlaceMembersExactly()
    {
        // Two SAMs: by job they'd go in party order (Other Sam first); the details say otherwise.
        var listing = Details(
            new CapturedSeat(PartyFinderSlotMask.ForJob("PLD"), Pld, 0xAAAA),
            new CapturedSeat(PartyFinderSlotMask.ForJob("SAM"), Sam, 0xBBBB),
            new CapturedSeat(PartyFinderSlotMask.ForJob("SAM"), Sam, 0xCCCC));

        var draft = MemberSyncBuilder.Build(listing, [PartyLeader, OtherSam, Me], 0, Now);

        Assert.True(draft.CanSend);
        Assert.Equal("Co Leader", draft.Seats[1].Occupant!.Name);
        Assert.Equal("Other Sam", draft.Seats[2].Occupant!.Name);
    }

    [Fact]
    public void WithoutUsableContentIdsItFallsBackToJobs()
    {
        var listing = Details(
            new CapturedSeat(PartyFinderSlotMask.ForJob("PLD"), Pld, 0xAAAA),
            new CapturedSeat(PartyFinderSlotMask.ForJob("SAM"), Sam, 0xDDDD)); // not in the party

        var draft = MemberSyncBuilder.Build(listing, [PartyLeader, Me], 0, Now);

        Assert.True(draft.CanSend);
        Assert.Equal("Co Leader", draft.Seats[1].Occupant!.Name);
    }

    [Fact]
    public void WithContentIdsAMemberWhoSwitchedJobKeepsTheJobTheirSeatRecords()
    {
        var listing = Details(
            new CapturedSeat(PartyFinderSlotMask.ForJob("PLD"), Pld, 0xAAAA),
            new CapturedSeat(PartyFinderSlotMask.ForJob("SAM"), Sam, 0xBBBB));

        var draft = MemberSyncBuilder.Build(listing, [PartyLeader with { JobCode = "WAR" }, Me with { JobCode = "DRG" }], 0, Now);

        Assert.True(draft.CanSend, string.Join(" ", draft.Blockers));
        Assert.Equal(new Occupant("Party Leader", "Twintania", "PLD"), draft.Seats[0].Occupant);
        Assert.Equal(new Occupant("Co Leader", "Omega", "SAM"), draft.Seats[1].Occupant);
        Assert.Equal("registered SAM, now on DRG", draft.SeatJobs![1]!.Describe());
    }
}
