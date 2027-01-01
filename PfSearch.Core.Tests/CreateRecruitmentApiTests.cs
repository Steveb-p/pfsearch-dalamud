using System.Net;
using System.Text.Json;
using PfSearch.Core.Api;
using PfSearch.Core.Model;

namespace PfSearch.Core.Tests;

public class CreateRecruitmentApiTests
{
    private static readonly PfSearchConnection Connection = new("https://pfsearch.example.com", "secret-token");

    /// <summary>The request example from docs/plugin-api.md.</summary>
    private static readonly CreateRecruitmentRequest ContractExample = new()
    {
        Title = "FRU prog, P3 onwards",
        DutyExternalId = 1006,
        Notes = "Bring P3 strats from the raidplan.",
        EarliestStart = DateTimeOffset.Parse("2026-11-09T19:00:00+00:00"),
        Duration = 180,
        LeaderCharacterId = 3,
        Slots =
        [
            new SlotRequest(["PLD", "WAR", "DRK", "GNB"], "MT"),
            new SlotRequest(["WHM", "SCH", "AST", "SGE"]),
            new SlotRequest(["MNK", "DRG", "NIN", "SAM", "RPR", "VPR"], "M1"),
        ],
        LeaderPosition = 0,
        LeaderJob = "PLD",
        Occupants = [new OccupantRequest("Random Player", "Cerberus", "SAM", "M2")],
    };

    private static PfSearchApiClient Client(StubHandler handler) => new(handler, "PfSearch-Tests/1.0");

