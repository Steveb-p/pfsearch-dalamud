using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Tenebris.Core.Api;

namespace Tenebris.Core.Tests;

/// <summary>Records requests and answers with canned responses.</summary>
internal sealed class StubHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> responses = new();

    public List<HttpRequestMessage> Requests { get; } = [];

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

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        this.Requests.Add(request);
        return Task.FromResult(this.responses.Dequeue()(request));
    }
}

public class ApiClientTests
{
    // The examples from docs/plugin-api.md, with the "..." placeholders filled in.
    public const string RunJson = """
        {
          "id": 12,
          "title": "FRU prog, phase 3",
          "duty": { "id": 5, "externalId": 1006, "name": "Futures Rewritten (Ultimate)" },
          "startsAt": "2026-11-02T19:00:00+00:00",
          "status": "open",
          "revision": 17,
          "leader": {
            "user": { "id": 1, "displayName": "Paweł" },
            "character": { "id": 3, "name": "Tessa Ulmo", "world": "Twintania", "lodestoneId": "12345678" }
          },
          "slots": [
            { "position": 0, "acceptedJobs": ["PLD", "WAR", "DRK", "GNB"], "accepted": {
                "id": 40, "position": 0, "status": "accepted", "job": "PLD",
                "user": { "id": 1, "displayName": "Paweł" },
                "character": { "id": 3, "name": "Tessa Ulmo", "world": "Twintania", "lodestoneId": "12345678" },
                "createdAt": "2026-10-31T17:00:00+00:00", "decidedAt": "2026-10-31T17:00:00+00:00" } },
            { "position": 1, "acceptedJobs": ["WHM", "AST"], "accepted": null }
          ],
          "registrations": [
            { "id": 40, "position": 0, "status": "accepted", "job": "PLD",
              "user": { "id": 1, "displayName": "Paweł" },
              "character": { "id": 3, "name": "Tessa Ulmo", "world": "Twintania", "lodestoneId": "12345678" },
              "createdAt": "2026-10-31T17:00:00+00:00", "decidedAt": "2026-10-31T17:00:00+00:00" },
            { "id": 41, "position": 1, "status": "pending", "job": "WHM",
              "user": { "id": 7, "displayName": "Someone" },
              "character": { "id": 9, "name": "Some One", "world": "Omega", "lodestoneId": "87654321" },
              "createdAt": "2026-10-31T18:02:11+00:00", "decidedAt": null }
          ]
        }
        """;

    private static readonly TenebrisConnection Connection = new("https://tenebris.example.com/", "secret-token");

    private static TenebrisApiClient Client(StubHandler handler) => new(handler, "Tenebris-Tests/1.0");

