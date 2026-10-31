using Tenebris.Core.Jobs;
using Tenebris.Core.Model;
using Tenebris.Core.Reconciliation;
using static Tenebris.Core.Tests.TestData;

namespace Tenebris.Core.Tests;

public class ReconcilerTests
{
    private static readonly Character Healer = Char(9, "Some One");
    private static readonly Character Dps = Char(10, "Other Person", "Twintania");

    [Fact]
    public void SlotsWithoutAnAcceptedMemberAreOpenForTheirJobs()
    {
        var result = Reconciler.Compute(Run(), [LeaderInParty()]);

        var slot = result.Slots.Single(s => s.Position == 2);
        Assert.Equal(SlotKind.Open, slot.Kind);
        Assert.Equal(PartyFinderSlotMask.ForJobs(PureHealers), slot.Mask);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void AcceptedMemberNotInThePartyIsReservedAndOmitted()
    {
        var run = Run(TakenSlot(2, PureHealers, Accepted(41, 2, Healer, "WHM")));

        var slot = Reconciler.Compute(run, [LeaderInParty()]).Slots.Single(s => s.Position == 2);

        Assert.Equal(SlotKind.Reserved, slot.Kind);
        Assert.Equal(PartyFinderSlotMask.Omitted, slot.Mask);
        Assert.Equal("Some One@Omega", slot.MemberNameWithWorld);
        Assert.Equal(41, slot.RegistrationId);
        Assert.Contains("reserved for Some One@Omega", slot.Describe());
    }

    [Fact]
    public void AcceptedMemberInThePartyIsSeatedWithTheirJob()
    {
        var run = Run(TakenSlot(2, PureHealers, Accepted(41, 2, Healer, "WHM")));

        var result = Reconciler.Compute(run, [LeaderInParty(), new PartyMember("Some One", "Omega", "WHM")]);
        var slot = result.Slots.Single(s => s.Position == 2);

        Assert.Equal(SlotKind.Seated, slot.Kind);
        Assert.True(slot.IsRosterMember);
        Assert.Equal(PartyFinderSlotMask.ForJob("WHM"), slot.Mask);
        Assert.Empty(result.UnplacedMembers);
    }

    [Fact]
    public void TheLeaderIsSeatedInTheirOwnSlot()
    {
        var slot = Reconciler.Compute(Run(), [LeaderInParty()]).Slots.Single(s => s.Position == 0);
        Assert.Equal(SlotKind.Seated, slot.Kind);
        Assert.Equal("Tessa Ulmo@Twintania", slot.MemberNameWithWorld);
    }

    [Fact]
    public void NamesAndWorldsMatchCaseInsensitively()
    {
        var run = Run(TakenSlot(2, PureHealers, Accepted(41, 2, Healer, "WHM")));
        var slot = Reconciler.Compute(run, [LeaderInParty(), new PartyMember("some one", "OMEGA", "WHM")]).Slots.Single(s => s.Position == 2);
        Assert.Equal(SlotKind.Seated, slot.Kind);
    }

    [Fact]
    public void SameNameOnAnotherWorldIsSomeoneElse()
    {
        var run = Run(TakenSlot(2, PureHealers, Accepted(41, 2, Healer, "WHM")));

        var result = Reconciler.Compute(run, [LeaderInParty(), new PartyMember("Some One", "Phoenix", "WHM")]);

        Assert.Equal(SlotKind.Reserved, result.Slots.Single(s => s.Position == 2).Kind);
        // The stranger isn't on the roster; WHM fits no open slot (slot 3 is SCH/SGE), so they're unplaced.
        Assert.Single(result.UnplacedMembers);
    }

    [Fact]
    public void PartyMembersNotOnTheRosterTakeTheFirstOpenSlotAcceptingTheirJob()
    {
        var result = Reconciler.Compute(Run(), [LeaderInParty(), new PartyMember("Random Dancer", "Lich", "DNC")]);

        var slot = result.Slots.Single(s => s.Position == 6);
        Assert.Equal(SlotKind.Seated, slot.Kind);
        Assert.False(slot.IsRosterMember);
        Assert.Equal("Random Dancer@Lich", slot.MemberNameWithWorld);
        Assert.Equal(SlotKind.Open, result.Slots.Single(s => s.Position == 4).Kind);
        Assert.Empty(result.UnplacedMembers);
    }

    [Fact]
    public void TwoRandomsOfTheSameRoleFillSlotsInOrder()
    {
        var result = Reconciler.Compute(Run(), [LeaderInParty(), new PartyMember("A", "Lich", "SAM"), new PartyMember("B", "Lich", "RPR")]);

        Assert.Equal("A@Lich", result.Slots.Single(s => s.Position == 4).MemberNameWithWorld);
        Assert.Equal("B@Lich", result.Slots.Single(s => s.Position == 5).MemberNameWithWorld);
    }

    [Fact]
    public void RandomsNeverTakeAReservedSlot()
    {
        var run = Run(TakenSlot(2, PureHealers, Accepted(41, 2, Healer, "WHM")));

        var result = Reconciler.Compute(run, [LeaderInParty(), new PartyMember("Random Healer", "Lich", "AST")]);

        Assert.Equal(SlotKind.Reserved, result.Slots.Single(s => s.Position == 2).Kind);
        Assert.Equal("Random Healer@Lich", Assert.Single(result.UnplacedMembers).NameWithWorld);
        Assert.Contains(result.Warnings, w => w.Contains("Random Healer@Lich"));
    }

    [Fact]
    public void PartyMemberOnANonCombatJobIsUnplaced()
    {
        var result = Reconciler.Compute(Run(), [LeaderInParty(), new PartyMember("Crafter", "Lich", null)]);
        Assert.Single(result.UnplacedMembers);
        Assert.Contains(result.Warnings, w => w.Contains("non-combat job"));
    }

    [Fact]
    public void WarnsWhenAMemberIsOnADifferentJobThanRegistered()
    {
        var run = Run(TakenSlot(7, Casters, Accepted(50, 7, Dps, "RDM")));

        var result = Reconciler.Compute(run, [LeaderInParty(), new PartyMember(Dps.Name, Dps.World, "BLM")]);

        Assert.Equal(SlotKind.Seated, result.Slots.Single(s => s.Position == 7).Kind);
        Assert.Contains(result.Warnings, w => w.Contains("on BLM in game but registered") && w.Contains("as RDM"));
    }

    [Fact]
    public void WarnsWhenLoggedInAsSomeoneOtherThanTheRunLeader()
    {
        var result = Reconciler.Compute(Run(), [new PartyMember("Alt Character", "Twintania", "WAR", IsLocalPlayer: true)]);

        Assert.Equal(SlotKind.Reserved, result.Slots.Single(s => s.Position == 0).Kind);
        Assert.Contains(result.Warnings, w => w.Contains("logged in as Alt Character@Twintania"));
    }

    [Fact]
    public void UnknownJobCodesAreReportedAndLeftOutOfTheMask()
    {
        var run = Run(OpenSlot(7, "BLM", "XYZ"));

        var result = Reconciler.Compute(run, [LeaderInParty()]);

        Assert.Equal(PartyFinderSlotMask.ForJob("BLM"), result.Slots.Single(s => s.Position == 7).Mask);
        Assert.Contains(result.Warnings, w => w.Contains("XYZ"));
    }

    [Fact]
    public void AnAcceptedFieldThatIsNotAcceptedStatusIsIgnored()
    {
        var weird = Accepted(41, 2, Healer, "WHM") with { Status = RegistrationStatus.Declined };
        var result = Reconciler.Compute(Run(TakenSlot(2, PureHealers, weird)), [LeaderInParty()]);
        Assert.Equal(SlotKind.Open, result.Slots.Single(s => s.Position == 2).Kind);
    }

    [Fact]
    public void SlotsComeBackInPositionOrderAndCoverTheWholeRun()
    {
        var run = Run() with { Slots = Run().Slots.Reverse().ToList() };
        var result = Reconciler.Compute(run, [LeaderInParty()]);
        Assert.Equal(Enumerable.Range(0, 8), result.Slots.Select(s => s.Position));
    }

    [Fact]
    public void CancelledRunsWarn()
    {
        var result = Reconciler.Compute(Run() with { Status = RunStatus.Cancelled }, [LeaderInParty()]);
        Assert.Contains(result.Warnings, w => w.Contains("cancelled"));
    }
}
