using Tenebris.Core.Drafting;
using Tenebris.Core.Jobs;
using Tenebris.Core.Model;
using Tenebris.Core.Reconciliation;
using static Tenebris.Core.Tests.TestData;

namespace Tenebris.Core.Tests;

/// <summary>
/// The party's listing compared with the recruitment. The owner's screenshot: Clarissa (SGE, leading) and Corinna
/// (SAM) seated; open seats for two tanks, WHM/AST, melee, ranged and casters. The recruitment opened from it.
/// </summary>
public class ListingDiffTests
{
    private static readonly Character Clarissa = Char(3, "Clarissa Fenwood", "Twintania");
    private static readonly Occupant Corinna = new("Corinna Wexley", "Louisoix", "SAM");
    private static readonly Character Tank = Char(20, "Late Tank", "Omega");

    private static readonly IReadOnlyList<PartyMember> Party =
        [new(Clarissa.Name, Clarissa.World, "SGE", IsLocalPlayer: true), new(Corinna.Name!, Corinna.World!, "SAM")];

    private static ulong Mask(params string[] codes) => PartyFinderSlotMask.ForJobs(codes);

    /// <summary>As opened from the listing: Clarissa's slot, the six open seats, then Corinna as an occupant.</summary>
    private static Recruitment OwnersRecruitment(params Slot[] overrides)
    {
        var slots = new List<Slot>
        {
            TakenSlot(0, ["SGE"], Accepted(1, 0, Clarissa, "SGE")),
            OpenSlot(1, Tanks),
            OpenSlot(2, Tanks),
            OpenSlot(3, PureHealers),
            OpenSlot(4, Melee),
            OpenSlot(5, Ranged),
            OpenSlot(6, Casters),
            new() { Position = 7, AcceptedJobs = ["SAM"], Occupant = Corinna },
        };
        foreach (var slot in overrides)
        {
            slots[slots.FindIndex(s => s.Position == slot.Position)] = slot;
        }

        return OpenRecruitment() with
        {
            Leader = new RecruitmentLeader { User = new User { Id = 1, Character = Clarissa }, Character = Clarissa },
            Slots = slots,
            Registrations = slots.Where(s => s.Accepted != null).Select(s => s.Accepted!).ToList(),
        };
    }

    private static IReadOnlyList<DesiredSlot> Desired(Recruitment? recruitment = null)
        => Reconciler.Compute(recruitment ?? OwnersRecruitment(), Party).Slots;

    private static LiveSeat Taken(string job) => new(PartyFinderSlotMask.ForJob(job), true);

    private static LiveSeat Open(params string[] jobs) => new(Mask(jobs), false);

    private static readonly LiveSeat Omitted = new(PartyFinderSlotMask.Omitted, false);

    /// <summary>The screenshot's listing, seat for seat.</summary>
    private static IReadOnlyList<LiveSeat> OwnersListing()
        => [Taken("SGE"), Taken("SAM"), Open(Tanks), Open(Tanks), Open(PureHealers), Open(Melee), Open(Ranged), Open(Casters)];

    [Fact]
    public void TheOwnersListingMatchesTheRecruitmentOpenedFromIt()
    {
        var comparison = ListingDiff.Compare(Desired(), OwnersListing(), 2);

        Assert.True(comparison.Matches, string.Join("; ", comparison.ForOwner().Select(c => c.Description)) + comparison.Problem);
        Assert.Empty(comparison.ForOwner());
        Assert.Equal(0, comparison.ExpectedOmitted);
        Assert.Equal(0, comparison.ActualOmitted);
    }

    [Fact]
    public void OpenSeatsInAnotherOrderStillMatch()
    {
        IReadOnlyList<LiveSeat> reordered = [Taken("SGE"), Taken("SAM"), Open(Casters), Open(Tanks), Open(Melee), Open(PureHealers), Open(Tanks), Open(Ranged)];

        Assert.True(ListingDiff.Compare(Desired(), reordered, 2).Matches);
    }

    [Fact]
    public void BaseClassesAndLimitedJobsInASeatAreIgnored()
    {
        IReadOnlyList<LiveSeat> wholeRoles =
        [
            Taken("SGE"), Taken("SAM"),
            Open(["GLA", "MRD", .. Tanks]), Open(Tanks), Open(["CNJ", .. PureHealers]),
            Open(["PGL", "LNC", "ROG", "BST", .. Melee]), Open(["ARC", .. Ranged]), Open(["THM", "ACN", "BLU", .. Casters]),
        ];

        Assert.Empty(ListingDiff.Compare(Desired(), wholeRoles, 2).ForOwner());
    }