    [Fact]
    public async Task GetRunParsesTheContractExampleAndKeepsTheETag()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, RunJson, "\"17\"");

        var result = await Client(handler).GetRunAsync(Connection, 12, null, CancellationToken.None);

        Assert.False(result.NotModified);
        var run = result.Fresh!.Run;
        Assert.Equal("\"17\"", result.Fresh.ETag);
        Assert.Equal("FRU prog, phase 3", run.Title);
        Assert.Equal(1006, run.Duty!.ExternalId);
        Assert.Equal(17, run.Revision);
        Assert.Equal(new DateTimeOffset(2026, 11, 2, 19, 0, 0, TimeSpan.Zero), run.StartsAt);
        Assert.Equal("Twintania", run.Leader.Character.World);
        Assert.Equal(["WHM", "AST"], run.Slots[1].AcceptedJobs);
        Assert.Null(run.Slots[1].Accepted);
        Assert.True(run.Slots[0].Accepted!.IsAccepted);
        var pending = Assert.Single(run.Registrations, r => r.IsPending);
        Assert.Equal("Some One@Omega", pending.Character.NameWithWorld);
        Assert.Null(pending.DecidedAt);
    }

    [Fact]
    public async Task RequestsCarryTheBearerTokenAndIfNoneMatch()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.NotModified);

        var result = await Client(handler).GetRunAsync(Connection, 12, "\"17\"", CancellationToken.None);

        Assert.True(result.NotModified);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://tenebris.example.com/api/plugin/runs/12", request.RequestUri!.ToString());
        Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
        Assert.Equal("secret-token", request.Headers.Authorization.Parameter);
        Assert.Equal("\"17\"", string.Join(",", request.Headers.GetValues("If-None-Match")));
    }

    [Fact]
    public async Task MissingETagFallsBackToTheRevision()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, RunJson);
        var result = await Client(handler).GetRunAsync(Connection, 12, null, CancellationToken.None);
        Assert.Equal("\"17\"", result.Fresh!.ETag);
    }

    [Fact]
    public async Task BaseUrlPathPrefixIsKept()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, """{ "user": { "id": 1, "displayName": "Paweł" }, "characters": [] }""");

        await Client(handler).GetMeAsync(Connection with { BaseUrl = "https://example.com/tenebris/" }, CancellationToken.None);

        Assert.Equal("https://example.com/tenebris/api/plugin/me", handler.Requests[0].RequestUri!.ToString());
    }

    [Fact]
    public async Task MeAndRunsParseTheContractExamples()
    {
        var handler = new StubHandler()
            .Respond(HttpStatusCode.OK, """
                { "user": { "id": 1, "displayName": "Paweł" },
                  "characters": [ { "id": 3, "name": "Tessa Ulmo", "world": "Twintania", "lodestoneId": "12345678" } ] }
                """)
            .Respond(HttpStatusCode.OK, """
                [ { "id": 12, "title": "FRU prog, phase 3",
                    "duty": { "id": 5, "externalId": 1006, "name": "Futures Rewritten (Ultimate)" },
                    "startsAt": "2026-11-02T19:00:00+00:00", "status": "open", "revision": 17, "pendingCount": 2 } ]
                """);
        var client = Client(handler);

        var me = await client.GetMeAsync(Connection, CancellationToken.None);
        var runs = await client.GetRunsAsync(Connection, CancellationToken.None);

        Assert.Equal("Paweł", me.User.DisplayName);
        Assert.Equal("Tessa Ulmo@Twintania", Assert.Single(me.Characters).NameWithWorld);
        Assert.Equal(2, Assert.Single(runs).PendingCount);
    }

    [Fact]
    public async Task AcceptAndDeclinePostToTheRegistrationAndReturnTheRun()
    {
        var handler = new StubHandler()
            .Respond(HttpStatusCode.OK, RunJson, "\"18\"")
            .Respond(HttpStatusCode.OK, RunJson, "\"19\"");
        var client = Client(handler);

        var accepted = await client.AcceptRegistrationAsync(Connection, 41, CancellationToken.None);
        var declined = await client.DeclineRegistrationAsync(Connection, 41, CancellationToken.None);

        Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
        Assert.EndsWith("/api/plugin/registrations/41/accept", handler.Requests[0].RequestUri!.ToString());
        Assert.EndsWith("/api/plugin/registrations/41/decline", handler.Requests[1].RequestUri!.ToString());
        Assert.Equal("\"18\"", accepted.ETag);
        Assert.Equal("\"19\"", declined.ETag);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, TenebrisErrorKind.Unauthorized, "Token invalid or revoked")]
    [InlineData(HttpStatusCode.Forbidden, TenebrisErrorKind.Forbidden, "isn't led by")]
    [InlineData(HttpStatusCode.NotFound, TenebrisErrorKind.NotFound, "Nope.")]
    [InlineData(HttpStatusCode.Conflict, TenebrisErrorKind.Conflict, "Nope.")]
    [InlineData(HttpStatusCode.InternalServerError, TenebrisErrorKind.Server, "500")]
    public async Task ErrorStatusesBecomeTypedErrors(HttpStatusCode status, TenebrisErrorKind kind, string messagePart)
    {
        var handler = new StubHandler().Respond(status, """{ "error": "Nope." }""");

        var e = await Assert.ThrowsAsync<TenebrisApiException>(() => Client(handler).GetRunAsync(Connection, 12, null, CancellationToken.None));

        Assert.Equal(kind, e.Kind);
        Assert.Equal(status, e.StatusCode);
        Assert.Equal("Nope.", e.ServerError);
        Assert.Contains(messagePart, e.Message);
    }

    [Fact]
    public async Task AConflictCarriesTheServersMessage()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.Conflict, """{ "error": "This slot already has an accepted registration." }""");
        var e = await Assert.ThrowsAsync<TenebrisApiException>(() => Client(handler).AcceptRegistrationAsync(Connection, 41, CancellationToken.None));
        Assert.Equal("This slot already has an accepted registration.", e.Message);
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
        var e = await Assert.ThrowsAsync<TenebrisApiException>(() => Client(handler).GetRunAsync(Connection, 12, null, CancellationToken.None));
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
}
