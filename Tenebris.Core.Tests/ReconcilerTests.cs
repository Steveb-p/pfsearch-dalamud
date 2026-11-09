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
    public void WarnsWhenAMemberIsOnADifferentJobThanRegistered()
    {
        var recruitment = OpenRecruitment(TakenSlot(7, Casters, Accepted(50, 7, Dps, "RDM")));

        var result = Reconciler.Compute(recruitment, [LeaderInParty(), new PartyMember(Dps.Name, Dps.World, "BLM")]);

        Assert.Equal(SlotKind.Seated, result.Slots.Single(s => s.Position == 7).Kind);
        Assert.Contains(result.Warnings, w => w.Contains("on BLM in game but registered") && w.Contains("as RDM"));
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

public class RecruitmentOriginTests
{
    // Opened from a listing with the leader, a SAM already in the party (left out), and open seats.
    private static readonly Recruitment FromListing = TestData.OpenRecruitment() with
    {
        Slots = TestData.OpenRecruitment().Slots.Where(s => s.Position != 5).ToList(),
    };

    private static readonly PartyMember Samurai = new("Early Bird", "Lich", "SAM");

    private static RecruitmentOrigin Origin(int recruitmentId = 12)
        => new() { RecruitmentId = recruitmentId, OutsideRoster = [OutsideMember.Of(Samurai)] };

    [Fact]
    public void MembersWhoWereAlreadyInThePartyTakeNoSlot()
    {
        var result = Reconciler.Compute(FromListing, [TestData.LeaderInParty(), Samurai], Origin());

        Assert.Equal("Early Bird@Lich", Assert.Single(result.OutsideRoster).NameWithWorld);
        Assert.All(result.Slots.Where(s => s.Position != 0), s => Assert.Equal(SlotKind.Open, s.Kind));
        Assert.Empty(result.UnplacedMembers);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void WithoutTheOriginTheSameMemberWouldTakeAMeleeSlot()
    {
        var result = Reconciler.Compute(FromListing, [TestData.LeaderInParty(), Samurai]);

        Assert.Empty(result.OutsideRoster);
        Assert.Equal("Early Bird@Lich", result.Slots.Single(s => s.Position == 4).MemberNameWithWorld);
    }

    [Fact]
    public void TheirSeatIsLeftAloneAndEveryOpenSlotStaysRecruitable()
    {
        var result = Reconciler.Compute(FromListing, [TestData.LeaderInParty(), Samurai], Origin());

        var plan = SeatLayoutPlanner.Plan(result.Slots, 8, [true, true, false, false, false, false, false, false], 2);

        Assert.True(plan.IsValid);
        Assert.Equal(6, plan.Seats.Count(s => s.Mask is > 0)); // the 6 open slots, none lost to the samurai
        Assert.Equal(0, plan.Seats.Count(s => s.Mask == 0));
    }

    [Fact]
    public void AnOriginForAnotherRecruitmentIsIgnored()
    {
        var result = Reconciler.Compute(FromListing, [TestData.LeaderInParty(), Samurai], Origin(recruitmentId: 99));
        Assert.Empty(result.OutsideRoster);
    }

    [Fact]
    public void AnAcceptedRegistrationStillWinsOverTheOrigin()
    {
        var accepted = FromListing with
        {
            Slots = FromListing.Slots.Select(s => s.Position == 4
                ? TestData.TakenSlot(4, TestData.Melee, TestData.Accepted(60, 4, TestData.Char(30, "Early Bird", "Lich"), "SAM"))
                : s).ToList(),
        };

        var result = Reconciler.Compute(accepted, [TestData.LeaderInParty(), Samurai], Origin());

        Assert.Empty(result.OutsideRoster);
        Assert.Equal(SlotKind.Seated, result.Slots.Single(s => s.Position == 4).Kind);
    }

    [Fact]
    public void ItBelongsToOneRecruitment()
    {
        Assert.False(Origin().IsStale(noneOpen: false, openRecruitmentId: 12));
        Assert.True(Origin().IsStale(noneOpen: false, openRecruitmentId: 13));
        Assert.True(Origin().IsStale(noneOpen: true, openRecruitmentId: null));
        Assert.False(Origin().IsStale(noneOpen: false, openRecruitmentId: null));
    }

    [Fact]
    public void OthersThanTheLeaderAreRecorded()
    {
        var others = OutsideMember.OthersThan([TestData.LeaderInParty(), Samurai], m => m.IsLocalPlayer);
        Assert.Equal("Early Bird", Assert.Single(others).Name);
    }
}
