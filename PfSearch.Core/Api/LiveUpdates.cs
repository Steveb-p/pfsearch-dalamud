using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.ServerSentEvents;
using System.Threading;
using System.Threading.Tasks;
using PfSearch.Core.Model;

namespace PfSearch.Core.Api;

/// <summary>
/// Stays connected to the stream of <c>GET /api/plugin/updates</c> while it's wanted, and says when to check pfsear.ch
/// for changes. An event says nothing of what changed: <see cref="RecruitmentPoller"/> fetches that.
/// </summary>
public sealed class LiveUpdates : IDisposable
{
    /// <summary>The hub sends a comment every 40 s: with three missing, the connection is dead.</summary>
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(2);

    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(15);

    /// <summary>The hub ending a stream that lasted this long is routine; sooner, it counts as a failure.</summary>
    public static readonly TimeSpan SettledAfter = TimeSpan.FromMinutes(1);

    public static readonly TimeSpan MaximumDelay = TimeSpan.FromMinutes(5);

    /// <summary>How long events are gathered into one check, and how far apart checks are at least.</summary>
    public static readonly TimeSpan GatherFor = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan MinimumGap = TimeSpan.FromSeconds(2);

    /// <summary>How often to look whether the stream is still wanted.</summary>
    public static readonly TimeSpan Recheck = TimeSpan.FromSeconds(1);

    // A token about to expire isn't worth connecting with.
    private static readonly TimeSpan TokenMargin = TimeSpan.FromMinutes(2);

    private readonly PfSearchApiClient client;
    private readonly HttpClient http;
    private readonly Func<PfSearchConnection?> targetProvider;
    private readonly Action<string>? log;
    private readonly TimeProvider time;
    private readonly Func<double> random;
    private readonly ITimer checkTimer;
    private readonly CancellationTokenSource cts = new();
    private readonly object gate = new();

    private Task? loop;
    private bool isLive;
    private bool checkDue;
    private long? lastCheckAt;
    private bool disposed;

