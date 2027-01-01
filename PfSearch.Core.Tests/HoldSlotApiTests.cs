using System.Net;
using PfSearch.Core.Api;
using PfSearch.Core.Reconciliation;

namespace PfSearch.Core.Tests;

/// <summary><c>POST /api/plugin/recruitment/slots/{position}/occupy</c>, <c>…/held</c> and <c>…/vacate</c>.</summary>
public class HoldSlotApiTests
{
    private static readonly PfSearchConnection Connection = new("https://pfsearch.example.com", "secret-token");

    private static PfSearchApiClient Client(StubHandler handler) => new(handler, "PfSearch-Tests/1.0");

    [Fact]
    public async Task HoldingASlotPostsTheJobsAndWhoTheyAre()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(21));

        var result = await Client(handler).OccupySlotAsync(Connection, TestData.RecruitmentId, 3, ["WAR", "GNB"], " Avis Nim ", "Shiva", CancellationToken.None);

        Assert.Equal(RecruitmentFetchKind.Fresh, result.Kind);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://pfsearch.example.com/api/plugin/recruitment/slots/3/occupy?recruitment=" + TestData.RecruitmentId, request.RequestUri!.ToString());
        Assert.Equal("""{"jobs":["WAR","GNB"],"name":"Avis Nim","world":"Shiva"}""", handler.Bodies[0].Body);
    }

    [Fact]
    public async Task ByJobAloneTheNameAndWorldAreNull()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(21));

        await Client(handler).OccupySlotAsync(Connection, TestData.RecruitmentId, 0, ["SGE"], "", "  ", CancellationToken.None);

        Assert.Equal("""{"jobs":["SGE"],"name":null,"world":null}""", handler.Bodies[0].Body);
    }

    [Fact]
    public async Task ChangingWhoASlotIsHeldForPostsTheSameBodyToHeld()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(21));

        var result = await Client(handler).ChangeHeldAsync(Connection, TestData.RecruitmentId, 4, ["DRK"], "Solan Ambry", " ", CancellationToken.None);

        Assert.Equal(RecruitmentFetchKind.Fresh, result.Kind);
        Assert.Equal("https://pfsearch.example.com/api/plugin/recruitment/slots/4/held?recruitment=" + TestData.RecruitmentId, Assert.Single(handler.Requests).RequestUri!.ToString());
        Assert.Equal("""{"jobs":["DRK"],"name":"Solan Ambry","world":null}""", handler.Bodies[0].Body);
    }

    [Fact]
    public async Task RecordingAnOccupantsJobPostsItWithTheOnesTheyFlexTo()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(21));

        await Client(handler).RecordOccupantJobAsync(Connection, TestData.RecruitmentId, 4, "SAM", ["VPR"], CancellationToken.None);

        Assert.Equal("https://pfsearch.example.com/api/plugin/recruitment/slots/4/job?recruitment=" + TestData.RecruitmentId, Assert.Single(handler.Requests).RequestUri!.ToString());
        Assert.Equal("""{"job":"SAM","flexJobs":["VPR"]}""", handler.Bodies[0].Body);
    }

    [Fact]
    public async Task FreeingASlotPostsWithoutABody()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(21));

        var result = await Client(handler).VacateSlotAsync(Connection, TestData.RecruitmentId, 5, CancellationToken.None);

        Assert.Equal(RecruitmentFetchKind.Fresh, result.Kind);
        Assert.Equal("https://pfsearch.example.com/api/plugin/recruitment/slots/5/vacate?recruitment=" + TestData.RecruitmentId, Assert.Single(handler.Requests).RequestUri!.ToString());
        Assert.Equal("", handler.Bodies[0].Body);
    }

    [Fact]
    public async Task A204MeansNoneIsOpen()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.NoContent);

        Assert.Equal(RecruitmentFetchKind.NoneOpen, (await Client(handler).OccupySlotAsync(Connection, TestData.RecruitmentId, 3, ["WAR"], null, null, CancellationToken.None)).Kind);
    }

    [Fact]
    public async Task A409IsATakenSlot()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.Conflict, """{ "error": "That slot is taken." }""");

        var e = await Assert.ThrowsAsync<PfSearchApiException>(() => Client(handler).OccupySlotAsync(Connection, TestData.RecruitmentId, 3, ["WAR"], null, null, CancellationToken.None));

        Assert.Equal(PfSearchErrorKind.Conflict, e.Kind);
    }

    [Fact]
    public async Task A404MeansThisPfSearchDoesntSupportItYet()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.NotFound);

        var e = await Assert.ThrowsAsync<PfSearchApiException>(() => Client(handler).VacateSlotAsync(Connection, TestData.RecruitmentId, 3, CancellationToken.None));

        Assert.Equal(PfSearchErrorKind.Unsupported, e.Kind);
        Assert.Contains("on the website", e.Message);
    }
}
