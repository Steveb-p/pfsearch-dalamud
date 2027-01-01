using System.Net;
using PfSearch.Core.Api;
using PfSearch.Core.Model;
using static PfSearch.Core.Tests.TestData;

namespace PfSearch.Core.Tests;

/// <summary><c>POST /api/plugin/registrations/{id}/decline</c> with its optional block.</summary>
public class DeclineBlockTests
{
    private static readonly PfSearchConnection Connection = new("https://pfsearch.example.com", "secret-token");

    private static PfSearchApiClient Client(StubHandler handler) => new(handler, "PfSearch-Tests/1.0");

    private static StubHandler Ok() => new StubHandler().Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(21));

    [Fact]
    public async Task APlainDeclineHasNoBody()
    {
        var handler = Ok();

        await Client(handler).DeclineRegistrationAsync(Connection, 42, null, CancellationToken.None);

        Assert.EndsWith("/api/plugin/registrations/42/decline", handler.Requests[0].RequestUri!.ToString());
        Assert.Equal(("", (string?)null), handler.Bodies[0]);
    }

    [Fact]
    public async Task ATimeoutSendsItsMinutes()
    {
        var handler = Ok();

        var result = await Client(handler).DeclineRegistrationAsync(Connection, 42, DeclineBlock.ForMinutes(30), CancellationToken.None);

        Assert.Equal(TestData.ETag(21), result.ETag);
        var (body, contentType) = handler.Bodies[0];
        Assert.StartsWith("application/json", contentType);
        Assert.Equal("""{"block":{"minutes":30}}""", body);
    }

    [Fact]
    public async Task ABanSendsRecruitment()
    {
        var handler = Ok();

        await Client(handler).DeclineRegistrationAsync(Connection, 42, DeclineBlock.Ban, CancellationToken.None);

        var (body, contentType) = handler.Bodies[0];
        Assert.StartsWith("application/json", contentType);
        Assert.Equal("""{"block":"recruitment"}""", body);
    }

    [Fact]
    public async Task BlockingTheLeadersOwnRegistrationIsA409()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.Conflict, """{ "error": "The leader's own registration can't be blocked." }""");

        var e = await Assert.ThrowsAsync<PfSearchApiException>(() => Client(handler).DeclineRegistrationAsync(Connection, 40, DeclineBlock.Ban, CancellationToken.None));

        Assert.Equal(PfSearchErrorKind.Conflict, e.Kind);
        Assert.Equal("The leader's own registration can't be blocked.", e.Message);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(1441)]
    public void ATimeoutLasts5To1440Minutes(int minutes)
        => Assert.Throws<ArgumentOutOfRangeException>(() => DeclineBlock.ForMinutes(minutes));

    [Fact]
    public void BlocksDescribeThemselves()
    {
        Assert.Equal("blocked for 30 min", DeclineBlock.ForMinutes(30).Describe());
        Assert.Equal("blocked for 2 h", DeclineBlock.ForMinutes(120).Describe());
        Assert.Equal("banned from this recruitment", DeclineBlock.Ban.Describe());
        Assert.True(DeclineBlock.Ban.IsBan);
        Assert.False(DeclineBlock.ForMinutes(5).IsBan);
    }

    [Fact]
    public void TheLeadersOwnRegistrationIsKnownByUserOrCharacter()
    {
        var recruitment = OpenRecruitment();
        var leaders = recruitment.Registrations.Single(r => r.Position == 0);
        var someone = Accepted(7, 2, Char(9, "Some One"), "WHM");

        Assert.True(recruitment.IsLeadersOwn(leaders));
        Assert.False(recruitment.IsLeadersOwn(someone));
        Assert.True(recruitment.IsLeadersOwn(someone with { User = new User { Id = 0 }, Character = Leader }));
    }
}
