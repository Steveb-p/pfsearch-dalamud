using System.Net;
using System.Text.Json;
using PfSearch.Core.Api;
using PfSearch.Core.Drafting;
using PfSearch.Core.Jobs;
using PfSearch.Core.Model;

namespace PfSearch.Core.Tests;

public class SyncDraftBuilderTests
{
    private const ulong LeaderId = 0xAAAA;
    private const ulong RandomId = 0xBBBB;

    private static readonly SeatedMember Leader = new("Tessa Ulmo", "Twintania", "PLD", LeaderId, IsLocalPlayer: true);
    private static readonly SeatedMember Random = new("Random Player", "Cerberus", "SAM", RandomId);

    private static ulong Mask(params string[] codes) => PartyFinderSlotMask.ForJobs(codes);

    private static ListingSnapshot Listing(params ListingSeat[] seats) => new(seats, "");

    /// <summary>The owner's case: leader and a random in, one WHM/AST seat open, the rest omitted.</summary>
    private static ListingSnapshot OwnersListing() => Listing(
        new ListingSeat(0, Mask("PLD"), LeaderId),
        new ListingSeat(1, Mask("SAM"), RandomId),
        new ListingSeat(2, Mask("WHM", "AST"), 0),
        new ListingSeat(3, 0, 0),
        new ListingSeat(4, 0, 0),
        new ListingSeat(5, 0, 0),
        new ListingSeat(6, 0, 0),
        new ListingSeat(7, 0, 0));

    [Fact]
    public void SeatsGoInGameOrderAsOccupantsAndOpenSeatsWithOmittedOnesLeftOut()
    {
        var draft = SyncDraftBuilder.Build(OwnersListing(), [Leader, Random], reservedSlots: 0);

        Assert.True(draft.CanSend);
        Assert.Equal(3, draft.Seats.Count);
        Assert.Equal(new Occupant("Tessa Ulmo", "Twintania", "PLD"), draft.Seats[0].Occupant);
        Assert.Equal(new Occupant("Random Player", "Cerberus", "SAM"), draft.Seats[1].Occupant);
        Assert.Null(draft.Seats[2].Occupant);
        Assert.Equal(["WHM", "AST"], draft.Seats[2].Open);
    }

    [Fact]
    public void OccupantsCarryTheJobTheirSeatRecordsNotTheirCurrentJob()
    {
        var draft = SyncDraftBuilder.Build(OwnersListing(), [Leader with { JobCode = "WAR" }, Random with { JobCode = "DRG" }], 0);

        Assert.Equal("PLD", draft.Seats[0].Occupant!.Job);
        Assert.Equal("SAM", draft.Seats[1].Occupant!.Job);
        Assert.Equal("registered PLD, now on WAR", draft.SeatJobs![0]!.Describe());
        Assert.Equal("SAM (listing)", (draft.SeatJobs![1]! with { CurrentJob = "SAM" }).Describe());
        Assert.Null(draft.SeatJobs[2]);
    }

    [Fact]
    public void AnOccupiedSeatTakingSeveralJobsFallsBackToTheMembersCurrentJob()
    {
        var listing = Listing(new ListingSeat(0, Mask("PLD"), LeaderId), new ListingSeat(1, Mask(TestData.Melee), RandomId));

        var draft = SyncDraftBuilder.Build(listing, [Leader, Random with { JobCode = "RPR" }], 0);

        Assert.Equal("RPR", draft.Seats[1].Occupant!.Job);
        Assert.Equal("RPR (current job)", draft.SeatJobs![1]!.Describe());
    }

    [Fact]
    public void OpenSeatsAreMappedLikeADraftsSlots()
    {
        var listing = Listing(new ListingSeat(0, Mask("PLD"), LeaderId), new ListingSeat(1, PartyFinderSlotMask.UiSelectableBits, 0));

        var draft = SyncDraftBuilder.Build(listing, [Leader], 0);

        Assert.Equal(JobCatalog.PfSearchJobCodes, draft.Seats[1].Open);
    }

