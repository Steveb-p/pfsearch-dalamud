using System.Net;
using System.Text.Json;
using PfSearch.Core.Api;
using PfSearch.Core.Model;

namespace PfSearch.Core.Tests;

public class ListingRecruitmentsApiTests
{
    private static readonly PfSearchConnection Connection = new("https://pfsearch.example.com", "secret-token");

    private const string LookUpJson = """
        {
          "recruitments": [
            {
              "id": "9f1c2a4e-6b7d-4e1f-8a3c-2d5e7f9a1b3c",
              "title": "FRU prog, P3 onwards",
              "duty": { "id": 5, "externalId": 1006, "name": "Futures Rewritten (Ultimate)" },
              "earliestStart": null,
              "duration": null,
              "openedAt": "2026-11-03T17:40:00+00:00",
              "leader": {
                "user": { "id": 1, "character": { "id": 3, "name": "Tessa Ulmo", "world": "Twintania", "lodestoneId": "12345678" } },
                "character": { "id": 3, "name": "Tessa Ulmo", "world": "Twintania", "lodestoneId": "12345678" }
              },
              "coLeaders": [],
              "listingOwner": { "name": "Kestrel Ca'nor", "world": "Twintania" },
              "exactListing": true,
              "slots": 8,
              "taken": 5,
              "joinAs": null,
              "whyNot": "pfsear.ch doesn't see you in its party yet. Ask its leaders to sync it, or to make you a co-leader."
            },
            {
              "id": "4d2e8b61-0a7c-4f3e-b5d9-1c6a8e2f7b40",
              "title": "Savage reclears",
              "duty": null,
              "earliestStart": "2026-11-03T19:00:00+00:00",
              "duration": 90,
              "openedAt": "2026-11-03T17:50:00+00:00",
              "leader": { "user": null, "character": { "name": "Kestrel Ca'nor", "world": "Twintania" } },
              "coLeaders": [ { "id": 7, "character": { "id": 9, "name": "Some One", "world": "Omega", "lodestoneId": "87654321" } } ],
              "listingOwner": null,
              "exactListing": false,
              "slots": 8,
              "taken": 2,
              "joinAs": "coLeader",
              "whyNot": null
            }
          ],
          "othersHidden": true
        }
        """;

    private static PfSearchApiClient Client(StubHandler handler) => new(handler, "PfSearch-Tests/1.0");

