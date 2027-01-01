using PfSearch.Core.Drafting;
using PfSearch.Core.Jobs;
using PfSearch.Core.Model;

namespace PfSearch.Core.Tests;

public class RecruitmentDraftTests
{
    private const ulong LeaderId = 0xAAAA;
    private const ulong MemberId = 0xBBBB;

    private static readonly DraftLeader Leader = new("Tessa Ulmo", "Twintania", "PLD", LeaderId);
    private static readonly ResolvedDuty Fru = new(1006, "Futures Rewritten (Ultimate)", "ContentFinderCondition 1006.");
    private static readonly ResolvedDuty NoDuty = ResolvedDuty.None("The listing has no specific duty.");
    private static readonly IReadOnlyList<Character> Claimed = [new Character { Id = 3, Name = "Tessa Ulmo", World = "Twintania" }];
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-09T17:00:00+00:00");

    private static ulong Mask(params string[] codes) => PartyFinderSlotMask.ForJobs(codes);

    private static ListingSnapshot Listing(string comment, params ListingSeat[] seats) => new(seats, comment);

    /// <summary>Leader in seat 1 (PLD), a member in seat 2, then tank / healers / melee / omitted / omitted / casters.</summary>
    private static ListingSnapshot TypicalListing(string comment = "Bring P3 strats from the raidplan.") => Listing(
        comment,
        new ListingSeat(0, Mask("PLD"), LeaderId),
        new ListingSeat(1, Mask("SAM"), MemberId),
        new ListingSeat(2, Mask("WAR", "DRK", "GNB"), 0),
        new ListingSeat(3, Mask(TestData.Healers), 0),
        new ListingSeat(4, Mask(TestData.Melee), 0),
        new ListingSeat(5, PartyFinderSlotMask.Omitted, 0),
        new ListingSeat(6, PartyFinderSlotMask.Omitted, 0),
        new ListingSeat(7, Mask(TestData.Casters), 0));

    private static readonly SeatedMember Member = new("Early Bird", "Lich", "SAM", MemberId);

    /// <summary>The party: the leader, plus the other member when the listing seats them. The seats it leaves out aren't held.</summary>
    private static RecruitmentDraft Build(ListingSnapshot listing, ResolvedDuty? duty = null, DraftLeader? leader = null, IReadOnlyList<SeatedMember>? party = null)
    {
        var l = leader ?? Leader;
        var self = new SeatedMember(l.Name, l.World, l.JobCode, l.ContentId, IsLocalPlayer: true);
        party ??= listing.Seats.Any(s => s.MemberContentId == MemberId) ? [self, Member] : [self];
        var draft = RecruitmentDraftBuilder.Build(listing, party, duty ?? Fru);
        draft.HoldRest = false;
        return draft;
    }

    [Fact]
    public void TheLeaderComesFirstWithTheJobTheirSeatRecords()
    {
        var draft = Build(TypicalListing());

        var first = draft.Slots[0];
        Assert.True(first.IsLeader);
        Assert.Equal(0, first.SeatIndex);
        Assert.Equal(["PLD"], first.Jobs);
        Assert.Equal("PLD", draft.LeaderJob);
        Assert.Equal(0, draft.LeaderPosition);
        Assert.Equal("PLD (listing)", draft.LeaderSeatJob!.Describe());
        Assert.Empty(draft.Blockers);
    }

