using System.Net;
using System.Text.Json;
using Tenebris.Core.Api;
using Tenebris.Core.Drafting;
using Tenebris.Core.Jobs;
using Tenebris.Core.Model;
using Tenebris.Core.Reconciliation;

namespace Tenebris.Core.Tests;

/// <summary>Holding the seats a listing leaves out for a saved party, and setting a listing up for one.</summary>
public class SavedPartyTests
{
    private const ulong LeaderId = 0xAAAA;

    private static readonly IReadOnlyList<Character> Claimed = [new Character { Id = 3, Name = "Clarissa Fenwood", World = "Twintania" }];
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-05T17:00:00+00:00");

    private static readonly SavedPartyMember Clarissa = new() { Id = 1, Name = "Clarissa Fenwood", World = "Twintania", Jobs = ["SCH"], You = true };
    private static readonly SavedPartyMember Avis = new() { Id = 2, Name = "Avis Nim", World = "Shiva", Jobs = ["GNB", "WAR"], Position = Positions.OT };
    private static readonly SavedPartyMember Ann = new() { Id = 3, Name = "Ann Smith", World = "Odin", Jobs = ["SGE", "BRD", "BLM", "DRG"] };
    private static readonly SavedPartyMember Healer = new() { Id = 4, Jobs = ["WHM"] };
    private static readonly SavedPartyMember Bob = new() { Id = 5, Name = "Bob", Jobs = ["PCT"] };

    private static readonly SavedParty Static = new() { Id = 7, Name = "Static", Role = "owner", Members = [Clarissa, Avis, Ann, Healer, Bob] };

    /// <summary>The leader on SCH and one melee seat open: the rest of the static isn't online yet.</summary>
    private static RecruitmentDraft OneMeleeShort()
    {
        var listing = new ListingSnapshot(
        [
            new ListingSeat(0, PartyFinderSlotMask.ForJobs(["SCH"]), LeaderId),
            new ListingSeat(1, PartyFinderSlotMask.ForJobs(TestData.Melee), 0),
            .. Enumerable.Range(2, 6).Select(i => new ListingSeat(i, PartyFinderSlotMask.Omitted, 0)),
        ], "P3 enrage");
        var self = new SeatedMember("Clarissa Fenwood", "Twintania", "SCH", LeaderId, IsLocalPlayer: true);
        var draft = RecruitmentDraftBuilder.Build(listing, [self], new ResolvedDuty(1238, "Dancing Mad (Ultimate)", "ContentFinderCondition 1238."));
        draft.HoldRest = true;
        return draft;
    }

    [Fact]
    public void EachIsHeldTheSeatOfTheJobHighestOnTheirListThatsLeft()
    {
        var draft = OneMeleeShort();

        draft.HoldFor(Static);

        Assert.Equal([Clarissa], draft.SavedPartyInParty);
        Assert.Equal([Avis, Ann, Healer, Bob], draft.SavedPartyToHold);
        Assert.Equal(
            [(Positions.MT, null), (Positions.OT, "Avis Nim@Shiva"), (Positions.H1, "someone on WHM"), (Positions.M2, null), (Positions.R1, "Ann Smith@Odin"), (Positions.R2, "Bob")],
            draft.HeldSlots.Select((h, i) => (h.Standard, draft.HeldFor(i)?.Member.Describe())));
        Assert.Empty(draft.Placement.Unplaced);
    }

    [Fact]
    public void TheyreSentByNameWithTheirJobsTheSeatTakes()
    {
        var draft = OneMeleeShort();
        draft.HoldFor(Static);

        var request = draft.ToRequest(Now, Claimed);

        Assert.Equal(
            [(null, null, null), (["GNB", "WAR"], "Avis Nim", "Shiva"), (["WHM"], null, null), (null, null, null), (["BRD"], "Ann Smith", "Odin"), (["PCT"], "Bob", null)],
            request.Slots.Where(s => s.Held).Select(s => (s.HeldJobs?.ToArray(), s.Name, s.World)));
        Assert.Equal(draft.HeldSlots.Select(h => h.Jobs), request.Slots.Where(s => s.Held).Select(s => s.Jobs));
        var json = JsonSerializer.Serialize(request.Slots.Where(s => s.Held).Skip(1).First(), TenebrisJson.Options);
        Assert.Equal("""{"jobs":["PLD","WAR","DRK","GNB"],"label":null,"held":true,"name":"Avis Nim","world":"Shiva","heldJobs":["GNB","WAR"]}""", json);
    }

