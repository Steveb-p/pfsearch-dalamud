using System.Net;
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
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(
            "/api/plugin/recruitments/by-listings?listings[]=18446744073709551615:Kestrel Ca'nor@Twintania&listings[]=12:Some One@Omega",
            Uri.UnescapeDataString(request.RequestUri!.PathAndQuery));

        var listing = Assert.Single(found.Listings);
        Assert.Equal("18446744073709551615", listing.ListingId);
        var recruitment = Assert.Single(listing.Recruitments);
        Assert.Equal((TestData.RecruitmentId, "FRU prog", 8, 6), (recruitment.Id, recruitment.Title, recruitment.Slots, recruitment.Taken));
        Assert.Equal(["H1", null], recruitment.OpenSpots.Select(s => s.Label));
        Assert.Equal(["WHM", "AST"], recruitment.OpenSpots[0].AcceptedJobs);
    }

    [Fact]
    public async Task KeepsAFullRequestsUrlWithinWhatWebServersTake()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, """{ "listings": [] }""");
        var longest = Enumerable.Range(0, ListingLookups.BatchSize).Select(_ => new ReceivedListing(ulong.MaxValue, "Abcdefghij'klm Nopqrs", "Halicarnassus")).ToList();

        await new TenebrisApiClient(handler, "Tenebris-Tests/1.0").FindBrowsedListingsAsync(Connection, longest, CancellationToken.None);

        Assert.InRange(Assert.Single(handler.Requests).RequestUri!.AbsoluteUri.Length, 1, 6000);
    }
}