    [Fact]
    public void TheOwnersCaseALeaderRegisteredAsSageButNowOnWhiteMageGetsASageSlot()
    {
        var listing = Listing("",
            new ListingSeat(0, Mask("SGE"), LeaderId),
            new ListingSeat(1, Mask("WHM", "AST"), 0),
            new ListingSeat(2, Mask(TestData.Tanks), 0),
            new ListingSeat(3, Mask(TestData.Tanks), 0),
            new ListingSeat(4, Mask(TestData.Melee), 0),
            new ListingSeat(5, Mask(TestData.Melee), 0),
            new ListingSeat(6, Mask(TestData.Ranged), 0),
            new ListingSeat(7, Mask(TestData.Casters), 0));

        var draft = Build(listing, leader: Leader with { JobCode = "WHM" });

        Assert.Equal(["SGE"], draft.Slots[0].Jobs);
        Assert.Equal("SGE", draft.LeaderJob);
        Assert.Equal("H2", draft.SlotLabel(0));
        Assert.Equal("H1", draft.SlotLabel(1));
        Assert.Equal("registered SGE, now on WHM", draft.LeaderSeatJob!.Describe());
        Assert.Empty(draft.Blockers);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhenTheLeadersSeatDoesntNameOneJobTheirCurrentJobIsUsed(bool seatRecordsNothing)
    {
        var mask = seatRecordsNothing ? PartyFinderSlotMask.Omitted : Mask(TestData.Tanks);
        var listing = Listing("", new ListingSeat(0, mask, LeaderId), new ListingSeat(1, Mask(TestData.Healers), 0));

        var draft = Build(listing, leader: Leader with { JobCode = "WAR" });

        Assert.Equal(["WAR"], draft.Slots[0].Jobs);
        Assert.Equal("WAR (current job)", draft.LeaderSeatJob!.Describe());
        Assert.Empty(draft.Blockers);
    }

    [Fact]
    public void OtherMembersBecomeOccupantsAndOmittedSeatsAreLeftOut()
    {
        var draft = Build(TypicalListing());

        Assert.Equal([0, 2, 3, 4, 7], draft.Slots.Select(s => s.SeatIndex));
        Assert.Equal([new Occupant("Early Bird", "Lich", "SAM")], draft.Occupants);
        Assert.Equal(["WAR", "DRK", "GNB"], draft.Slots[1].Jobs);
        Assert.Equal(TestData.Healers, draft.Slots[2].Jobs);
        Assert.Equal(TestData.Casters, draft.Slots[4].Jobs);
    }

    [Fact]
    public void BaseClassesAndBlueMageAreDropped()
    {
        var listing = Listing("", new ListingSeat(0, Mask("PLD"), LeaderId), new ListingSeat(1, Mask("GLA", "PLD", "WAR", "MRD", "BLU", "BLM"), 0));

        var slot = Build(listing).Slots[1];

        Assert.Equal(["PLD", "WAR", "BLM"], slot.Jobs);
        Assert.Equal(["GLA", "MRD", "BLU"], slot.DroppedJobs);
    }

    [Fact]
    public void ASeatWithNoPfSearchJobBlocksTheDraft()
    {
        var listing = Listing("", new ListingSeat(0, Mask("PLD"), LeaderId), new ListingSeat(1, Mask("CNJ", "BLU"), 0));

        var draft = Build(listing);

        var blocker = Assert.Single(draft.Blockers);
        Assert.Contains("A seat only takes", blocker);
        Assert.Contains("CNJ/BLU", blocker);
        Assert.Empty(draft.Slots[1].Jobs);
        Assert.Contains(blocker, draft.Problems(Now, Claimed));
        Assert.Throws<InvalidOperationException>(() => draft.ToRequest(Now, Claimed));
    }

    [Fact]
    public void TheAllJobsMaskBecomesEveryPfSearchJob()
    {
        var listing = Listing("", new ListingSeat(0, Mask("PLD"), LeaderId), new ListingSeat(1, PartyFinderSlotMask.UiSelectableBits, 0));

        var slot = Build(listing).Slots[1];

        Assert.Equal(JobCatalog.PfSearchJobCodes, slot.Jobs);
        Assert.Equal(["GLA", "PGL", "MRD", "LNC", "ARC", "CNJ", "THM", "ACN", "ROG", "BLU"], slot.DroppedJobs);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("CRP")]
    [InlineData("BLU")]
    [InlineData("GLA")]
    public void ALeaderOnAJobPfSearchCantTakeBlocksTheDraftWhenTheirSeatNamesNoSingleJob(string? job)
    {
        var listing = Listing("", new ListingSeat(0, Mask(TestData.Tanks), LeaderId), new ListingSeat(1, Mask(TestData.Healers), 0));

        var draft = Build(listing, leader: Leader with { JobCode = job is "CRP" ? null : job });

        Assert.Null(draft.LeaderJob);
        Assert.Contains(draft.Blockers, b => b.Contains("Pick the job you'll play"));
    }

    [Fact]
    public void ALeaderOnAJobPfSearchCantTakeIsFineWhenTheirSeatRecordsOne()
    {
        var draft = Build(TypicalListing(), leader: Leader with { JobCode = "BLU" });

        Assert.Equal("PLD", draft.LeaderJob);
        Assert.Equal("registered PLD, now on BLU", draft.LeaderSeatJob!.Describe());
        Assert.Empty(draft.Blockers);
    }

    [Fact]
    public void ASeatRegisteredAsAJobPfSearchCantTakeBlocksTheDraft()
    {
        var listing = Listing("", new ListingSeat(0, Mask("BLU"), LeaderId), new ListingSeat(1, Mask(TestData.Healers), 0));

        var draft = Build(listing, leader: Leader with { JobCode = "BLU" });

        Assert.Null(draft.LeaderJob);
        Assert.Contains(draft.Blockers, b => b.Contains("Your seat is registered as BLU"));
    }

    [Fact]
    public void ListingDataWithSomeoneElseInSeatOneIsntYourListing()
    {
        var listing = Listing("",
            new ListingSeat(0, Mask("SAM"), MemberId),
            new ListingSeat(1, Mask("PLD"), LeaderId),
            new ListingSeat(2, Mask(TestData.Healers), 0));

        var draft = Build(listing);

        Assert.Contains(draft.Blockers, b => b.Contains("listing data is for Early Bird@Lich's listing, not yours"));
    }

    [Fact]
    public void AMemberWhoIsntThePartyLeaderCantDraftFromTheirOwnOldData()
    {
        // The log's case: the client still held its own earlier listing (the local player in seat 1), but someone else
        // leads the party now.
        var me = new SeatedMember(Leader.Name, Leader.World, "PLD", LeaderId, IsLocalPlayer: true);
        var partyLeader = Member with { IsPartyLeader = true };

        var draft = Build(TypicalListing(), party: [me, partyLeader]);

        Assert.Contains(draft.Blockers, b => b.Contains("You're not the party leader"));
    }

    [Fact]
    public void WithoutSeatingSeatOneIsTakenAsTheLeaders()
    {
        var listing = Listing("", new ListingSeat(0, Mask("PLD"), 0), new ListingSeat(1, Mask(TestData.Healers), 0));

        var draft = Build(listing);

        Assert.Equal(0, draft.Slots[0].SeatIndex);
        Assert.Equal(2, draft.Slots.Count);
        Assert.Contains(draft.Warnings, w => w.Contains("seating the party leader only"));
        Assert.Empty(draft.Blockers);
    }

    [Fact]
    public void ASeatListingSomeoneWhoLeftCountsAsOpen()
    {
        var listing = Listing("", new ListingSeat(0, Mask("PLD"), LeaderId), new ListingSeat(1, Mask("WHM"), 0xCCCC));

        var draft = Build(listing);

        Assert.Equal(["WHM"], draft.Slots[1].Jobs);
        Assert.Contains(draft.Warnings, w => w.Contains("isn't in the party any more"));
    }

    [Fact]
    public void NoOpenSeatsLeavesOnlyTheLeadersSlot()
    {
        var draft = Build(Listing("", new ListingSeat(0, Mask("PLD"), LeaderId), new ListingSeat(1, Mask("SAM"), MemberId)));
        Assert.Single(draft.Slots);
        Assert.Single(draft.Occupants);
        Assert.Contains(draft.Warnings, w => w.Contains("no open seats"));
    }

    [Fact]
    public void AMemberTheListingDoesntSeatYetIsNotGuessedIntoASeat()
    {
        var listing = Listing("", new ListingSeat(0, Mask("PLD"), LeaderId), new ListingSeat(1, Mask("SAM"), 0), new ListingSeat(2, Mask(TestData.Healers), 0));

        var draft = Build(listing, party: [new SeatedMember(Leader.Name, Leader.World, "PLD", LeaderId, true), Member]);

        Assert.Empty(draft.Occupants);
        Assert.Contains(draft.Blockers, b => b.Contains("Early Bird@Lich isn't seated in the listing data yet"));
    }

    [Fact]
    public void AnOccupantKeepsTheJobTheirSeatRecordsAfterSwitching()
    {
        var nowOnDragoon = Member with { JobCode = "DRG" };
        var draft = Build(TypicalListing(), party: [new SeatedMember(Leader.Name, Leader.World, "PLD", LeaderId, true), nowOnDragoon]);

        Assert.Equal([new Occupant("Early Bird", "Lich", "SAM")], draft.Occupants);
        Assert.Equal("registered SAM, now on DRG", draft.OccupantSeatJobs[0].Describe());
        Assert.Empty(draft.Blockers);
    }

    [Fact]
    public void AnOccupantOnAJobPfSearchCantTakeBlocksTheDraftWhenTheirSeatNamesNoSingleJob()
    {
        var listing = Listing("", new ListingSeat(0, Mask("PLD"), LeaderId), new ListingSeat(1, Mask(TestData.Melee), MemberId));
        var blueMage = Member with { JobCode = "BLU" };

        var draft = Build(listing, party: [new SeatedMember(Leader.Name, Leader.World, "PLD", LeaderId, true), blueMage]);

        Assert.Empty(draft.Occupants);
        Assert.Contains(draft.Blockers, b => b.Contains("Early Bird@Lich is on BLU"));
    }

    [Fact]
    public void AnOccupantInASeatWithSeveralJobsGetsTheirCurrentJob()
    {
        var listing = Listing("", new ListingSeat(0, Mask("PLD"), LeaderId), new ListingSeat(1, Mask(TestData.Melee), MemberId));

        var draft = Build(listing);

        Assert.Equal([new Occupant("Early Bird", "Lich", "SAM")], draft.Occupants);
        Assert.Equal("SAM (current job)", draft.OccupantSeatJobs[0].Describe());
    }

    [Fact]
    public void TheTitleComesFromTheDutyAndTheNotesFromTheComment()
    {
        var draft = Build(TypicalListing("Bring P3 strats.\nDiscord in bio."));

        Assert.Equal("Futures Rewritten (Ultimate)", draft.Title);
        Assert.Equal("Bring P3 strats.\nDiscord in bio.", draft.Notes);
    }

    [Fact]
    public void WithoutADutyNameTheTitleIsTheCommentsFirstLine()
    {
        var draft = Build(TypicalListing("\n  Savage reclears, fast clears only  \nsecond line"), NoDuty);
        Assert.Equal("Savage reclears, fast clears only", draft.Title);
    }

    [Fact]
    public void AFieldOperationIsSentWithItsDuty()
    {
        var draft = Build(TypicalListing(), new ResolvedDuty(761, "Delubrum Reginae (Savage)", "ContentFinderCondition 761."));
        Assert.Equal("Delubrum Reginae (Savage)", draft.Title);
        Assert.Equal(761, draft.ToRequest(Now, Claimed).DutyExternalId);
    }

    [Fact]
    public void WithoutADutyNoneIsSent()
        => Assert.Null(Build(TypicalListing("Roulette carry"), NoDuty).ToRequest(Now, Claimed).DutyExternalId);

    [Fact]
    public void LongTitlesAreCutToTheLimit()
        => Assert.Equal(100, Build(TypicalListing(new string('x', 150)), NoDuty).Title.Length);

    [Fact]
    public void NoDutyAndNoCommentLeavesTheTitleForTheLeader()
    {
        var draft = Build(TypicalListing(""), NoDuty);
        Assert.Equal("", draft.Title);
        Assert.Contains("Give it a title.", draft.Problems(Now, Claimed));
    }

    [Fact]
    public void YourOwnListingIsYours()
    {
        var listing = TypicalListing();
        var draft = RecruitmentDraftBuilder.Build(listing, [new SeatedMember(Leader.Name, Leader.World, Leader.JobCode, Leader.ContentId, IsLocalPlayer: true)], Fru, listingId: 18446744073709551615);
        draft.HoldRest = false;

        var request = draft.ToRequest(Now, Claimed);

        Assert.Equal(new CharacterName(Leader.Name, Leader.World), request.ListingOwner);
        Assert.Equal("18446744073709551615", request.ListingId);
    }

    [Fact]
    public void TheRequestHasTheContractsShape()
    {
        var draft = Build(TypicalListing());
        draft.EarliestStart = DateTimeOffset.Parse("2026-11-09T19:00:00+00:00");
        draft.Duration = 180;

        var request = draft.ToRequest(Now, Claimed);

        Assert.Equal("Futures Rewritten (Ultimate)", request.Title);
        Assert.Equal(1006, request.DutyExternalId); // the listing's own duty id, as in the contract's example
        Assert.Equal("Bring P3 strats from the raidplan.", request.Notes);
        Assert.Equal(draft.EarliestStart, request.EarliestStart);
        Assert.True(request.Live); // up in the game, with "not before" too
        Assert.Equal(180, request.Duration);
        Assert.Equal(3, request.LeaderCharacterId);
        Assert.Equal(0, request.LeaderPosition);
        Assert.Equal("PLD", request.LeaderJob);
        Assert.Equal(5, request.Slots.Count);
        Assert.Equal(["PLD"], request.Slots[0].Jobs);
        Assert.Contains(request.LeaderJob, request.Slots[request.LeaderPosition].Jobs);
        Assert.All(request.Slots, s => Assert.NotEmpty(s.Jobs));

        // An 8-seat listing: positions are guessed over the slots, then the occupants, but only H1/H2/R1/R2.
        Assert.Equal([null, null, null, null, "R2"], request.Slots.Select(s => s.Label));
        Assert.Equal([new OccupantRequest("Early Bird", "Lich", "SAM")], request.Occupants);
    }

    [Fact]
    public void APlannedOneNeedsAStartAndLeavesTheListingOut()
    {
        var draft = RecruitmentDraftBuilder.Build(TypicalListing(), [new SeatedMember(Leader.Name, Leader.World, Leader.JobCode, Leader.ContentId, IsLocalPlayer: true), Member], Fru, listingId: 9000000000000000001);
        draft.HoldRest = false;
        draft.Planned = true;

        Assert.Contains("Say when it starts.", draft.Problems(Now, Claimed));

        draft.EarliestStart = Now.AddDays(1);

        Assert.Empty(draft.Problems(Now, Claimed));
        var request = draft.ToRequest(Now, Claimed);
        Assert.False(request.Live);
        Assert.Null(request.ListingId);
        Assert.Equal(draft.EarliestStart, request.EarliestStart);
    }

    [Fact]
    public void BlankNotesAreSentAsNullAndTheTitleTrimmed()
    {
        var draft = Build(TypicalListing(""));
        draft.Title = "  FRU  ";
        draft.Notes = "   ";

        var request = draft.ToRequest(Now, Claimed);

        Assert.Equal("FRU", request.Title);
        Assert.Null(request.Notes);
        Assert.Null(request.EarliestStart);
        Assert.Null(request.Duration);
    }

    [Fact]
    public void TheLeaderCharacterIsMatchedByNameAndHomeWorld()
    {
        var draft = Build(TypicalListing());
        IReadOnlyList<Character> characters =
        [
            new Character { Id = 7, Name = "Tessa Ulmo", World = "Omega" },
            new Character { Id = 8, Name = "Tessa ulmo", World = "TWINTANIA" },
        ];

        Assert.Equal(8, draft.FindLeaderCharacter(characters)!.Id);
    }

    [Fact]
    public void AnUnclaimedCharacterCantBeSent()
    {
        var draft = Build(TypicalListing());
        IReadOnlyList<Character> others = [new Character { Id = 7, Name = "Tessa Ulmo", World = "Omega" }];

        Assert.Contains(draft.Problems(Now, others), p => p.Contains("isn't one of your characters on pfsear.ch"));
        Assert.Contains(draft.Problems(Now, null), p => p.Contains("aren't loaded yet"));
        Assert.Empty(draft.Problems(Now, Claimed));
    }

    [Fact]
    public void EditableFieldsAreValidated()
    {
        var draft = Build(TypicalListing());
        draft.Title = new string('t', 101);
        draft.Notes = new string('n', 2001);
        draft.EarliestStart = Now.AddMinutes(-1);

        var problems = draft.Problems(Now, Claimed);

        Assert.Contains(problems, p => p.Contains("title is 101"));
        Assert.Contains(problems, p => p.Contains("notes are 2001"));
        Assert.Contains("The start has to be in the future.", problems);
    }
}
