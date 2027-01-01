using PfSearch.Core.Jobs;
using PfSearch.Core.Model;
using PfSearch.Core.Reconciliation;
using static PfSearch.Core.Tests.TestData;

namespace PfSearch.Core.Tests;

/// <summary>
/// A co-leader at the controls: the local player is the in-game party leader and owns the listing, but the pfsear.ch
/// leader is someone else (Tessa Ulmo@Twintania, accepted in slot 1 as PLD).
/// </summary>
public class CoLeaderTests
{
    private static readonly PartyMember CoLeader = new("Co Leader", "Omega", "SCH", IsLocalPlayer: true);
    private static readonly PartyMember PfSearchLeader = new(Leader.Name, Leader.World, "PLD"); // in the party, but not us

    /// <summary>The standard recruitment as the co-leader sees it, without its last slot (7 slots).</summary>
    private static Recruitment CoLed(params Slot[] overrides)
    {
        var recruitment = OpenRecruitment(overrides) with { YourRole = RecruitmentRole.CoLeader };
        return recruitment with { Slots = recruitment.Slots.Where(s => s.Position != 7).ToList() };
    }

    private static bool[] FirstSeats(int occupied) => Enumerable.Range(0, 8).Select(i => i < occupied).ToArray();

    [Fact]
    public void WithTheLeaderAbsentTheirSlotIsReservedAndTheCoLeaderTakesNoSlot()
    {
        var result = Reconciler.Compute(CoLed(), [CoLeader]);

        var leaderSlot = result.Slots.Single(s => s.Position == 0);
        Assert.Equal(SlotKind.Reserved, leaderSlot.Kind);
        Assert.Equal("Tessa Ulmo@Twintania", leaderSlot.MemberNameWithWorld);
        Assert.Equal("Co Leader@Omega", Assert.Single(result.OutsideRoster).NameWithWorld);
        Assert.Empty(result.UnplacedMembers);
        Assert.Empty(result.Warnings); // being someone other than the leader is the point of co-leading
        Assert.Equal(SlotKind.Open, result.Slots.Single(s => s.Position == 3).Kind); // SCH/SGE: not taken by the SCH co-leader
    }

    [Fact]
    public void WithTheLeaderAbsentSeatOneIsTheCoLeadersAndTheLeadersSlotIsOmittedAtTheEnd()
    {
        var result = Reconciler.Compute(CoLed(), [CoLeader]);

        var plan = SeatLayoutPlanner.Plan(result.Slots, 8, FirstSeats(1), 1);

        Assert.True(plan.IsValid, string.Join(" ", plan.Errors));
        Assert.Null(plan.Seats[0].Mask); // seat 1: the co-leader, left as the game has it
        Assert.Null(plan.Seats[0].Position); // not the pfsear.ch leader's slot
        Assert.Equal(PartyFinderSlotMask.ForJobs(Tanks), plan.Seats[1].Mask); // slot 2 first
        Assert.Equal(0UL, plan.Seats[7].Mask);
        Assert.Equal(0, plan.Seats[7].Position); // the leader's slot: omitted until they join
        Assert.Equal(6, plan.Seats.Count(s => s.Mask is > 0));
    }

    [Fact]
    public void WithTheLeaderInThePartyTheirSlotIsSeatedWhereverTheGameSeatsThem()
    {
        var result = Reconciler.Compute(CoLed(), [CoLeader, PfSearchLeader]);

        Assert.Equal(SlotKind.Seated, result.Slots.Single(s => s.Position == 0).Kind);
        Assert.Equal("Co Leader@Omega", Assert.Single(result.OutsideRoster).NameWithWorld);

        var plan = SeatLayoutPlanner.Plan(result.Slots, 8, FirstSeats(2), 2);

        Assert.True(plan.IsValid);
        Assert.All(plan.Seats.Take(2), s => Assert.Null(s.Mask)); // co-leader in seat 1, the leader in seat 2
        Assert.DoesNotContain(plan.Seats, s => s.Position == 0);
        Assert.Equal(6, plan.Seats.Count(s => s.Mask is > 0));
        Assert.DoesNotContain(plan.Seats, s => s.Mask == 0);
    }

    [Fact]
    public void ACoLeaderWithAnAcceptedRegistrationIsMatchedLikeAnyMember()
    {
        var recruitment = CoLed(TakenSlot(3, ["SCH", "SGE"], Accepted(70, 3, Char(30, "Co Leader", "Omega"), "SCH")));

        var result = Reconciler.Compute(recruitment, [CoLeader]);

        var slot = result.Slots.Single(s => s.Position == 3);
        Assert.Equal(SlotKind.Seated, slot.Kind);
        Assert.True(slot.IsRosterMember);
        Assert.Empty(result.OutsideRoster);
        Assert.Equal(SlotKind.Reserved, result.Slots.Single(s => s.Position == 0).Kind);

        var plan = SeatLayoutPlanner.Plan(result.Slots, 8, FirstSeats(1), 1);
        Assert.True(plan.IsValid);
        Assert.Equal(5, plan.Seats.Count(s => s.Mask is > 0));
        Assert.Equal(2, plan.Seats.Count(s => s.Mask == 0)); // the leader's reserved slot, and the 8th seat
    }

    [Fact]
    public void TheLocalPlayerIsNeverTakenForARandom()
    {
        var dancer = CoLeader with { JobCode = "DNC" };

        var result = Reconciler.Compute(CoLed(), [dancer, new PartyMember("Random", "Lich", "BRD")]);

        Assert.Equal("Random@Lich", result.Slots.Single(s => s.Position == 6).MemberNameWithWorld); // the random did
        Assert.Equal("Co Leader@Omega", Assert.Single(result.OutsideRoster).NameWithWorld);
    }

    [Fact]
    public void AFullCompositionPlusASlotlessCoLeaderDoesntFit()
    {
        // 8 slots, the co-leader outside them: 7 open seats left and none for the leader to join into.
        var recruitment = OpenRecruitment() with { YourRole = RecruitmentRole.CoLeader };
        var result = Reconciler.Compute(recruitment, [CoLeader]);

        var plan = SeatLayoutPlanner.Plan(result.Slots, 8, FirstSeats(1), 1);

        Assert.False(plan.IsValid);
        Assert.Contains(plan.Errors, e => e.Contains("aren't in the party yet") && e.Contains("co-leader can register"));
    }

    [Fact]
    public void TheLeaderOnAnotherCharacterStillGetsTheWarning()
    {
        var result = Reconciler.Compute(OpenRecruitment(), [CoLeader]);

        Assert.Contains(result.Warnings, w => w.Contains("leader character is Tessa Ulmo@Twintania"));
        Assert.Equal("Co Leader@Omega", Assert.Single(result.OutsideRoster).NameWithWorld);
    }
}
