using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Networking.Http;
using Dalamud.Plugin.Services;
using Tenebris.Core.Api;
using Tenebris.Core.Model;

namespace Tenebris.Services;

internal enum RecruitmentState
{
    /// <summary>Not configured, or no successful poll yet.</summary>
    Unknown,

    /// <summary>tenebris said 204: the leader has no open recruitment.</summary>
    NoneOpen,

    Open,
}

/// <summary>Where opening a recruitment from the listing stands.</summary>
/// <param name="Violations">On a 422: what tenebris didn't take, in body order.</param>
internal sealed record CreateStatus(bool Busy, bool Succeeded, string? Error, IReadOnlyList<Violation> Violations)
{
    public static CreateStatus Idle { get; } = new(false, false, null, []);
}

/// <summary>Everything the window shows about tenebris, captured at one moment.</summary>
internal sealed record SessionSnapshot(
    Me? Me,
    string? MeError,
    bool MeBusy,
    RecruitmentState State,
    Recruitment? Recruitment,
    string? Error,
    DateTimeOffset? LastPollAt,
    DateTimeOffset? NextPollAt,
    IReadOnlySet<int> BusyRegistrations,
    string? ActionError,
    CreateStatus Create,
    CreateStatus Sync);

/// <summary>
/// The plugin's connection to tenebris: the API client, the background poll of the leader's open recruitment, and
/// the leader's accept/decline actions. HTTP only; nothing here touches the game.
/// </summary>
internal sealed class TenebrisSession : IDisposable
{
    private readonly Configuration config;
    private readonly IPluginLog log;
    private readonly NotificationService notifications;
    private readonly HappyEyeballsCallback happyEyeballs = new(null, 75);
    private readonly TenebrisApiClient api;
    private readonly RecruitmentPoller poller;
    private readonly CancellationTokenSource cts = new();
    private readonly object gate = new();
    private readonly HashSet<int> busyRegistrations = [];

    private Me? me;
    private string? meError;
    private bool meBusy;
    private RecruitmentState state = RecruitmentState.Unknown;
    private Recruitment? recruitment;
    private string? error;
    private string? actionError;
    private CreateStatus create = CreateStatus.Idle;
    private CreateStatus sync = CreateStatus.Idle;

    // A recruitment just opened from, or synced to, the live listing: the listing already matches it.
    private int? listingMatchesRecruitmentId;

    // Pending registrations already seen in the open recruitment, so only new ones notify.
    private int knownPendingRecruitmentId;
    private HashSet<int>? knownPending;