    [Fact]
    public void ADifferenceIsWordedWithoutTheBaseClasses()
    {
        var seats = OwnersListing().ToList();
        seats[4] = Open("CNJ", "WHM");

        var change = Assert.Single(ListingDiff.Compare(Desired(), seats, 2).ForMember());

        Assert.Equal("Ask the party leader to change a seat open for WHM to take WHM/AST", change.Description);
    }

    [Fact]
    public void ASeatOpenForBaseClassesOnlyIsStillOpen()
    {
        var seats = OwnersListing().ToList();
        seats[2] = Open("GLA");

        var change = Assert.Single(ListingDiff.Compare(Desired(), seats, 2).ForOwner());

        Assert.Equal(ChangeKind.JobsDiffer, change.Kind);
        Assert.Contains("GLA", change.Description);
    }

    [Fact]
    public void OccupiedSeatsAreNotCompared()
    {
        // Clarissa's seat says WHM (she switched), Corinna sits in what was a melee seat, and they're not first.
        IReadOnlyList<LiveSeat> listing = [Open(Tanks), Taken("WHM"), Open(Tanks), new(Mask(Melee), true), Open(PureHealers), Open(Melee), Open(Ranged), Open(Casters)];

        Assert.True(ListingDiff.Compare(Desired(), listing, 2).Matches);
    }

    [Fact]
    public void OneMaskDifferingIsTheOnlyChange()
    {
        IReadOnlyList<LiveSeat> listing = [Taken("SGE"), Taken("SAM"), Open(Tanks), Open(Tanks), Open(Healers), Open(Melee), Open(Ranged), Open(Casters)];

        var comparison = ListingDiff.Compare(Desired(), listing, 2);

        var mismatch = Assert.Single(comparison.Mismatches);
        Assert.Equal(ChangeKind.JobsDiffer, mismatch.Kind);
        Assert.Equal(3, mismatch.Slot!.Position);
        Assert.Equal("Open for WHM/AST, but the listing's seat takes WHM/SCH/AST/SGE", Assert.Single(comparison.ForOwner()).Description);
        Assert.Equal("Ask the party leader to change a healer seat to take WHM/AST", Assert.Single(comparison.ForMember()).Description);
    }

    [Fact]
    public void AReservedSlotStillOpenInTheListingShouldBeOmitted()
    {
        // A tank was accepted but isn't in the party: their slot is omitted so a random can't take it.
        var recruitment = OwnersRecruitment(TakenSlot(2, Tanks, Accepted(5, 2, Tank, "DRK")));

        var comparison = ListingDiff.Compare(Desired(recruitment), OwnersListing(), 2);

        Assert.Equal(1, comparison.ExpectedOmitted);
        Assert.Equal(0, comparison.ActualOmitted);
        var mismatch = Assert.Single(comparison.Mismatches);
        Assert.Equal(ChangeKind.SeatToOmit, mismatch.Kind);
        Assert.Equal("Late Tank@Omega", mismatch.Slot!.MemberNameWithWorld);
        Assert.Equal("Ask the party leader to omit a tank seat (reserved for Late Tank@Omega, who isn't in the party yet)",
            Assert.Single(comparison.ForMember()).Description);
        Assert.StartsWith("Omit the seat reserved for Late Tank@Omega (DRK)", Assert.Single(comparison.ForOwner()).Description);
    }

    [Fact]
    public void AnOmittedSeatThatShouldBeOpen()
    {
        IReadOnlyList<LiveSeat> listing = [Taken("SGE"), Taken("SAM"), Open(Tanks), Open(Tanks), Open(PureHealers), Open(Melee), Open(Ranged), Omitted];

        var comparison = ListingDiff.Compare(Desired(), listing, 2);

        Assert.Equal(0, comparison.ExpectedOmitted);
        Assert.Equal(1, comparison.ActualOmitted);
        Assert.Equal(ChangeKind.SeatToOpen, Assert.Single(comparison.Mismatches).Kind);
        Assert.Equal("Ask the party leader to open a seat for BLM/SMN/RDM/PCT", Assert.Single(comparison.ForMember()).Description);
    }

    [Fact]
    public void AnOpenSeatNoSlotNeedsShouldBeOmitted()
    {
        // A seven-slot recruitment in an eight-seat listing: the eighth seat is omitted.
        var recruitment = OwnersRecruitment() with { Slots = OwnersRecruitment().Slots.Where(s => s.Position != 5).ToList() };

        var comparison = ListingDiff.Compare(Desired(recruitment), OwnersListing(), 2);

        var mismatch = Assert.Single(comparison.Mismatches);
        Assert.Null(mismatch.Slot);
        Assert.Equal("Ask the party leader to omit a seat open for BRD/MCH/DNC: the recruitment has no open slot for it", Assert.Single(comparison.ForMember()).Description);
        Assert.Equal("The listing has a seat open for BRD/MCH/DNC that no open slot needs: omit it", Assert.Single(comparison.ForOwner()).Description);
    }

