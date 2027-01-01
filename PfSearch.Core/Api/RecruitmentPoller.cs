using System;
using System.Threading;
using System.Threading.Tasks;
using PfSearch.Core.Reconciliation;

namespace PfSearch.Core.Api;

/// <summary>What to poll, read fresh before every request so settings changes apply immediately.</summary>
/// <param name="Background">
/// Poll every <paramref name="Interval"/> on its own. When false, the loop only polls when asked to (<see cref="RecruitmentPoller.Poke"/>).
/// </param>
/// <param name="Live">Changes are heard of as they happen (<see cref="LiveUpdates"/>), so the background only polls every <see cref="RecruitmentPoller.LiveInterval"/>.</param>
/// <param name="Listing">What to say of the party's listing when checking its recruitment; while it's up, the background polls at least every <see cref="RecruitmentPoller.LiveInterval"/>.</param>
public sealed record PollTarget(PfSearchConnection Connection, TimeSpan Interval, bool Background = true, bool Live = false, ListingReport? Listing = null);

/// <summary>
/// One poll's outcome: <see cref="Fresh"/> (200), <see cref="NotModified"/> (304), <see cref="NoneOpen"/> (204), or
/// <see cref="Error"/>.
/// </summary>
/// <param name="RecruitmentChanged">
/// The open recruitment is a different one than after the previous successful poll: a new one was opened, the
/// leader's only one went away (204), or one appeared where there was none. False on the first poll and on errors.
/// </param>
public sealed record PollUpdate(
    RecruitmentWithETag? Fresh,
    bool NotModified,
    bool NoneOpen,
    PfSearchApiException? Error,
    bool RecruitmentChanged);

/// <summary>
/// Loop polling <c>GET /api/plugin/recruitment</c> with <c>If-None-Match</c>: on its own every interval while the
/// target allows background polling, otherwise only when poked.
/// </summary>
/// <remarks>
/// This only ever reaches pfsear.ch over HTTP. It never touches the game: everything game-side happens on the
/// leader's click (see PartyFinderApplier in the plugin).
/// </remarks>
public sealed class RecruitmentPoller : IDisposable
{
    public static readonly TimeSpan MinimumInterval = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan MaximumBackoff = TimeSpan.FromMinutes(10);

    /// <summary>Often enough to be the sign of life that keeps a recruitment open.</summary>
    public static readonly TimeSpan LiveInterval = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan IdleRecheck = TimeSpan.FromSeconds(2);

    private readonly PfSearchApiClient client;
    private readonly Func<PollTarget?> targetProvider;
    private readonly bool fallsBack;
    private readonly CancellationTokenSource cts = new();
    private readonly SemaphoreSlim wake = new(0, 1);
    private readonly object gate = new();

    private Task? loop;
    private bool pollRequested;
    private bool answering;
    private string? etag;
    private bool hasResult;
    private Guid? recruitmentId;
    private Guid? selected;
    private int selection;
    private int consecutiveFailures;
    private DateTimeOffset? lastSuccessAt;
    private DateTimeOffset? nextPollAt;
    private PfSearchApiException? lastError;
    private bool disposed;

    /// <param name="fallsBack">Once the picked recruitment isn't open any more, go on with the one that starts first; else there's none.</param>
    public RecruitmentPoller(PfSearchApiClient client, Func<PollTarget?> targetProvider, bool fallsBack = true)
    {
        this.fallsBack = fallsBack;
        this.client = client;
        this.targetProvider = targetProvider;
    }

    /// <summary>Raised on a thread-pool thread after every poll.</summary>
    public event Action<PollUpdate>? OnUpdated;

    /// <summary>Id of the open recruitment as of the last successful poll; null when none is open or nothing is known yet.</summary>
    public Guid? RecruitmentId
    {
        get { lock (this.gate) { return this.recruitmentId; } }
    }

    /// <summary>Whether at least one poll succeeded since the last <see cref="Reset"/>.</summary>
    public bool HasResult
    {
        get { lock (this.gate) { return this.hasResult; } }
    }

    public DateTimeOffset? LastSuccessAt
    {
        get { lock (this.gate) { return this.lastSuccessAt; } }
    }