    [Fact]
    public async Task LooksUpAListingByItsOwnerAndId()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, LookUpJson);

        var found = await Client(handler).FindListingRecruitmentsAsync(Connection, new CharacterName("Kestrel Ca'nor", "Twintania"), 18446744073709551615, CancellationToken.None);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://pfsearch.example.com/api/plugin/recruitments/by-listing?name=Kestrel%20Ca%27nor&world=Twintania&listingId=18446744073709551615",
            request.RequestUri!.AbsoluteUri);
        Assert.True(found.OthersHidden);
        Assert.Equal([TestData.RecruitmentId, TestData.OtherRecruitmentId], found.Recruitments.Select(r => r.Id));

        Assert.Equal([null, 90], found.Recruitments.Select(r => r.Duration));

        var exact = found.Recruitments[0];
        Assert.True(exact.ExactListing);
        Assert.False(exact.CanJoin);
        Assert.StartsWith("pfsear.ch doesn't see you", exact.WhyNot);
        Assert.Equal((8, 5), (exact.Slots, exact.Taken));
        Assert.Equal(new CharacterName("Kestrel Ca'nor", "Twintania"), exact.ListingOwner);

        var byName = found.Recruitments[1];
        Assert.True(byName.CanJoin);
        Assert.False(byName.Leader.IsOnPfSearch);
        Assert.Equal("Some One@Omega", Assert.Single(byName.CoLeaders).Describe());
    }

    [Fact]
    public async Task LeavesTheIdOutWhenThereIsNone()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, """{ "recruitments": [], "othersHidden": false }""");

        var found = await Client(handler).FindListingRecruitmentsAsync(Connection, new CharacterName("Tessa Ulmo", "Twintania"), null, CancellationToken.None);

        Assert.Empty(found.Recruitments);
        Assert.Equal("https://pfsearch.example.com/api/plugin/recruitments/by-listing?name=Tessa%20Ulmo&world=Twintania",
            Assert.Single(handler.Requests).RequestUri!.AbsoluteUri);
    }

    [Fact]
    public async Task JoiningAsACoLeaderGivesTheRecruitmentToFollow()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(4));

        var joined = await Client(handler).JoinAsCoLeaderAsync(Connection, TestData.RecruitmentId, CancellationToken.None);

        Assert.Equal(TestData.RecruitmentId, joined.Recruitment.Id);
        Assert.Equal(TestData.ETag(4), joined.ETag);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal($"https://pfsearch.example.com/api/plugin/recruitments/{TestData.RecruitmentId}/co-leaders/me", request.RequestUri!.ToString());
    }

    [Fact]
    public async Task ARefusedJoinSaysWhy()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.Forbidden, """{ "error": "Its leaders have blocked you from it." }""");

        var e = await Assert.ThrowsAsync<PfSearchApiException>(() => Client(handler).JoinAsCoLeaderAsync(Connection, TestData.RecruitmentId, CancellationToken.None));

        Assert.Equal(PfSearchErrorKind.Forbidden, e.Kind);
        Assert.Equal("Its leaders have blocked you from it.", e.Message);
    }

    [Fact]
    public async Task RecordsAListingPostedAgain()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(3));

        var result = await Client(handler).RecordListingAsync(Connection, TestData.RecruitmentId, new ListingRequest("9000000000000000001", new CharacterName("Tessa Ulmo", "Twintania")), CancellationToken.None);

        Assert.Equal(RecruitmentFetchKind.Fresh, result.Kind);
        Assert.Equal("https://pfsearch.example.com/api/plugin/recruitment/listing?recruitment=" + TestData.RecruitmentId, Assert.Single(handler.Requests).RequestUri!.ToString());
        using var json = JsonDocument.Parse(Assert.Single(handler.Bodies).Body!);
        Assert.Equal("9000000000000000001", json.RootElement.GetProperty("listingId").GetString());
        Assert.Equal("Tessa Ulmo", json.RootElement.GetProperty("listingOwner").GetProperty("name").GetString());
        Assert.Equal("Twintania", json.RootElement.GetProperty("listingOwner").GetProperty("world").GetString());
    }

    [Fact]
    public async Task RecordingAListingWithNoneOpenSaysSo()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.NoContent);

        var result = await Client(handler).RecordListingAsync(Connection, TestData.RecruitmentId, new ListingRequest("12", new CharacterName("Tessa Ulmo", "Twintania")), CancellationToken.None);

        Assert.Equal(RecruitmentFetchKind.NoneOpen, result.Kind);
    }

    [Fact]
    public async Task OpeningOneSendsItsListingWhenKnown()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.Created, ApiClientTests.RecruitmentJson);
        var request = new CreateRecruitmentRequest
        {
            Title = "FRU prog",
            LeaderCharacterId = 3,
            Slots = [new SlotRequest(["PLD"])],
            LeaderJob = "PLD",
            ListingOwner = new CharacterName("Kestrel Ca'nor", "Twintania"),
            ListingId = ListingIds.Format(18446744073709551615UL),
        };

        await Client(handler).CreateRecruitmentAsync(Connection, request, CancellationToken.None);

        using var json = JsonDocument.Parse(Assert.Single(handler.Bodies).Body!);
        Assert.Equal("18446744073709551615", json.RootElement.GetProperty("listingId").GetString());
        Assert.Equal("Kestrel Ca'nor", json.RootElement.GetProperty("listingOwner").GetProperty("name").GetString());
    }

    [Fact]
    public async Task ASyncSendsTheListingsIdOnlyWhenKnown()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson).Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson);
        var seats = new SyncRequest { Seats = [SyncSeat.OpenFor(["PLD"])] };

        await Client(handler).SyncRecruitmentAsync(Connection, TestData.RecruitmentId, seats with { ListingId = "42" }, CancellationToken.None);
        await Client(handler).SyncRecruitmentAsync(Connection, TestData.RecruitmentId, seats, CancellationToken.None);

        using var withId = JsonDocument.Parse(handler.Bodies[0].Body!);
        using var withoutId = JsonDocument.Parse(handler.Bodies[1].Body!);
        Assert.Equal("42", withId.RootElement.GetProperty("listingId").GetString());
        Assert.False(withoutId.RootElement.TryGetProperty("listingId", out _));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(0UL, null)]
    [InlineData(18446744073709551615UL, "18446744073709551615")]
    public void ListingIdsAreSentAsDigits(ulong? listingId, string? sent)
    {
        Assert.Equal(sent, ListingIds.Format(listingId));
    }
}
