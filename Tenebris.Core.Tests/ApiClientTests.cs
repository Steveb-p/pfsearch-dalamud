using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Tenebris.Core.Api;
using Tenebris.Core.Model;

namespace Tenebris.Core.Tests;

/// <summary>Records requests and answers with canned responses.</summary>
internal sealed class StubHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> responses = new();

    public List<HttpRequestMessage> Requests { get; } = [];

    /// <summary>Each request's body and Content-Type, captured before the client disposes the request.</summary>
    public List<(string? Body, string? ContentType)> Bodies { get; } = [];

    public StubHandler Respond(HttpStatusCode status, string? json = null, string? etag = null)
    {
        this.responses.Enqueue(_ =>
        {
            var response = new HttpResponseMessage(status);
            if (json != null)
            {
                response.Content = new StringContent(json, Encoding.UTF8, "application/json");
            }

            if (etag != null)
            {
                response.Headers.ETag = EntityTagHeaderValue.Parse(etag);
            }

            return response;
        });
        return this;
    }

    public StubHandler Throw(Exception exception)
    {
        this.responses.Enqueue(_ => throw exception);
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        this.Requests.Add(request);
        this.Bodies.Add(request.Content == null
            ? (null, null)
            : (await request.Content.ReadAsStringAsync(cancellationToken), request.Content.Headers.ContentType?.ToString()));
        return this.responses.Dequeue()(request);
    }
}

public class ApiClientTests
{
    private const string LeaderRegistration = """
        { "id": 40, "position": 0, "status": "accepted", "job": "PLD",
          "user": { "id": 1, "character": { "id": 3, "name": "Tessa Ulmo", "world": "Twintania", "lodestoneId": "12345678" } },
          "character": { "id": 3, "name": "Tessa Ulmo", "world": "Twintania", "lodestoneId": "12345678" },
          "createdAt": "2026-11-03T17:40:00+00:00", "decidedAt": "2026-11-03T17:40:00+00:00", "inParty": true }
        """;

    private const string HealerRegistration = """
        { "id": 41, "position": 1, "status": "accepted", "job": "WHM",
          "user": { "id": 7, "character": { "id": 9, "name": "Some One", "world": "Omega", "lodestoneId": "87654321" } },
          "character": { "id": 9, "name": "Some One", "world": "Omega", "lodestoneId": "87654321" },
          "createdAt": "2026-11-03T18:02:11+00:00", "decidedAt": "2026-11-03T18:05:00+00:00", "inParty": false }
        """;

    private const string PendingRegistration = """
        { "id": 42, "position": 2, "status": "pending", "job": "BLM",
          "user": { "id": 8, "character": { "id": 10, "name": "Other Person", "world": "Lich", "lodestoneId": "11223344" } },
          "character": { "id": 10, "name": "Other Person", "world": "Lich", "lodestoneId": "11223344" },
          "createdAt": "2026-11-03T18:10:00+00:00", "decidedAt": null }
        """;

    // The Recruitment example from docs/plugin-api.md, with the "..." placeholders filled in.
    public static readonly string RecruitmentJson = $$"""
        {
          "id": "9f1c2a4e-6b7d-4e1f-8a3c-2d5e7f9a1b3c",
          "title": "FRU prog, P3 onwards",
          "duty": { "id": 5, "externalId": 1006, "name": "Futures Rewritten (Ultimate)" },
          "notes": "Bring P3 strats from the raidplan.",
          "earliestStart": "2026-11-03T19:00:00+00:00",
          "duration": 180,
          "status": "open",
          "full": false,
          "openedAt": "2026-11-03T17:40:00+00:00",
          "closesAt": "2026-11-04T07:00:00+00:00",
          "closedAt": null,
          "revision": 17,
          "leader": {
            "user": { "id": 1, "character": { "id": 3, "name": "Tessa Ulmo", "world": "Twintania", "lodestoneId": "12345678" } },
            "character": { "id": 3, "name": "Tessa Ulmo", "world": "Twintania", "lodestoneId": "12345678" }
          },
          "password": "4271",
          "calledInAt": null,
          "coLeaders": [ { "id": 7, "character": { "id": 9, "name": "Some One", "world": "Omega", "lodestoneId": "87654321" } } ],
          "yourRole": "leader",
          "slots": [
            { "position": 0, "label": "MT", "acceptedJobs": ["PLD", "WAR", "DRK", "GNB"], "accepted": {{LeaderRegistration}} },
            { "position": 1, "acceptedJobs": ["WHM", "AST"], "accepted": {{HealerRegistration}} },
            { "position": 2, "acceptedJobs": ["BLM", "SMN", "RDM", "PCT"], "accepted": null }
          ],
          "registrations": [ {{LeaderRegistration}}, {{HealerRegistration}}, {{PendingRegistration}} ]
        }
        """;