    public DateTimeOffset? NextPollAt
    {
        get { lock (this.gate) { return this.nextPollAt; } }
    }

    /// <summary>A poll somebody asked for (<see cref="Poke"/>) is due or under way; not one of the background's own.</summary>
    public bool IsRefreshing
    {
        get { lock (this.gate) { return this.pollRequested || this.answering; } }
    }

    public PfSearchApiException? LastError
    {
        get { lock (this.gate) { return this.lastError; } }
    }

    public int ConsecutiveFailures
    {
        get { lock (this.gate) { return this.consecutiveFailures; } }
    }

    /// <summary>
    /// The wait before the next poll: the interval (never below 15 s) while healthy; doubling per consecutive
    /// failure up to 10 minutes; straight to 10 minutes for errors retrying can't fix (bad token, not a member),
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

    /// <summary>The wait before the background's next poll. A failed one is retried as soon as without live updates.</summary>
    public static TimeSpan ComputeDelay(PollTarget target, int consecutiveFailures, bool permanentError)
    {
        var interval = target.Live && consecutiveFailures == 0 && target.Interval < LiveInterval ? LiveInterval : target.Interval;
        if (target.Listing?.State == ListingState.Up && interval > LiveInterval)
        {
            interval = LiveInterval;
        }

        return ComputeDelay(interval, consecutiveFailures, permanentError);
    }

    public void Start()
    {
        lock (this.gate)
        {
            this.loop ??= Task.Run(() => this.RunAsync(this.cts.Token));
        }
    }

    /// <summary>Poll as soon as possible (settings changed, manual refresh, a conflict to resolve), background polling or not.</summary>
    public void Poke()
    {
        lock (this.gate)
        {
            this.consecutiveFailures = 0;
            this.lastError = null;
            this.pollRequested = true;
            this.WakeLocked();
        }
    }

    /// <summary>Read the target again: poll now if it polls in the background, once more if one is under way; otherwise drop the next one.</summary>
    public void Reschedule()
    {
        lock (this.gate)
        {
            this.WakeLocked();
        }
    }

    private void WakeLocked()
    {
        if (!this.disposed && this.wake.CurrentCount == 0)
        {
            this.wake.Release();
        }
    }

    /// <summary>The recruitment picked to be polled, or null for the one that starts first.</summary>
    public Guid? Selected
    {
        get { lock (this.gate) { return this.selected; } }
    }

    /// <summary>
    /// Polls that recruitment from now on, or the one that starts first (null), starting now. The outcome of a poll
    /// already under way is dropped. Once the picked one isn't open any more, it's back to the one that starts first.
    /// </summary>
    public void Select(Guid? id)
    {
        lock (this.gate)
        {
            this.selected = id;
            this.selection++;
            this.etag = null;
        }

        this.Poke();
    }

    /// <summary>Picks a recruitment the caller just got (it opened or joined it), without asking for it again.</summary>
    public void Follow(RecruitmentWithETag fresh)
    {
        lock (this.gate)
        {
            this.selected = fresh.Recruitment.Id;
            this.selection++;
        }

        this.Seed(fresh);
    }

    /// <summary>
    /// Records a recruitment the caller got some other way (an accept/decline response) so the next poll sends its
    /// ETag instead of downloading the same revision again.
    /// </summary>
    public void Seed(RecruitmentWithETag fresh)
    {
        lock (this.gate)
        {
            this.etag = fresh.ETag;
            this.recruitmentId = fresh.Recruitment.Id;
            this.hasResult = true;
            this.lastSuccessAt = DateTimeOffset.UtcNow;
        }
    }

    /// <summary>Records that the caller learnt there's no open recruitment (it closed it), as a 204 would.</summary>
    public void SeedNoneOpen()
    {
        lock (this.gate)
        {
            this.etag = null;
            this.recruitmentId = null;
            this.selected = null;
            this.selection++;
            this.hasResult = true;
            this.lastSuccessAt = DateTimeOffset.UtcNow;
        }
    }

    /// <summary>Forget the cached ETag, so the next poll fetches the full recruitment.</summary>
    public void ForgetETag()
    {
        lock (this.gate)
        {
            this.etag = null;
        }
    }

