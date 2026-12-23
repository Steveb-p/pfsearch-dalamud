using Tenebris.Core.Drafting;
using Tenebris.Core.Jobs;
using Tenebris.Core.Model;
using Tenebris.Core.Reconciliation;
using static Tenebris.Core.Tests.TestData;

namespace Tenebris.Core.Tests;

/// <summary>Someone who joined as MCH and is on WHM for now still holds their seat as MCH.</summary>
public class SwitchedJobTests
{
    private static readonly PartyMember AvisOnWhm = new("Avis Nim", "Shiva", "WHM");
    private static readonly Dictionary<string, string> SeatedAsMch = new() { ["avis nim@shiva"] = "MCH" };

    private static Recruitment With(Occupant occupant)
        => OpenRecruitment(new Slot { Position = 6, AcceptedJobs = [.. occupant.Jobs], Occupant = occupant });

    private static JobSwap? SwapOf(Recruitment recruitment, PartyMember avis)
        => JobSwap.Of(recruitment.Slots.Single(s => s.Position == 6), SlotOfAvis(Reconciler.Compute(recruitment, [LeaderInParty(), avis])));

    private static string SentJob(Recruitment recruitment, string listingJob)
    {
        var avis = new JobPicks().Settle([new SeatedMember("Avis Nim", "Shiva", "WHM", 0xA1)], recruitment).Single();
        return SeatJob.FromMask(avis, PartyFinderSlotMask.ForJob(listingJob)).Job!;
    }

    private static DesiredSlot SlotOfAvis(ReconcileResult result) => Assert.Single(result.Slots, s => s.MemberName == "Avis Nim");

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void SomeoneASyncRecordedKeepsTheirRecordedJobWithoutAListing(bool held, bool inParty)
    {
        var slot = SlotOfAvis(Reconciler.Compute(With(new Occupant("Avis Nim", "Shiva", "MCH", held, inParty)), [LeaderInParty(), AvisOnWhm]));

        Assert.Equal("MCH", slot.MemberJob);
        Assert.Equal(PartyFinderSlotMask.ForJob("MCH"), slot.Mask);
    }

    [Fact]
    public void ARecordedSwapGoesBeforeTheListingsJob()
    {
        var recruitment = With(new Occupant("Avis Nim", "Shiva", "WHM"));

        var slot = SlotOfAvis(Reconciler.Compute(recruitment, [LeaderInParty(), AvisOnWhm], SeatedAsMch));

        Assert.Equal("WHM", slot.MemberJob);
        Assert.Null(JobSwap.Of(recruitment.Slots[6], slot));
        Assert.Equal("WHM", SentJob(recruitment, listingJob: "MCH"));
    }

    [Fact]
    public void ASyncKeepsTheRecordedJobWhileTheLeaderIsAskedAboutTheNewOne()
    {
        var recruitment = With(new Occupant("Avis Nim", "Shiva", "MCH"));
        var swap = SwapOf(recruitment, AvisOnWhm);

        Assert.Equal(JobSwapRoute.Occupant, swap!.Route);
        Assert.Equal(("MCH", "WHM"), (swap.Job, swap.NewJob));
        Assert.Equal("MCH", SentJob(recruitment, listingJob: "WHM"));
    }

    [Fact]
    public void AFullPartysSyncKeepsRecordedJobsEvenForSomeoneOnANonCombatJob()
    {
        SeatedMember[] party = [new("Avis Nim", "Shiva", null, 0xA1), new("New One", "Omega", "SAM", 0xA2)];

        var draft = PartySyncBuilder.Build(new JobPicks().Settle(party, With(new Occupant("Avis Nim", "Shiva", "MCH"))), 0);

        Assert.True(draft.CanSend);
        Assert.Equal(["MCH", "SAM"], draft.Seats.Select(s => s.Occupant!.Job));
    }

