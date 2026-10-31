using Tenebris.Core.Model;
using Tenebris.Core.Reconciliation;
using static Tenebris.Core.Tests.TestData;

namespace Tenebris.Core.Tests;

public class ListingDiffTests
{
    private static readonly Character Healer = Char(9, "Some One");
    private static readonly DateTimeOffset AppliedAt = DateTimeOffset.Parse("2026-10-31T19:00:00+00:00");

    private static IReadOnlyList<DesiredSlot> Desired(Run run, params PartyMember[] party)
        => Reconciler.Compute(run, party).Slots;

    private static AppliedListingState Applied(Run run, params PartyMember[] party)
        => AppliedListingState.FromDesired(run.Id, run.Revision, Desired(run, party), AppliedAt);

    [Fact]
    public void WithoutAnAppliedStateEverySlotIsPending()
    {
        var changes = ListingDiff.Compute(Desired(Run(), LeaderInParty()), null, 12);

        Assert.Equal(8, changes.Count);
        Assert.All(changes, c => Assert.Equal(ChangeKind.NotYetApplied, c.Kind));
        Assert.All(changes, c => Assert.True(c.RequiresApply));
    }

    [Fact]
    public void AnAppliedStateForAnotherRunCountsAsNone()
    {
        var applied = Applied(Run(), LeaderInParty());
        applied.RunId = 99;

        var changes = ListingDiff.Compute(Desired(Run(), LeaderInParty()), applied, 12);

        Assert.All(changes, c => Assert.Equal(ChangeKind.NotYetApplied, c.Kind));
    }

    [Fact]
    public void NothingChangedMeansNoChanges()
    {
        var applied = Applied(Run(), LeaderInParty());
        Assert.Empty(ListingDiff.Compute(Desired(Run(), LeaderInParty()), applied, 12));
    }

    [Fact]
    public void AcceptingSomeoneWhoIsNotInThePartyAsksToOmitTheirSlot()
    {
        var applied = Applied(Run(), LeaderInParty());
        var accepted = Run(TakenSlot(2, PureHealers, Accepted(41, 2, Healer, "WHM")));

        var change = Assert.Single(ListingDiff.Compute(Desired(accepted, LeaderInParty()), applied, 12));

        Assert.Equal(2, change.Position);
        Assert.Equal(ChangeKind.Reserve, change.Kind);
        Assert.True(change.RequiresApply);
        Assert.Contains("Slot 3", change.Description);
        Assert.Contains("Some One@Omega", change.Description);
    }

    [Fact]
    public void WhenTheReservedMemberJoinsTheDiffOffersToReopenTheirSlot()
    {
        var run = Run(TakenSlot(2, PureHealers, Accepted(41, 2, Healer, "WHM")));
        var applied = Applied(run, LeaderInParty());

        var change = Assert.Single(ListingDiff.Compute(Desired(run, LeaderInParty(), new PartyMember("Some One", "Omega", "WHM")), applied, 12));

        Assert.Equal(ChangeKind.Reopen, change.Kind);
        Assert.True(change.RequiresApply);
        Assert.Contains("joined the party", change.Description);
    }

    [Fact]
    public void ReleasingAReservationReopensTheSlot()
    {
        var reserved = Run(TakenSlot(2, PureHealers, Accepted(41, 2, Healer, "WHM")));
        var applied = Applied(reserved, LeaderInParty());

        var change = Assert.Single(ListingDiff.Compute(Desired(Run(), LeaderInParty()), applied, 12));

        Assert.Equal(ChangeKind.Reopen, change.Kind);
        Assert.Contains("released", change.Description);
    }

    [Fact]
    public void SomeoneJoiningThroughTheListingNeedsNoListingChange()
    {
        var applied = Applied(Run(), LeaderInParty());

        var changes = ListingDiff.Compute(Desired(Run(), LeaderInParty(), new PartyMember("Random", "Lich", "DNC")), applied, 12);

        var change = Assert.Single(changes);
        Assert.Equal(ChangeKind.MemberJoined, change.Kind);
        Assert.False(change.RequiresApply);
        Assert.True(ListingDiff.CanAcknowledgeWithoutApply(changes));
    }

    [Fact]
    public void AMemberLeavingAsksToReopenTheirSlot()
    {
        var applied = Applied(Run(), LeaderInParty(), new PartyMember("Random", "Lich", "DNC"));

        var change = Assert.Single(ListingDiff.Compute(Desired(Run(), LeaderInParty()), applied, 12));

        Assert.Equal(ChangeKind.MemberLeft, change.Kind);
        Assert.True(change.RequiresApply);
        Assert.False(ListingDiff.CanAcknowledgeWithoutApply([change]));
    }