    /// <summary>A minimal different recruitment (a new one opened after the first closed).</summary>
    public const string OtherRecruitmentJson = """
        { "id": "4d2e8b61-0a7c-4f3e-b5d9-1c6a8e2f7b40", "title": "Savage reclears", "duty": null, "notes": null, "earliestStart": null, "duration": null,
          "status": "open", "full": true, "openedAt": "2026-11-03T21:00:00+00:00", "closesAt": "2026-11-04T09:00:00+00:00",
          "closedAt": null, "revision": 2,
          "leader": { "user": { "id": 1, "character": { "id": 3, "name": "Tessa Ulmo", "world": "Twintania", "lodestoneId": "12345678" } },
                      "character": { "id": 3, "name": "Tessa Ulmo", "world": "Twintania", "lodestoneId": "12345678" } },
          "coLeaders": [ { "id": 7, "character": { "id": 9, "name": "Some One", "world": "Omega", "lodestoneId": "87654321" } }, { "id": 8, "character": null } ],
          "yourRole": "coLeader",
          "slots": [], "registrations": [] }
        """;

    private static readonly TenebrisConnection Connection = new("https://tenebris.example.com/", "secret-token");

    private static TenebrisApiClient Client(StubHandler handler) => new(handler, "Tenebris-Tests/1.0");

    [Fact]
    public void BuildETagUsesIdAndRevision() => Assert.Equal("\"9f1c2a4e-6b7d-4e1f-8a3c-2d5e7f9a1b3c-17\"", TenebrisApiClient.BuildETag(TestData.RecruitmentId, 17));

