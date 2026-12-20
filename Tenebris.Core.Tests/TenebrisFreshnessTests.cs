using Tenebris.Core.Drafting;
using Tenebris.Core.Jobs;
using Tenebris.Core.Model;
using Tenebris.Core.Reconciliation;
using static Tenebris.Core.Tests.TestData;

namespace Tenebris.Core.Tests;

/// <summary>
/// Whether tenebris is up to date with the party. The owner's case (in game, as a member): Yolanda leads and owns the
/// listing; Mina Vari (WHM) joined into the healer seat, but tenebris still shows slot 7 (H1, WHM/AST) open, and has
/// Clarissa (accepted) as not joined yet although she's in the party.
/// </summary>
public class TenebrisFreshnessTests
{
    private static readonly Character Yolanda = Char(1, "Yolanda Ashcombe", "Twintania");
    private static readonly Character Clarissa = Char(3, "Clarissa Fenwood", "Twintania");
    private static readonly Character Late = Char(5, "Late Tank", "Omega");

    private static readonly PartyMember YolandaInParty = new(Yolanda.Name, Yolanda.World, "PLD");
    private static readonly PartyMember ClarissaInParty = new(Clarissa.Name, Clarissa.World, "SGE", IsLocalPlayer: true);
    private static readonly PartyMember Mina = new("Mina Vari", "Odin", "WHM");

    private static Slot Labeled(Slot slot, string label) => slot with { Label = label };

    /// <summary>Yolanda's slot (in the party), Clarissa's (inParty false), a tank, the H1 healer slot and DPS, all open.</summary>
    private static Recruitment OwnersRecruitment(bool clarissaInParty = false, params Slot[] extra)
    {
        List<Slot> slots =
        [
            Labeled(TakenSlot(0, Tanks, Accepted(1, 0, Yolanda, "PLD") with { InParty = true }), "MT"),
            Labeled(OpenSlot(1, Tanks), "OT"),
            Labeled(TakenSlot(3, ["SCH", "SGE"], Accepted(2, 3, Clarissa, "SGE") with { InParty = clarissaInParty }), "H2"),
            Labeled(OpenSlot(6, PureHealers), "H1"),
            OpenSlot(7, [.. Melee, .. Ranged, .. Casters]),
            .. extra,
        ];
        return OpenRecruitment() with
        {
            Slots = slots,
            Registrations = slots.Where(s => s.Accepted != null).Select(s => s.Accepted!).ToList(),
        };
    }

    private static TenebrisFreshness Compare(Recruitment recruitment, IReadOnlyList<PartyMember> party, IReadOnlyDictionary<string, string>? seatJobs = null)
        => TenebrisFreshness.Compare(recruitment, Reconciler.Compute(recruitment, party), seatJobs);

    [Fact]
    public void TheOwnersCaseIsOutOfDateTwice()
    {
        var freshness = Compare(OwnersRecruitment(), [YolandaInParty, ClarissaInParty, Mina]);

        Assert.False(freshness.UpToDate);
        Assert.Equal(
            [
                "Clarissa Fenwood@Twintania (slot 4 (H2)) is in the party; pfsear.ch says not joined yet",
                "Mina Vari@Odin (WHM) joined into slot 7 (H1); pfsear.ch still shows it open",
            ],
            freshness.Changes.Select(c => c.Description));
        Assert.Equal([StaleKind.NotJoinedOnTenebris, StaleKind.JoinedOpenSlot], freshness.Changes.Select(c => c.Kind));
        Assert.Equal("Mina Vari joined", freshness.Changes[1].Short);
    }

    [Fact]
    public void AfterASyncItIsUpToDate()
    {
        var synced = OwnersRecruitment(clarissaInParty: true);
        synced = synced with
        {
            Slots = synced.Slots.Select(s => s.Position == 6 ? s with { AcceptedJobs = ["WHM"], Occupant = new Occupant("Mina Vari", "Odin", "WHM") } : s).ToList(),
        };

        Assert.True(Compare(synced, [YolandaInParty, ClarissaInParty, Mina]).UpToDate);
    }