    [Fact]
    public void AnAcceptedMemberLeavingKeepsTheSlotReservedForThem()
    {
        var run = Run(TakenSlot(2, PureHealers, Accepted(41, 2, Healer, "WHM")));
        var applied = Applied(run, LeaderInParty(), new PartyMember("Some One", "Omega", "WHM"));

        var change = Assert.Single(ListingDiff.Compute(Desired(run, LeaderInParty()), applied, 12));

        Assert.Equal(ChangeKind.MemberLeft, change.Kind);
        Assert.Contains("keep it reserved", change.Description);
    }

    [Fact]
    public void ChangedAcceptedJobsAreAChange()
    {
        var applied = Applied(Run(), LeaderInParty());
        var changes = ListingDiff.Compute(Desired(Run(OpenSlot(3, Healers)), LeaderInParty()), applied, 12);

        var change = Assert.Single(changes);
        Assert.Equal(ChangeKind.ChangeJobs, change.Kind);
        Assert.Contains("SCH/SGE", change.Description);
    }

    [Fact]
    public void AReservationMovingToSomeoneElseNeedsNoListingChange()
    {
        var applied = Applied(Run(TakenSlot(2, PureHealers, Accepted(41, 2, Healer, "WHM"))), LeaderInParty());
        var other = Run(TakenSlot(2, PureHealers, Accepted(42, 2, Char(11, "Third Person"), "AST")));

        var change = Assert.Single(ListingDiff.Compute(Desired(other, LeaderInParty()), applied, 12));

        Assert.Equal(ChangeKind.ReservationChanged, change.Kind);
        Assert.False(change.RequiresApply);
    }

    [Fact]
    public void AddedAndRemovedSlotsAreChanges()
    {
        var sevenSlots = Run() with { Slots = Run().Slots.Where(s => s.Position != 7).ToList() };
        var applied = Applied(sevenSlots, LeaderInParty());

        var added = Assert.Single(ListingDiff.Compute(Desired(Run(), LeaderInParty()), applied, 12));
        Assert.Equal(ChangeKind.SlotAdded, added.Kind);

        var removed = Assert.Single(ListingDiff.Compute(Desired(sevenSlots, LeaderInParty()), Applied(Run(), LeaderInParty()), 12));
        Assert.Equal(ChangeKind.SlotRemoved, removed.Kind);
        Assert.Equal(7, removed.Position);
    }

    [Fact]
    public void KeysAreStableForTheSameChangeAndDifferForDifferentOnes()
    {
        var applied = Applied(Run(), LeaderInParty());
        var a = Run(TakenSlot(2, PureHealers, Accepted(41, 2, Healer, "WHM")));
        var b = Run(TakenSlot(2, PureHealers, Accepted(42, 2, Char(11, "Third Person"), "AST")));

        var first = ListingDiff.Compute(Desired(a, LeaderInParty()), applied, 12).Single().Key;
        var again = ListingDiff.Compute(Desired(a, LeaderInParty()), applied, 12).Single().Key;
        var other = ListingDiff.Compute(Desired(b, LeaderInParty()), applied, 12).Single().Key;

        Assert.Equal(first, again);
        Assert.NotEqual(first, other);
    }

    [Fact]
    public void FullCycleAcceptApplyJoinApply()
    {
        // 1. Leader posts the listing with everything open.
        var applied = Applied(Run(), LeaderInParty());

        // 2. Leader accepts a healer who isn't in the party yet: the plugin asks to omit slot 3.
        var withHealer = Run(TakenSlot(2, PureHealers, Accepted(41, 2, Healer, "WHM")));
        var reserve = ListingDiff.Compute(Desired(withHealer, LeaderInParty()), applied, 12);
        Assert.Equal(ChangeKind.Reserve, Assert.Single(reserve).Kind);

        // 3. Leader applies.
        applied = Applied(withHealer, LeaderInParty());
        Assert.Empty(ListingDiff.Compute(Desired(withHealer, LeaderInParty()), applied, 12));

        // 4. The healer joins (invited): the plugin offers to reopen the slot.
        var party = new[] { LeaderInParty(), new PartyMember("Some One", "Omega", "WHM") };
        var reopen = ListingDiff.Compute(Desired(withHealer, party), applied, 12);
        Assert.Equal(ChangeKind.Reopen, Assert.Single(reopen).Kind);

        // 5. Applied again: in line.
        applied = Applied(withHealer, party);
        Assert.Empty(ListingDiff.Compute(Desired(withHealer, party), applied, 12));
    }
}
