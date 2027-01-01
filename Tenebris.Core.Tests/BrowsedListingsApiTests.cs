using System.Net;
using System.Text.Json;
using Tenebris.Core.Api;
using Tenebris.Core.Browsing;

namespace Tenebris.Core.Tests;

public class BrowsedListingsApiTests
{
    private static readonly TenebrisConnection Connection = new("https://tenebris.example.com", "secret-token");

    [Fact]
    public async Task LooksUpListingsByIdAndRecruiter()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, """
            { "listings": [ { "listingId": "18446744073709551615", "recruitments": [ {
              "id": "9f1c2a4e-6b7d-4e1f-8a3c-2d5e7f9a1b3c", "title": "FRU prog", "slots": 8,
              "openSpots": [ { "label": "H1", "acceptedJobs": ["WHM", "AST"] }, { "label": null, "acceptedJobs": ["BRD"] } ]
            } ] } ] }
            """);

        var found = await new TenebrisApiClient(handler, "Tenebris-Tests/1.0").FindBrowsedListingsAsync(
            Connection,
            [new ReceivedListing(18446744073709551615, "Kestrel Ca'nor", "Twintania"), new ReceivedListing(12, "Some One", "Omega")],
            CancellationToken.None);

        var request = Assert.Single(handler.Requests);
        Assert.Equal((HttpMethod.Post, "/api/plugin/recruitments/by-listings"), (request.Method, request.RequestUri!.PathAndQuery));
        using var body = JsonDocument.Parse(Assert.Single(handler.Bodies).Body!);
        Assert.Equal(
            ["18446744073709551615:Kestrel Ca'nor@Twintania", "12:Some One@Omega"],
            body.RootElement.GetProperty("listings").EnumerateArray().Select(l => l.GetString()));

        var listing = Assert.Single(found.Listings);
        Assert.Equal("18446744073709551615", listing.ListingId);
        var recruitment = Assert.Single(listing.Recruitments);
        Assert.Equal((TestData.RecruitmentId, "FRU prog", 8, 6), (recruitment.Id, recruitment.Title, recruitment.Slots, recruitment.Taken));
        Assert.Equal(["H1", null], recruitment.OpenSpots.Select(s => s.Label));
        Assert.Equal(["WHM", "AST"], recruitment.OpenSpots[0].AcceptedJobs);
        Assert.Equal("Bearer secret-token", request.Headers.Authorization?.ToString());
    }

    [Fact]
    public async Task LooksThemUpWithoutATokenToo()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, """{ "listings": [] }""");

        await new TenebrisApiClient(handler, "Tenebris-Tests/1.0").FindBrowsedListingsAsync(
            Connection with { Token = " " },
            [new ReceivedListing(12, "Some One", "Omega")],
            CancellationToken.None);

        Assert.Null(Assert.Single(handler.Requests).Headers.Authorization);
    }
}
