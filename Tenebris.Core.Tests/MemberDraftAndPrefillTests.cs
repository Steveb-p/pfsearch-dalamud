using System.Text.Json;
using Tenebris.Core.Api;
using Tenebris.Core.Drafting;
using Tenebris.Core.Jobs;
using Tenebris.Core.Model;

namespace Tenebris.Core.Tests;

/// <summary>"Open from my listing" as a member: the owner's case, Clarissa co-leading while Morwen leads in game.</summary>
public class MemberDraftTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-11T21:40:00+00:00");

    private static readonly SeatedMember Morwen = new("Morwen Ka'lir", "Twintania", "VPR", 0x10, IsPartyLeader: true);
    private static readonly SeatedMember Clarissa = new("Clarissa Fenwood", "Twintania", "SGE", 0x20, IsLocalPlayer: true);
    private static readonly SeatedMember Corinna = new("Corinna Wexley", "Louisoix", "SAM", 0x30);
    private static readonly IReadOnlyList<SeatedMember> Party = [Morwen, Clarissa, Corinna];
    private static readonly ResolvedDuty Dancing = new(1094, "Dancing Mad (Ultimate)", "ContentFinderCondition 1094.");

    private static ulong Mask(params string[] codes) => PartyFinderSlotMask.ForJobs(codes);

    private static CriteriaSnapshot Criteria() => new(
    [
        new ListingSeat(0, Mask("VPR"), 0x10),
        new ListingSeat(1, Mask("SGE"), 0x20),
        new ListingSeat(2, Mask("SAM"), 0x30),
        new ListingSeat(3, Mask(TestData.Tanks), 0),
        new ListingSeat(4, Mask(TestData.Tanks), 0),
        new ListingSeat(5, Mask("WHM", "AST"), 0),
        new ListingSeat(6, Mask(TestData.Ranged), 0),
        new ListingSeat(7, 0, 0),
    ], Now, true, Dancing, "P3 LC / LPDU\nForgive us father for we have simmed");

    private static RecruitmentDraft FromCriteria(bool leadYourself = false)
    {
        var draft = RecruitmentDraftBuilder.FromSeats(CriteriaSyncBuilder.Build(Criteria(), Party, 0, Now), Party, Dancing, Criteria().Comment, 8, "the party's Recruitment Criteria", leadYourself);
        draft.HoldRest = false;
        return draft;
    }

    [Fact]
    public void ThePartyLeadersSeatIsTheLeaderSlotAndEveryoneElseAnOccupant()
    {
        var draft = FromCriteria();

        Assert.Empty(draft.Blockers);
        Assert.True(draft.LedByPartyLeader);
        Assert.Equal("Morwen Ka'lir", draft.Leader.Name);
        Assert.Equal("Morwen Ka'lir", draft.PartyLeader!.Name);
        Assert.Equal(["VPR"], draft.Slots[0].Jobs);
        Assert.True(draft.Slots[0].IsLeader);
        Assert.Equal(["Clarissa Fenwood", "Corinna Wexley"], draft.Occupants.Select(o => o.Name)); // you included
        Assert.Equal("SGE", draft.Occupants[0].Job);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheListingIsThePartyLeadersWhoeverLeadsIt(bool leadYourself)
    {
        var draft = RecruitmentDraftBuilder.FromSeats(CriteriaSyncBuilder.Build(Criteria(), Party, 0, Now), Party, Dancing, "", 8, "x", leadYourself, listingId: 42);
        draft.HoldRest = false;

        var request = draft.ToRequest(Now, [new Character { Id = 7, Name = "Clarissa Fenwood", World = "Twintania" }]);

        Assert.Equal(new CharacterName("Morwen Ka'lir", "Twintania"), request.ListingOwner);
        Assert.Equal("42", request.ListingId);
    }

    [Fact]
    public void RecruitmentCriteriaGiveNoListingId()
    {
        var request = FromCriteria().ToRequest(Now, null);

        Assert.Null(request.ListingId);
        Assert.NotNull(request.ListingOwner);
    }

    [Fact]
    public void ARecruitmentThePartyLeaderLeadsNamesThemAndNeedsNoneOfYourCharacters()
    {
        var draft = FromCriteria();

        Assert.Empty(draft.Problems(Now, null));
        var request = draft.ToRequest(Now, null);
        Assert.Null(request.LeaderCharacterId);
        Assert.Equal(new CharacterName("Morwen Ka'lir", "Twintania"), request.LeaderCharacter);
        Assert.Equal("VPR", request.LeaderJob);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(request, TenebrisJson.Options));
        var leader = json.RootElement.GetProperty("leaderCharacter");
        Assert.Equal("Morwen Ka'lir", leader.GetProperty("name").GetString());
        Assert.Equal("Twintania", leader.GetProperty("world").GetString());
        Assert.False(json.RootElement.TryGetProperty("leaderCharacterId", out _));
    }

    [Fact]
    public void LeadingItYourselfNeedsYourCharacter()
    {
        var draft = FromCriteria(leadYourself: true);

        Assert.False(draft.LedByPartyLeader);
        Assert.Equal("Morwen Ka'lir", draft.PartyLeader!.Name);
        Assert.Contains("Your pfsear.ch characters aren't loaded yet.", draft.Problems(Now, null));
        var request = draft.ToRequest(Now, [new Character { Id = 7, Name = "Clarissa Fenwood", World = "Twintania" }]);
        Assert.Equal(7, request.LeaderCharacterId);
        Assert.Null(request.LeaderCharacter);
    }

    [Fact]
    public void AsThePartyLeaderNobodyElseCanLeadIt()
    {
        IReadOnlyList<SeatedMember> party = [Morwen with { IsLocalPlayer = true }, Clarissa with { IsLocalPlayer = false }, Corinna];

        var draft = RecruitmentDraftBuilder.FromSeats(CriteriaSyncBuilder.Build(Criteria(), party, 0, Now), party, Dancing, "", 8, "x");

        Assert.False(draft.LedByPartyLeader);
        Assert.Null(draft.PartyLeader);
    }

    [Fact]
    public void LeadingItYourselfYourSeatIsTheLeaderSlotAndEveryoneElseAnOccupant()
    {
        var draft = FromCriteria(leadYourself: true);

        Assert.Empty(draft.Blockers);
        Assert.Equal(["SGE"], draft.Slots[0].Jobs);
        Assert.True(draft.Slots[0].IsLeader);
        Assert.Equal("SGE", draft.LeaderJob);
        Assert.Equal("Clarissa Fenwood", draft.Leader.Name);
        Assert.Equal(["Morwen Ka'lir", "Corinna Wexley"], draft.Occupants.Select(o => o.Name)); // the party leader included
        Assert.Equal(5, draft.Slots.Count); // you, two tanks, WHM/AST, ranged; the omitted seat skipped
        Assert.Equal(TestData.Ranged, draft.Slots[4].Jobs);
    }

    [Fact]
    public void TheOwnersCaseRegisteredAsSageNowOnWhiteMageGetsASageLeaderSlotAtH2()
    {
        // Clarissa joined as SGE and switched to WHM; Morwen joined as VPR and is on RPR now.
        IReadOnlyList<SeatedMember> party = [Morwen with { JobCode = "RPR" }, Clarissa with { JobCode = "WHM" }, Corinna];

        var draft = RecruitmentDraftBuilder.FromSeats(CriteriaSyncBuilder.Build(Criteria(), party, 0, Now), party, Dancing, "", 8, "x", leadYourself: true);

        Assert.Empty(draft.Blockers);
        Assert.Equal(["SGE"], draft.Slots[0].Jobs);
        Assert.Equal("SGE", draft.LeaderJob);
        Assert.Equal("H2", draft.SlotLabel(0));
        Assert.Equal("registered SGE, now on WHM", draft.LeaderSeatJob!.Describe());
        Assert.Equal(new Occupant("Morwen Ka'lir", "Twintania", "VPR"), draft.Occupants[0]);
        Assert.Equal("registered VPR, now on RPR", draft.OccupantSeatJobs[0].Describe());
        Assert.Equal("SAM (listing)", draft.OccupantSeatJobs[1].Describe());
    }

    [Fact]
    public void WhenYourSeatTakesSeveralJobsYourCurrentJobIsUsed()
    {
        var criteria = Criteria() with { Seats = Criteria().Seats.Select(s => s.Index == 1 ? s with { Mask = Mask("WHM", "SGE") } : s).ToList() };
        IReadOnlyList<SeatedMember> party = [Morwen, Clarissa with { JobCode = "WHM" }, Corinna];

        var draft = RecruitmentDraftBuilder.FromSeats(CriteriaSyncBuilder.Build(criteria, party, 0, Now), party, Dancing, "", 8, "x", leadYourself: true);

        Assert.Equal(["WHM"], draft.Slots[0].Jobs);
        Assert.Equal("WHM (current job)", draft.LeaderSeatJob!.Describe());
    }

    [Fact]
    public void ADetailedListingGivesTheSeatJobsToo()
    {
        var listing = new CapturedListing(1, "Morwen Ka'lir", "Twintania", 0x10,
        [
            new CapturedSeat(Mask("VPR"), 41, 0x10), new CapturedSeat(Mask("SGE"), 40, 0x20), new CapturedSeat(Mask("SAM"), 34, 0x30),
            new CapturedSeat(Mask("WHM", "AST"), 0),
        ], 4, 3, 1, Now, FromDetails: true)
        { Duty = Dancing, PartySize = 8 };
        IReadOnlyList<SeatedMember> party = [Morwen, Clarissa with { JobCode = "WHM" }, Corinna];

        var draft = RecruitmentDraftBuilder.FromSeats(MemberSyncBuilder.Build(listing, party, 0, Now), party, listing.Duty, "", listing.PartySize, "x", leadYourself: true);

        Assert.Empty(draft.Blockers);
        Assert.Equal("SGE", draft.LeaderJob);
        Assert.Equal("registered SGE, now on WHM", draft.LeaderSeatJob!.Describe());
    }

    [Fact]
    public void TitleDutyAndNotesComeFromTheSource()
    {
        var draft = FromCriteria();

        Assert.Equal("Dancing Mad (Ultimate)", draft.Title);
        Assert.Equal(1094, draft.Duty.ContentFinderConditionId);
        Assert.Equal("P3 LC / LPDU\nForgive us father for we have simmed", draft.Notes);
        Assert.Equal("the party's Recruitment Criteria", draft.Source);
    }

    [Fact]
    public void PositionsAreGuessedOverSlotsThenOccupants()
    {
        var draft = FromCriteria(leadYourself: true);

        // H1/H2/R1/R2 by convention; the two tanks and the melee occupants start without one (the party decides).
        Assert.Equal(["H2", null, null, "H1", "R1"], Enumerable.Range(0, draft.Slots.Count).Select(draft.SlotLabel));
        Assert.Equal([null, null], Enumerable.Range(0, draft.Occupants.Count).Select(draft.OccupantLabel));
    }

    [Fact]
    public void AReceivedListingDraftsTheSameWayByJob()
    {
        var listing = new CapturedListing(1, "Morwen Ka'lir", "Twintania", 0x10,
        [
            new CapturedSeat(Mask("VPR"), 41), new CapturedSeat(Mask("SGE"), 40), new CapturedSeat(Mask("SAM"), 34),
            new CapturedSeat(Mask("WHM", "AST"), 0),
        ], 4, 3, 1, Now)
        { Comment = "Prog", Duty = Dancing, PartySize = 8 };

        var draft = RecruitmentDraftBuilder.FromSeats(MemberSyncBuilder.Build(listing, Party, 0, Now), Party, listing.Duty, listing.Comment, listing.PartySize, "the party's listing");

        Assert.Empty(draft.Blockers);
        Assert.Equal(2, draft.Slots.Count);
        Assert.Equal(["WHM", "AST"], draft.Slots[1].Jobs);
        Assert.Equal(2, draft.Occupants.Count);
    }

    [Fact]
    public void AnUnusableSourceBlocksTheDraftWithItsReason()
    {
        var stale = Criteria() with { WindowOpen = false, SeenAt = Now.AddMinutes(-10) };

        var draft = RecruitmentDraftBuilder.FromSeats(CriteriaSyncBuilder.Build(stale, Party, 0, Now), Party, Dancing, "", 8, "x");

        Assert.Contains(draft.Blockers, b => b.Contains("last open 10 min ago"));
    }

    [Fact]
    public void ALabelCanBeChangedButNotToOneAlreadyGiven()
    {
        var draft = FromCriteria();

        Assert.False(draft.TrySetSlotLabel(1, "H1")); // slot 4 has it
        Assert.False(draft.TrySetSlotLabel(1, "XX"));
        Assert.True(draft.TrySetSlotLabel(1, "MT"));
        Assert.True(draft.TrySetSlotLabel(2, "OT"));
        Assert.False(draft.TrySetSlotLabel(2, "MT"));
        Assert.True(draft.TrySetSlotLabel(1, null));
        Assert.True(draft.TrySetOccupantLabel(0, "M1"));
        Assert.Equal("M1", draft.OccupantLabel(0));
        Assert.False(draft.IsLabelFree("OT", 1));
    }
}