    public TenebrisSession(Configuration config, IPluginLog log, NotificationService notifications, string version)
    {
        this.config = config;
        this.log = log;
        this.notifications = notifications;

        var handler = new SocketsHttpHandler
        {
            // Dalamud's IPv4/IPv6 racing connect, as recommended for plugin HTTP clients.
            ConnectCallback = this.happyEyeballs.ConnectCallback,
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        this.api = new TenebrisApiClient(handler, $"Tenebris-Dalamud/{version}");
        this.poller = new RecruitmentPoller(this.api, this.GetPollTarget);
        this.poller.Updated += this.OnPollUpdated;
        this.poller.Start();
    }

    public SessionSnapshot GetSnapshot()
    {
        lock (this.gate)
        {
            return new SessionSnapshot(
                this.me, this.meError, this.meBusy,
                this.state, this.recruitment, this.error,
                this.poller.LastSuccessAt, this.poller.NextPollAt,
                this.busyRegistrations.ToHashSet(), this.actionError, this.create, this.sync);
        }
    }

    /// <summary>What tenebris last said about the leader's open recruitment.</summary>
    public (RecruitmentState State, Recruitment? Recruitment) GetRecruitment()
    {
        lock (this.gate)
        {
            return (this.state, this.recruitment);
        }
    }

    public void Dispose()
    {
        this.cts.Cancel();
        this.poller.Updated -= this.OnPollUpdated;
        this.poller.Dispose();
        this.api.Dispose();
        this.happyEyeballs.Dispose();
        this.cts.Dispose();
    }

    /// <summary>Call after the URL, token or poll interval changed: it may be another tenebris or another leader now.</summary>
    public void OnSettingsChanged()
    {
        lock (this.gate)
        {
            this.meError = null;
            this.error = null;
            this.actionError = null;
            this.state = RecruitmentState.Unknown;
            this.recruitment = null;
            this.knownPending = null;
        }

        this.poller.Reset();
        this.poller.Poke();
    }

    public void RefreshNow() => this.poller.Poke();

    /// <summary>Loads the token owner's characters if they aren't yet (the draft needs them to pick the leader's).</summary>
    public void EnsureMe()
    {
        lock (this.gate)
        {
            if (this.me != null || this.meBusy)
            {
                return;
            }
        }

        this.TestConnection();
    }

    /// <summary>
    /// The id of a recruitment just opened from the live listing or synced to it, once: the listing already matches
    /// it, so the framework thread can record it as applied.
    /// </summary>
    public int? TakeListingMatch()
    {
        lock (this.gate)
        {
            var id = this.listingMatchesRecruitmentId;
            this.listingMatchesRecruitmentId = null;
            return id;
        }
    }

    public void ResetSyncStatus()
    {
        lock (this.gate)
        {
            if (!this.sync.Busy)
            {
                this.sync = CreateStatus.Idle;
            }
        }
    }

    public void ResetCreateStatus()
    {
        lock (this.gate)
        {
            if (!this.create.Busy)
            {
                this.create = CreateStatus.Idle;
            }
        }
    }

    /// <summary>
    /// <c>POST /api/plugin/recruitments</c>, only ever from the preview window's "Open recruitment" button. On 201 the
    /// new recruitment is followed straight away (the poller is seeded with it and its ETag).
    /// </summary>
    public void CreateRecruitment(CreateRecruitmentRequest request)
    {
        lock (this.gate)
        {
            if (this.create.Busy)
            {
                return;
            }

            this.create = new CreateStatus(true, false, null, []);
        }

        var connection = this.config.GetConnection();
        _ = Task.Run(async () =>
        {
            try
            {
                var result = await this.api.CreateRecruitmentAsync(connection, request, this.cts.Token).ConfigureAwait(false);
                this.poller.Seed(result);
                lock (this.gate)
                {
                    this.SetRecruitment(result.Recruitment, notify: false);
                    this.error = null;
                    this.create = new CreateStatus(false, true, null, []);
                    this.listingMatchesRecruitmentId = result.Recruitment.Id;
                }

                this.log.Information($"Opened recruitment #{result.Recruitment.Id} \"{result.Recruitment.Title}\" from the listing.");
            }
            catch (TenebrisApiException e)
            {
                var message = e.Kind switch
                {
                    TenebrisErrorKind.Conflict => "You already lead or co-lead an open recruitment on tenebris. Showing it now.",
                    TenebrisErrorKind.Invalid when e.Violations.Count > 0 => "tenebris didn't take it:",
                    _ => e.Message,
                };
                lock (this.gate)
                {
                    this.create = new CreateStatus(false, false, message, e.Violations);
                }

                if (e.Kind == TenebrisErrorKind.Conflict)
                {
                    this.poller.ForgetETag();
                    this.poller.Poke();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e)
            {
                if (!this.cts.IsCancellationRequested)
                {
                    this.log.Error(e, "Opening a recruitment failed unexpectedly");
                    lock (this.gate)
                    {
                        this.create = new CreateStatus(false, false, $"Unexpected error: {e.Message}", []);
                    }
                }
            }
            finally
            {
                lock (this.gate)
                {
                    if (this.create.Busy)
                    {
                        this.create = this.create with { Busy = false };
                    }
                }
            }
        });
    }

    public void TestConnection()
    {
        lock (this.gate)
        {
            if (this.meBusy)
            {
                return;
            }

            this.meBusy = true;
            this.meError = null;
        }

        var connection = this.config.GetConnection();
        _ = Task.Run(async () =>
        {
            try
            {
                var result = await this.api.GetMeAsync(connection, this.cts.Token).ConfigureAwait(false);
                lock (this.gate)
                {
                    this.me = result;
                }
            }
            catch (TenebrisApiException e)
            {
                lock (this.gate)
                {
                    this.me = null;
                    this.meError = e.Message;
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e)
            {
                // Unloading mid-request, or a bug; never let a fire-and-forget task go unobserved.
                if (!this.cts.IsCancellationRequested)
                {
                    this.log.Error(e, "tenebris request failed unexpectedly");
                }
            }
            finally
            {
                lock (this.gate)
                {
                    this.meBusy = false;
                }
            }
        });
    }

    /// <summary>
    /// <c>POST /api/plugin/recruitment/sync</c>, only ever on the leader's click or <c>/tenebris sync</c>. On 200 the
    /// result is followed straight away (poller seeded) and the listing recorded as matching it.
    /// </summary>
    /// <param name="onDone">Called (on a thread-pool thread) with a one-line outcome, for the chat command.</param>
    public void Sync(SyncRequest request, Action<string, bool>? onDone = null)
    {
        lock (this.gate)
        {
            if (this.sync.Busy)
            {
                return;
            }

            this.sync = new CreateStatus(true, false, null, []);
        }

        var connection = this.config.GetConnection();
        _ = Task.Run(async () =>
        {
            string outcome;
            var ok = false;
            try
            {
                var result = await this.api.SyncRecruitmentAsync(connection, request, this.cts.Token).ConfigureAwait(false);
                if (result.Fresh is { } fresh)
                {
                    this.poller.Seed(fresh);
                    lock (this.gate)
                    {
                        this.SetRecruitment(fresh.Recruitment, notify: false);
                        this.error = null;
                        this.listingMatchesRecruitmentId = fresh.Recruitment.Id;
                        this.sync = new CreateStatus(false, true, null, []);
                    }

                    var open = fresh.Recruitment.Slots.Count(s => !s.IsTaken);
                    outcome = $"tenebris now matches the game: {fresh.Recruitment.Slots.Count} slot(s), {open} open.";
                    ok = true;
                }
                else
                {
                    lock (this.gate)
                    {
                        this.state = RecruitmentState.NoneOpen;
                        this.recruitment = null;
                        this.knownPending = null;
                        this.sync = new CreateStatus(false, false, "You have no open recruitment on tenebris to update.", []);
                    }

                    outcome = "You have no open recruitment on tenebris to update.";
                }
            }
            catch (TenebrisApiException e)
            {
                outcome = e.Kind switch
                {
                    TenebrisErrorKind.Conflict => "The recruitment changed on tenebris at the same moment. Fetched it again; check, then update again.",
                    TenebrisErrorKind.Invalid when e.Violations.Count > 0 => "tenebris didn't take it:",
                    _ => e.Message,
                };
                lock (this.gate)
                {
                    this.sync = new CreateStatus(false, false, outcome, e.Violations);
                }

                if (e.Violations.Count > 0)
                {
                    outcome += " " + string.Join(" ", e.Violations.Select(v => $"{v.Path}: {v.Message}"));
                }

                if (e.Kind is TenebrisErrorKind.Conflict or TenebrisErrorKind.Forbidden)
                {
                    this.poller.ForgetETag();
                    this.poller.Poke();
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e)
            {
                if (this.cts.IsCancellationRequested)
                {
                    return;
                }

                this.log.Error(e, "Syncing the recruitment failed unexpectedly");
                outcome = $"Unexpected error: {e.Message}";
                lock (this.gate)
                {
                    this.sync = new CreateStatus(false, false, outcome, []);
                }
            }

            this.log.Information("[Sync] " + outcome);
            onDone?.Invoke(outcome, ok);
        });
    }

    /// <param name="position">The open slot for a registration waiting without one; null otherwise (no body is sent).</param>
    public void Accept(Registration registration, int? position = null) => this.Decide(registration, accept: true, position);

    public void Decline(Registration registration) => this.Decide(registration, accept: false);

    private void Decide(Registration registration, bool accept, int? position = null)
    {
        lock (this.gate)
        {
            if (!this.busyRegistrations.Add(registration.Id))
            {
                return;
            }

            this.actionError = null;
        }

        var connection = this.config.GetConnection();
        _ = Task.Run(async () =>
        {
            try
            {
                var result = accept
                    ? await this.api.AcceptRegistrationAsync(connection, registration.Id, position, this.cts.Token).ConfigureAwait(false)
                    : await this.api.DeclineRegistrationAsync(connection, registration.Id, this.cts.Token).ConfigureAwait(false);
                this.poller.Seed(result);
                lock (this.gate)
                {
                    this.SetRecruitment(result.Recruitment, notify: false);
                }

                this.log.Information($"{(accept ? "Accepted" : "Declined")} registration {registration.Id} ({registration.Character.NameWithWorld}).");
            }
            catch (TenebrisApiException e)
            {
                lock (this.gate)
                {
                    // 403 on a recruitment we were following: most likely removed as a co-leader (or no longer a member).
                    var message = e.Kind == TenebrisErrorKind.Forbidden && this.recruitment?.IsCoLeader == true
                        ? "tenebris says you can't act on this recruitment any more: you were probably removed as a co-leader. Checking…"
                        : e.Message;
                    this.actionError = $"{(accept ? "Accept" : "Decline")} failed for {registration.Character.NameWithWorld}: {message}";
                }

                // 409: the registration or recruitment changed under us, or the recruitment closed (expiry included).
                // 404: the registration is gone. 403: we may not lead or co-lead it any more (the poll then answers
                // 204, which resets the recorded listing state). Either way our copy is stale: fetch the current state.
                if (e.Kind is TenebrisErrorKind.Conflict or TenebrisErrorKind.NotFound or TenebrisErrorKind.Forbidden)
                {
                    this.poller.ForgetETag();
                    this.poller.Poke();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e)
            {
                if (!this.cts.IsCancellationRequested)
                {
                    this.log.Error(e, "tenebris request failed unexpectedly");
                }
            }
            finally
            {
                lock (this.gate)
                {
                    this.busyRegistrations.Remove(registration.Id);
                }
            }
        });
    }

    private PollTarget? GetPollTarget()
    {
        var connection = this.config.GetConnection();
        return connection.IsComplete
            ? new PollTarget(connection, TimeSpan.FromSeconds(this.config.GetPollIntervalSeconds()))
            : null;
    }

    private void OnPollUpdated(PollUpdate update)
    {
        if (update.RecruitmentChanged)
        {
            this.log.Information(update.NoneOpen
                ? "The open recruitment went away (closed, or expired)."
                : $"Open recruitment is now #{update.Fresh?.Recruitment.Id}.");
        }

        lock (this.gate)
        {
            if (update.Error != null)
            {
                this.error = update.Error.Message;
                return;
            }

            this.error = null;
            if (update.NoneOpen)
            {
                this.state = RecruitmentState.NoneOpen;
                this.recruitment = null;
                this.knownPending = null;
                this.knownPendingRecruitmentId = 0;
            }
            else if (update.Fresh != null)
            {
                this.SetRecruitment(update.Fresh.Recruitment, notify: true);
            }
        }
    }

    /// <summary>Caller holds the lock.</summary>
    private void SetRecruitment(Recruitment fresh, bool notify)
    {
        this.state = RecruitmentState.Open;
        this.recruitment = fresh;

        // Notify about pending registrations not seen before in this recruitment; never on its first fetch.
        var pending = fresh.Registrations.Where(r => r.IsPending).ToList();
        if (notify && this.knownPending != null && this.knownPendingRecruitmentId == fresh.Id)
        {
            foreach (var registration in pending.Where(r => !this.knownPending.Contains(r.Id)))
            {
                this.notifications.Enqueue(
                    "New registration",
                    registration.Position is { } wanted
                        ? $"{registration.Character.NameWithWorld} wants slot {wanted + 1} as {registration.Job} in \"{fresh.Title}\"."
                        : $"{registration.Character.NameWithWorld} is waiting without a slot as {registration.Job} in \"{fresh.Title}\".",
                    NotificationType.Info);
            }
        }

        this.knownPending = pending.Select(r => r.Id).ToHashSet();
        this.knownPendingRecruitmentId = fresh.Id;
    }
}
