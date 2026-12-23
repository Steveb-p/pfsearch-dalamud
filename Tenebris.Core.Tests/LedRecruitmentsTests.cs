using System.Net;
using Tenebris.Core.Api;
using Tenebris.Core.Model;

namespace Tenebris.Core.Tests;

/// <summary><c>GET /api/plugin/recruitments</c>, and which recruitment is for a party forming now.</summary>
public class LedRecruitmentsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 18, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task TheTokenOwnersRecruitmentsAreListed()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, """
            { "recruitments": [
              { "id": "0198c0de-0000-7000-8000-000000000001", "title": "On now", "duty": null, "earliestStart": null, "started": true, "yourRole": "leader", "slots": 8, "taken": 5, "pending": 2, "listingId": "9000000000000000001" },
              { "id": "0198c0de-0000-7000-8000-000000000002", "title": "Later", "duty": { "id": 5, "externalId": 1006, "name": "Futures Rewritten (Ultimate)" },
                "earliestStart": "2026-12-25T18:00:00+00:00", "started": false, "yourRole": "coLeader", "slots": 8, "taken": 1, "pending": 0, "listingId": null }
            ] }
            """);

        var led = (await new TenebrisApiClient(handler, "test").GetLedRecruitmentsAsync(new TenebrisConnection("https://tenebris.example.com", "secret-token"), CancellationToken.None)).Recruitments;

        Assert.Equal("https://tenebris.example.com/api/plugin/recruitments", Assert.Single(handler.Requests).RequestUri!.ToString());
        Assert.Equal(["On now", "Later"], led.Select(r => r.Title));
        Assert.Equal([true, false], led.Select(r => r.HasStarted(Now)));
        Assert.True(led[1].HasStarted(Now.AddDays(1)));
        Assert.Equal([2, 0], led.Select(r => r.Pending));
        Assert.Equal(["9000000000000000001", null], led.Select(r => r.ListingId));
        Assert.Equal("Later\nFutures Rewritten (Ultimate)\nYou co-lead it · 1 of 8 slots taken", led[1].Describe());
    }

    [Fact]
    public void ARecruitmentIsOnOnceItsStartHasComeOrItFillsAListing()
    {
        Assert.True(new Recruitment().IsOn(Now));
        Assert.True(new Recruitment { EarliestStart = Now }.IsOn(Now));
        Assert.False(new Recruitment { EarliestStart = Now.AddHours(1) }.IsOn(Now));
        Assert.True(new Recruitment { EarliestStart = Now.AddHours(1), ListingId = "9000000000000000001" }.IsOn(Now));
    }
}
