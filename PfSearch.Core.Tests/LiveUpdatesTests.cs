using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Time.Testing;
using PfSearch.Core.Api;

namespace PfSearch.Core.Tests;

public sealed class LiveUpdatesTests : IDisposable
{
    private const string PluginToken = "plugin-token";
    private const string Event = "id: urn:uuid:1\ndata: {}\n\n";
    private const string Heartbeat = ":\n";

    private static readonly PfSearchConnection Connection = new("https://pfsearch.example.com", PluginToken);

    private readonly FakeTimeProvider time = new(DateTimeOffset.Parse("2026-12-26T20:00:00+00:00"));
    private readonly Server server;
    private readonly Hub hub;
    private readonly PfSearchApiClient client;
    private readonly LiveUpdates live;
    private readonly ConcurrentQueue<string> log = new();
    private PfSearchConnection? target = Connection;
    private int checks;

    public LiveUpdatesTests()
    {
        this.server = new Server(this.time);
        this.hub = new Hub(this.time);
        this.client = new PfSearchApiClient(this.server, "test");
        this.live = new LiveUpdates(this.client, this.hub, "test", () => Volatile.Read(ref this.target), this.log.Enqueue, this.time, () => 1);
        this.live.OnCheckDue += () => Interlocked.Increment(ref this.checks);
    }

    public void Dispose()
    {
        this.live.Dispose();
        this.client.Dispose();
    }

    private int Checks => Volatile.Read(ref this.checks);