    [Fact]
    public void AnAcceptedMemberTenebrisHasInThePartyWhoIsntIsFlagged()
    {
        var change = Assert.Single(Compare(OwnersRecruitment(clarissaInParty: true), [YolandaInParty]).Changes);

        Assert.Equal(StaleKind.LeftOnTenebris, change.Kind);
        Assert.Equal("Clarissa Fenwood@Twintania (slot 4 (H2)) isn't in the party; pfsear.ch says they are", change.Description);
    }

    [Fact]
    public void AnOccupantWhoLeftIsFlagged()
    {
        var recruitment = OwnersRecruitment(clarissaInParty: true, new Slot { Position = 4, AcceptedJobs = ["SAM"], Occupant = new Occupant("Random Player", "Cerberus", "SAM") });

        var change = Assert.Single(Compare(recruitment, [YolandaInParty, ClarissaInParty]).Changes);

        Assert.Equal(StaleKind.OccupantLeft, change.Kind);
        Assert.Equal("Random Player@Cerberus left the party; pfsear.ch still shows them in slot 5", change.Description);
        Assert.Equal("Random Player left", change.Short);
    }

    [Fact]
    public void AnAcceptedMemberSittingOnAJobTheirSlotDoesntTakeIsInAnotherSeat()
    {
        var seatJobs = new Dictionary<string, string> { ["clarissa fenwood@twintania"] = "WHM" };

        var change = Assert.Single(Compare(OwnersRecruitment(clarissaInParty: true), [YolandaInParty, ClarissaInParty], seatJobs).Changes);

        Assert.Equal(StaleKind.OtherSeat, change.Kind);
        Assert.Equal("Clarissa Fenwood@Twintania sits in the party as WHM, which slot 4 (H2) (SCH/SGE) doesn't take; pfsear.ch has them there as SGE", change.Description);
        Assert.Equal(new JobCorrection(2, "Clarissa Fenwood@Twintania", "WHM", "slot 4 (H2)", "SCH/SGE"), change.Correction);
    }

    [Fact]
    public void OnlyAnotherSeatComesWithACorrection()
    {
        var change = Assert.Single(Compare(OwnersRecruitment(clarissaInParty: true), [YolandaInParty, ClarissaInParty, Mina]).Changes);

        Assert.Equal(StaleKind.JoinedOpenSlot, change.Kind);
        Assert.Null(change.Correction);
    }

    [Fact]
    public void ACurrentJobAloneIsntTakenAsAnotherSeat()
    {
        // Registered and seated as SGE, on WHM now: without the listing saying otherwise, that's not a different seat.
        var onWhm = ClarissaInParty with { JobCode = "WHM" };

        Assert.True(Compare(OwnersRecruitment(clarissaInParty: true), [YolandaInParty, onWhm]).UpToDate);
        Assert.True(Compare(OwnersRecruitment(clarissaInParty: true), [YolandaInParty, onWhm],
            new Dictionary<string, string> { ["clarissa fenwood@twintania"] = "SGE" }).UpToDate);
    }

    [Fact]
    public void SomeoneNoOpenSlotTakesHasNoSlot()
    {
        var change = Assert.Single(Compare(OwnersRecruitment(clarissaInParty: true), [YolandaInParty, ClarissaInParty, new PartyMember("Crafter", "Lich", null)]).Changes);

        Assert.Equal(StaleKind.NoSlot, change.Kind);
        Assert.Contains("pfsear.ch has no slot for them", change.Description);
    }

    private static Slot HeldForSideCaster(bool inParty)
        => new() { Position = 4, AcceptedJobs = Casters, Occupant = new Occupant("Side Caster", "Omega", "PCT", Held: true, InParty: inParty) };

    [Fact]
    public void SomeoneHeldForNotJoinedYetIsUpToDate()
        => Assert.True(Compare(OwnersRecruitment(clarissaInParty: true, HeldForSideCaster(inParty: false)), [YolandaInParty, ClarissaInParty]).UpToDate);

    [Fact]
    public void SomeoneHeldForWhoJoinedIsFlagged()
    {
        var recruitment = OwnersRecruitment(clarissaInParty: true, HeldForSideCaster(inParty: false));

        var change = Assert.Single(Compare(recruitment, [YolandaInParty, ClarissaInParty, new PartyMember("Side Caster", "Omega", "PCT")]).Changes);

        Assert.Equal(StaleKind.NotJoinedOnTenebris, change.Kind);
        Assert.Equal("Side Caster@Omega (slot 5) is in the party; pfsear.ch says not joined yet", change.Description);
    }