    [Fact]
    public void ANumberOfPeopleThatDoesntMatchThePartyIsntCompared()
    {
        IReadOnlyList<LiveSeat> listing = [Taken("SGE"), Open(Melee), Open(Tanks), Open(Tanks), Open(PureHealers), Open(Melee), Open(Ranged), Open(Casters)];

        var comparison = ListingDiff.Compare(Desired(), listing, 2);

        Assert.False(comparison.Compared);
        Assert.False(comparison.Matches);
        Assert.Contains("seats 1 people but the party has 2", comparison.Problem);
        Assert.Empty(comparison.ForOwner());
    }

    [Fact]
    public void ChangeKeysAreStableAndDistinct()
    {
        var recruitment = OwnersRecruitment(OpenSlot(1, "PLD"), OpenSlot(2, "PLD"));

        var first = ListingDiff.Compare(Desired(recruitment), OwnersListing(), 2).ForOwner().Select(c => c.Key).ToList();
        var again = ListingDiff.Compare(Desired(recruitment), OwnersListing(), 2).ForOwner().Select(c => c.Key).ToList();

        Assert.Equal(2, first.Count);
        Assert.Equal(first, again);
        Assert.Equal(2, first.Distinct().Count());
    }

    [Fact]
    public void WithoutAListingEverySlotIsListed()
    {
        var changes = ListingDiff.WithoutListing(Desired());

        Assert.Equal(8, changes.Count);
        Assert.All(changes, c => Assert.Equal(ChangeKind.NotPosted, c.Kind));
    }

    [Theory]
    [InlineData(new[] { "PLD", "WAR", "DRK", "GNB" }, "a tank seat")]
    [InlineData(new[] { "WHM", "SCH", "AST", "SGE" }, "a healer seat")]
    [InlineData(new[] { "WHM", "AST" }, "a seat open for WHM/AST")]
    [InlineData(new[] { "MNK", "DRG", "NIN", "SAM", "RPR", "VPR", "BRD", "MCH", "DNC", "BLM", "SMN", "RDM", "PCT" }, "a DPS seat")]
    public void SeatsAreNamedByRoleWhenTheyTakeAWholeOne(string[] jobs, string expected)
        => Assert.Equal(expected, ListingDiff.SeatName(Mask(jobs)));
}

