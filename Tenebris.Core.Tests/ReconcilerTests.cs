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
        var result = Reconciler.Compute(OpenRecruitment(), [LeaderInParty()]);

        var slot = result.Slots.Single(s => s.Position == 2);
        Assert.Equal(SlotKind.Open, slot.Kind);
        Assert.Equal(PartyFinderSlotMask.ForJobs(PureHealers), slot.Mask);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void AcceptedMemberNotInThePartyIsReservedAndOmitted()
    {
        var recruitment = OpenRecruitment(TakenSlot(2, PureHealers, Accepted(41, 2, Healer, "WHM")));

        var slot = Reconciler.Compute(recruitment, [LeaderInParty()]).Slots.Single(s => s.Position == 2);

        Assert.Equal(SlotKind.Reserved, slot.Kind);
        Assert.Equal(PartyFinderSlotMask.Omitted, slot.Mask);
        Assert.Equal("Some One@Omega", slot.MemberNameWithWorld);
        Assert.Equal(41, slot.RegistrationId);
        Assert.Contains("reserved for Some One@Omega", slot.Describe());
    }

    [Fact]
    public void AcceptedMemberInThePartyIsSeatedWithTheirJob()
    {
        var recruitment = OpenRecruitment(TakenSlot(2, PureHealers, Accepted(41, 2, Healer, "WHM")));

        var result = Reconciler.Compute(recruitment, [LeaderInParty(), new PartyMember("Some One", "Omega", "WHM")]);
        var slot = result.Slots.Single(s => s.Position == 2);

        Assert.Equal(SlotKind.Seated, slot.Kind);
        Assert.True(slot.IsRosterMember);
        Assert.Equal(PartyFinderSlotMask.ForJob("WHM"), slot.Mask);
        Assert.Empty(result.UnplacedMembers);
    }

    [Fact]
    public void TheLeaderIsSeatedInTheirOwnSlot()
    {
        var slot = Reconciler.Compute(OpenRecruitment(), [LeaderInParty()]).Slots.Single(s => s.Position == 0);
        Assert.Equal(SlotKind.Seated, slot.Kind);
        Assert.Equal("Tessa Ulmo@Twintania", slot.MemberNameWithWorld);
    }

    [Fact]
    public void NamesAndWorldsMatchCaseInsensitively()
    {
        var recruitment = OpenRecruitment(TakenSlot(2, PureHealers, Accepted(41, 2, Healer, "WHM")));
        var slot = Reconciler.Compute(recruitment, [LeaderInParty(), new PartyMember("some one", "OMEGA", "WHM")]).Slots.Single(s => s.Position == 2);
        Assert.Equal(SlotKind.Seated, slot.Kind);
    }

    [Fact]
    public void SameNameOnAnotherWorldIsSomeoneElse()
    {
        var recruitment = OpenRecruitment(TakenSlot(2, PureHealers, Accepted(41, 2, Healer, "WHM")));

        var result = Reconciler.Compute(recruitment, [LeaderInParty(), new PartyMember("Some One", "Phoenix", "WHM")]);

        Assert.Equal(SlotKind.Reserved, result.Slots.Single(s => s.Position == 2).Kind);
        // The stranger isn't on the roster; WHM fits no open slot (slot 3 is SCH/SGE), so they're unplaced.
        Assert.Single(result.UnplacedMembers);
    }

    [Fact]
    public void PartyMembersNotOnTheRosterTakeTheFirstOpenSlotAcceptingTheirJob()
    {
        var result = Reconciler.Compute(OpenRecruitment(), [LeaderInParty(), new PartyMember("Random Dancer", "Lich", "DNC")]);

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
        var result = Reconciler.Compute(OpenRecruitment(), [LeaderInParty(), new PartyMember("A", "Lich", "SAM"), new PartyMember("B", "Lich", "RPR")]);

        Assert.Equal("A@Lich", result.Slots.Single(s => s.Position == 4).MemberNameWithWorld);
        Assert.Equal("B@Lich", result.Slots.Single(s => s.Position == 5).MemberNameWithWorld);
    }

    [Fact]
    public void RandomsNeverTakeAReservedSlot()
    {
        var recruitment = OpenRecruitment(TakenSlot(2, PureHealers, Accepted(41, 2, Healer, "WHM")));

        var result = Reconciler.Compute(recruitment, [LeaderInParty(), new PartyMember("Random Healer", "Lich", "AST")]);

        Assert.Equal(SlotKind.Reserved, result.Slots.Single(s => s.Position == 2).Kind);
        Assert.Equal("Random Healer@Lich", Assert.Single(result.UnplacedMembers).NameWithWorld);
        Assert.Contains(result.Warnings, w => w.Contains("Random Healer@Lich"));
    }

    [Fact]
    public void PartyMemberOnANonCombatJobIsUnplaced()
    {
        var result = Reconciler.Compute(OpenRecruitment(), [LeaderInParty(), new PartyMember("Crafter", "Lich", null)]);
        Assert.Single(result.UnplacedMembers);
        Assert.Contains(result.Warnings, w => w.Contains("non-combat job"));
    }

    [Fact]
    public void AMemberOnADifferentJobThanRegisteredKeepsTheirRegisteredOne()
    {
        var recruitment = OpenRecruitment(TakenSlot(7, Casters, Accepted(50, 7, Dps, "RDM")));

        var result = Reconciler.Compute(recruitment, [LeaderInParty(), new PartyMember(Dps.Name, Dps.World, "BLM")]);

        var slot = result.Slots.Single(s => s.Position == 7);
        Assert.Equal(SlotKind.Seated, slot.Kind);
        Assert.Equal(("RDM", "BLM"), (slot.MemberJob, slot.CurrentJob));
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void WarnsWhenLoggedInAsSomeoneOtherThanTheRecruitmentLeader()
    {
        var result = Reconciler.Compute(OpenRecruitment(), [new PartyMember("Alt Character", "Twintania", "WAR", IsLocalPlayer: true)]);

        Assert.Equal(SlotKind.Reserved, result.Slots.Single(s => s.Position == 0).Kind);
        Assert.Contains(result.Warnings, w => w.Contains("logged in as Alt Character@Twintania"));
    }

    [Fact]
    public void UnknownJobCodesAreReportedAndLeftOutOfTheMask()
    {
        var recruitment = OpenRecruitment(OpenSlot(7, "BLM", "XYZ"));

        var result = Reconciler.Compute(recruitment, [LeaderInParty()]);

        Assert.Equal(PartyFinderSlotMask.ForJob("BLM"), result.Slots.Single(s => s.Position == 7).Mask);
        Assert.Contains(result.Warnings, w => w.Contains("XYZ"));
    }

    [Fact]
    public void AnAcceptedFieldThatIsNotAcceptedStatusIsIgnored()
    {
        var weird = Accepted(41, 2, Healer, "WHM") with { Status = RegistrationStatus.Declined };
        var result = Reconciler.Compute(OpenRecruitment(TakenSlot(2, PureHealers, weird)), [LeaderInParty()]);
        Assert.Equal(SlotKind.Open, result.Slots.Single(s => s.Position == 2).Kind);
    }

    [Fact]
    public void SlotsComeBackInPositionOrderAndCoverTheWholeRecruitment()
    {
        var recruitment = OpenRecruitment() with { Slots = OpenRecruitment().Slots.Reverse().ToList() };
        var result = Reconciler.Compute(recruitment, [LeaderInParty()]);
        Assert.Equal(Enumerable.Range(0, 8), result.Slots.Select(s => s.Position));
    }

    [Fact]
    public void ClosedRecruitmentsWarn()
    {
        var result = Reconciler.Compute(OpenRecruitment() with { Status = RecruitmentStatus.Closed }, [LeaderInParty()]);
        Assert.Contains(result.Warnings, w => w.Contains("closed"));
    }
}