    /// <summary>Forget everything (the token or URL changed: it may be another leader now).</summary>
    public void Reset()
    {
        lock (this.gate)
        {
            this.etag = null;
            this.hasResult = false;
            this.recruitmentId = null;
            this.selected = null;
            this.selection++;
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
        lock (this.gate)
        {
            this.disposed = true;
            this.wake.Dispose();
        }
    }

    /// <summary>One poll, or null when there's nothing to poll or another recruitment was picked meanwhile. Public so tests can drive it without the loop.</summary>
    public async Task<PollUpdate?> PollOnceAsync(CancellationToken cancellationToken)
    {
        var target = this.targetProvider();
        if (target == null || !target.Connection.IsComplete)
        {
            return null;
        }

        string? sentETag;
        Guid? asked;
        int askedSelection;
        lock (this.gate)
        {
            sentETag = this.etag;
            asked = this.selected;
            askedSelection = this.selection;
        }

        PollUpdate update;
        try
        {
            // Named when there's a listing to tell of, so that the one that starts first isn't taken for the party's.
            var named = asked ?? target.Listing?.RecruitmentId;
            var listing = target.Listing is { } report && report.RecruitmentId == named ? report.State : (ListingState?)null;
            var result = await this.client.GetRecruitmentAsync(target.Connection, named, sentETag, cancellationToken, listing).ConfigureAwait(false);
            var pickedIsGone = named != null && result.Kind == RecruitmentFetchKind.NoneOpen;
            if (pickedIsGone && this.fallsBack)
            {
                result = await this.client.GetRecruitmentAsync(target.Connection, null, null, cancellationToken).ConfigureAwait(false);
            }

            lock (this.gate)
            {
                if (this.selection != askedSelection)
                {
                    return null;
                }

                if (pickedIsGone)
                {
                    this.selected = null;
                }

                var previousId = this.recruitmentId;
                var hadResult = this.hasResult;
                switch (result.Kind)
                {
                    case RecruitmentFetchKind.Fresh:
                        this.etag = result.Fresh!.ETag;
                        this.recruitmentId = result.Fresh.Recruitment.Id;
                        break;
                    case RecruitmentFetchKind.NoneOpen:
                        this.etag = null;
                        this.recruitmentId = null;
                        break;
                    case RecruitmentFetchKind.NotModified:
                        // Same recruitment, same revision: nothing to record.
                        break;
                }

                this.hasResult = true;
                this.consecutiveFailures = 0;
                this.lastError = null;
                this.lastSuccessAt = DateTimeOffset.UtcNow;

                update = new PollUpdate(
                    result.Fresh,
                    result.Kind == RecruitmentFetchKind.NotModified,
                    result.Kind == RecruitmentFetchKind.NoneOpen,
                    null,
                    hadResult && previousId != this.recruitmentId);
            }
        }
        catch (PfSearchApiException e)
        {
            lock (this.gate)
            {
                if (this.selection != askedSelection)
                {
                    return null;
                }

                this.consecutiveFailures++;
                this.lastError = e;
            }

            update = new PollUpdate(null, false, false, e, false);
        }

        this.OnUpdated?.Invoke(update);
        return update;
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TimeSpan delay;
            DateTimeOffset? next = null;
            try
            {
                var target = this.targetProvider();
                bool requested;
                lock (this.gate)
                {
                    requested = this.pollRequested;
                    this.pollRequested = false;
                    this.answering = requested;
                }

                var update = target != null && (target.Background || requested)
                    ? await this.PollOnceAsync(cancellationToken).ConfigureAwait(false)
                    : null;
                if (update == null || target == null || !target.Background)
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

                    delay = ComputeDelay(target, failures, update.Error?.IsPermanent == true);
                    next = DateTimeOffset.UtcNow + delay;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                // A bug in an OnUpdated handler must not kill the loop.
                lock (this.gate)
                {
                    this.consecutiveFailures++;
                    this.lastError = new PfSearchApiException(PfSearchErrorKind.InvalidResponse, $"Internal error while polling: {e.Message}", inner: e);
                }

                delay = MaximumBackoff;
                next = DateTimeOffset.UtcNow + delay;
            }

            lock (this.gate)
            {
                this.nextPollAt = next;
                this.answering = false;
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
