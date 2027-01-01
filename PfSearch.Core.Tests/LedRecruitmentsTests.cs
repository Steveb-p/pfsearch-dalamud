using System.Net;
using PfSearch.Core.Api;
using PfSearch.Core.Model;

namespace PfSearch.Core.Tests;

/// <summary><c>GET /api/plugin/recruitments</c>, and which recruitment is for a party forming now.</summary>
public class LedRecruitmentsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 18, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task TheTokenOwnersRecruitmentsAreListed()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, """
            { "recruitments": [
              { "id": "0198c0de-0000-7000-8000-000000000001", "title": "On now", "duty": null, "earliestStart": null, "duration": null, "live": true, "yourRole": "leader", "slots": 8, "taken": 5, "pending": 2, "listingId": "9000000000000000001" },
              { "id": "0198c0de-0000-7000-8000-000000000002", "title": "Later", "duty": { "id": 5, "externalId": 1006, "name": "Futures Rewritten (Ultimate)" },
                "earliestStart": "2026-12-25T18:00:00+00:00", "duration": 150, "live": false, "yourRole": "coLeader", "slots": 8, "taken": 1, "pending": 0, "listingId": null }
            ] }
            """);

        var led = (await new PfSearchApiClient(handler, "test").GetLedRecruitmentsAsync(new PfSearchConnection("https://pfsearch.example.com", "secret-token"), CancellationToken.None)).Recruitments;

        Assert.Equal("https://pfsearch.example.com/api/plugin/recruitments", Assert.Single(handler.Requests).RequestUri!.ToString());
        Assert.Equal(["On now", "Later"], led.Select(r => r.Title));
        Assert.Equal([true, false], led.Select(r => r.Live));
        Assert.Equal("On now", led[0].Starts(Now));
        Assert.Equal($"{led[1].EarliestStart!.Value.ToLocalTime():ddd d MMM HH:mm}", led[1].Starts(Now));
        Assert.Equal("Waiting to start", led[1].Starts(Now.AddDays(1)));
        Assert.Equal([null, 150], led.Select(r => r.Duration));
        Assert.Equal([2, 0], led.Select(r => r.Pending));
        Assert.Equal(["9000000000000000001", null], led.Select(r => r.ListingId));
        Assert.Equal("Later\nFutures Rewritten (Ultimate)\nYou co-lead it · 1 of 8 slots taken", led[1].Describe());
    }

    [Fact]
    public async Task TheLastOneClosedCanBeOpenedAgainUntilItsTooLate()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, """
            { "recruitments": [], "reopenable": [
              { "id": "0198c0de-0000-7000-8000-000000000001", "title": "Closed last", "duty": null, "closedAt": "2026-12-24T17:00:00+00:00", "reopenableUntil": "2026-12-24T20:00:00+00:00" },
              { "id": "0198c0de-0000-7000-8000-000000000002", "title": "Before", "duty": null, "closedAt": "2026-12-24T16:00:00+00:00", "reopenableUntil": "2026-12-24T19:00:00+00:00" }
            ] }
            """);

        var reopenable = (await new PfSearchApiClient(handler, "test").GetLedRecruitmentsAsync(new PfSearchConnection("https://pfsearch.example.com", "secret-token"), CancellationToken.None)).Reopenable;

        Assert.Equal("Closed last", ReopenableRecruitment.Last(reopenable, Now)?.Title);
        Assert.Null(ReopenableRecruitment.Last(reopenable, Now.AddHours(2)));
        Assert.Null(ReopenableRecruitment.Last([], Now));
    }

    [Fact]
    public async Task OpeningOneAgainPostsWithoutABodyAndReturnsIt()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(21));

        var result = await new PfSearchApiClient(handler, "test").ReopenRecruitmentAsync(new PfSearchConnection("https://pfsearch.example.com", "secret-token"), TestData.RecruitmentId, CancellationToken.None);

        Assert.Equal(TestData.RecruitmentId, result.Recruitment.Id);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal($"https://pfsearch.example.com/api/plugin/recruitments/{TestData.RecruitmentId}/reopen", request.RequestUri!.ToString());
        Assert.Equal("", handler.Bodies[0].Body);
    }

    [Fact]
    public void OnlyAPlannedOneWaitsOnceItsStartHasCome()
    {
        Assert.True(new Recruitment { EarliestStart = Now }.IsWaitingToStart(Now));
        Assert.False(new Recruitment { EarliestStart = Now.AddHours(1) }.IsWaitingToStart(Now));
        Assert.False(new Recruitment { EarliestStart = Now, Live = true }.IsWaitingToStart(Now));
        Assert.False(new Recruitment { Live = true }.IsWaitingToStart(Now));
    }

    [Fact]
    public async Task StartingAPlannedOnePostsWithoutABodyAndReturnsIt()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(21));

        var result = await Start(handler);

        Assert.Equal(TestData.RecruitmentId, result.Fresh?.Recruitment.Id);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal($"https://pfsearch.example.com/api/plugin/recruitment/live?recruitment={TestData.RecruitmentId}", request.RequestUri!.ToString());
        Assert.Equal("", handler.Bodies[0].Body);
    }

    [Fact]
    public async Task StartingAClosedOneFindsNone()
        => Assert.Equal(RecruitmentFetchKind.NoneOpen, (await Start(new StubHandler().Respond(HttpStatusCode.NoContent))).Kind);

    [Fact]
    public async Task StartingOneWhileAnotherIsOnSaysWhyNot()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.Conflict, """{ "error": "You already lead or co-lead a recruitment that's on now." }""");

        var refused = await Assert.ThrowsAsync<PfSearchApiException>(() => Start(handler));

        Assert.Equal(PfSearchErrorKind.Conflict, refused.Kind);
        Assert.Contains("You already lead or co-lead a recruitment that's on now.", refused.Message);
    }

    private static Task<RecruitmentFetchResult> Start(StubHandler handler)
        => new PfSearchApiClient(handler, "test").StartRecruitmentAsync(new PfSearchConnection("https://pfsearch.example.com", "secret-token"), TestData.RecruitmentId, CancellationToken.None);
}