public class OccupantTests
{
    private static readonly Occupant RandomSam = new("Random Player", "Cerberus", "SAM");
    private static readonly PartyMember RandomSamInParty = new("Random Player", "Cerberus", "SAM");

    /// <summary>Slot 5 (position 4) is held by an occupant, as a sync records it: just their job.</summary>
    private static Recruitment WithOccupant(Occupant occupant)
        => OpenRecruitment(new Slot { Position = 4, AcceptedJobs = [occupant.Job], Occupant = occupant });

    [Fact]
    public void AnOccupantInThePartyIsSeated()
    {
        var result = Reconciler.Compute(WithOccupant(RandomSam), [LeaderInParty(), RandomSamInParty]);

        var slot = result.Slots.Single(s => s.Position == 4);
        Assert.Equal(SlotKind.Seated, slot.Kind);
        Assert.True(slot.IsOccupant);
        Assert.False(slot.IsRosterMember);
        Assert.Equal("Random Player@Cerberus", slot.MemberNameWithWorld);
        Assert.Empty(result.UnplacedMembers);
        Assert.Empty(result.SyncHints);
        Assert.Equal(SlotKind.Open, result.Slots.Single(s => s.Position == 5).Kind); // not also counted as a random
    }

    [Fact]
    public void AnOccupantMarkedByJobAloneIsWhoeverInThePartyPlaysIt()
    {
        var result = Reconciler.Compute(WithOccupant(new Occupant(null, null, "SAM")), [LeaderInParty(), RandomSamInParty]);

        var slot = result.Slots.Single(s => s.Position == 4);
        Assert.Equal(SlotKind.Seated, slot.Kind);
        Assert.True(slot.IsOccupant);
        Assert.Equal("Random Player@Cerberus", slot.MemberNameWithWorld);
        Assert.Empty(result.UnplacedMembers);
        Assert.Empty(result.SyncHints);
    }