    [Fact]
    public void TheSeatOfWhoIsntComingIsOpenToAnyone()
    {
        var draft = OneMeleeShort();

        draft.HoldFor(Static, [Avis.Id, Ann.Id, Healer.Id]);

        var seat = draft.ToRequest(Now, Claimed).Slots[^1];
        Assert.False(seat.Held);
        Assert.Null(seat.Name);
        Assert.Equal(TestData.Casters, seat.Jobs);
        Assert.False(draft.ToPrefill().Slots[^1].Held);
        Assert.Null(draft.HeldFor(5));
        Assert.Equal((Bob, SeatUse.Open), (draft.SeatOf(5)!.Member, draft.SeatOf(5)!.Use));
    }

    [Fact]
    public void SomeoneNotComingNeverMovesSomeoneWhoIs()
    {
        var seats = StandardHolds.Missing([TestData.Tanks, TestData.Tanks, ["SCH"], TestData.Melee, TestData.Melee, TestData.Casters], 8);
        SavedPartyMember brdOrWhm = new() { Id = 1, Name = "First", Jobs = ["BRD", "WHM"] };
        SavedPartyMember dnc = new() { Id = 2, Name = "Second", Jobs = ["DNC"] };

        var placement = SavedPartyHolds.Place(seats, [brdOrWhm], open: [dnc]);

        Assert.Equal([null, "BRD"], placement.Holds.Select(h => h?.Jobs[0]));
        Assert.Empty(placement.Unplaced);
    }

    [Fact]
    public void AGuestsSeatIsOmittedAndAnAbsenteesOpenWhenSettingTheListingUp()
    {
        PartyMember[] party = [new("Clarissa Fenwood", "Twintania", "SCH", IsLocalPlayer: true)];

        var plan = SavedPartyListing.Plan(Static, [Avis.Id, Healer.Id], party, 8, guests: [Bob.Id]);

        SlotKind KindOf(string standard) => plan.Slots[plan.Standards.ToList().IndexOf(standard)].Kind;
        Assert.Equal(SlotKind.Reserved, KindOf(Positions.R2));
        Assert.Equal(SlotKind.Open, KindOf(Positions.R1));
    }

    [Fact]
    public void AGuestsSeatIsHeldForWhoeverPlaysItsJobs()
    {
        var draft = OneMeleeShort();

        draft.HoldFor(Static, [Avis.Id, Bob.Id], guests: [Ann.Id, Healer.Id]);

        Assert.Equal([null, "Avis Nim@Shiva", null, null, null, "Bob"], draft.HeldSlots.Select((_, i) => draft.HeldFor(i)?.Member.Describe()));
        Assert.Equal(TestData.Ranged, draft.ToRequest(Now, Claimed).Slots.Where(s => s.Held).ElementAt(4).Jobs);
    }

    [Fact]
    public void SomeoneIsMovedToTheirNextJobWhenThatLetsBothIn()
    {
        var seats = StandardHolds.Missing([TestData.Tanks, TestData.Tanks, ["SCH"], TestData.Melee, TestData.Melee, TestData.Casters], 8);
        SavedPartyMember brdOrWhm = new() { Id = 1, Name = "First", Jobs = ["BRD", "WHM"] };
        SavedPartyMember brd = new() { Id = 2, Name = "Second", Jobs = ["DNC"] };

        var placement = SavedPartyHolds.Place(seats, [brdOrWhm, brd]);

        Assert.Equal([("First", "WHM"), ("Second", "DNC")], placement.Holds.Select(h => (h!.Member.Name, h.Jobs[0])));
    }