    /// <param name="handler">For the stream only; shouldn't follow redirects.</param>
    /// <param name="targetProvider">Whose changes to follow, or null while the stream isn't wanted.</param>
    /// <param name="random">Between 0 and 1, for the jitter.</param>
    public LiveUpdates(
        PfSearchApiClient client,
        HttpMessageHandler handler,
        string userAgent,
        Func<PfSearchConnection?> targetProvider,
        Action<string>? log = null,
        TimeProvider? time = null,
        Func<double>? random = null)
    {
        this.client = client;
        this.targetProvider = targetProvider;
        this.log = log;
        this.time = time ?? TimeProvider.System;
        this.random = random ?? Random.Shared.NextDouble;
        this.http = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        this.http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        this.checkTimer = this.time.CreateTimer(_ => this.Check(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Raised on a thread-pool thread when something may have changed, and when <see cref="IsLive"/> did.</summary>
    public event Action? OnCheckDue;

    /// <summary>Changes are heard of as they happen. Stays true while reconnecting to a hub that ended the stream as usual.</summary>
    public bool IsLive
    {
        get { lock (this.gate) { return this.isLive; } }
    }

    public void Start()
    {
        lock (this.gate)
        {
            this.loop ??= Task.Run(() => this.RunAsync(this.cts.Token));
        }
    }

    public void Dispose()
    {
        lock (this.gate)
        {
            if (this.disposed)
            {
                return;
            }

            this.disposed = true;
            this.isLive = false;
        }

        this.cts.Cancel();
        try
        {
            this.loop?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // Cancelled or faulted; either way it's over.
        }

        this.checkTimer.Dispose();
        this.http.Dispose();
        this.cts.Dispose();
    }

    /// <summary>The wait before connecting again: doubling per consecutive failure, at least half of it random.</summary>
    /// <param name="jitter">Between 0 and 1.</param>
    public static TimeSpan ComputeDelay(int consecutiveFailures, double jitter)
    {
        var seconds = Math.Min(2 * Math.Pow(2, Math.Min(consecutiveFailures, 10)), MaximumDelay.TotalSeconds);
        return TimeSpan.FromSeconds(seconds * (0.5 + (jitter / 2)));
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            if (this.targetProvider() is { IsComplete: true } connection)
            {
                await this.FollowWhileWantedAsync(connection, cancellationToken).ConfigureAwait(false);
            }

            await Task.Delay(Recheck, this.time, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task FollowWhileWantedAsync(PfSearchConnection connection, CancellationToken cancellationToken)
    {
        using var wanted = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var following = this.FollowAsync(connection, wanted.Token);
        try
        {
            while (this.targetProvider() == connection)
            {
                await Task.Delay(Recheck, this.time, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            await wanted.CancelAsync().ConfigureAwait(false);
            await following.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            this.Dropped();
        }
    }

    /// <summary>Connects, and again whenever the stream ends, until cancelled.</summary>
    private async Task FollowAsync(PfSearchConnection connection, CancellationToken cancellationToken)
    {
        var supported = false;
        UpdatesSubscription? subscription = null;
        var failures = 0;
        while (true)
        {
            long? openedAt = null;
            var wentSilent = false;
            var permanent = false;
            try
            {
                supported = supported || (await this.client.GetMeAsync(connection, cancellationToken).ConfigureAwait(false)).Supports(ApiVersions.LiveUpdates);
                if (!supported)
                {
                    // It may be updated while the game runs.
                    await Task.Delay(RecruitmentPoller.MaximumBackoff, this.time, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (subscription == null || subscription.ExpiresAt - this.time.GetUtcNow() < TokenMargin)
                {
                    subscription = await this.client.GetUpdatesAsync(connection, cancellationToken).ConfigureAwait(false);
                }

                using var response = await this.ConnectAsync(subscription, cancellationToken).ConfigureAwait(false);
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    subscription = null;
                }

                if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentType?.MediaType != "text/event-stream")
                {
                    this.log?.Invoke($"Live updates: refused with {(int)response.StatusCode}.");
                }
                else
                {
                    openedAt = this.time.GetTimestamp();
                    this.Connected();
                    await this.ReadAsync(response, cancellationToken).ConfigureAwait(false);
                    this.log?.Invoke("Live updates: ended by the server.");
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (TimeoutException e)
            {
                wentSilent = openedAt != null;
                this.log?.Invoke($"Live updates: {e.Message}");
            }
            catch (Exception e)
            {
                permanent = e is PfSearchApiException { IsPermanent: true };
                // Other exceptions may quote a header, so the token.
                this.log?.Invoke($"Live updates: {(e is PfSearchApiException or HttpRequestException or IOException ? e.Message : e.GetType().Name)}");
            }

            var lasted = openedAt is { } at ? this.time.GetElapsedTime(at) - (wentSilent ? IdleTimeout : TimeSpan.Zero) : TimeSpan.Zero;
            var settled = lasted >= SettledAfter;
            failures = settled ? 0 : failures + 1;
            if (!settled || wentSilent)
            {
                this.Dropped();
            }

            var delay = permanent ? RecruitmentPoller.MaximumBackoff : ComputeDelay(failures, this.random());
            await Task.Delay(delay, this.time, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<HttpResponseMessage> ConnectAsync(UpdatesSubscription subscription, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(subscription.Url, UriKind.Absolute, out var url)
            || !(url.Scheme == Uri.UriSchemeHttps || (url.Scheme == Uri.UriSchemeHttp && url.IsLoopback)))
        {
            throw new PfSearchApiException(PfSearchErrorKind.InvalidResponse, "pfsear.ch sent an address for its updates that isn't https.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, url) { Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionOrLower };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", subscription.Token);

        using var timeout = new CancellationTokenSource(ConnectTimeout, this.time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            return await this.http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, either.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"No answer within {ConnectTimeout.TotalSeconds:0} s.");
        }
    }

    private async Task ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var stream = new IdleTimeoutStream(body, IdleTimeout, this.time);
        await foreach (var _ in SseParser.Create(stream).EnumerateAsync(cancellationToken).ConfigureAwait(false))
        {
            this.CheckIn(GatherFor);
        }
    }

    private void Connected()
    {
        this.log?.Invoke("Live updates: connected.");
        lock (this.gate)
        {
            this.isLive = !this.disposed;
        }

        // What happened while not connected isn't sent again.
        this.CheckIn(TimeSpan.Zero);
    }

    private void Dropped()
    {
        lock (this.gate)
        {
            if (!this.isLive)
            {
                return;
            }

            this.isLive = false;
        }

        this.CheckIn(TimeSpan.Zero);
    }

    private void CheckIn(TimeSpan delay)
    {
        lock (this.gate)
        {
            if (this.disposed || this.checkDue)
            {
                return;
            }

            this.checkDue = true;
            if (this.lastCheckAt is { } last && MinimumGap - this.time.GetElapsedTime(last) is var gap && gap > delay)
            {
                delay = gap;
            }

            this.checkTimer.Change(delay, Timeout.InfiniteTimeSpan);
        }
    }

    private void Check()
    {
        lock (this.gate)
        {
            if (this.disposed)
            {
                return;
            }

            this.checkDue = false;
            this.lastCheckAt = this.time.GetTimestamp();
        }

        this.OnCheckDue?.Invoke();
    }
}
