using System;
using System.Threading;
using System.Threading.Tasks;

namespace Tenebris.Core.Api;

/// <summary>What to poll, read fresh before every request so settings changes apply immediately.</summary>
public sealed record PollTarget(TenebrisConnection Connection, int RunId, TimeSpan Interval);

/// <summary>One poll's outcome. Exactly one of <see cref="Fresh"/>, <see cref="NotModified"/>, <see cref="Error"/> is set.</summary>
public sealed record PollUpdate(int RunId, RunWithETag? Fresh, bool NotModified, TenebrisApiException? Error);

/// <summary>
/// Background loop polling <c>GET /api/plugin/runs/{id}</c> with <c>If-None-Match</c>.
/// </summary>
/// <remarks>
/// This only ever reaches tenebris over HTTP. It never touches the game: everything game-side happens on the
/// leader's click (see PartyFinderApplier in the plugin).
/// </remarks>
public sealed class RunPoller : IDisposable
{
    public static readonly TimeSpan MinimumInterval = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan MaximumBackoff = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan IdleRecheck = TimeSpan.FromSeconds(2);

    private readonly TenebrisApiClient client;
    private readonly Func<PollTarget?> targetProvider;
    private readonly CancellationTokenSource cts = new();
    private readonly SemaphoreSlim wake = new(0, 1);
    private readonly object gate = new();

    private Task? loop;
    private int etagRunId;
    private string? etag;
    private int consecutiveFailures;
    private DateTimeOffset? lastSuccessAt;
    private DateTimeOffset? nextPollAt;
    private TenebrisApiException? lastError;

    public RunPoller(TenebrisApiClient client, Func<PollTarget?> targetProvider)
    {
        this.client = client;
        this.targetProvider = targetProvider;
    }

    /// <summary>Raised on a thread-pool thread after every poll.</summary>
    public event Action<PollUpdate>? Updated;

    public DateTimeOffset? LastSuccessAt
    {
        get { lock (this.gate) { return this.lastSuccessAt; } }
    }

    public DateTimeOffset? NextPollAt
    {
        get { lock (this.gate) { return this.nextPollAt; } }
    }

    public TenebrisApiException? LastError
    {
        get { lock (this.gate) { return this.lastError; } }
    }

    public int ConsecutiveFailures
    {
        get { lock (this.gate) { return this.consecutiveFailures; } }
    }

    /// <summary>
    /// The wait before the next poll: the interval (never below 15 s) while healthy; doubling per consecutive
    /// failure up to 10 minutes; straight to 10 minutes for errors retrying can't fix (bad token, wrong run),
    /// which a settings change cuts short via <see cref="Poke"/>.
    /// </summary>
    public static TimeSpan ComputeDelay(TimeSpan interval, int consecutiveFailures, bool permanentError)
    {
        var baseInterval = interval < MinimumInterval ? MinimumInterval : interval;
        if (consecutiveFailures <= 0)
        {
            return baseInterval;
        }

        if (permanentError)
        {
            return MaximumBackoff;
        }

        var factor = Math.Pow(2, Math.Min(consecutiveFailures, 10));
        var backoff = TimeSpan.FromTicks((long)Math.Min(baseInterval.Ticks * factor, MaximumBackoff.Ticks));
        return backoff < baseInterval ? baseInterval : backoff;
    }

    public void Start()
    {
        lock (this.gate)
        {
            this.loop ??= Task.Run(() => this.RunAsync(this.cts.Token));
        }
    }

    /// <summary>Poll as soon as possible (settings changed, run picked, manual refresh).</summary>
    public void Poke()
    {
        lock (this.gate)
        {
            this.consecutiveFailures = 0;
            this.lastError = null;
            if (this.wake.CurrentCount == 0)
            {
                this.wake.Release();
            }
        }
    }

    /// <summary>
    /// Records a run the caller got some other way (an accept/decline response) so the next poll sends its ETag
    /// instead of downloading the same revision again.
    /// </summary>
    public void Seed(int runId, string etag)
    {
        lock (this.gate)
        {
            this.etagRunId = runId;
            this.etag = etag;
        }
    }

    /// <summary>Forget the cached ETag, so the next poll fetches the full run.</summary>
    public void ForgetETag()
    {
        lock (this.gate)
        {
            this.etag = null;
            this.etagRunId = 0;
        }
    }

    public void Dispose()
    {
        this.cts.Cancel();
        try
        {
            this.loop?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // Cancelled or faulted; either way it's over.
        }

        this.cts.Dispose();
        this.wake.Dispose();
    }

    /// <summary>One poll. Public so tests (and a manual "refresh now") can drive it without the loop.</summary>
    public async Task<PollUpdate?> PollOnceAsync(CancellationToken cancellationToken)
    {
        var target = this.targetProvider();
        if (target == null || !target.Connection.IsComplete)
        {
            return null;
        }

        string? sentETag;
        lock (this.gate)
        {
            sentETag = this.etagRunId == target.RunId ? this.etag : null;
        }

        PollUpdate update;
        try
        {
            var result = await this.client.GetRunAsync(target.Connection, target.RunId, sentETag, cancellationToken).ConfigureAwait(false);
            lock (this.gate)
            {
                this.consecutiveFailures = 0;
                this.lastError = null;
                this.lastSuccessAt = DateTimeOffset.UtcNow;
                if (result.Fresh != null)
                {
                    this.etagRunId = target.RunId;
                    this.etag = result.Fresh.ETag;
                }
            }

            update = new PollUpdate(target.RunId, result.Fresh, result.NotModified, null);
        }
        catch (TenebrisApiException e)
        {
            lock (this.gate)
            {
                this.consecutiveFailures++;
                this.lastError = e;
            }

            update = new PollUpdate(target.RunId, null, false, e);
        }

        this.Updated?.Invoke(update);
        return update;
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TimeSpan delay;
            try
            {
                var target = this.targetProvider();
                var update = await this.PollOnceAsync(cancellationToken).ConfigureAwait(false);
                if (update == null || target == null)
                {
                    delay = IdleRecheck;
                }
                else
                {
                    int failures;
                    lock (this.gate)
                    {
                        failures = this.consecutiveFailures;
                    }

                    delay = ComputeDelay(target.Interval, failures, update.Error?.IsPermanent == true);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                // A bug in an Updated handler must not kill the loop.
                lock (this.gate)
                {
                    this.consecutiveFailures++;
                    this.lastError = new TenebrisApiException(TenebrisErrorKind.InvalidResponse, $"Internal error while polling: {e.Message}", inner: e);
                }

                delay = MaximumBackoff;
            }

            lock (this.gate)
            {
                this.nextPollAt = DateTimeOffset.UtcNow + delay;
            }

            try
            {
                await this.wake.WaitAsync(delay, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