    [Fact]
    public void SomeoneNoSeatTakesIsSaidSo()
    {
        var draft = OneMeleeShort();
        SavedPartyMember thirdHealer = new() { Id = 9, Name = "Third", Jobs = ["SCH", "SGE"] };

        draft.HoldFor(Static with { Members = [.. Static.Members, thirdHealer] });

        Assert.Equal([thirdHealer], draft.Placement.Unplaced);
    }

    [Fact]
    public void HoldingForWhoeverPlaysTheJobsSendsNoNames()
    {
        var draft = OneMeleeShort();
        draft.HoldFor(null);

        Assert.All(draft.ToRequest(Now, Claimed).Slots, s => Assert.Null(s.Name));
    }

    [Fact]
    public void AListingIsSetUpWithTheirSeatsOmitted()
    {
        IReadOnlyList<PartyMember> party = [new("Clarissa Fenwood", "Twintania", "SCH", IsLocalPlayer: true), new("Ann Smith", "Odin", "DRG")];

        var plan = SavedPartyListing.Plan(Static, null, party, 8);

        Assert.True(plan.CanWrite);
        Assert.Equal([Clarissa, Ann], plan.InParty);
        Assert.Equal(
            [(null, SlotKind.Seated), (null, SlotKind.Seated), (Positions.MT, SlotKind.Open), (Positions.OT, SlotKind.Reserved), (Positions.H1, SlotKind.Reserved), (Positions.M2, SlotKind.Open), (Positions.R1, SlotKind.Open), (Positions.R2, SlotKind.Reserved)],
            plan.Standards.Zip(plan.Slots, (standard, slot) => (standard, slot.Kind)));
        var seats = SeatLayoutPlanner.Plan(plan.Slots, 8, [true, true, false, false, false, false, false, false], 2);
        Assert.Equal(
            ["party member (left as the game has it)", "party member (left as the game has it)", "open for PLD/WAR/DRK/GNB", "open for MNK/DRG/NIN/SAM/RPR/VPR", "open for BRD/MCH/DNC",
             "omitted, reserved for Avis Nim@Shiva", "omitted, held for someone on WHM", "omitted, reserved for Bob"],
            seats.Seats.Select(s => s.Description));
    }

    [Theory]
    [InlineData(4, "The duty has 4 seats: setting a listing up from a saved party takes a full party of 8.")]
    [InlineData(8, "Clarissa Fenwood@Twintania isn't on a combat job a seat takes. Change job first.")]
    public void AListingIsntSetUpWhenItCant(int seats, string problem)
    {
        var plan = SavedPartyListing.Plan(Static, null, [new("Clarissa Fenwood", "Twintania", seats == 8 ? "MIN" : "SCH", IsLocalPlayer: true)], seats);

        Assert.Equal([problem], plan.Problems);
    }