    [Fact]
    public void SomeoneHeldForWhoLeftIsFlagged()
    {
        var recruitment = OwnersRecruitment(clarissaInParty: true, HeldForSideCaster(inParty: true));

        var change = Assert.Single(Compare(recruitment, [YolandaInParty, ClarissaInParty]).Changes);

        Assert.Equal(StaleKind.LeftOnTenebris, change.Kind);
        Assert.Equal("Side Caster@Omega (slot 5) isn't in the party; pfsear.ch says they are", change.Description);
        Assert.Equal("Side Caster left", change.Short);
    }

    [Fact]
    public void ReservedMembersNotJoinedYetAreUpToDate()
    {
        var recruitment = OwnersRecruitment(clarissaInParty: true, TakenSlot(2, Tanks, Accepted(9, 2, Late, "DRK")));

        Assert.True(Compare(recruitment, [YolandaInParty, ClarissaInParty]).UpToDate);
    }

    [Fact]
    public void KeysAreStable()
    {
        var first = Compare(OwnersRecruitment(), [YolandaInParty, ClarissaInParty, Mina]).Changes.Select(c => c.Key);
        var again = Compare(OwnersRecruitment(), [YolandaInParty, ClarissaInParty, Mina]).Changes.Select(c => c.Key);

        Assert.Equal(first, again);
    }
}

public class SeatJobsOfTests
{
    private static readonly SeatedMember Yolanda = new("Yolanda Ashcombe", "Twintania", "PLD", 0x10, IsPartyLeader: true);
    private static readonly SeatedMember Clarissa = new("Clarissa Fenwood", "Twintania", "WHM", 0x20, IsLocalPlayer: true);

    [Fact]
    public void ListingSeatsGiveEachPlacedMembersRecordedJob()
    {
        ListingSeat[] seats =
        [
            new(0, PartyFinderSlotMask.ForJob("PLD"), 0x10),
            new(1, PartyFinderSlotMask.ForJob("SGE"), 0x20),
            new(2, PartyFinderSlotMask.ForJobs(PureHealers), 0x99), // someone not in the party
        ];

        var jobs = TenebrisFreshness.SeatJobsOf(seats, [Yolanda, Clarissa]);

        Assert.Equal("SGE", jobs["clarissa fenwood@twintania"]); // the seat's, not her current WHM
        Assert.Equal(2, jobs.Count);
    }

    [Fact]
    public void ASeatTakingSeveralJobsRecordsNone()
        => Assert.Empty(TenebrisFreshness.SeatJobsOf([new ListingSeat(1, PartyFinderSlotMask.ForJobs(PureHealers), 0x20)], [Clarissa]));

    [Fact]
    public void OnlyAListingsDetailsSayWhoSitsWhere()
    {
        CapturedSeat[] withIds = [new(PartyFinderSlotMask.ForJob("PLD"), 19, 0x10), new(PartyFinderSlotMask.ForJob("SGE"), 40, 0x20)];
        CapturedSeat[] withoutIds = [new(PartyFinderSlotMask.ForJob("PLD"), 19), new(PartyFinderSlotMask.ForJob("SGE"), 40)];
        var now = DateTimeOffset.Parse("2026-11-12T20:00:00+00:00");

        var details = new CapturedListing(1, Yolanda.Name, Yolanda.World, 0x10, withIds, 2, 2, 1, now, FromDetails: true);
        var list = new CapturedListing(1, Yolanda.Name, Yolanda.World, 0x10, withoutIds, 2, 2, 1, now);

        Assert.Equal("SGE", TenebrisFreshness.SeatJobsOf(details, [Yolanda, Clarissa])["clarissa fenwood@twintania"]);
        Assert.Empty(TenebrisFreshness.SeatJobsOf(list, [Yolanda, Clarissa]));
        Assert.NotNull(MemberListingSource.Choose(null, details, [Yolanda, Clarissa], now).SeatJobs);
    }
}