    [Fact]
    public void AnOpenSeatWithNoPfSearchJobBlocksIt()
    {
        var listing = Listing(new ListingSeat(0, Mask("PLD"), LeaderId), new ListingSeat(1, Mask("GLA", "BLU"), 0));

        var draft = SyncDraftBuilder.Build(listing, [Leader], 0);

        Assert.False(draft.CanSend);
        Assert.Contains(draft.Blockers, b => b.Contains("A seat only takes GLA/BLU"));
        Assert.Throws<InvalidOperationException>(() => draft.ToRequest());
    }

    [Fact]
    public void AMemberOnAJobPfSearchCantTakeBlocksItWhenTheirSeatNamesNoSingleJob()
    {
        var listing = Listing(new ListingSeat(0, Mask("PLD"), LeaderId), new ListingSeat(1, Mask(TestData.Melee), RandomId));

        var draft = SyncDraftBuilder.Build(listing, [Leader, Random with { JobCode = null }], 0);

        Assert.Contains(draft.Blockers, b => b.Contains("Random Player@Cerberus is on a non-combat job"));
    }

    [Fact]
    public void AMemberWhoSwitchedToANonCombatJobKeepsTheirSeatsJob()
    {
        var draft = SyncDraftBuilder.Build(OwnersListing(), [Leader, Random with { JobCode = null }], 0);

        Assert.True(draft.CanSend);
        Assert.Equal("SAM", draft.Seats[1].Occupant!.Job);
    }

    [Fact]
    public void SeatsPlusReservedSlotsCapAtEight()
    {
        var full = Listing(Enumerable.Range(0, 8).Select(i => new ListingSeat(i, Mask(i == 0 ? "PLD" : "BLM"), i == 0 ? LeaderId : 0)).ToArray());

        Assert.True(SyncDraftBuilder.Build(full, [Leader], 0).CanSend);
        var draft = SyncDraftBuilder.Build(full, [Leader], 1);
        Assert.False(draft.CanSend);
        Assert.Contains(draft.Blockers, b => b.Contains("make 9") && b.Contains("8 at most"));
        Assert.True(SyncDraftBuilder.Build(OwnersListing(), [Leader, Random], 5).CanSend); // 3 seats + 5 reserved
    }

    [Fact]
    public void WithoutSeatingOnlyThePartyLeaderIsPlacedAndNobodyElseIsGuessed()
    {
        var listing = Listing(new ListingSeat(0, Mask("PLD"), 0), new ListingSeat(1, Mask("SAM"), 0), new ListingSeat(2, Mask("WHM"), 0));

        var solo = SyncDraftBuilder.Build(listing, [Leader], 0);
        Assert.True(solo.CanSend);
        Assert.Equal("Tessa Ulmo", solo.Seats[0].Occupant!.Name);
        Assert.Contains(solo.Warnings, w => w.Contains("seating the party leader only"));

        var withRandom = SyncDraftBuilder.Build(listing, [Random, Leader], 0);
        Assert.False(withRandom.CanSend);
        Assert.Contains(withRandom.Blockers, b => b.Contains("Random Player@Cerberus isn't seated"));
    }

    [Fact]
    public void TheOwnerPathRefusesListingDataThatIsntTheLocalPlayers()
    {
        // The local player is a member now; seat 1 still holds them from when they led (the log's 22:35 dump).
        var me = Leader with { IsPartyLeader = false };
        var partyLeader = Random with { IsPartyLeader = true };

        var draft = SyncDraftBuilder.Build(OwnersListing(), [me, partyLeader], 0);

        Assert.False(draft.CanSend);
        Assert.Contains(draft.Blockers, b => b.Contains("You're not the party leader"));
    }