    [Fact]
    public void AnOccupantMarkedByJobAloneIsNeverTheLeaderOrAnAcceptedMember()
    {
        var recruitment = OpenRecruitment(
            TakenSlot(2, ["SAM"], Accepted(41, 2, Char(9, "Random Player", "Cerberus"), "SAM")),
            new Slot { Position = 4, AcceptedJobs = ["SAM"], Occupant = new Occupant(null, null, "SAM") });

        var result = Reconciler.Compute(recruitment, [LeaderInParty(), RandomSamInParty]);

        var slot = result.Slots.Single(s => s.Position == 4);
        Assert.Equal(SlotKind.Open, slot.Kind);
        Assert.Equal("someone on SAM", slot.StaleOccupant);
        Assert.Equal(SlotKind.Seated, result.Slots.Single(s => s.Position == 2).Kind);
    }

    private static readonly Occupant SideCasterHeld = new("Side Caster", "Omega", "PCT", Held: true);

    [Fact]
    public void SomeoneHeldForWhoIsntInThePartyIsReserved()
    {
        var result = Reconciler.Compute(WithOccupant(SideCasterHeld), [LeaderInParty()]);

        var slot = result.Slots.Single(s => s.Position == 4);
        Assert.Equal(SlotKind.Reserved, slot.Kind);
        Assert.Equal(PartyFinderSlotMask.Omitted, slot.Mask);
        Assert.True(slot.IsOccupant);
        Assert.Equal("omitted, reserved for Side Caster@Omega (PCT)", slot.Describe());
        Assert.Empty(result.SyncHints);
    }

    [Fact]
    public void SomeoneHeldForIsSeatedOnceInTheParty()
    {
        var result = Reconciler.Compute(WithOccupant(SideCasterHeld), [LeaderInParty(), new PartyMember("Side Caster", "Omega", "PCT")]);

        var slot = result.Slots.Single(s => s.Position == 4);
        Assert.Equal(SlotKind.Seated, slot.Kind);
        Assert.True(slot.IsOccupant);
        Assert.Equal(PartyFinderSlotMask.ForJob("PCT"), slot.Mask);
        Assert.Empty(result.UnplacedMembers);
    }

    [Fact]
    public void SomeoneHeldForByJobAloneIsReservedUntilSomeoneOnItJoins()
    {
        var recruitment = WithOccupant(new Occupant(null, null, "PCT", Held: true));

        var reserved = Reconciler.Compute(recruitment, [LeaderInParty()]).Slots.Single(s => s.Position == 4);
        var seated = Reconciler.Compute(recruitment, [LeaderInParty(), new PartyMember("Side Caster", "Omega", "PCT")]).Slots.Single(s => s.Position == 4);

        Assert.Equal(SlotKind.Reserved, reserved.Kind);
        Assert.Equal("omitted, held for someone on PCT", reserved.Describe());
        Assert.Equal(SlotKind.Seated, seated.Kind);
        Assert.Equal("Side Caster@Omega", seated.MemberNameWithWorld);
    }

    [Fact]
    public void AHoldByNameAloneNeverTakesAnAcceptedMemberOfThatName()
    {
        var recruitment = OpenRecruitment(
            new Slot { Position = 2, AcceptedJobs = ["WHM"], Occupant = new Occupant("Some One", null, "WHM", Held: true) },
            TakenSlot(3, ["SCH", "SGE"], Accepted(41, 3, Char(9, "Some One", "Phoenix"), "SCH")));

        var result = Reconciler.Compute(recruitment, [LeaderInParty(), new PartyMember("Some One", "Phoenix", "SCH")]);

        Assert.Equal(SlotKind.Reserved, result.Slots.Single(s => s.Position == 2).Kind);
        Assert.Equal(SlotKind.Seated, result.Slots.Single(s => s.Position == 3).Kind); // as a sync seats them: registrations first
    }