/// <summary>A member's sources, turned into seats to compare.</summary>
public class MemberListingSourceTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-11T21:40:00+00:00");

    [Fact]
    public void ASlotWithAPositionIsNamedByIt()
    {
        var slot = new DesiredSlot { Position = 6, Label = "R1", Kind = SlotKind.Open, AcceptedJobs = ["BRD"], Mask = PartyFinderSlotMask.ForJob("BRD") };

        Assert.Equal("R1: open for BRD", Assert.Single(ListingDiff.WithoutListing([slot])).Description);
        Assert.Equal("Open for BRD", Assert.Single(ListingDiff.WithoutListing([slot with { Label = null }])).Description);
    }

    [Fact]
    public void AListPageShowsOnlyTheSeatsNotOmittedSoTheRestArePaddedAsOmitted()
    {
        // Two people in, one WHM/AST seat open; the other five omitted, beyond the three shown.
        var listing = new CapturedListing(1, "Morwen Ka'lir", "Twintania", 0x10,
        [
            new CapturedSeat(PartyFinderSlotMask.ForJob("VPR"), 41), new CapturedSeat(PartyFinderSlotMask.ForJob("SGE"), 40),
            new CapturedSeat(PartyFinderSlotMask.ForJobs(PureHealers), 0),
            .. Enumerable.Repeat(new CapturedSeat(0, 0), 5),
        ], 3, 2, 1, Now)
        { PartySize = 8 };

        var seats = ListingDiff.SeatsOf(listing);

        Assert.Equal(8, seats.Count);
        Assert.Equal(2, seats.Count(s => s.Occupied));
        Assert.Equal(5, seats.Count(s => !s.Occupied && s.Mask == PartyFinderSlotMask.Omitted));
    }

    private static readonly SeatedMember Morwen = new("Morwen Ka'lir", "Twintania", "VPR", 0x10, IsPartyLeader: true);
    private static readonly SeatedMember Clarissa = new("Clarissa Fenwood", "Twintania", "SGE", 0x20, IsLocalPlayer: true);
    private static readonly IReadOnlyList<SeatedMember> Party = [Morwen, Clarissa];

    private static CriteriaSnapshot Criteria(bool windowOpen = true, int minutesAgo = 0) => new(
    [
        new ListingSeat(0, PartyFinderSlotMask.ForJob("VPR"), 0x10),
        new ListingSeat(1, PartyFinderSlotMask.ForJob("SGE"), 0x20),
        new ListingSeat(2, PartyFinderSlotMask.ForJobs(PureHealers), 0),
    ], Now.AddMinutes(-minutesAgo), windowOpen);

    private static CapturedListing Received(bool details, int minutesAgo) => new(1, "Morwen Ka'lir", "Twintania", 0x10,
    [
        new CapturedSeat(PartyFinderSlotMask.ForJob("VPR"), 41), new CapturedSeat(PartyFinderSlotMask.ForJob("SGE"), 40),
        new CapturedSeat(PartyFinderSlotMask.ForJobs(PureHealers), 0),
    ], 3, 2, 1, Now.AddMinutes(-minutesAgo), details)
    { PartySize = 3 };

    [Fact]
    public void UsableCriteriaComeFirst()
    {
        var source = MemberListingSource.Choose(Criteria(), Received(true, 0), Party, Now);

        Assert.Equal("the party's Recruitment Criteria, open now", source.Description);
        Assert.Equal(3, source.Seats!.Count);
    }

    [Fact]
    public void WhoeverJoinedSinceIsSeatedInEitherSource()
    {
        SeatedMember[] party = [.. Party, new("New Healer", "Odin", "WHM", 0x30)];

        Assert.All(MemberListingSource.Choose(Criteria(), null, party, Now).Seats!, s => Assert.True(s.Occupied));
        Assert.Equal(3, MemberListingSource.Choose(null, Received(details: true, minutesAgo: 1), party, Now).Seats!.Count(s => s.Occupied));
    }

    [Fact]
    public void StaleCriteriaFallBackToTheListingsDetailsWithTheirAge()
    {
        var source = MemberListingSource.Choose(Criteria(windowOpen: false, minutesAgo: 10), Received(details: true, minutesAgo: 2), Party, Now);

        Assert.Equal("the party's listing details, seen 2 min ago", source.Description);
        Assert.NotNull(source.Seats);
    }

    [Fact]
    public void AListPageSaysSo()
        => Assert.Equal("the party's listing as the Party Finder list showed it 1 min ago",
            MemberListingSource.Choose(null, Received(details: false, minutesAgo: 1), Party, Now).Description);

    [Fact]
    public void WithNoFreshSourceItSaysWhatToOpen()
    {
        var source = MemberListingSource.Choose(null, Received(details: false, minutesAgo: 30), Party, Now);

        Assert.Null(source.Seats);
        Assert.Contains("last seen 30 min ago", source.Problem);
        Assert.Contains("open its Recruitment Criteria, or your party's listing's details", source.Problem);
    }

    [Fact]
    public void AMembersComparisonIsWordedForThePartyLeader()
    {
        var source = MemberListingSource.Choose(Criteria(), null, Party, Now);
        var desired = new List<DesiredSlot>
        {
            new() { Position = 0, Kind = SlotKind.Seated, AcceptedJobs = ["VPR"], Mask = PartyFinderSlotMask.ForJob("VPR"), MemberName = "Morwen Ka'lir", MemberWorld = "Twintania", MemberJob = "VPR" },
            new() { Position = 1, Kind = SlotKind.Seated, AcceptedJobs = ["SGE"], Mask = PartyFinderSlotMask.ForJob("SGE"), MemberName = "Clarissa Fenwood", MemberWorld = "Twintania", MemberJob = "SGE" },
            new() { Position = 2, Kind = SlotKind.Open, AcceptedJobs = ["WHM"], Mask = PartyFinderSlotMask.ForJob("WHM") },
        };

        var change = Assert.Single(ListingDiff.Compare(desired, source.Seats!, 2).ForMember());

        Assert.Equal("Ask the party leader to change a seat open for WHM/AST to take WHM", change.Description);
    }

    [Fact]
    public void CriteriaSeatsAreOccupiedByPartyMembersOnly()
    {
        ListingSeat[] seats = [new(0, PartyFinderSlotMask.ForJob("VPR"), 0x10), new(1, PartyFinderSlotMask.ForJob("SGE"), 0x99), new(2, PartyFinderSlotMask.ForJobs(PureHealers), 0)];

        var live = ListingDiff.SeatsOf(seats, new HashSet<ulong> { 0x10, 0x20 });

        Assert.Equal([true, false, false], live.Select(s => s.Occupied)); // 0x99 left the party
    }
}