    [Fact]
    public void TheBodyHasTheContractsShapeWithGuessedPositions()
    {
        var json = JsonSerializer.Serialize(SyncDraftBuilder.Build(OwnersListing(), [Leader, Random], 0).ToRequest(), PfSearchJson.Options);

        Assert.Equal(
            """{"seats":[{"occupant":{"name":"Tessa Ulmo","world":"Twintania","job":"PLD"}},{"occupant":{"name":"Random Player","world":"Cerberus","job":"SAM"}},{"open":["WHM","AST"],"label":"H1"}]}""",
            json);
    }
}

public class SyncAndAcceptApiTests
{
    private static readonly PfSearchConnection Connection = new("https://pfsearch.example.com", "secret-token");

    private static readonly SyncRequest ContractExample = new()
    {
        Seats =
        [
            SyncSeat.Seated(new Occupant("Tessa Ulmo", "Twintania", "PLD")),
            SyncSeat.Seated(new Occupant("Random Player", "Cerberus", "SAM")),
            SyncSeat.OpenFor(["WHM", "AST"]),
        ],
    };

    private static PfSearchApiClient Client(StubHandler handler) => new(handler, "PfSearch-Tests/1.0");

    [Fact]
    public async Task A200ReturnsTheReshapedRecruitmentAndItsETag()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(18));

        var result = await Client(handler).SyncRecruitmentAsync(Connection, TestData.RecruitmentId, ContractExample, CancellationToken.None);

        Assert.Equal(RecruitmentFetchKind.Fresh, result.Kind);
        Assert.Equal(TestData.ETag(18), result.Fresh!.ETag);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://pfsearch.example.com/api/plugin/recruitment/sync?recruitment=" + TestData.RecruitmentId, request.RequestUri!.ToString());
        var (body, contentType) = handler.Bodies[0];
        Assert.StartsWith("application/json", contentType);
        using var json = JsonDocument.Parse(body!);
        var seats = json.RootElement.GetProperty("seats");
        Assert.Equal(3, seats.GetArrayLength());
        Assert.Equal("Random Player", seats[1].GetProperty("occupant").GetProperty("name").GetString());
        Assert.False(seats[1].TryGetProperty("open", out _));
        Assert.Equal(["WHM", "AST"], seats[2].GetProperty("open").EnumerateArray().Select(j => j.GetString()));
        Assert.False(seats[2].TryGetProperty("occupant", out _));
    }

    [Fact]
    public async Task A204MeansNoOpenRecruitment()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.NoContent);
        var result = await Client(handler).SyncRecruitmentAsync(Connection, TestData.RecruitmentId, ContractExample, CancellationToken.None);
        Assert.Equal(RecruitmentFetchKind.NoneOpen, result.Kind);
    }

    [Fact]
    public async Task A409IsAConcurrentChange()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.Conflict, """{ "error": "The recruitment changed at the same moment." }""");
        var e = await Assert.ThrowsAsync<PfSearchApiException>(() => Client(handler).SyncRecruitmentAsync(Connection, TestData.RecruitmentId, ContractExample, CancellationToken.None));
        Assert.Equal(PfSearchErrorKind.Conflict, e.Kind);
    }

    [Fact]
    public async Task A422ListsTheViolations()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.UnprocessableEntity, """
            { "error": "A recruitment holds 8 slots at most.",
              "violations": [ { "path": "seats", "message": "A recruitment holds 8 slots at most." } ] }
            """);

        var e = await Assert.ThrowsAsync<PfSearchApiException>(() => Client(handler).SyncRecruitmentAsync(Connection, TestData.RecruitmentId, ContractExample, CancellationToken.None));

        Assert.Equal(PfSearchErrorKind.Invalid, e.Kind);
        Assert.Equal([new Violation("seats", "A recruitment holds 8 slots at most.")], e.Violations);
    }

    [Fact]
    public async Task AcceptingIntoASlotSendsThePositionAsJson()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(19));

        await Client(handler).AcceptRegistrationAsync(Connection, 42, 3, CancellationToken.None);

        var (body, contentType) = handler.Bodies[0];
        Assert.StartsWith("application/json", contentType);
        Assert.Equal("""{"position":3}""", body);
    }

    [Fact]
    public async Task RecordingAJobPostsItToTheRegistrationAndReturnsTheRecruitment()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(20));

        var result = await Client(handler).RecordJobAsync(Connection, 42, "SGE", ["SCH"], CancellationToken.None);

        Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
        Assert.EndsWith("/api/plugin/registrations/42/job", handler.Requests[0].RequestUri!.ToString());
        var (body, contentType) = handler.Bodies[0];
        Assert.StartsWith("application/json", contentType);
        Assert.Equal("""{"job":"SGE","flexJobs":["SCH"]}""", body);
        Assert.Equal(TestData.ETag(20), result.ETag);
    }

    [Fact]
    public async Task AnOrdinaryAcceptStaysBodyless()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(19));

        await Client(handler).AcceptRegistrationAsync(Connection, 42, null, CancellationToken.None);

        var (body, contentType) = handler.Bodies[0];
        Assert.Equal("", body);
        Assert.Null(contentType);
    }

    [Fact]
    public async Task OccupantsAndSlotlessRegistrationsAreRead()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, """
            { "id": "9f1c2a4e-6b7d-4e1f-8a3c-2d5e7f9a1b3c", "title": "FRU", "status": "open", "revision": 20,
              "leader": { "user": { "id": 1, "character": null }, "character": { "id": 3, "name": "Tessa Ulmo", "world": "Twintania" } },
              "slots": [
                { "position": 0, "acceptedJobs": ["PLD"], "accepted": null, "occupant": { "name": "Tessa Ulmo", "world": "Twintania", "job": "PLD" } },
                { "position": 1, "acceptedJobs": ["SAM"], "accepted": null, "occupant": { "name": "Random Player", "world": "Cerberus", "job": "SAM" } },
                { "position": 2, "acceptedJobs": ["WHM", "AST"], "accepted": null, "occupant": null }
              ],
              "registrations": [
                { "id": 50, "position": null, "status": "pending", "job": "SCH",
                  "user": { "id": 9, "character": { "id": 20, "name": "Late Comer", "world": "Omega" } }, "character": { "id": 20, "name": "Late Comer", "world": "Omega" },
                  "createdAt": "2026-11-11T18:00:00+00:00", "decidedAt": null }
              ] }
            """, TestData.ETag(20));

        var recruitment = (await Client(handler).GetRecruitmentAsync(Connection, null, null, CancellationToken.None)).Fresh!.Recruitment;

        Assert.Equal(new Occupant("Random Player", "Cerberus", "SAM"), recruitment.Slots[1].Occupant);
        Assert.True(recruitment.Slots[1].IsTaken);
        Assert.False(recruitment.Slots[2].IsTaken);
        var waiting = Assert.Single(recruitment.Registrations);
        Assert.Null(waiting.Position);
        Assert.True(waiting.IsWaitingWithoutSlot);
    }
}

public class SyncLabelTests
{
    private static readonly SyncDraft Seats = new(
    [
        SyncSeat.Seated(new Occupant("A", "W", "PLD")),
        SyncSeat.Seated(new Occupant("B", "W", "SAM")),
        SyncSeat.OpenFor(["WHM", "AST"]),
        SyncSeat.OpenFor(TestData.Healers),
    ], [], []);

    [Fact]
    public void SeatsGetGuessedPositionsInGameOrderForAnEightSeatParty()
        => Assert.Equal([null, null, "H1", null], Seats.WithGuessedLabels(8).Seats.Select(s => s.Label)); // no MT/M1 guessed

    [Fact]
    public void OtherPartySizesSendNoLabels()
    {
        var labelled = Seats.WithGuessedLabels(4);
        Assert.All(labelled.Seats, s => Assert.Null(s.Label));
        Assert.DoesNotContain("label", System.Text.Json.JsonSerializer.Serialize(labelled.ToRequest(), PfSearch.Core.Api.PfSearchJson.Options));
    }
}
