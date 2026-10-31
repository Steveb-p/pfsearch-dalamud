using System.Net;
using Tenebris.Core.Api;

namespace Tenebris.Core.Tests;

public class RunPollerTests
{
    private static readonly TenebrisConnection Connection = new("https://tenebris.example.com", "secret-token");

    [Fact]
    public void HealthyPollingUsesTheIntervalButNeverLessThanFifteenSeconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), RunPoller.ComputeDelay(TimeSpan.FromSeconds(30), 0, false));
        Assert.Equal(TimeSpan.FromSeconds(15), RunPoller.ComputeDelay(TimeSpan.FromSeconds(5), 0, false));
    }

    [Fact]
    public void FailuresBackOffExponentiallyUpToTenMinutes()
    {
        var interval = TimeSpan.FromSeconds(30);
        Assert.Equal(TimeSpan.FromSeconds(60), RunPoller.ComputeDelay(interval, 1, false));
        Assert.Equal(TimeSpan.FromSeconds(120), RunPoller.ComputeDelay(interval, 2, false));
        Assert.Equal(TimeSpan.FromSeconds(240), RunPoller.ComputeDelay(interval, 3, false));
        Assert.Equal(TimeSpan.FromMinutes(10), RunPoller.ComputeDelay(interval, 8, false));
        Assert.Equal(TimeSpan.FromMinutes(10), RunPoller.ComputeDelay(interval, 1000, false));
    }

    [Fact]
    public void PermanentErrorsWaitTheMaximum()
        => Assert.Equal(TimeSpan.FromMinutes(10), RunPoller.ComputeDelay(TimeSpan.FromSeconds(30), 1, true));

    [Fact]
    public async Task PollingSendsTheLastETagAndReportsNotModified()
    {
        var handler = new StubHandler()
            .Respond(HttpStatusCode.OK, ApiClientTests.RunJson, "\"17\"")
            .Respond(HttpStatusCode.NotModified);
        using var client = new TenebrisApiClient(handler, "test");
        var updates = new List<PollUpdate>();
        using var poller = new RunPoller(client, () => new PollTarget(Connection, 12, TimeSpan.FromSeconds(30)));
        poller.Updated += updates.Add;

        var first = await poller.PollOnceAsync(CancellationToken.None);
        var second = await poller.PollOnceAsync(CancellationToken.None);

        Assert.False(handler.Requests[0].Headers.Contains("If-None-Match"));
        Assert.Equal("\"17\"", string.Join(",", handler.Requests[1].Headers.GetValues("If-None-Match")));
        Assert.Equal(17, first!.Fresh!.Run.Revision);
        Assert.True(second!.NotModified);
        Assert.Equal(2, updates.Count);
        Assert.NotNull(poller.LastSuccessAt);
    }

    [Fact]
    public async Task SwitchingRunsDropsTheETag()
    {
        var handler = new StubHandler()
            .Respond(HttpStatusCode.OK, ApiClientTests.RunJson, "\"17\"")
            .Respond(HttpStatusCode.OK, ApiClientTests.RunJson, "\"3\"");
        using var client = new TenebrisApiClient(handler, "test");
        var runId = 12;
        using var poller = new RunPoller(client, () => new PollTarget(Connection, runId, TimeSpan.FromSeconds(30)));

        await poller.PollOnceAsync(CancellationToken.None);
        runId = 13;
        await poller.PollOnceAsync(CancellationToken.None);

        Assert.False(handler.Requests[1].Headers.Contains("If-None-Match"));
        Assert.EndsWith("/runs/13", handler.Requests[1].RequestUri!.ToString());
    }

    [Fact]
    public async Task SeededETagsAreUsed()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.NotModified);
        using var client = new TenebrisApiClient(handler, "test");
        using var poller = new RunPoller(client, () => new PollTarget(Connection, 12, TimeSpan.FromSeconds(30)));

        poller.Seed(12, "\"18\"");
        await poller.PollOnceAsync(CancellationToken.None);

        Assert.Equal("\"18\"", string.Join(",", handler.Requests[0].Headers.GetValues("If-None-Match")));
    }

    [Fact]
    public async Task ErrorsAreCountedAndAPokeResetsThem()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.Unauthorized, """{ "error": "Unknown token." }""");
        using var client = new TenebrisApiClient(handler, "test");
        using var poller = new RunPoller(client, () => new PollTarget(Connection, 12, TimeSpan.FromSeconds(30)));

        var update = await poller.PollOnceAsync(CancellationToken.None);

        Assert.Equal(TenebrisErrorKind.Unauthorized, update!.Error!.Kind);
        Assert.True(update.Error.IsPermanent);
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
        using var poller = new RunPoller(client, () => null);

        Assert.Null(await poller.PollOnceAsync(CancellationToken.None));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task TheBackgroundLoopPollsAndStopsOnDispose()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, ApiClientTests.RunJson, "\"17\"");
        using var client = new TenebrisApiClient(handler, "test");
        var polled = new TaskCompletionSource<PollUpdate>(TaskCreationOptions.RunContinuationsAsynchronously);
        var poller = new RunPoller(client, () => new PollTarget(Connection, 12, TimeSpan.FromSeconds(30)));
        poller.Updated += u => polled.TrySetResult(u);

        poller.Start();
        var update = await polled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        poller.Dispose();

        Assert.NotNull(update.Fresh);
        Assert.Single(handler.Requests); // the next poll is 30 s away, and Dispose stopped the loop
    }
}
