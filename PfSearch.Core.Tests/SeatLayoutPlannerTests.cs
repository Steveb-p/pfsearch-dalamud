using PfSearch.Core.Jobs;
using PfSearch.Core.Model;
using PfSearch.Core.Reconciliation;
using static PfSearch.Core.Tests.TestData;

namespace PfSearch.Core.Tests;

public class SeatLayoutPlannerTests
{
    private static readonly Character Healer = Char(9, "Some One");
    private static readonly Character Caster = Char(10, "Other Person");

    private static bool[] FirstSeats(int occupied, int seats = 8) => Enumerable.Range(0, seats).Select(i => i < occupied).ToArray();

    private static ulong?[] Masks(SeatLayoutPlan plan) => plan.Seats.Select(s => s.Mask).ToArray();

    [Fact]
    public void SoloLeaderOpenSeatsFollowPfSearchOrderAndOmittedSeatsGoLast()
    {
        var recruitment = OpenRecruitment(
            TakenSlot(2, PureHealers, Accepted(41, 2, Healer, "WHM")),
            TakenSlot(7, Casters, Accepted(42, 7, Caster, "RDM")));
        var desired = Reconciler.Compute(recruitment, [LeaderInParty()]).Slots;

        var plan = SeatLayoutPlanner.Plan(desired, 8, FirstSeats(1), 1);

        Assert.True(plan.IsValid, string.Join(" ", plan.Errors));
        Assert.Equal(
            new ulong?[]
            {
                null, // leader, left as the game has it
                PartyFinderSlotMask.ForJobs(Tanks), // slot 2
                PartyFinderSlotMask.ForJobs(["SCH", "SGE"]), // slot 4 (slot 3 is reserved)
                PartyFinderSlotMask.ForJobs(Melee), // slot 5
                PartyFinderSlotMask.ForJobs(Melee), // slot 6
                PartyFinderSlotMask.ForJobs(Ranged), // slot 7
                0, // reserved for Some One
                0, // reserved for Other Person
            },
            Masks(plan));
        Assert.Equal(2, plan.Seats[6].Position);
        Assert.Equal(7, plan.Seats[7].Position);
    }

    [Fact]
    public void TheLeaderNeedNotBeInPfSearchSlotOne()
    {
        var recruitment = OpenRecruitment(
            TakenSlot(0, Tanks, Accepted(2, 0, Char(20, "Main Tank"), "WAR")),
            TakenSlot(7, Casters, Accepted(1, 7, Leader, "BLM")));
        var desired = Reconciler.Compute(recruitment, [LeaderInParty("BLM")]).Slots;

        var plan = SeatLayoutPlanner.Plan(desired, 8, FirstSeats(1), 1);

        Assert.True(plan.IsValid);
        Assert.Null(plan.Seats[0].Mask);
        Assert.Equal(PartyFinderSlotMask.ForJobs(Tanks), plan.Seats[1].Mask); // pfsear.ch slot 2
        Assert.Equal(0UL, plan.Seats[7].Mask); // reserved for the main tank
    }

    [Fact]
    public void PartyMembersSeatsAreLeftAloneAndOpenSeatsComeAfter()
    {
        var recruitment = OpenRecruitment(TakenSlot(2, PureHealers, Accepted(41, 2, Healer, "WHM")));
        var party = new[] { LeaderInParty(), new PartyMember("Some One", "Omega", "WHM"), new PartyMember("Random", "Lich", "DNC") };
        var desired = Reconciler.Compute(recruitment, party).Slots;

        var plan = SeatLayoutPlanner.Plan(desired, 8, FirstSeats(3), 3);

        Assert.True(plan.IsValid);
        Assert.Equal(new ulong?[] { null, null, null }, Masks(plan)[..3]);
        Assert.Equal(PartyFinderSlotMask.ForJobs(Tanks), plan.Seats[3].Mask);
        Assert.Equal(5, plan.Seats.Count(s => s.Mask is > 0)); // 8 - 3 seated, nothing reserved
        Assert.DoesNotContain(plan.Seats, s => s.Mask == 0);
    }

    [Fact]
    public void AGapLeftBySomeoneWhoLeftIsFilledFirst()
    {
        var desired = Reconciler.Compute(OpenRecruitment(), [LeaderInParty(), new PartyMember("A", "Lich", "SAM")]).Slots;
        bool[] occupied = [true, false, true, false, false, false, false, false];

        var plan = SeatLayoutPlanner.Plan(desired, 8, occupied, 2);

        Assert.True(plan.IsValid);
        Assert.Empty(plan.Warnings);
        Assert.Null(plan.Seats[2].Mask);
        Assert.Equal(PartyFinderSlotMask.ForJobs(Tanks), plan.Seats[1].Mask);
    }