    [Fact]
    public async Task PartiesParseTheContractExample()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, """
            { "parties": [ { "id": 4, "name": "Static", "role": "owner",
                "owner": { "id": 1, "character": { "id": 3, "name": "Tessa Ulmo", "world": "Twintania", "lodestoneId": "12345678" } },
                "members": [
                  { "id": 11, "name": "Tessa Ulmo", "world": "Twintania", "jobs": ["SGE", "BRD", "BLM", "DRG"], "position": null, "you": true },
                  { "id": 12, "name": "Avis Nim", "world": "Shiva", "jobs": ["GNB", "WAR"], "position": "OT", "you": false },
                  { "id": 13, "name": null, "world": null, "jobs": ["WHM"], "position": null, "you": false } ] } ] }
            """);

        var parties = await new TenebrisApiClient(handler, "Tenebris-Tests/1.0").GetPartiesAsync(new TenebrisConnection("https://example.com", "token"), CancellationToken.None);

        Assert.EndsWith("/api/plugin/parties", handler.Requests[0].RequestUri!.ToString());
        var party = Assert.Single(parties.Parties);
        Assert.Equal(["Tessa Ulmo@Twintania", "Avis Nim@Shiva", "someone on WHM"], party.Members.Select(m => m.Describe()));
        Assert.Equal(Positions.OT, party.Members[1].Position);
        Assert.True(party.Members[0].You);
    }

    [Fact]
    public void ASeatIsHeldForWhoIsPickedWithoutASavedParty()
    {
        var draft = OneMeleeShort();

        draft.PickHolder(2, " Myrtle Bexley ", "Twintania", ["WHM"]);

        var seat = draft.ToRequest(Now, Claimed).Slots.Where(s => s.Held).ElementAt(2);
        Assert.Equal(("Myrtle Bexley", "Twintania"), (seat.Name, seat.World));
        Assert.Equal(["WHM", "AST"], seat.Jobs);
        Assert.Equal(["WHM"], seat.HeldJobs);
        Assert.Equal("Myrtle Bexley@Twintania", draft.HolderOf(2)?.NameWithWorld);
        Assert.Null(draft.HolderOf(0)?.Name);
    }

    [Fact]
    public void PickingSomeoneWhoHasAnotherSeatMovesThem()
    {
        var draft = OneMeleeShort();
        draft.HoldFor(Static);
        var avis = new HoldFriend("Avis Nim", "Shiva", ["GNB", "WAR"]);
        Assert.True(draft.SpotOf(avis, 0)?.Movable);
        Assert.False(draft.SpotOf(new HoldFriend("Clarissa Fenwood", "Twintania", []), 0)?.Movable);

        draft.PickHolder(0, "Avis Nim", "Shiva", ["WAR"]);

        Assert.Equal(["Avis Nim", null, null, null, "Ann Smith", "Bob"], Names(draft));
        draft.PickHolder(1, "Avis Nim", "Shiva", ["WAR"]);
        Assert.Equal([null, "Avis Nim", null, null, "Ann Smith", "Bob"], Names(draft));
        Assert.Null(draft.SpotOf(avis, 1));
    }

    [Fact]
    public void ASavedPartyMemberReplacedByHandTakesASeatLeftOrIsSaidToHaveNone()
    {
        var draft = OneMeleeShort();
        draft.HoldFor(Static);

        draft.PickHolder(1, "Myrtle Bexley", "Twintania", ["WAR"]);
        draft.PickHolder(5, "Felicia Marlowe", "Shiva", ["BLM"]);

        Assert.Equal(["Avis Nim", "Myrtle Bexley", null, null, "Ann Smith", "Felicia Marlowe"], Names(draft));
        Assert.Equal([Bob], draft.Placement.Unplaced);
    }

    [Fact]
    public void SomeonePickedByHandIsComingUntilUnticked()
    {
        var draft = OneMeleeShort();
        draft.HoldFor(Static, [Ann.Id, Healer.Id, Bob.Id], guests: [Avis.Id]);

        draft.PickHolder(0, "Avis Nim", "Shiva", ["GNB"]);

        Assert.Contains(Avis.Id, draft.Coming);
        Assert.DoesNotContain(Avis.Id, draft.Guests);

        draft.HoldFor(Static, [Ann.Id, Healer.Id, Bob.Id]);

        Assert.DoesNotContain("Avis Nim", Names(draft));
    }

    [Fact]
    public void WhoWasPickedStaysWhenItsDraftedAgainAndGoesWithWhoeverPlaysTheirJobs()
    {
        var draft = OneMeleeShort();
        draft.HoldFor(Static);
        draft.PickHolder(3, "Myrtle Bexley", null, ["VPR"]);
        var again = OneMeleeShort();

        again.KeepHolders(draft);

        Assert.Equal(Names(draft), Names(again));
        Assert.Equal("Myrtle Bexley", again.HolderOf(3)?.Name);

        again.HoldFor(null);

        Assert.All(Names(again), Assert.Null);
    }

    private static IEnumerable<string?> Names(RecruitmentDraft draft) => draft.HeldSlots.Select((_, i) => draft.HolderOf(i)?.Name);
}