    [Fact]
    public async Task A200ParsesTheContractExampleAndKeepsTheETag()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, RecruitmentJson, TestData.ETag(17));

        var result = await Client(handler).GetRecruitmentAsync(Connection, null, null, CancellationToken.None);

        Assert.Equal(RecruitmentFetchKind.Fresh, result.Kind);
        Assert.Equal(TestData.ETag(17), result.Fresh!.ETag);
        var recruitment = result.Fresh.Recruitment;
        Assert.Equal(TestData.RecruitmentId, recruitment.Id);
        Assert.Equal("FRU prog, P3 onwards", recruitment.Title);
        Assert.Equal(1006, recruitment.Duty!.ExternalId); // FRU's ContentFinderCondition row
        Assert.Equal("Bring P3 strats from the raidplan.", recruitment.Notes);
        Assert.Equal(new DateTimeOffset(2026, 11, 3, 19, 0, 0, TimeSpan.Zero), recruitment.EarliestStart);
        Assert.Equal(180, recruitment.Duration);
        Assert.Equal(new DateTimeOffset(2026, 11, 3, 17, 40, 0, TimeSpan.Zero), recruitment.OpenedAt);
        Assert.Equal(new DateTimeOffset(2026, 11, 4, 7, 0, 0, TimeSpan.Zero), recruitment.ClosesAt);
        Assert.Null(recruitment.ClosedAt);
        Assert.False(recruitment.Full);
        Assert.False(recruitment.IsClosed);
        Assert.Equal(17, recruitment.Revision);
        Assert.Equal("Twintania", recruitment.Leader.Character.World);
        Assert.Equal(["WHM", "AST"], recruitment.Slots[1].AcceptedJobs);
        Assert.Equal("MT", recruitment.Slots[0].Label);
        Assert.Null(recruitment.Slots[1].Label); // left out, as in the contract's example
        Assert.Equal("Some One@Omega", recruitment.Slots[1].Accepted!.Character.NameWithWorld);
        Assert.Null(recruitment.Slots[2].Accepted);
        var pending = Assert.Single(recruitment.Registrations, r => r.IsPending);
        Assert.Equal("Other Person@Lich", pending.Character.NameWithWorld);
        Assert.Null(pending.DecidedAt);
    }

    [Fact]
    public async Task CoLeadersAndYourRoleAreRead()
    {
        var handler = new StubHandler()
            .Respond(HttpStatusCode.OK, RecruitmentJson, TestData.ETag(17))
            .Respond(HttpStatusCode.OK, OtherRecruitmentJson, TestData.OtherETag(2));
        var client = Client(handler);

        var led = (await client.GetRecruitmentAsync(Connection, null, null, CancellationToken.None)).Fresh!.Recruitment;
        var coLed = (await client.GetRecruitmentAsync(Connection, null, null, CancellationToken.None)).Fresh!.Recruitment;

        Assert.Equal("Some One@Omega", Assert.Single(led.CoLeaders).Describe());
        Assert.Equal(RecruitmentRole.Leader, led.YourRole);
        Assert.False(led.IsCoLeader);
        Assert.Equal(["Some One@Omega", "a member"], coLed.CoLeaders.Select(u => u.Describe())); // in the order they were added; no character: "a member"
        Assert.True(coLed.IsCoLeader);
    }

    [Fact]
    public async Task ALeaderWhoIsntOnTenebrisIsReadByName()
    {
        var json = OtherRecruitmentJson.Replace(
            """
            "leader": { "user": { "id": 1, "character": { "id": 3, "name": "Tessa Ulmo", "world": "Twintania", "lodestoneId": "12345678" } },
                          "character": { "id": 3, "name": "Tessa Ulmo", "world": "Twintania", "lodestoneId": "12345678" } },
            """,
            """
            "leader": { "user": null, "character": { "name": "Random Player", "world": "Cerberus" } },
            """,
            StringComparison.Ordinal);
        Assert.NotEqual(OtherRecruitmentJson, json);
        var handler = new StubHandler().Respond(HttpStatusCode.OK, json, TestData.OtherETag(2));

        var recruitment = (await Client(handler).GetRecruitmentAsync(Connection, null, null, CancellationToken.None)).Fresh!.Recruitment;

        Assert.False(recruitment.Leader.IsOnTenebris);
        Assert.Equal("Random Player@Cerberus", recruitment.Leader.Character.NameWithWorld);
        Assert.False(recruitment.IsLeadersOwn(new Registration { User = new User { Id = 7 }, Character = new Character { Id = 9 } }));
        Assert.True(recruitment.IsCoLeader);
    }

    [Fact]
    public async Task WithoutCoLeaderFieldsItIsYourOwnRecruitment()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, """
            { "id": "c7a35e19-8f2b-4d6a-9e1c-3b7f0a5d2e68", "title": "Old server", "status": "open", "revision": 1,
              "leader": { "user": { "id": 1, "character": { "id": 3, "name": "Tessa Ulmo", "world": "Twintania" } }, "character": { "id": 3, "name": "Tessa Ulmo", "world": "Twintania" } },
              "slots": [], "registrations": [] }
            """);

        var recruitment = (await Client(handler).GetRecruitmentAsync(Connection, null, null, CancellationToken.None)).Fresh!.Recruitment;

        Assert.Empty(recruitment.CoLeaders);
        Assert.False(recruitment.IsCoLeader);
    }

    [Fact]
    public async Task AForbiddenAcceptIsAForbiddenError()
    {
        // What a co-leader gets after being removed: the plugin then refetches (and the poll answers 204).
        var handler = new StubHandler().Respond(HttpStatusCode.Forbidden, """{ "error": "You neither lead nor co-lead this recruitment." }""");

        var e = await Assert.ThrowsAsync<TenebrisApiException>(() => Client(handler).AcceptRegistrationAsync(Connection, 42, CancellationToken.None));

        Assert.Equal(TenebrisErrorKind.Forbidden, e.Kind);
        Assert.Equal("You neither lead nor co-lead this recruitment.", e.Message);
    }

    [Fact]
    public async Task WhetherAnOccupantIsHeldAndInThePartyIsRead()
    {
        var json = OtherRecruitmentJson.Replace("\"slots\": []", """
            "slots": [
              { "position": 0, "acceptedJobs": ["PCT"], "accepted": null, "occupant": { "name": null, "world": null, "job": "PCT", "held": true, "inParty": false } },
              { "position": 1, "acceptedJobs": ["SAM"], "accepted": null, "occupant": { "name": "Random Player", "world": "Cerberus", "job": "SAM" } }
            ]
            """, StringComparison.Ordinal);
        var handler = new StubHandler().Respond(HttpStatusCode.OK, json, TestData.OtherETag(2));

        var recruitment = (await Client(handler).GetRecruitmentAsync(Connection, null, null, CancellationToken.None)).Fresh!.Recruitment;

        Assert.Equal(new Occupant(null, null, "PCT", Held: true, InParty: false), recruitment.Slots[0].Occupant);
        Assert.Equal(new Occupant("Random Player", "Cerberus", "SAM"), recruitment.Slots[1].Occupant); // without them, as before
    }

    [Fact]
    public async Task NullableFieldsMayBeNull()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, OtherRecruitmentJson, TestData.OtherETag(2));

        var recruitment = (await Client(handler).GetRecruitmentAsync(Connection, null, null, CancellationToken.None)).Fresh!.Recruitment;

        Assert.Null(recruitment.Duty);
        Assert.Null(recruitment.Notes);
        Assert.Null(recruitment.EarliestStart);
        Assert.Null(recruitment.Duration);
        Assert.True(recruitment.Full);
    }

    [Fact]
    public async Task A304MeansUnchangedAndTheRequestCarriesTokenAndIfNoneMatch()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.NotModified);

        var result = await Client(handler).GetRecruitmentAsync(Connection, null, TestData.ETag(17), CancellationToken.None);

        Assert.Equal(RecruitmentFetchKind.NotModified, result.Kind);
        Assert.Null(result.Fresh);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://tenebris.example.com/api/plugin/recruitment", request.RequestUri!.ToString());
        Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
        Assert.Equal("secret-token", request.Headers.Authorization.Parameter);
        Assert.Equal(TestData.ETag(17), string.Join(",", request.Headers.GetValues("If-None-Match")));
    }

    [Fact]
    public async Task A204MeansNoOpenRecruitment()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.NoContent);

        var result = await Client(handler).GetRecruitmentAsync(Connection, null, TestData.ETag(17), CancellationToken.None);

        Assert.Equal(RecruitmentFetchKind.NoneOpen, result.Kind);
        Assert.Null(result.Fresh);
    }

    [Fact]
    public async Task MissingETagIsRebuiltFromIdAndRevision()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, RecruitmentJson);
        var result = await Client(handler).GetRecruitmentAsync(Connection, null, null, CancellationToken.None);
        Assert.Equal(TestData.ETag(17), result.Fresh!.ETag);
    }

    [Fact]
    public async Task BaseUrlPathPrefixIsKept()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, """{ "user": { "id": 1, "character": null }, "characters": [] }""");

        await Client(handler).GetMeAsync(Connection with { BaseUrl = "https://example.com/tenebris/" }, CancellationToken.None);

        Assert.Equal("https://example.com/tenebris/api/plugin/me", handler.Requests[0].RequestUri!.ToString());
    }

    [Fact]
    public async Task MeParsesTheContractExample()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, """
            { "user": { "id": 1, "character": { "id": 3, "name": "Tessa Ulmo", "world": "Twintania", "lodestoneId": "12345678" } },
              "characters": [ { "id": 3, "name": "Tessa Ulmo", "world": "Twintania", "lodestoneId": "12345678" } ] }
            """);

        var me = await Client(handler).GetMeAsync(Connection, CancellationToken.None);

        Assert.Equal("Tessa Ulmo@Twintania", me.User.Describe());
        Assert.Equal("Tessa Ulmo@Twintania", Assert.Single(me.Characters).NameWithWorld);
    }

    [Fact]
    public async Task AcceptAndDeclinePostToTheRegistrationAndReturnTheRecruitment()
    {
        var handler = new StubHandler()
            .Respond(HttpStatusCode.OK, RecruitmentJson, TestData.ETag(18))
            .Respond(HttpStatusCode.OK, RecruitmentJson, TestData.ETag(19));
        var client = Client(handler);

        var accepted = await client.AcceptRegistrationAsync(Connection, 42, CancellationToken.None);
        var declined = await client.DeclineRegistrationAsync(Connection, 42, CancellationToken.None);

        Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
        Assert.EndsWith("/api/plugin/registrations/42/accept", handler.Requests[0].RequestUri!.ToString());
        Assert.EndsWith("/api/plugin/registrations/42/decline", handler.Requests[1].RequestUri!.ToString());
        Assert.Equal(TestData.ETag(18), accepted.ETag);
        Assert.Equal(TestData.RecruitmentId, accepted.Recruitment.Id);
        Assert.Equal(TestData.ETag(19), declined.ETag);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, TenebrisErrorKind.Unauthorized, "Token invalid or revoked")]
    [InlineData(HttpStatusCode.Forbidden, TenebrisErrorKind.Forbidden, "Nope.")]
    [InlineData(HttpStatusCode.NotFound, TenebrisErrorKind.NotFound, "Nope.")]
    [InlineData(HttpStatusCode.Conflict, TenebrisErrorKind.Conflict, "Nope.")]
    [InlineData(HttpStatusCode.InternalServerError, TenebrisErrorKind.Server, "500")]
    public async Task ErrorStatusesBecomeTypedErrors(HttpStatusCode status, TenebrisErrorKind kind, string messagePart)
    {
        var handler = new StubHandler().Respond(status, """{ "error": "Nope." }""");

        var e = await Assert.ThrowsAsync<TenebrisApiException>(() => Client(handler).GetRecruitmentAsync(Connection, null, null, CancellationToken.None));

        Assert.Equal(kind, e.Kind);
        Assert.Equal(status, e.StatusCode);
        Assert.Equal("Nope.", e.ServerError);
        Assert.Contains(messagePart, e.Message);
    }

    [Fact]
    public async Task AForbiddenWithoutABodyExplainsBothCauses()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.Forbidden);
        var e = await Assert.ThrowsAsync<TenebrisApiException>(() => Client(handler).GetRecruitmentAsync(Connection, null, null, CancellationToken.None));
        Assert.Contains("isn't led by", e.Message);
        Assert.Contains("member", e.Message);
        Assert.True(e.IsPermanent);
    }

    [Fact]
    public async Task AConflictBecauseTheRecruitmentClosedCarriesTheServersMessage()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.Conflict, """{ "error": "This recruitment is closed." }""");

        var e = await Assert.ThrowsAsync<TenebrisApiException>(() => Client(handler).AcceptRegistrationAsync(Connection, 42, CancellationToken.None));

        Assert.Equal(TenebrisErrorKind.Conflict, e.Kind);
        Assert.Equal("This recruitment is closed.", e.Message);
        Assert.False(e.IsPermanent);
    }

    [Fact]
    public async Task NonJsonErrorBodiesStillMapByStatus()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.Unauthorized, "<html>nope</html>");
        var e = await Assert.ThrowsAsync<TenebrisApiException>(() => Client(handler).GetMeAsync(Connection, CancellationToken.None));
        Assert.Equal(TenebrisErrorKind.Unauthorized, e.Kind);
        Assert.Null(e.ServerError);
    }

    [Fact]
    public async Task NetworkFailuresAreReported()
    {
        var handler = new StubHandler().Throw(new HttpRequestException("Connection refused"));
        var e = await Assert.ThrowsAsync<TenebrisApiException>(() => Client(handler).GetMeAsync(Connection, CancellationToken.None));
        Assert.Equal(TenebrisErrorKind.Network, e.Kind);
        Assert.Contains("Connection refused", e.Message);
    }

    [Fact]
    public async Task GarbageSuccessBodiesAreReported()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, "<html>a login page</html>");
        var e = await Assert.ThrowsAsync<TenebrisApiException>(() => Client(handler).GetRecruitmentAsync(Connection, null, null, CancellationToken.None));
        Assert.Equal(TenebrisErrorKind.InvalidResponse, e.Kind);
    }

    [Theory]
    [InlineData("", "token")]
    [InlineData("not a url", "token")]
    [InlineData("ftp://example.com", "token")]
    [InlineData("https://example.com", "")]
    public async Task IncompleteSettingsFailWithoutARequest(string url, string token)
    {
        var handler = new StubHandler();
        var connection = new TenebrisConnection(url, token);

        Assert.False(connection.IsComplete);
        var e = await Assert.ThrowsAsync<TenebrisApiException>(() => Client(handler).GetMeAsync(connection, CancellationToken.None));
        Assert.Equal(TenebrisErrorKind.NotConfigured, e.Kind);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("http://tenebris.example.com", true)]
    [InlineData("https://tenebris.example.com", false)]
    [InlineData("http://localhost:8000", false)]
    [InlineData("http://127.0.0.1:8000", false)]
    public void PlainHttpToARemoteHostIsFlagged(string url, bool insecure)
        => Assert.Equal(insecure, new TenebrisConnection(url, "t").IsInsecure);

    [Fact]
    public void ARecruitmentPastClosesAtCountsAsClosed()
    {
        var recruitment = TestData.OpenRecruitment();
        Assert.False(recruitment.IsClosedAt(recruitment.ClosesAt.AddMinutes(-1)));
        Assert.True(recruitment.IsClosedAt(recruitment.ClosesAt));
        Assert.True((recruitment with { Status = "closed" }).IsClosedAt(recruitment.OpenedAt));
    }
}