public class PrefillTests
{
    private static readonly SeatedMember Me = new("Tessa Ulmo", "Twintania", "PLD", 0xAA, IsLocalPlayer: true, IsPartyLeader: true);

    private static RecruitmentDraft Draft(string comment = "Bring P3 strats.")
    {
        var draft = RecruitmentDraftBuilder.Build(
            new ListingSnapshot([
                new ListingSeat(0, PartyFinderSlotMask.ForJob("PLD"), 0xAA),
                new ListingSeat(1, PartyFinderSlotMask.ForJobs(TestData.Tanks), 0),
                new ListingSeat(2, PartyFinderSlotMask.ForJobs(["WHM", "AST"]), 0),
            ], comment),
            [Me],
            new ResolvedDuty(1006, "Futures Rewritten (Ultimate)", ""),
            partySize: 8);
        draft.HoldRest = false;
        return draft;
    }

    [Fact]
    public void ThePrefillIsTheBodyWithTheLeaderByNameAndWorld()
    {
        var prefill = Draft().ToPrefill();

        Assert.Equal("Futures Rewritten (Ultimate)", prefill.Title);
        Assert.Equal(1006, prefill.DutyExternalId);
        Assert.Equal(new PrefillCharacter("Tessa Ulmo", "Twintania"), prefill.LeaderCharacter);
        Assert.Equal([new SlotRequest(["PLD"]), new SlotRequest(TestData.Tanks), new SlotRequest(["WHM", "AST"], "H1")],
            prefill.Slots, new SlotComparer());
        Assert.Equal("PLD", prefill.LeaderJob);

        var json = System.Text.Json.JsonSerializer.Serialize(prefill, Api.TenebrisJson.Options);
        Assert.Contains("\"leaderCharacter\":{\"name\":\"Tessa Ulmo\",\"world\":\"Twintania\"}", json);
        Assert.DoesNotContain("leaderCharacterId", json);
    }

