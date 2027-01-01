using PfSearch.Core.Drafting;
using PfSearch.Core.Jobs;
using PfSearch.Core.Model;
using PfSearch.Core.Reconciliation;

namespace PfSearch.Core.Tests;

/// <summary>Someone a sync recorded left the party: what their seat in the listing says, and whether an update by itself may go by it.</summary>
public class LeaverSeatTests
{
    private static readonly string[] Dragoon = ["DRG"];

    /// <summary>The leader, a melee slot Rowan was recorded in as DRG, and another melee slot, open.</summary>
    private static readonly Recruitment Recruitment = TestData.OpenRecruitment() with
    {
        Slots =
        [
            TestData.TakenSlot(0, TestData.Tanks, TestData.Accepted(1, 0, TestData.Leader, "PLD") with { InParty = true }),
            new Slot { Position = 1, AcceptedJobs = Dragoon, Occupant = new Occupant("Rowan Quill", "Ragnarok", "DRG") },
            TestData.OpenSlot(2, TestData.Melee),
        ],
    };

    private static ulong Mask(params string[] jobs) => PartyFinderSlotMask.ForJobs(jobs, out _);

    private static (ReconcileResult Result, ListingComparison Comparison) Compare(Recruitment recruitment, params ulong[] free)
    {
        var result = Reconciler.Compute(recruitment, [TestData.LeaderInParty()]);
        return (result, ListingDiff.Compare(result.Slots, [new LiveSeat(Mask("PLD"), true), .. free.Select(mask => new LiveSeat(mask, false))], 1));
    }

    [Fact]
    public void TheirSeatMayTakeMoreJobsThanTheOneTheyPlayed()
    {
        var (_, comparison) = Compare(Recruitment, Mask(TestData.Melee), Mask(TestData.Melee));

        Assert.False(comparison.Matches);
        Assert.True(comparison.MatchesButForLeavers);
    }

    [Fact]
    public void AnotherSeatMayNotDiffer()
    {
        var (_, comparison) = Compare(Recruitment, Mask(TestData.Melee), Mask(TestData.Casters));

        Assert.False(comparison.MatchesButForLeavers);
    }

    [Fact]
    public void AnOmittedSeatIsNotLeftByThem()
    {
        var (_, comparison) = Compare(Recruitment, Mask(TestData.Melee), PartyFinderSlotMask.Omitted);

        Assert.False(comparison.MatchesButForLeavers);
    }

    [Fact]
    public void AnAcceptedMembersSlotStaysTheirs()
    {
        var mina = TestData.Accepted(2, 1, TestData.Char(4, "Mina Vari"), "DRG");
        var recruitment = Recruitment with
        {
            Slots = [Recruitment.Slots[0], TestData.TakenSlot(1, Dragoon, mina with { InParty = true }), Recruitment.Slots[2]],
        };

        var (result, comparison) = Compare(recruitment, Mask(TestData.Melee), Mask(TestData.Melee));

        Assert.True(Assert.Single(PfSearchFreshness.Compare(recruitment, result).Changes).IsLeave);
        Assert.False(comparison.MatchesButForLeavers);
    }

    [Fact]
    public void AnOccupantWhoLeftIsALeaveAndNoJoin()
    {
        var (result, _) = Compare(Recruitment, Mask(TestData.Melee), Mask(TestData.Melee));

        var change = Assert.Single(PfSearchFreshness.Compare(Recruitment, result).Changes);
        Assert.True(change.IsLeave);
        Assert.False(change.IsJoin);
    }

    [Fact]
    public void TheGameStillHasThemInTheirSeatUntilThePartyFinderIsOpened()
    {
        var before = new[] { new ListingSeat(0, Mask("PLD"), 1), new ListingSeat(1, Mask("DRG"), 3) };
        var after = new[] { before[0], new ListingSeat(1, Mask(TestData.Melee), 0) };

        Assert.True(ListingDiff.HasLeaver(before, [1]));
        Assert.False(ListingDiff.HasLeaver(after, [1]));
    }

    [Fact]
    public void ReopeningTheirSeatTakesNoOpenSlotAway()
    {
        var seats = new[]
        {
            SyncSeat.Seated(new Occupant(TestData.Leader.Name, TestData.Leader.World, "PLD")),
            SyncSeat.OpenFor(TestData.Melee),
            SyncSeat.OpenFor(TestData.Melee),
        };

        Assert.Empty(SyncLosses.Of(Recruitment, seats));
    }
}