    [Fact]
    public async Task ConnectingIsLiveAndChecksOnce()
    {
        await this.ConnectAsync();

        var request = Assert.Single(this.hub.Requests);
        Assert.Equal("https://hub.example.com/.well-known/mercure?match=a%2F1", request.Url);
        Assert.Equal("text/event-stream", request.Accept);
        Assert.Equal("Bearer hub-token-1", request.Authorization);
        await this.PassAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, this.Checks);
    }

    [Fact]
    public async Task EachTokenOnlyGoesWhereItsFor()
    {
        await this.ConnectAsync();
        this.hub.Streams[0].End();
        await this.UntilAsync(() => this.hub.Requests.Count == 2);

        Assert.All(this.hub.Requests, r => Assert.DoesNotContain(PluginToken, r.Everything));
        Assert.All(this.server.Requests, r => Assert.DoesNotContain("hub-token", r.Everything));
        Assert.DoesNotContain(this.log, m => m.Contains("token"));
        Assert.DoesNotContain("hub-token", new Model.UpdatesSubscription { Token = "hub-token" }.ToString());
    }

    [Theory]
    [InlineData(Event)]
    [InlineData("event: anything\nid: 2\ndata: {}\n\n")]
    [InlineData("data: {\r\ndata: }\r\n\r\n")]
    public async Task AnEventChecks(string text)
    {
        await this.ConnectAsync();
        await this.PassAsync(TimeSpan.FromSeconds(5));

        this.hub.Streams[0].Send(text);
        await this.UntilAsync(() => this.Checks == 2);
    }

    [Fact]
    public async Task AnEventInPiecesChecksOnceItsWhole()
    {
        await this.ConnectAsync();
        this.hub.Streams[0].Send("id: 1\nda");
        await this.PassAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, this.Checks);

        this.hub.Streams[0].Send("ta: {}\n\n");
        await this.UntilAsync(() => this.Checks == 2);
    }

    [Fact]
    public async Task HeartbeatsDontCheck()
    {
        await this.ConnectAsync();
        for (var i = 0; i < 10; i++)
        {
            this.hub.Streams[0].Send(Heartbeat);
            await this.PassAsync(TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(10));
        }

        Assert.Equal(1, this.Checks);
        Assert.Single(this.hub.Requests); // still the same connection after more than the idle timeout
        Assert.True(this.live.IsLive);
    }

    [Fact]
    public async Task ABurstOfEventsIsOneCheckAndOneMoreForThoseAfterIt()
    {
        await this.ConnectAsync();
        await this.PassAsync(TimeSpan.FromSeconds(5));

        this.hub.Streams[0].Send(string.Concat(Enumerable.Repeat(Event, 20)));
        await this.UntilAsync(() => this.Checks == 2);
        this.hub.Streams[0].Send(string.Concat(Enumerable.Repeat(Event, 20)));
        await this.PassAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(2, this.Checks); // not within 2 s of the last

        await this.PassAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(3, this.Checks);
    }

    [Fact]
    public async Task AStreamTheHubEndsAsUsualIsReconnectedWithTheSameTokenAndChecksAgain()
    {
        await this.ConnectAsync();
        await this.PassAsync(LiveUpdates.SettledAfter + TimeSpan.FromSeconds(1));
        this.hub.Streams[0].End();
        var wasLive = true;
        await this.UntilAsync(() =>
        {
            wasLive &= this.live.IsLive;
            return this.hub.Requests.Count == 2 && this.Checks == 2;
        });

        Assert.True(wasLive);
        Assert.Equal("Bearer hub-token-1", this.hub.Requests[1].Authorization);
        Assert.Equal(1, this.server.Subscriptions);
        Assert.InRange(this.hub.Requests[1].At - this.hub.Requests[0].At, TimeSpan.FromSeconds(62), TimeSpan.FromSeconds(75));
    }

    [Fact]
    public async Task ATokenAboutToExpireIsReplaced()
    {
        this.server.TokenLifetime = TimeSpan.FromMinutes(4);
        await this.ConnectAsync();
        for (var i = 0; i < 3; i++)
        {
            this.hub.Streams[0].Send(Heartbeat);
            await this.PassAsync(TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(10));
        }

        this.hub.Streams[0].End();
        await this.UntilAsync(() => this.hub.Requests.Count == 2);

        Assert.Equal("Bearer hub-token-2", this.hub.Requests[1].Authorization);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task ATokenTheHubRefusesIsReplacedWithBackoff(HttpStatusCode status)
    {
        this.hub.Answer = _ => new HttpResponseMessage(status);
        this.live.Start();
        await this.UntilAsync(() => this.hub.Requests.Count == 4);

        Assert.Equal(["Bearer hub-token-1", "Bearer hub-token-2", "Bearer hub-token-3", "Bearer hub-token-4"], this.hub.Requests.Select(r => r.Authorization));
        this.AssertGapsAtLeast(4, 8, 16);
        Assert.False(this.live.IsLive);
        Assert.Equal(0, this.Checks);
    }

    [Fact]
    public async Task AHubThatAcceptsAndClosesAtOnceIsBackedOffFrom()
    {
        this.hub.Answer = _ => Hub.EventStream(new MemoryStream());
        this.live.Start();
        await this.UntilAsync(() => this.hub.Requests.Count == 5);

        this.AssertGapsAtLeast(4, 8, 16, 32);
        Assert.Equal(1, this.server.Subscriptions);
        await this.UntilAsync(() => !this.live.IsLive);
    }

    [Fact]
    public async Task ANetworkFailureAndAPageInsteadOfAStreamAreBackedOffFromToo()
    {
        this.hub.Answer = n => n == 1
            ? throw new HttpRequestException("refused")
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>", Encoding.UTF8, "text/html") };
        this.live.Start();
        await this.UntilAsync(() => this.hub.Requests.Count == 3);

        this.AssertGapsAtLeast(4, 8);
        Assert.Equal(0, this.Checks);
        Assert.False(this.live.IsLive);
    }

    [Fact]
    public void TheWaitDoublesUpToFiveMinutesAndHalfOfItIsRandom()
    {
        Assert.Equal(TimeSpan.FromSeconds(2), LiveUpdates.ComputeDelay(0, 1));
        Assert.Equal(TimeSpan.FromSeconds(1), LiveUpdates.ComputeDelay(0, 0));
        Assert.Equal(TimeSpan.FromSeconds(16), LiveUpdates.ComputeDelay(3, 1));
        Assert.Equal(TimeSpan.FromSeconds(8), LiveUpdates.ComputeDelay(3, 0));
        Assert.Equal(TimeSpan.FromMinutes(5), LiveUpdates.ComputeDelay(1000, 1));
    }

    [Fact]
    public async Task ASilentConnectionIsGivenUpAndItsEndChecks()
    {
        await this.ConnectAsync();
        await this.PassAsync(LiveUpdates.IdleTimeout - TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        Assert.True(this.live.IsLive);
        Assert.False(this.hub.Streams[0].Closed);

        this.hub.Answer = _ => throw new HttpRequestException("unreachable");
        await this.UntilAsync(() => !this.live.IsLive);
        await this.UntilAsync(() => this.Checks == 2 && this.hub.Streams[0].Closed);
    }

    [Fact]
    public async Task AHubThatDoesntAnswerIsGivenUp()
    {
        this.hub.Hang = true;
        this.live.Start();
        await this.UntilAsync(() => this.hub.Requests.Count == 2);

        Assert.True(this.hub.Requests[1].At - this.hub.Requests[0].At >= LiveUpdates.ConnectTimeout);
        Assert.False(this.live.IsLive);
    }

    [Fact]
    public async Task TheConnectionClosesOnceItIsntWantedAndReopensWhenItIs()
    {
        await this.ConnectAsync();
        Volatile.Write(ref this.target, null);
        await this.UntilAsync(() => !this.live.IsLive && this.hub.Streams[0].Closed);
        await this.PassAsync(TimeSpan.FromMinutes(1));
        Assert.Single(this.hub.Requests);

        Volatile.Write(ref this.target, Connection);
        await this.UntilAsync(() => this.live.IsLive);
        Assert.Equal(2, this.hub.Requests.Count);
    }

    [Fact]
    public async Task AnotherPluginTokenGetsItsOwnStream()
    {
        await this.ConnectAsync();
        Volatile.Write(ref this.target, Connection with { Token = "another" });
        await this.UntilAsync(() => this.hub.Requests.Count == 2);

        Assert.True(this.hub.Streams[0].Closed);
        Assert.Equal("Bearer hub-token-2", this.hub.Requests[1].Authorization);
        Assert.Equal("Bearer another", this.server.Requests[^1].Authorization);
    }

    [Fact]
    public async Task NothingIsAskedWhileItIsntWanted()
    {
        Volatile.Write(ref this.target, null);
        this.live.Start();
        await this.PassAsync(TimeSpan.FromMinutes(1));

        Assert.Empty(this.server.Requests);
        Assert.Empty(this.hub.Requests);
    }

    [Fact]
    public async Task AServerWithoutItIsAskedAgainMuchLater()
    {
        this.server.ApiVersion = 1;
        this.live.Start();
        await this.PassAsync(TimeSpan.FromMinutes(9), TimeSpan.FromSeconds(10));
        Assert.Equal("/api/plugin/me", new Uri(Assert.Single(this.server.Requests).Url).AbsolutePath);
        Assert.False(this.live.IsLive);

        this.server.ApiVersion = 2;
        await this.UntilAsync(() => this.live.IsLive, TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task ARejectedPluginTokenIsRetriedMuchLater()
    {
        this.server.Status = HttpStatusCode.Unauthorized;
        this.live.Start();
        await this.PassAsync(TimeSpan.FromMinutes(9), TimeSpan.FromSeconds(10));

        Assert.Single(this.server.Requests);
    }

    [Theory]
    [InlineData("http://hub.example.com/.well-known/mercure", false)]
    [InlineData("ftp://localhost/", false)]
    [InlineData("/.well-known/mercure", false)]
    [InlineData("", false)]
    [InlineData("http://localhost:32769/.well-known/mercure", true)]
    [InlineData("http://127.0.0.1:32769/.well-known/mercure", true)]
    public async Task OnlyHttpsOrThisComputerIsConnectedTo(string url, bool connects)
    {
        this.server.HubUrl = url;
        this.live.Start();
        await this.UntilAsync(() => this.server.Subscriptions > 0);
        await this.PassAsync(TimeSpan.FromSeconds(3));

        Assert.Equal(connects, this.hub.Requests.Count > 0);
        Assert.Equal(connects, this.live.IsLive);
    }

    [Fact]
    public async Task DisposingClosesTheConnectionAndSaysNothingMore()
    {
        await this.ConnectAsync();
        this.hub.Streams[0].Send(Event);
        this.live.Dispose();

        Assert.True(this.hub.Streams[0].Closed);
        Assert.True(this.hub.Disposed);
        Assert.False(this.live.IsLive);
        var before = this.Checks;
        await this.PassAsync(TimeSpan.FromMinutes(1));
        Assert.Equal(before, this.Checks);
        Assert.Single(this.hub.Requests);
        this.live.Dispose();
    }

    private async Task ConnectAsync()
    {
        this.live.Start();
        await this.UntilAsync(() => this.live.IsLive && this.Checks == 1);
    }

    /// <summary>Lets the clock run until something is so.</summary>
    private async Task UntilAsync(Func<bool> condition, TimeSpan? step = null)
    {
        for (var i = 0; i < 2000; i++)
        {
            if (condition())
            {
                return;
            }

            this.time.Advance(step ?? TimeSpan.FromMilliseconds(100));
            await Task.Delay(2);
        }

        Assert.Fail("Didn't happen. " + string.Join(" ", this.log));
    }

    private async Task PassAsync(TimeSpan duration, TimeSpan? step = null)
    {
        for (var end = this.time.GetUtcNow() + duration; this.time.GetUtcNow() < end;)
        {
            await Task.Delay(2);
            this.time.Advance(step ?? TimeSpan.FromMilliseconds(500));
        }

        await Task.Delay(20);
    }

    private void AssertGapsAtLeast(params int[] seconds)
    {
        for (var i = 0; i < seconds.Length; i++)
        {
            Assert.InRange(this.hub.Requests[i + 1].At - this.hub.Requests[i].At, TimeSpan.FromSeconds(seconds[i]), TimeSpan.FromSeconds(seconds[i] * 2));
        }
    }

    private sealed record Sent(string Url, string? Authorization, string Accept, string Everything, DateTimeOffset At)
    {
        public static Sent Of(HttpRequestMessage request, DateTimeOffset at)
            => new(request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.ToString(), request.Headers.Accept.ToString(), request.RequestUri + "\n" + request.Headers, at);
    }

    private sealed class Server(TimeProvider time) : HttpMessageHandler
    {
        private int subscriptions;

        public List<Sent> Requests { get; } = [];

        public int ApiVersion { get; set; } = 2;

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public string HubUrl { get; set; } = "https://hub.example.com/.well-known/mercure?match=a%2F1";

        public TimeSpan TokenLifetime { get; set; } = TimeSpan.FromHours(1);

        public int Subscriptions => Volatile.Read(ref this.subscriptions);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (this.Requests)
            {
                this.Requests.Add(Sent.Of(request, time.GetUtcNow()));
            }

            var json = request.RequestUri!.AbsolutePath == "/api/plugin/updates"
                ? $$"""{ "url": "{{this.HubUrl}}", "token": "hub-token-{{Interlocked.Increment(ref this.subscriptions)}}", "expiresAt": "{{time.GetUtcNow() + this.TokenLifetime:O}}" }"""
                : $$"""{ "user": { "id": 1 }, "characters": [], "apiVersion": {{this.ApiVersion}} }""";
            return Task.FromResult(new HttpResponseMessage(this.Status) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }

    private sealed class Hub(TimeProvider time) : HttpMessageHandler
    {
        public List<Sent> Requests { get; } = [];

        public List<HubStream> Streams { get; } = [];

        /// <summary>The answer to the nth connection, instead of a stream that stays open.</summary>
        public Func<int, HttpResponseMessage>? Answer { get; set; }

        public bool Hang { get; set; }

        public bool Disposed { get; private set; }

        public static HttpResponseMessage EventStream(Stream body)
        {
            var content = new StreamContent(body);
            content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HubStream? stream = null;
            if (this.Answer == null)
            {
                this.Streams.Add(stream = new HubStream());
            }

            this.Requests.Add(Sent.Of(request, time.GetUtcNow()));
            if (this.Hang)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return stream != null ? EventStream(stream.Body) : this.Answer!(this.Requests.Count);
        }

        protected override void Dispose(bool disposing)
        {
            this.Disposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class HubStream
    {
        private readonly Pipe pipe = new();
        private volatile bool closed;

        public HubStream()
        {
            this.Body = new ClosingStream(this);
        }

        public Stream Body { get; }

        /// <summary>The plugin let go of it.</summary>
        public bool Closed => this.closed;

        public void Send(string text) => this.pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes(text)).AsTask().GetAwaiter().GetResult();

        public void End() => this.pipe.Writer.Complete();

        private sealed class ClosingStream(HubStream owner) : MemoryStream
        {
            private readonly Stream inner = owner.pipe.Reader.AsStream(leaveOpen: true);

            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => this.inner.ReadAsync(buffer, cancellationToken);

            protected override void Dispose(bool disposing)
            {
                owner.closed = true;
                base.Dispose(disposing);
            }
        }
    }
}
