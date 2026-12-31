using System.Net;
using Tenebris.Core.Api;
using Tenebris.Core.Model;

namespace Tenebris.Core.Tests;

public class HistoryTests
{
    private static readonly TenebrisConnection Connection = new("https://tenebris.example.com", "secret-token");

    private static TenebrisApiClient Client(StubHandler handler) => new(handler, "Tenebris-Tests/1.0");

    [Fact]
    public async Task LoadsWhatWasDoneInARecruitment()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, """
            {
              "entries": [
                {
                  "at": "2026-11-03T18:04:00+00:00",
                  "text": "Tessa Ulmo (Twintania) confirmed for Some One (Omega).",
                  "source": "website",
                  "answeredForThem": true,
                  "differentAccount": false
                },
                {
                  "at": "2026-11-03T18:00:00+00:00",
                  "text": "Tessa Ulmo (Twintania) changed the password.",
                  "source": "plugin",
                  "answeredForThem": false,
                  "differentAccount": false
                }
              ]
            }
            """);

        var history = await Client(handler).GetHistoryAsync(Connection, TestData.RecruitmentId, CancellationToken.None);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal($"https://tenebris.example.com/api/plugin/recruitments/{TestData.RecruitmentId:D}/history", request.RequestUri!.AbsoluteUri);
        Assert.Equal([HistoryMark.AnsweredForThem, HistoryMark.Plugin], history.Entries.Select(e => e.Mark));
        Assert.Equal("Tessa Ulmo (Twintania) confirmed for Some One (Omega).", history.Entries[0].Text);
        Assert.Equal(new DateTimeOffset(2026, 11, 3, 18, 4, 0, TimeSpan.Zero), history.Entries[0].At);
    }

    [Fact]
    public async Task SaysWhyItCantBeSeen()
    {
        const string why = "Only its leaders and its party see what was done in this recruitment.";
        var handler = new StubHandler().Respond(HttpStatusCode.Forbidden, $$"""{ "error": "{{why}}" }""");

        var e = await Assert.ThrowsAsync<TenebrisApiException>(() => Client(handler).GetHistoryAsync(Connection, TestData.RecruitmentId, CancellationToken.None));

        Assert.Contains(why, e.Message);
    }

    [Theory]
    [InlineData("website", false, false, HistoryMark.None)]
    [InlineData("link", false, false, HistoryMark.None)]
    [InlineData("link", false, true, HistoryMark.DifferentAccount)]
    [InlineData("plugin", false, false, HistoryMark.Plugin)]
    [InlineData("plugin", true, false, HistoryMark.AnsweredForThem)]
    public void PointsOutWhoReallyAnswered(string source, bool answeredForThem, bool differentAccount, HistoryMark mark)
        => Assert.Equal(mark, new HistoryEntry { Source = source, AnsweredForThem = answeredForThem, DifferentAccount = differentAccount }.Mark);
}