    [Fact]
    public void AHoldByJobAloneNeverTakesSomeoneAnotherHoldNames()
    {
        var recruitment = OpenRecruitment(
            new Slot { Position = 1, AcceptedJobs = ["GNB"], Occupant = new Occupant(null, null, "GNB", Held: true) },
            new Slot { Position = 4, AcceptedJobs = ["DRK"], Occupant = new Occupant("Solan Ambry", null, "DRK", Held: true) });

        var result = Reconciler.Compute(recruitment, [LeaderInParty(), new PartyMember("Solan Ambry", "Shiva", "GNB")]);

        Assert.Equal(SlotKind.Reserved, result.Slots.Single(s => s.Position == 1).Kind);
        Assert.Equal("Solan Ambry@Shiva", result.Slots.Single(s => s.Position == 4).MemberNameWithWorld); // as a sync seats him: by name first
    }

    [Fact]
    public void AnOccupantWhoLeftLeavesAStaleSlotTreatedAsOpenWithAHintToSync()
    {
        var result = Reconciler.Compute(WithOccupant(RandomSam), [LeaderInParty()]);

        var slot = result.Slots.Single(s => s.Position == 4);
        Assert.Equal(SlotKind.Open, slot.Kind);
        Assert.Equal(PartyFinderSlotMask.ForJob("SAM"), slot.Mask);
        Assert.Equal("Random Player@Cerberus", slot.StaleOccupant);
        Assert.Contains("sync", slot.Describe());
        Assert.Contains(result.SyncHints, h => h.Contains("Random Player@Cerberus") && h.Contains("left the party"));
    }

    [Fact]
    public void TakenSlotsAreAcceptedOrOccupied()
    {
        var recruitment = WithOccupant(RandomSam);
        Assert.True(recruitment.Slots.Single(s => s.Position == 0).IsTaken); // the leader's accepted registration
        Assert.True(recruitment.Slots.Single(s => s.Position == 4).IsTaken); // the occupant
        Assert.False(recruitment.Slots.Single(s => s.Position == 5).IsTaken);
    }

    [Fact]
    public void RegistrationsWaitingWithoutASlotChangeNothing()
    {
        var waiting = new Registration
        {
            Id = 99, Position = null, Status = RegistrationStatus.Pending, Job = "WHM",
            Character = Char(40, "Waiting One"), User = new User { Id = 40, Character = Char(40, "Waiting One") },
        };
        var recruitment = OpenRecruitment();
        var withWaiting = recruitment with { Registrations = [.. recruitment.Registrations, waiting] };

        var before = Reconciler.Compute(recruitment, [LeaderInParty()]);
        var after = Reconciler.Compute(withWaiting, [LeaderInParty()]);

        Assert.True(waiting.IsWaitingWithoutSlot);
        Assert.Equal(before.Slots, after.Slots);
    }

    [Fact]
    public void TheOccupantLeavingAsksToReopenTheirSeatInTheListing()
    {
        // Their slot (SAM) is open again; the seat they left is omitted in the listing.
        var desired = Reconciler.Compute(WithOccupant(RandomSam), [LeaderInParty()]).Slots;
        IReadOnlyList<LiveSeat> listing =
        [
            new(PartyFinderSlotMask.ForJob("PLD"), true),
            .. new[] { Tanks, PureHealers, new[] { "SCH", "SGE" }, Melee, Ranged, Casters }.Select(jobs => new LiveSeat(PartyFinderSlotMask.ForJobs(jobs), false)),
            new(PartyFinderSlotMask.Omitted, false),
        ];

        var change = Assert.Single(ListingDiff.Compare(desired, listing, 1).ForOwner());

        Assert.Equal(ChangeKind.SeatToOpen, change.Kind);
        Assert.Equal("Open for SAM, but the listing omits that seat", change.Description);
        Assert.True(change.RequiresApply);
    }

    [Fact]
    public void ACoLeaderRecordedAsAnOccupantIsSeatedInThatSlot()
    {
        var coLeader = new PartyMember("Co Leader", "Omega", "SCH", IsLocalPlayer: true);
        var recruitment = WithOccupant(new Occupant("Co Leader", "Omega", "SCH")) with { YourRole = RecruitmentRole.CoLeader };

        var result = Reconciler.Compute(recruitment, [coLeader]);

        Assert.Empty(result.OutsideRoster);
        Assert.True(result.Slots.Single(s => s.Position == 4).IsOccupant);
    }
}