    [Fact]
    public void SeatingThatDoesNotMatchThePartyFallsBackToTheFirstSeats()
    {
        var desired = Reconciler.Compute(OpenRecruitment(), [LeaderInParty(), new PartyMember("A", "Lich", "SAM")]).Slots;

        var plan = SeatLayoutPlanner.Plan(desired, 8, FirstSeats(0), 2);

        Assert.True(plan.IsValid);
        Assert.Contains(plan.Warnings, w => w.Contains("assuming"));
        Assert.Null(plan.Seats[0].Mask);
        Assert.Null(plan.Seats[1].Mask);
    }

    [Fact]
    public void TooManyOpenSlotsForTheFreeSeatsIsAnError()
    {
        // Two strangers nobody can place: 7 open slots, 5 free seats.
        var party = new[] { LeaderInParty(), new PartyMember("C1", "Lich", null), new PartyMember("C2", "Lich", null) };
        var desired = Reconciler.Compute(OpenRecruitment(), party).Slots;

        var plan = SeatLayoutPlanner.Plan(desired, 8, FirstSeats(3), 3);

        Assert.False(plan.IsValid);
        Assert.Empty(plan.Seats);
        Assert.Contains(plan.Errors, e => e.Contains("only 5 seat(s) are free"));
    }

    [Fact]
    public void ARecruitmentBiggerThanTheListingIsAnError()
    {
        var desired = Reconciler.Compute(OpenRecruitment(), [LeaderInParty()]).Slots;
        var plan = SeatLayoutPlanner.Plan(desired, 4, FirstSeats(1, 4), 1);
        Assert.Contains(plan.Errors, e => e.Contains("only has 4 seats"));
    }

    [Fact]
    public void SeatsTheCompositionDoesNotUseAreOmitted()
    {
        var lightParty = OpenRecruitment() with { Slots = OpenRecruitment().Slots.Take(4).ToList() };
        var desired = Reconciler.Compute(lightParty, [LeaderInParty()]).Slots;

        var plan = SeatLayoutPlanner.Plan(desired, 8, FirstSeats(1), 1);

        Assert.True(plan.IsValid);
        Assert.Equal(3, plan.Seats.Count(s => s.Mask is > 0));
        Assert.All(plan.Seats.Skip(4), s => Assert.Equal(0UL, s.Mask));
        Assert.Contains("not in the composition", plan.Seats[7].Description);
    }

    [Fact]
    public void ALightPartyListingFitsAFourSlotRecruitment()
    {
        var lightParty = OpenRecruitment() with { Slots = OpenRecruitment().Slots.Take(4).ToList() };
        var desired = Reconciler.Compute(lightParty, [LeaderInParty()]).Slots;

        var plan = SeatLayoutPlanner.Plan(desired, 4, FirstSeats(1, 4), 1);

        Assert.True(plan.IsValid);
        Assert.Equal(4, plan.Seats.Count);
    }

    [Fact]
    public void EverythingReservedOpensTheReservedSeatForThem()
    {
        var recruitment = OpenRecruitment() with
        {
            Slots = [OpenRecruitment().Slots[0], TakenSlot(1, Tanks, Accepted(2, 1, Char(20, "Off Tank"), "DRK"))],
        };
        var desired = Reconciler.Compute(recruitment, [LeaderInParty()]).Slots;

        var plan = SeatLayoutPlanner.Plan(desired, 8, FirstSeats(1), 1);

        Assert.True(plan.IsValid);
        Assert.DoesNotContain(plan.Warnings, w => w.Contains("recruit nobody"));
        Assert.Equal(PartyFinderSlotMask.ForJob("DRK"), plan.Seats[1].Mask);
        Assert.Equal("open for DRK, reserved for Off Tank@Omega to join with the password", plan.Seats[1].Description);
    }

    [Fact]
    public void AnOpenSlotWithNoKnownJobIsAnError()
    {
        var desired = Reconciler.Compute(OpenRecruitment(OpenSlot(7, "XYZ")), [LeaderInParty()]).Slots;
        var plan = SeatLayoutPlanner.Plan(desired, 8, FirstSeats(1), 1);
        Assert.Contains(plan.Errors, e => e.Contains("Open, but accepts no job"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    public void UnsupportedSeatCountsAreErrors(int seats)
    {
        var desired = Reconciler.Compute(OpenRecruitment(), [LeaderInParty()]).Slots;
        Assert.False(SeatLayoutPlanner.Plan(desired, seats, FirstSeats(1, Math.Max(seats, 1)), 1).IsValid);
    }

    [Fact]
    public void EveryWrittenMaskIsOneTheGameWindowCanProduce()
    {
        var recruitment = OpenRecruitment(TakenSlot(2, PureHealers, Accepted(41, 2, Healer, "WHM")));
        var desired = Reconciler.Compute(recruitment, [LeaderInParty()]).Slots;

        var plan = SeatLayoutPlanner.Plan(desired, 8, FirstSeats(1), 1);

        Assert.All(plan.Seats.Where(s => s.Mask != null), s => Assert.True(PartyFinderSlotMask.IsUiProducible(s.Mask!.Value)));
    }
}
