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

/// <summary>Everything the window shows about tenebris, captured at one moment.</summary>
internal sealed record SessionSnapshot(
    Me? Me,
    string? MeError,
    bool MeBusy,
    IReadOnlyList<RunSummary>? Runs,
    string? RunsError,
    bool RunsBusy,
    Run? Run,
    string? RunError,
    DateTimeOffset? LastPollAt,
    DateTimeOffset? NextPollAt,
    IReadOnlySet<int> BusyRegistrations,
    string? ActionError);

/// <summary>
/// The plugin's connection to tenebris: the API client, the background poll of the selected run, and the leader's
/// accept/decline actions. HTTP only; nothing here touches the game.
/// </summary>
internal sealed class TenebrisSession : IDisposable
{
    private readonly Configuration config;
    private readonly IPluginLog log;
    private readonly NotificationService notifications;
    private readonly HappyEyeballsCallback happyEyeballs = new(null, 75);
    private readonly TenebrisApiClient api;
    private readonly RunPoller poller;
    private readonly CancellationTokenSource cts = new();
    private readonly object gate = new();

    private Me? me;
    private string? meError;
    private bool meBusy;
    private IReadOnlyList<RunSummary>? runs;
    private string? runsError;
    private bool runsBusy;
    private Run? run;
    private string? runError;
    private readonly HashSet<int> busyRegistrations = [];
    private string? actionError;

    // Pending registrations already seen for the selected run, so only new ones notify.
    private int knownPendingRunId;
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
        this.poller = new RunPoller(this.api, this.GetPollTarget);
        this.poller.Updated += this.OnPollUpdated;
        this.poller.Start();
    }

    public SessionSnapshot GetSnapshot()
    {
        lock (this.gate)
        {
            return new SessionSnapshot(
                this.me, this.meError, this.meBusy,
                this.runs, this.runsError, this.runsBusy,
                this.run, this.runError ?? this.poller.LastError?.Message,
                this.poller.LastSuccessAt, this.poller.NextPollAt,
                this.busyRegistrations.ToHashSet(), this.actionError);
        }
    }

    /// <summary>The selected run as last fetched, or null.</summary>
    public Run? CurrentRun
    {
        get { lock (this.gate) { return this.run; } }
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

    /// <summary>Call after the URL, token or poll interval changed.</summary>
    public void OnSettingsChanged()
    {
        lock (this.gate)
        {
            this.meError = null;
            this.runsError = null;
            this.runError = null;
        }

        this.poller.ForgetETag();
        this.poller.Poke();
    }

    public void SelectRun(int? runId)
    {
        this.config.SelectedRunId = runId;
        lock (this.gate)
        {
            this.run = null;
            this.runError = null;
            this.actionError = null;
            this.knownPending = null;
            this.knownPendingRunId = 0;
        }

        this.poller.ForgetETag();
        this.poller.Poke();
    }

    public void RefreshNow() => this.poller.Poke();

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

    public void RefreshRuns()
    {
        lock (this.gate)
        {
            if (this.runsBusy)
            {
                return;
            }

            this.runsBusy = true;
            this.runsError = null;
        }

        var connection = this.config.GetConnection();
        _ = Task.Run(async () =>
        {
            try
            {
                var result = await this.api.GetRunsAsync(connection, this.cts.Token).ConfigureAwait(false);
                lock (this.gate)
                {
                    this.runs = result;
                }
            }
            catch (TenebrisApiException e)
            {
                lock (this.gate)
                {
                    this.runsError = e.Message;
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
                    this.runsBusy = false;
                }
            }
        });
    }

    public void Accept(Registration registration) => this.Decide(registration, accept: true);

    public void Decline(Registration registration) => this.Decide(registration, accept: false);

    private void Decide(Registration registration, bool accept)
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
                    ? await this.api.AcceptRegistrationAsync(connection, registration.Id, this.cts.Token).ConfigureAwait(false)
                    : await this.api.DeclineRegistrationAsync(connection, registration.Id, this.cts.Token).ConfigureAwait(false);
                this.poller.Seed(result.Run.Id, result.ETag);
                lock (this.gate)
                {
                    if (this.config.SelectedRunId == result.Run.Id)
                    {
                        this.run = result.Run;
                        this.runError = null;
                        this.RememberPending(result.Run, notify: false);
                    }
                }

                this.log.Information($"{(accept ? "Accepted" : "Declined")} registration {registration.Id} ({registration.Character.NameWithWorld}).");
            }
            catch (TenebrisApiException e)
            {
                lock (this.gate)
                {
                    this.actionError = $"{(accept ? "Accept" : "Decline")} failed for {registration.Character.NameWithWorld}: {e.Message}";
                }

                // A conflict means our copy is stale: fetch the current run.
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
                    this.busyRegistrations.Remove(registration.Id);
                }
            }
        });
    }

    private PollTarget? GetPollTarget()
    {
        if (this.config.SelectedRunId is not { } runId)
        {
            return null;
        }

        var connection = this.config.GetConnection();
        return connection.IsComplete
            ? new PollTarget(connection, runId, TimeSpan.FromSeconds(this.config.GetPollIntervalSeconds()))
            : null;
    }

    private void OnPollUpdated(PollUpdate update)
    {
        lock (this.gate)
        {
            if (this.config.SelectedRunId != update.RunId)
            {
                return;
            }

            if (update.Error != null)
            {
                this.runError = update.Error.Message;
                return;
            }

            this.runError = null;
            if (update.Fresh != null)
            {
                this.run = update.Fresh.Run;
                this.RememberPending(update.Fresh.Run, notify: true);
            }
        }
    }

    /// <summary>Tracks pending registration ids; notifies about ones not seen before (never on the first fetch).</summary>
    private void RememberPending(Run fresh, bool notify)
    {
        var pending = fresh.Registrations.Where(r => r.IsPending).ToList();
        var ids = pending.Select(r => r.Id).ToHashSet();
        if (this.knownPending != null && this.knownPendingRunId == fresh.Id && notify)
        {
            foreach (var registration in pending.Where(r => !this.knownPending.Contains(r.Id)))
            {
                this.notifications.Enqueue(
                    "New registration",
                    $"{registration.Character.NameWithWorld} wants slot {registration.Position + 1} as {registration.Job} in \"{fresh.Title}\".",
                    NotificationType.Info);
            }
        }

        this.knownPending = ids;
        this.knownPendingRunId = fresh.Id;
    }
}