    [Fact]
    public async Task A201ReturnsTheNewRecruitmentAndItsETag()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.Created, ApiClientTests.RecruitmentJson, TestData.ETag(1));

        var created = await Client(handler).CreateRecruitmentAsync(Connection, ContractExample, CancellationToken.None);

        Assert.Equal(TestData.RecruitmentId, created.Recruitment.Id);
        Assert.Equal(TestData.ETag(1), created.ETag);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://pfsearch.example.com/api/plugin/recruitments", request.RequestUri!.ToString());
        Assert.Equal("secret-token", request.Headers.Authorization!.Parameter);
    }

    [Fact]
    public async Task TheBodyIsJsonWithTheRightContentType()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.Created, ApiClientTests.RecruitmentJson, TestData.ETag(1));

        await Client(handler).CreateRecruitmentAsync(Connection, ContractExample, CancellationToken.None);

        var (body, contentType) = Assert.Single(handler.Bodies);
        Assert.NotNull(contentType);
        Assert.StartsWith("application/json", contentType); // without it pfsear.ch answers 415

        // Field for field the contract's example.
        using var json = JsonDocument.Parse(body!);
        var root = json.RootElement;
        Assert.Equal("FRU prog, P3 onwards", root.GetProperty("title").GetString());
        Assert.Equal(1006, root.GetProperty("dutyExternalId").GetInt32());
        Assert.Equal("Bring P3 strats from the raidplan.", root.GetProperty("notes").GetString());
        Assert.Equal("2026-11-09T19:00:00+00:00", root.GetProperty("earliestStart").GetString());
        Assert.True(root.GetProperty("live").GetBoolean());
        Assert.Equal(180, root.GetProperty("duration").GetInt32());
        Assert.Equal(3, root.GetProperty("leaderCharacterId").GetInt32());
        var slots = root.GetProperty("slots");
        Assert.Equal(3, slots.GetArrayLength());
        Assert.Equal(["PLD", "WAR", "DRK", "GNB"], slots[0].GetProperty("jobs").EnumerateArray().Select(j => j.GetString()));
        Assert.Equal("MT", slots[0].GetProperty("label").GetString());
        Assert.Equal(JsonValueKind.Null, slots[1].GetProperty("label").ValueKind); // "label": null, as in the example
        Assert.Equal("M1", slots[2].GetProperty("label").GetString());
        Assert.Equal(2, slots[0].EnumerateObject().Count());
        Assert.Equal(0, root.GetProperty("leaderPosition").GetInt32());
        Assert.Equal("PLD", root.GetProperty("leaderJob").GetString());
        var occupant = Assert.Single(root.GetProperty("occupants").EnumerateArray().ToList());
        Assert.Equal("Random Player", occupant.GetProperty("name").GetString());
        Assert.Equal("Cerberus", occupant.GetProperty("world").GetString());
        Assert.Equal("SAM", occupant.GetProperty("job").GetString());
        Assert.Equal("M2", occupant.GetProperty("label").GetString());
        Assert.Equal(4, occupant.EnumerateObject().Count());
        Assert.Equal(11, root.EnumerateObject().Count());
    }

    [Fact]
    public async Task ALocalEarliestStartKeepsItsOffset()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.Created, ApiClientTests.RecruitmentJson);
        var request = ContractExample with { EarliestStart = new DateTimeOffset(2026, 11, 9, 20, 0, 0, TimeSpan.FromHours(1)), DutyExternalId = null, Notes = null };

        await Client(handler).CreateRecruitmentAsync(Connection, request, CancellationToken.None);

        using var json = JsonDocument.Parse(handler.Bodies[0].Body!);
        Assert.Equal("2026-11-09T20:00:00+01:00", json.RootElement.GetProperty("earliestStart").GetString());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("dutyExternalId").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("notes").ValueKind);
    }

    [Fact]
    public async Task A409MeansOneIsAlreadyOpen()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.Conflict, """{ "error": "You already have an open recruitment." }""");

        var e = await Assert.ThrowsAsync<PfSearchApiException>(() => Client(handler).CreateRecruitmentAsync(Connection, ContractExample, CancellationToken.None));

        Assert.Equal(PfSearchErrorKind.Conflict, e.Kind);
        Assert.Equal("You already have an open recruitment.", e.Message);
    }

    [Fact]
    public async Task A422ListsTheViolations()
    {
        // The contract's example, plus a second violation to check the order is kept.
        var handler = new StubHandler().Respond(HttpStatusCode.UnprocessableEntity, """
            {
              "error": "This value should not be blank.",
              "violations": [
                { "path": "title", "message": "This value should not be blank." },
                { "path": "slots[1][0]", "message": "Slots only take level-capped combat jobs." }
              ]
            }
            """);

        var e = await Assert.ThrowsAsync<PfSearchApiException>(() => Client(handler).CreateRecruitmentAsync(Connection, ContractExample, CancellationToken.None));

        Assert.Equal(PfSearchErrorKind.Invalid, e.Kind);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, e.StatusCode);
        Assert.Equal("This value should not be blank.", e.ServerError);
        Assert.Equal(
            [new Violation("title", "This value should not be blank."), new Violation("slots[1][0]", "Slots only take level-capped combat jobs.")],
            e.Violations);
        Assert.Contains("title: This value should not be blank.", e.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "The request body isn't valid JSON.")]
    [InlineData(HttpStatusCode.UnsupportedMediaType, "Send the body as application/json.")]
    public async Task UnreadableRequestsAreReportedAsPluginBugs(HttpStatusCode status, string error)
    {
        var handler = new StubHandler().Respond(status, $$"""{ "error": "{{error}}" }""");

        var e = await Assert.ThrowsAsync<PfSearchApiException>(() => Client(handler).CreateRecruitmentAsync(Connection, ContractExample, CancellationToken.None));

        Assert.Equal(PfSearchErrorKind.BadRequest, e.Kind);
        Assert.Equal(error, e.ServerError);
        Assert.Contains(error, e.Message);
        Assert.Contains("bug in the plugin", e.Message);
    }

    [Fact]
    public async Task AcceptAndDeclineStillSendNoJsonBody()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(18));

        await Client(handler).AcceptRegistrationAsync(Connection, 42, CancellationToken.None);

        Assert.Equal("", handler.Bodies[0].Body);
    }
}
