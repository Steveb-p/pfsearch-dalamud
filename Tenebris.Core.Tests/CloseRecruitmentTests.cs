using System.Net;
using Tenebris.Core.Api;
using Tenebris.Core.Reconciliation;

namespace Tenebris.Core.Tests;

/// <summary><c>POST /api/plugin/recruitment/close</c>.</summary>
public class CloseRecruitmentApiTests
{
    private static readonly TenebrisConnection Connection = new("https://tenebris.example.com", "secret-token");

    private static TenebrisApiClient Client(StubHandler handler) => new(handler, "Tenebris-Tests/1.0");

    [Fact]
    public async Task ItPostsWithoutABodyAndReturnsTheClosedRecruitment()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(21));

        var result = await Client(handler).CloseRecruitmentAsync(Connection, TestData.RecruitmentId, CancellationToken.None);

        Assert.Equal(RecruitmentFetchKind.Fresh, result.Kind);
        Assert.Equal(TestData.RecruitmentId, result.Fresh!.Recruitment.Id);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://tenebris.example.com/api/plugin/recruitment/close?recruitment=" + TestData.RecruitmentId, request.RequestUri!.ToString());
        Assert.Equal("", handler.Bodies[0].Body);
    }

    [Fact]
    public async Task A204MeansNoneWasOpen()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.NoContent);

        Assert.Equal(RecruitmentFetchKind.NoneOpen, (await Client(handler).CloseRecruitmentAsync(Connection, TestData.RecruitmentId, CancellationToken.None)).Kind);
    }

    [Fact]
    public async Task A409IsAConcurrentChange()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.Conflict, """{ "error": "The recruitment changed at the same moment." }""");

        var e = await Assert.ThrowsAsync<TenebrisApiException>(() => Client(handler).CloseRecruitmentAsync(Connection, TestData.RecruitmentId, CancellationToken.None));

        Assert.Equal(TenebrisErrorKind.Conflict, e.Kind);
    }

    [Fact]
    public async Task A404MeansThisTenebrisDoesntSupportItYet()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.NotFound);

        var e = await Assert.ThrowsAsync<TenebrisApiException>(() => Client(handler).CloseRecruitmentAsync(Connection, TestData.RecruitmentId, CancellationToken.None));

        Assert.Equal(TenebrisErrorKind.Unsupported, e.Kind);
        Assert.Contains("Close it on the website", e.Message);
    }
}

public class FullPartyRuleTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 16, 20, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset At(double seconds) => T0.AddSeconds(seconds);

    [Fact]
    public void APartyThatFillsUpClosesItOnceItStayedFull()
    {
        var rule = new FullPartyRule();

        Assert.False(rule.Observe(TestData.RecruitmentId, 7, At(0)));
        Assert.False(rule.Observe(TestData.RecruitmentId, 8, At(1)));
        Assert.False(rule.Observe(TestData.RecruitmentId, 8, At(10)));
        Assert.True(rule.Observe(TestData.RecruitmentId, 8, At(11)));
        Assert.False(rule.Observe(TestData.RecruitmentId, 8, At(30))); // once per recruitment
    }

    [Fact]
    public void SomeoneLeavingBeforeItSettlesStartsTheWaitAgain()
    {
        var rule = new FullPartyRule();

        rule.Observe(TestData.RecruitmentId, 7, At(0));
        rule.Observe(TestData.RecruitmentId, 8, At(1));
        rule.Observe(TestData.RecruitmentId, 7, At(5));
        Assert.False(rule.Observe(TestData.RecruitmentId, 8, At(6)));
        Assert.False(rule.Observe(TestData.RecruitmentId, 8, At(12)));
        Assert.True(rule.Observe(TestData.RecruitmentId, 8, At(16)));
    }

    [Fact]
    public void APartyAlreadyFullWhenItWasOpenedNeverClosesIt()
    {
        var rule = new FullPartyRule();

        Assert.False(rule.Observe(TestData.RecruitmentId, 8, At(0)));
        Assert.False(rule.Observe(TestData.RecruitmentId, 8, At(60)));
    }

    [Fact]
    public void OpenedAgainWithAFullPartyItClosesOnlyOnceTheresRoomAndItFillsUpAgain()
    {
        var rule = new FullPartyRule();
        rule.Observe(TestData.RecruitmentId, 7, At(0));
        rule.Observe(TestData.RecruitmentId, 8, At(1));
        Assert.True(rule.Observe(TestData.RecruitmentId, 8, At(11)));
        rule.Observe(null, 8, At(12));

        Assert.False(rule.Observe(TestData.RecruitmentId, 8, At(20)));
        Assert.False(rule.Observe(TestData.RecruitmentId, 8, At(40)));

        rule.Observe(TestData.RecruitmentId, 7, At(50));
        rule.Observe(TestData.RecruitmentId, 8, At(51));
        Assert.True(rule.Observe(TestData.RecruitmentId, 8, At(61)));
    }

    [Fact]
    public void ZoningNeitherCountsAsRoomNorInterruptsTheWait()
    {
        var rule = new FullPartyRule();

        Assert.False(rule.Observe(TestData.RecruitmentId, 8, At(0)));
        Assert.False(rule.Observe(TestData.RecruitmentId, null, At(1)));
        Assert.False(rule.Observe(TestData.RecruitmentId, 8, At(20)));

        rule.Observe(TestData.RecruitmentId, 7, At(30));
        rule.Observe(TestData.RecruitmentId, 8, At(31));
        rule.Observe(TestData.RecruitmentId, null, At(35));
        Assert.True(rule.Observe(TestData.RecruitmentId, 8, At(41)));
    }

    [Fact]
    public void RoomInAnotherRecruitmentDoesntCount()
    {
        var rule = new FullPartyRule();

        rule.Observe(TestData.RecruitmentId, 7, At(0));
        Assert.False(rule.Observe(TestData.OtherRecruitmentId, 8, At(1)));
        Assert.False(rule.Observe(TestData.OtherRecruitmentId, 8, At(30)));
    }

    [Fact]
    public void NoOpenRecruitmentNeverCloses()
    {
        var rule = new FullPartyRule();

        Assert.False(rule.Observe(null, 7, At(0)));
        Assert.False(rule.Observe(null, 8, At(30)));
    }
}