    [Fact]
    public void TheLinkIsTheFormWithUnpaddedBase64UrlJson()
    {
        var url = PrefillLink.Build("https://tenebris-server.wip/", Draft().ToPrefill());

        Assert.StartsWith("https://tenebris-server.wip/recruitments/new?draft=", url);
        var draft = url[(url.IndexOf("draft=", StringComparison.Ordinal) + 6)..];
        Assert.DoesNotContain('=', draft);
        Assert.DoesNotContain('+', draft);
        Assert.DoesNotContain('/', draft);
        Assert.Equal("Futures Rewritten (Ultimate)", PrefillLink.Decode(draft)!.Title);
    }

    [Fact]
    public void LongNotesAreTrimmedToKeepTheLinkShort()
    {
        var draft = Draft();
        draft.Notes = string.Concat(Enumerable.Repeat("Bring P3 strats from the raidplan. ", 80)); // ~2800 characters

        var url = PrefillLink.Build("https://tenebris-server.wip", draft.ToPrefill());

        Assert.True(url.Length <= PrefillLink.MaxLength, $"{url.Length} characters");
        var decoded = PrefillLink.Decode(url[(url.IndexOf("draft=", StringComparison.Ordinal) + 6)..])!;
        Assert.StartsWith("Bring P3 strats", decoded.Notes);
        Assert.EndsWith("…", decoded.Notes);
        Assert.Equal(3, decoded.Slots.Count); // nothing else is cut
    }

    [Fact]
    public void ShortNotesAreLeftAlone()
    {
        var url = PrefillLink.Build("https://x", Draft().ToPrefill());
        Assert.Equal("Bring P3 strats.", PrefillLink.Decode(url[(url.IndexOf("draft=", StringComparison.Ordinal) + 6)..])!.Notes);
    }

    private sealed class SlotComparer : IEqualityComparer<SlotRequest>
    {
        public bool Equals(SlotRequest? x, SlotRequest? y) => x!.Label == y!.Label && x.Jobs.SequenceEqual(y.Jobs);

        public int GetHashCode(SlotRequest obj) => obj.Label?.GetHashCode() ?? 0;
    }
}