    [Fact]
    public void AnAcceptedMembersSwapIsRecordedOnTheirRegistrationAndIsNoWarning()
    {
        var recruitment = OpenRecruitment(TakenSlot(6, Ranged, Accepted(41, 6, Char(9, "Avis Nim", "Shiva"), "MCH")));

        Assert.Empty(Reconciler.Compute(recruitment, [LeaderInParty(), AvisOnWhm]).Warnings);
        Assert.Equal(JobSwapRoute.Registration, SwapOf(recruitment, AvisOnWhm)!.Route);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SwappingToAJobTheyFlexToTradesPlacesWithTheirOwn(bool held)
    {
        var occupant = new Occupant("Avis Nim", "Shiva", "MCH", held, InParty: true, FlexJobs: ["VPR", "DNC"]);

        var toViper = SwapOf(With(occupant), AvisOnWhm with { JobCode = "VPR" })!;
        Assert.Equal(JobSwapRoute.Occupant, toViper.Route);
        Assert.Equal(["MCH", "DNC"], toViper.FlexJobs);
        Assert.Equal(["VPR", "DNC"], SwapOf(With(occupant), AvisOnWhm)!.FlexJobs);
    }

    [Fact]
    public void AJobToFlexToIsAddedAndRemovedWithoutChangingTheirJob()
    {
        var recruitment = OpenRecruitment(TakenSlot(6, Ranged, Accepted(41, 6, Char(9, "Avis Nim", "Shiva"), "MCH") with { FlexJobs = ["VPR"] }));
        var slot = SlotOfAvis(Reconciler.Compute(recruitment, [LeaderInParty()]));

        Assert.Equal(["VPR"], slot.MemberFlexJobs);
        var added = JobSwap.ToggleFlex(recruitment.Slots[6], slot, "WHM")!;
        Assert.Equal((JobSwapRoute.Registration, "MCH"), (added.Route, added.NewJob));
        Assert.Equal(["VPR", "WHM"], added.FlexJobs);
        Assert.Empty(JobSwap.ToggleFlex(recruitment.Slots[6], slot, "VPR")!.FlexJobs);
        Assert.Null(JobSwap.ToggleFlex(recruitment.Slots[6], slot, "MCH"));
    }

    [Theory]
    [InlineData("MCH")]
    [InlineData(null)]
    public void ThereIsNothingToAskOnTheirOwnJobOrANonCombatOne(string? job)
        => Assert.Null(SwapOf(With(new Occupant("Avis Nim", "Shiva", "MCH")), AvisOnWhm with { JobCode = job }));

    [Fact]
    public void SomeoneNewTakesTheSlotOfTheJobTheyJoinedAs()
    {
        var slot = SlotOfAvis(Reconciler.Compute(OpenRecruitment(), [LeaderInParty(), AvisOnWhm], SeatedAsMch));

        Assert.Equal(6, slot.Position);
        Assert.Equal("MCH", slot.MemberJob);
    }

    [Fact]
    public void ASlotHeldByJobAloneFindsThemByTheJobTheyJoinedAs()
    {
        var slot = SlotOfAvis(Reconciler.Compute(With(new Occupant(null, null, "MCH", Held: true)), [LeaderInParty(), AvisOnWhm], SeatedAsMch));

        Assert.Equal(6, slot.Position);
        Assert.Equal(SlotKind.Seated, slot.Kind);
        Assert.Equal("MCH", slot.MemberJob);
    }

    [Fact]
    public void SomeoneOnACrafterTakesASlotOnceAJobIsPicked()
    {
        var picks = new JobPicks();
        var crafter = AvisOnWhm with { JobCode = null };
        PartyMember[] party = [LeaderInParty(), crafter];
        SeatedMember[] seated = [new("Avis Nim", "Shiva", null, 0xA1)];
        picks.Prune(OpenRecruitment(), party);
        Assert.False(PartySyncBuilder.Build(picks.Settle(seated, OpenRecruitment()), 0).CanSend);

        picks.Pick("Avis Nim", "Shiva", "MCH");

        var slot = SlotOfAvis(Reconciler.Compute(OpenRecruitment(), party, picks.Over(null)));
        Assert.Equal((6, "MCH"), (slot.Position, slot.MemberJob));
        Assert.Equal("MCH", Assert.Single(PartySyncBuilder.Build(picks.Settle(seated, OpenRecruitment()), 0).Seats).Occupant!.Job);
        Assert.Equal(JobSwapRoute.Pick, JobSwap.To(OpenRecruitment().Slots[6], slot, "BRD")!.Route);
    }

    [Fact]
    public void APickLastsUntilASyncRecordsThemOrTheyLeave()
    {
        var picks = new JobPicks();
        PartyMember[] party = [LeaderInParty(), AvisOnWhm];
        picks.Prune(OpenRecruitment(), party);

        picks.Pick("Avis Nim", "Shiva", "MCH");
        picks.Prune(OpenRecruitment(), party);
        Assert.Single(picks.Over(null));
        picks.Prune(With(new Occupant("Avis Nim", "Shiva", "MCH")), party);
        Assert.Empty(picks.Over(null));

        picks.Pick("Avis Nim", "Shiva", "MCH");
        picks.Prune(OpenRecruitment(), [LeaderInParty()]);
        Assert.Empty(picks.Over(null));
    }

    [Fact]
    public void AnAcceptedMembersJobCanBeChangedBeforeTheyJoinButNotAHeldSlots()
    {
        var accepted = OpenRecruitment(TakenSlot(6, Ranged, Accepted(41, 6, Char(9, "Avis Nim", "Shiva"), "MCH")));
        var held = With(new Occupant("Avis Nim", "Shiva", "MCH", Held: true));

        Assert.Equal(JobSwapRoute.Registration, RouteOf(accepted));
        Assert.Null(RouteOf(held));

        static JobSwapRoute? RouteOf(Recruitment r) => JobSwap.RouteOf(r.Slots[6], SlotOfAvis(Reconciler.Compute(r, [LeaderInParty()])));
    }

    [Fact]
    public void SomeoneFlexingShowsTheJobsTheyCanSwapTo()
    {
        var flexing = new Occupant("Avis Nim", "Shiva", "MCH", InParty: true, FlexJobs: ["VPR"]);

        Assert.Equal(["VPR"], SlotOfAvis(Reconciler.Compute(With(flexing), [LeaderInParty(), AvisOnWhm])).MemberFlexJobs);
    }

    [Fact]
    public void ADraftNamesWhoNeedsAJobAndKeepsPositionsOnceItsPicked()
    {
        var picks = new JobPicks();
        SeatedMember[] party =
        [
            new(Leader.Name, Leader.World, "PLD", 0xA0, IsLocalPlayer: true, IsPartyLeader: true),
            new("Avis Nim", "Shiva", null, 0xA1),
            new("Tank Two", "Omega", "WAR", 0xA2),
        ];
        var listing = new ListingSnapshot([new(0, PartyFinderSlotMask.ForJob("PLD"), 0xA0), new(1, 0, 0xA1), new(2, PartyFinderSlotMask.ForJob("WAR"), 0xA2)], "");
        RecruitmentDraft Draft()
        {
            var members = picks.Settle(party);
            return RecruitmentDraftBuilder.Build(listing, members, ResolvedDuty.None("")).WithParty(members);
        }

        var before = Draft();
        Assert.Equal("Avis Nim", Assert.Single(before.NeedJob).Name);
        Assert.NotEmpty(before.Blockers);
        Assert.True(before.TrySetOccupantLabel(0, "OT"));

        picks.Pick("Avis Nim", "Shiva", "MCH");
        var after = Draft();
        after.KeepPositions(before);

        Assert.Empty(after.NeedJob);
        Assert.Empty(after.Blockers);
        Assert.Equal(["MCH", "WAR"], after.Occupants.Select(o => o.Job));
        Assert.Equal("OT", after.OccupantLabel(1));
    }
}
