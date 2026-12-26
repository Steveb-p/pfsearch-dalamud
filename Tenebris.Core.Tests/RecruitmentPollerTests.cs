using System.Net;
using Tenebris.Core.Api;

namespace Tenebris.Core.Tests;

public class RecruitmentPollerTests
{
    private static readonly TenebrisConnection Connection = new("https://tenebris.example.com", "secret-token");

    private static RecruitmentPoller Poller(TenebrisApiClient client)
        => new(client, () => new PollTarget(Connection, TimeSpan.FromSeconds(30)));

    private static string? IfNoneMatch(HttpRequestMessage request)
        => request.Headers.TryGetValues("If-None-Match", out var values) ? string.Join(",", values) : null;

    [Fact]
    public void HealthyPollingUsesTheIntervalButNeverLessThanFifteenSeconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), RecruitmentPoller.ComputeDelay(TimeSpan.FromSeconds(30), 0, false));
        Assert.Equal(TimeSpan.FromSeconds(15), RecruitmentPoller.ComputeDelay(TimeSpan.FromSeconds(5), 0, false));
    }

    [Fact]
    public void FailuresBackOffExponentiallyUpToTenMinutes()
    {
        var interval = TimeSpan.FromSeconds(30);
        Assert.Equal(TimeSpan.FromSeconds(60), RecruitmentPoller.ComputeDelay(interval, 1, false));
        Assert.Equal(TimeSpan.FromSeconds(120), RecruitmentPoller.ComputeDelay(interval, 2, false));
        Assert.Equal(TimeSpan.FromSeconds(240), RecruitmentPoller.ComputeDelay(interval, 3, false));
        Assert.Equal(TimeSpan.FromMinutes(10), RecruitmentPoller.ComputeDelay(interval, 8, false));
        Assert.Equal(TimeSpan.FromMinutes(10), RecruitmentPoller.ComputeDelay(interval, 1000, false));
    }

    [Fact]
    public void PermanentErrorsWaitTheMaximum()
        => Assert.Equal(TimeSpan.FromMinutes(10), RecruitmentPoller.ComputeDelay(TimeSpan.FromSeconds(30), 1, true));

    [Fact]
    public async Task PollingSendsTheLastETagAndReportsNotModified()
    {
        var handler = new StubHandler()
            .Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(17))
            .Respond(HttpStatusCode.NotModified);
        using var client = new TenebrisApiClient(handler, "test");
        var updates = new List<PollUpdate>();
        using var poller = Poller(client);
        poller.OnUpdated += updates.Add;

        var first = await poller.PollOnceAsync(CancellationToken.None);
        var second = await poller.PollOnceAsync(CancellationToken.None);

        Assert.Null(IfNoneMatch(handler.Requests[0]));
        Assert.Equal(TestData.ETag(17), IfNoneMatch(handler.Requests[1]));
        Assert.Equal(17, first!.Fresh!.Recruitment.Revision);
        Assert.False(first.RecruitmentChanged); // nothing known before the first poll
        Assert.True(second!.NotModified);
        Assert.False(second.RecruitmentChanged);
        Assert.Equal(TestData.RecruitmentId, poller.RecruitmentId);
        Assert.Equal(2, updates.Count);
        Assert.NotNull(poller.LastSuccessAt);
    }

    [Fact]
    public async Task ANewlyOpenedRecruitmentIsReportedAsAChangeAndItsETagUsedFromThenOn()
    {
        var handler = new StubHandler()
            .Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(17))
            .Respond(HttpStatusCode.OK, ApiClientTests.OtherRecruitmentJson, TestData.OtherETag(2))
            .Respond(HttpStatusCode.NotModified);
        using var client = new TenebrisApiClient(handler, "test");
        using var poller = Poller(client);

        await poller.PollOnceAsync(CancellationToken.None);
        var switched = await poller.PollOnceAsync(CancellationToken.None);
        var after = await poller.PollOnceAsync(CancellationToken.None);

        Assert.Equal(TestData.ETag(17), IfNoneMatch(handler.Requests[1])); // the server answers 200 since the first isn't the open one now
        Assert.True(switched!.RecruitmentChanged);
        Assert.Equal(TestData.OtherRecruitmentId, switched.Fresh!.Recruitment.Id);
        Assert.Equal(TestData.OtherRecruitmentId, poller.RecruitmentId);
        Assert.Equal(TestData.OtherETag(2), IfNoneMatch(handler.Requests[2]));
        Assert.False(after!.RecruitmentChanged);
    }

    [Fact]
    public async Task A204ClearsTheRecruitmentAndTheETag()
    {
        var handler = new StubHandler()
            .Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(17))
            .Respond(HttpStatusCode.NoContent)
            .Respond(HttpStatusCode.NoContent)
            .Respond(HttpStatusCode.OK, ApiClientTests.OtherRecruitmentJson, TestData.OtherETag(2));
        using var client = new TenebrisApiClient(handler, "test");
        using var poller = Poller(client);

        await poller.PollOnceAsync(CancellationToken.None);
        var gone = await poller.PollOnceAsync(CancellationToken.None);
        var stillNone = await poller.PollOnceAsync(CancellationToken.None);
        var reopened = await poller.PollOnceAsync(CancellationToken.None);

        Assert.True(gone!.NoneOpen);
        Assert.True(gone.RecruitmentChanged);
        Assert.Null(gone.Fresh);
        Assert.True(stillNone!.NoneOpen);
        Assert.False(stillNone.RecruitmentChanged);
        Assert.Null(IfNoneMatch(handler.Requests[2])); // no ETag to send while none is open
        Assert.Null(IfNoneMatch(handler.Requests[3]));
        Assert.True(reopened!.RecruitmentChanged);
        Assert.Equal(TestData.OtherRecruitmentId, poller.RecruitmentId);
    }

    [Fact]
    public async Task NoneOpenFromTheStartIsNotAChange()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.NoContent);
        using var client = new TenebrisApiClient(handler, "test");
        using var poller = Poller(client);

        var update = await poller.PollOnceAsync(CancellationToken.None);

        Assert.True(update!.NoneOpen);
        Assert.False(update.RecruitmentChanged);
        Assert.True(poller.HasResult);
        Assert.Null(poller.RecruitmentId);
    }

    [Fact]
    public async Task SeededETagsAreUsed()
    {
        var handler = new StubHandler()
            .Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(18))
            .Respond(HttpStatusCode.NotModified);
        using var client = new TenebrisApiClient(handler, "test");
        using var poller = Poller(client);

        // An accept answered with the full recruitment; the poller should ask for that revision next.
        var accepted = await client.AcceptRegistrationAsync(Connection, 42, CancellationToken.None);
        poller.Seed(accepted);
        Assert.NotNull(poller.LastSuccessAt); // The answer is as good as a check.
        await poller.PollOnceAsync(CancellationToken.None);

        Assert.Equal(TestData.ETag(18), IfNoneMatch(handler.Requests[1]));
    }

    [Fact]
    public async Task ResetForgetsEverything()
    {
        var handler = new StubHandler()
            .Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(17))
            .Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(17));
        using var client = new TenebrisApiClient(handler, "test");
        using var poller = Poller(client);

        await poller.PollOnceAsync(CancellationToken.None);
        poller.Reset();
        var update = await poller.PollOnceAsync(CancellationToken.None);

        Assert.Null(IfNoneMatch(handler.Requests[1]));
        Assert.False(update!.RecruitmentChanged); // a fresh start, not a switch
    }

    [Fact]
    public async Task ErrorsAreCountedKeepTheKnownRecruitmentAndAPokeResetsThem()
    {
        var handler = new StubHandler()
            .Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(17))
            .Respond(HttpStatusCode.Unauthorized, """{ "error": "Unknown token." }""");
        using var client = new TenebrisApiClient(handler, "test");
        using var poller = Poller(client);

        await poller.PollOnceAsync(CancellationToken.None);
        var update = await poller.PollOnceAsync(CancellationToken.None);

        Assert.Equal(TenebrisErrorKind.Unauthorized, update!.Error!.Kind);
        Assert.True(update.Error.IsPermanent);
        Assert.False(update.RecruitmentChanged);
        Assert.Equal(TestData.RecruitmentId, poller.RecruitmentId);
        Assert.Equal(1, poller.ConsecutiveFailures);
        poller.Poke();
        Assert.Equal(0, poller.ConsecutiveFailures);
        Assert.Null(poller.LastError);
    }

    [Fact]
    public async Task NothingIsPolledWithoutATarget()
    {
        var handler = new StubHandler();
        using var client = new TenebrisApiClient(handler, "test");
        using var poller = new RecruitmentPoller(client, () => null);

        Assert.Null(await poller.PollOnceAsync(CancellationToken.None));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task TheBackgroundLoopPollsAndStopsOnDispose()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(17));
        using var client = new TenebrisApiClient(handler, "test");
        var polled = new TaskCompletionSource<PollUpdate>(TaskCreationOptions.RunContinuationsAsynchronously);
        var poller = Poller(client);
        poller.OnUpdated += u => polled.TrySetResult(u);

        poller.Start();
        var update = await polled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        poller.Dispose();

        Assert.NotNull(update.Fresh);
        Assert.Single(handler.Requests); // the next poll is 30 s away, and Dispose stopped the loop
    }

    [Fact]
    public async Task WithoutBackgroundPollingTheLoopOnlyPollsWhenPoked()
    {
        var handler = new StubHandler()
            .Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(17))
            .Respond(HttpStatusCode.NotModified);
        using var client = new TenebrisApiClient(handler, "test");
        var polls = new List<TaskCompletionSource>
        {
            new(TaskCreationOptions.RunContinuationsAsynchronously),
            new(TaskCreationOptions.RunContinuationsAsynchronously),
        };
        var count = 0;
        using var poller = new RecruitmentPoller(client, () => new PollTarget(Connection, TimeSpan.FromSeconds(15), Background: false));
        poller.OnUpdated += _ => polls[Math.Min(Interlocked.Increment(ref count), polls.Count) - 1].TrySetResult();

        poller.Start();
        await Task.Delay(TimeSpan.FromMilliseconds(300));
        Assert.Empty(handler.Requests);

        poller.Poke();
        await polls[0].Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(handler.Requests);
        Assert.Null(poller.NextPollAt);

        poller.Poke();
        await polls[1].Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(TestData.ETag(17), IfNoneMatch(handler.Requests[1]));
    }

    [Fact]
    public async Task ARescheduleDoesNotPollWithoutBackgroundPolling()
    {
        var handler = new StubHandler();
        using var client = new TenebrisApiClient(handler, "test");
        using var poller = new RecruitmentPoller(client, () => new PollTarget(Connection, TimeSpan.FromSeconds(15), Background: false));

        poller.Start();
        poller.Reschedule();
        await Task.Delay(TimeSpan.FromMilliseconds(300));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task SeedingNoneOpenDropsTheETag()
    {
        var handler = new StubHandler()
            .Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(17))
            .Respond(HttpStatusCode.NoContent);
        using var client = new TenebrisApiClient(handler, "test");
        using var poller = Poller(client);

        await poller.PollOnceAsync(CancellationToken.None);
        poller.SeedNoneOpen();
        var after = await poller.PollOnceAsync(CancellationToken.None);

        Assert.Null(IfNoneMatch(handler.Requests[1]));
        Assert.Null(poller.RecruitmentId);
        Assert.False(after!.RecruitmentChanged); // already known to be gone
    }

    [Fact]
    public async Task ThePickedRecruitmentIsAskedForWithoutTheOtherOnesETag()
    {
        var handler = new StubHandler()
            .Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(17))
            .Respond(HttpStatusCode.OK, ApiClientTests.OtherRecruitmentJson, TestData.OtherETag(2));
        using var client = new TenebrisApiClient(handler, "test");
        using var poller = Poller(client);

        await poller.PollOnceAsync(CancellationToken.None);
        poller.Select(TestData.OtherRecruitmentId);
        await poller.PollOnceAsync(CancellationToken.None);

        Assert.Equal("", handler.Requests[0].RequestUri!.Query);
        Assert.Equal($"?recruitment={TestData.OtherRecruitmentId}", handler.Requests[1].RequestUri!.Query);
        Assert.Null(IfNoneMatch(handler.Requests[1]));
        Assert.Equal(TestData.OtherRecruitmentId, poller.RecruitmentId);
    }

    [Fact]
    public async Task OnceThePickedRecruitmentIsGoneItsBackToTheOneThatStartsFirst()
    {
        var handler = new StubHandler()
            .Respond(HttpStatusCode.NoContent)
            .Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(17));
        using var client = new TenebrisApiClient(handler, "test");
        using var poller = Poller(client);

        poller.Select(TestData.OtherRecruitmentId);
        var update = await poller.PollOnceAsync(CancellationToken.None);

        Assert.Equal("", handler.Requests[1].RequestUri!.Query);
        Assert.Equal(TestData.RecruitmentId, update!.Fresh!.Recruitment.Id);
        Assert.Null(poller.Selected);
    }

    [Fact]
    public async Task WithoutFallingBackThereIsNoneOnceThePickedRecruitmentIsGone()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.NoContent);
        using var client = new TenebrisApiClient(handler, "test");
        using var poller = new RecruitmentPoller(client, () => new PollTarget(new TenebrisConnection("https://tenebris.example.com", "secret-token"), TimeSpan.FromSeconds(30)), fallsBack: false);

        poller.Select(TestData.OtherRecruitmentId);
        var update = await poller.PollOnceAsync(CancellationToken.None);

        Assert.Single(handler.Requests);
        Assert.True(update!.NoneOpen);
        Assert.Null(poller.Selected);
    }

    [Fact]
    public async Task APollUnderWayWhenAnotherRecruitmentIsPickedIsDropped()
    {
        RecruitmentPoller? poller = null;
        var handler = new PickingHandler(() => poller!.Select(TestData.OtherRecruitmentId));
        using var client = new TenebrisApiClient(handler, "test");
        var updates = new List<PollUpdate>();
        using (poller = Poller(client))
        {
            poller.OnUpdated += updates.Add;

            Assert.Null(await poller.PollOnceAsync(CancellationToken.None));
            Assert.Empty(updates);
            Assert.Null(poller.RecruitmentId);
            Assert.Equal(TestData.OtherRecruitmentId, poller.Selected);
        }
    }

    [Fact]
    public async Task AFollowedRecruitmentIsPickedAndItsETagSent()
    {
        var handler = new StubHandler()
            .Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(18))
            .Respond(HttpStatusCode.NotModified);
        using var client = new TenebrisApiClient(handler, "test");
        using var poller = Poller(client);

        poller.Follow(await client.JoinAsCoLeaderAsync(Connection, TestData.RecruitmentId, CancellationToken.None));
        await poller.PollOnceAsync(CancellationToken.None);

        Assert.Equal($"?recruitment={TestData.RecruitmentId}", handler.Requests[1].RequestUri!.Query);
        Assert.Equal(TestData.ETag(18), IfNoneMatch(handler.Requests[1]));
    }

    /// <summary>Answers with a recruitment, once another one was picked.</summary>
    private sealed class PickingHandler(Action pick) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            pick();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ApiClientTests.RecruitmentJson) });
        }
    }
}
