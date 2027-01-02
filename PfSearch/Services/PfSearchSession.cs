using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Networking.Http;
using Dalamud.Plugin.Services;
using PfSearch.Core.Api;
using PfSearch.Core.Browsing;
using PfSearch.Core.Model;
using PfSearch.Core.Reconciliation;

namespace PfSearch.Services;

internal enum RecruitmentState
{
    /// <summary>Not configured, or no successful poll yet.</summary>
    Unknown,

    /// <summary>pfsear.ch said 204: the leader has no open recruitment.</summary>
    NoneOpen,

    Open,
}

/// <summary>Where opening a recruitment from the listing stands.</summary>
/// <param name="Violations">On a 422: what pfsear.ch didn't take, in body order.</param>
/// <param name="RecruitmentId">The one opened.</param>
internal sealed record CreateStatus(bool Busy, bool Succeeded, string? Error, IReadOnlyList<Violation> Violations, Guid? RecruitmentId = null)
{
    public static CreateStatus Idle { get; } = new(false, false, null, []);
}

/// <summary>Where a password change or a call-in stands: running, or its outcome (Failed: an error, or the cooldown).</summary>
internal sealed record ActionStatus(bool Busy, string? Message, bool Failed)
{
    public static ActionStatus Idle { get; } = new(false, null, false);
}

/// <summary>Where looking up the open recruitments for the party's listing stands, for the listing it was asked about.</summary>
internal sealed record ListingLookup(CharacterName? Owner, ulong? ListingId, bool Busy, ListingRecruitments? Found, string? Error)
{
    public static ListingLookup Idle { get; } = new(null, null, false, null, null);
}

/// <summary>Where loading the saved parties stands: null <see cref="Parties"/> until they've loaded once.</summary>
internal sealed record PartiesStatus(bool Busy, IReadOnlyList<SavedParty>? Parties, string? Error)
{
    public static PartiesStatus Idle { get; } = new(false, null, null);

    /// <summary>The parties with someone in them: the ones to hold seats for or set the listing up with.</summary>
    public IReadOnlyList<SavedParty>? Usable => this.Parties?.Where(p => p.Members.Count > 0).ToList();
}

/// <summary>A new invite link, shown until the Saved parties window lets it go: pfsear.ch shows it this once.</summary>
internal sealed record NewInviteLink(int PartyId, string Url, string Role);

/// <summary>
/// Where the Saved parties window's changes stand: one at a time (<see cref="Busy"/> names it), what the last one did
/// or why it failed, and the invite links of the party whose sharing is open.
/// </summary>
internal sealed record PartyManagementStatus(
    string? Busy,
    string? Done,
    string? Error,
    int? InvitesFor,
    bool InvitesBusy,
    IReadOnlyList<SavedPartyInvite>? Invites,
    string? InvitesError,
    NewInviteLink? NewInvite)
{
    public static PartyManagementStatus Idle { get; } = new(null, null, null, null, false, null, null, null);
}

/// <summary>Where joining a recruitment found for the listing as a co-leader stands.</summary>
internal sealed record JoinStatus(Guid? RecruitmentId, bool Busy, bool Succeeded, string? Error)
{
    public static JoinStatus Idle { get; } = new(null, false, false, null);
}

/// <summary>Where starting a planned recruitment with the party stands.</summary>
internal sealed record StartStatus(Guid? RecruitmentId, bool Busy, string? Error)
{
    public static StartStatus Idle { get; } = new(null, false, null);

    public string? ErrorFor(Guid id) => this.RecruitmentId == id ? this.Error : null;
}

/// <summary>Everything the window shows about pfsear.ch, captured at one moment.</summary>
/// <param name="Live">Changes are heard of as they happen.</param>
/// <param name="Refreshing">A check somebody asked for is under way.</param>
/// <param name="Deciding">The registrations being answered: true for accepting, false for declining.</param>
internal sealed record SessionSnapshot(
    Me? Me,
    string? MeError,
    bool MeBusy,
    RecruitmentState State,
    Recruitment? Recruitment,
    IReadOnlyList<LedRecruitment> Recruitments,
    IReadOnlyList<ReopenableRecruitment> Reopenable,
    string? Error,
    DateTimeOffset? LastPollAt,
    DateTimeOffset? NextPollAt,
    bool Live,
    bool Refreshing,
    IReadOnlyDictionary<int, bool> Deciding,
    string? ActionError,
    CreateStatus Create,
    CreateStatus Sync,
    ActionStatus Password,
    ActionStatus Audience,
    ActionStatus Asking,
    ActionStatus CallIn,
    ActionStatus Labels,
    ActionStatus Job,
    ActionStatus Held,
    ActionStatus Slots,
    ActionStatus Close,
    ActionStatus Reopen,
    StartStatus Start,
    bool TokenRejected,
    ListingLookup Lookup,
    JoinStatus Join,
    PartiesStatus Parties,
    PartyManagementStatus PartyManagement)
{
    /// <summary>Something is being sent about the recruitment shown.</summary>
    public bool Acting => this.Deciding.Count > 0 || this.Sync.Busy || this.Password.Busy || this.Audience.Busy || this.Asking.Busy || this.CallIn.Busy || this.Labels.Busy
                          || this.Job.Busy || this.Held.Busy || this.Slots.Busy || this.Close.Busy || this.Start.Busy;
}

/// <summary>
/// The plugin's connection to pfsear.ch: the API client, the poll of the leader's open recruitment (in the background,
/// with live updates, only while <see cref="Configuration.BackgroundChecks"/> is on), and the leader's actions. HTTP only; nothing here
/// touches the game.
/// </summary>
internal sealed class PfSearchSession : IDisposable
{
    private const string NotOpen = "That recruitment isn't open on pfsear.ch any more.";

    private readonly Configuration config;
    private readonly IPluginLog log;
    private readonly NotificationService notifications;
    private readonly HappyEyeballsCallback happyEyeballs = new(null, 75);
    private readonly PfSearchApiClient api;
    // For a recruitment picked in the window: the session of the party's own, which has everything not about one recruitment.
    private readonly PfSearchSession? party;
    private readonly RecruitmentPoller poller;
    // The party's session has it, for both: it's about all of the token owner's recruitments.
    private readonly LiveUpdates? live;
    private readonly CancellationTokenSource cts = new();
    private readonly object gate = new();
    private readonly Dictionary<int, bool> deciding = [];

    private Me? me;
    private string? meError;
    private bool meBusy;
    private RecruitmentState state = RecruitmentState.Unknown;
    private Recruitment? recruitment;
    private IReadOnlyList<LedRecruitment> recruitments = [];
    private IReadOnlyList<ReopenableRecruitment> reopenable = [];
    private ActionStatus reopen = ActionStatus.Idle;
    private StartStatus start = StartStatus.Idle;
    // The recruitment the leader said their party is for, before its start or listing says so.
    private Guid? chosenForParty;
    private ListingReport? listing;
    // The last one told of at once, so that each change makes for one check.
    private ListingReport? checkedListing;
    private bool loggedIn;
    // The character logged in, or the last one that was.
    private CharacterName? character;
    private string? error;
    private string? actionError;
    private CreateStatus create = CreateStatus.Idle;
    private CreateStatus sync = CreateStatus.Idle;
    private ActionStatus password = ActionStatus.Idle;
    private ActionStatus audience = ActionStatus.Idle;
    private ActionStatus asking = ActionStatus.Idle;
    private ActionStatus callIn = ActionStatus.Idle;
    private ActionStatus labels = ActionStatus.Idle;
    private ActionStatus job = ActionStatus.Idle;
    private ActionStatus held = ActionStatus.Idle;
    private ActionStatus slots = ActionStatus.Idle;
    private ActionStatus close = ActionStatus.Idle;
    private ListingLookup lookup = ListingLookup.Idle;
    private JoinStatus join = JoinStatus.Idle;
    private PartiesStatus parties = PartiesStatus.Idle;
    private PartyManagementStatus partyManagement = PartyManagementStatus.Idle;

    // "Not them" answers to "is this who you held the slot for?", by recruitment and HeldIdentity.Key.
    private readonly HashSet<string> dismissedIdentities = [];
    private bool tokenRejected;

    // Pending registrations already seen in the open recruitment, so only new ones notify.
    private Guid knownPendingRecruitmentId;
    private HashSet<int>? knownPending;

    public PfSearchSession(Configuration config, IPluginLog log, NotificationService notifications, string version)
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
        var userAgent = $"PfSearchCompanion-Dalamud/{version}";
        this.api = new PfSearchApiClient(handler, userAgent);
        var liveHandler = new SocketsHttpHandler
        {
            ConnectCallback = this.happyEyeballs.ConnectCallback,
            AllowAutoRedirect = false,
            UseCookies = false,
        };
        this.live = new LiveUpdates(this.api, liveHandler, userAgent, this.GetLiveTarget, message => log.Debug(message));
        this.live.OnCheckDue += this.OnLiveCheckDue;
        this.poller = new RecruitmentPoller(this.api, this.GetPollTarget);
        this.poller.OnUpdated += this.OnPollUpdated;
        this.Picked = new PfSearchSession(this);
        this.poller.Start();
        this.live.Start();
    }

    private PfSearchSession(PfSearchSession party)
    {
        this.party = party;
        this.config = party.config;
        this.log = party.log;
        this.notifications = party.notifications;
        this.api = party.api;
        this.poller = new RecruitmentPoller(this.api, this.GetPollTarget, fallsBack: false);
        this.poller.OnUpdated += this.OnPollUpdated;
        this.poller.Start();
    }

    /// <summary>
    /// Another of the token owner's recruitments than the party's, picked to be shown in the main window. Null on itself.
    /// </summary>
    public PfSearchSession? Picked { get; }

    /// <summary>What the main window shows: the recruitment picked, else the party's.</summary>
    public PfSearchSession Shown => this.Picked is { poller.Selected: not null } picked ? picked : this;

    /// <summary>The client, for the services that keep their own state (<see cref="ListImportSession"/>).</summary>
    public PfSearchApiClient Api => this.api;

    public SessionSnapshot GetSnapshot()
    {
        var own = this.GetOwnSnapshot();
        return this.party?.GetOwnSnapshot() is not { } shared
            ? own
            : own with
            {
                Me = shared.Me,
                MeError = shared.MeError,
                MeBusy = shared.MeBusy,
                Recruitments = shared.Recruitments,
                Reopenable = shared.Reopenable,
                Reopen = shared.Reopen,
                Start = shared.Start,
                Create = shared.Create,
                Lookup = shared.Lookup,
                Join = shared.Join,
                Parties = shared.Parties,
                PartyManagement = shared.PartyManagement,
            };
    }

    private SessionSnapshot GetOwnSnapshot()
    {
        var isLive = this.IsLive();
        lock (this.gate)
        {
            return new SessionSnapshot(
                this.me, this.meError, this.meBusy,
                this.state, this.recruitment, this.recruitments, this.reopenable, this.error,
                this.poller.LastSuccessAt, this.poller.NextPollAt, isLive,
                this.poller.IsRefreshing, new Dictionary<int, bool>(this.deciding), this.actionError, this.create, this.sync, this.password, this.audience, this.asking, this.callIn, this.labels, this.job,
                this.held, this.slots, this.close, this.reopen, this.start, this.tokenRejected, this.lookup, this.join, this.parties, this.partyManagement);
        }
    }

    /// <summary>What pfsear.ch last said about the recruitment the party is for; none open when the leader only has others planned.</summary>
    public (RecruitmentState State, Recruitment? Recruitment) GetPartyRecruitment()
    {
        lock (this.gate)
        {
            return this.recruitment != null && !this.IsForParty(this.recruitment) ? (RecruitmentState.NoneOpen, null) : (this.state, this.recruitment);
        }
    }

    /// <summary>The recruitment is the party's: it's the one followed, and live.</summary>
    public bool IsForParty(Recruitment candidate)
    {
        lock (this.gate)
        {
            return this.IsFollowedForParty(candidate) && this.OtherCharacterOf(candidate) == null;
        }
    }

    /// <summary>Whether a character is logged in: the plugin doesn't check by itself while none is.</summary>
    public bool LoggedIn
    {
        get { lock (this.gate) { return this.party?.LoggedIn ?? this.loggedIn; } }
    }

    /// <summary>Who's logged in, about once a second. What the leader said their party is for doesn't go for another character.</summary>
    /// <param name="current">The character, or null while none is, or the game hasn't said who yet.</param>
    public void SetCharacter(bool isLoggedIn, CharacterName? current)
    {
        bool returned;
        lock (this.gate)
        {
            var known = isLoggedIn && current != null;
            returned = known && !this.loggedIn;
            this.loggedIn = known || (isLoggedIn && this.loggedIn);
            if (current != null && this.character?.IsSameAs(current) != true)
            {
                if (this.character != null)
                {
                    this.chosenForParty = null;
                }

                this.character = current;
            }
        }

        if (returned)
        {
            this.poller.Reschedule();
            this.Picked?.poller.Reschedule();
        }
    }

    /// <summary>
    /// The other of the player's characters the followed recruitment is for, and the one they're on; null when it's for
    /// this one. That character's slot in it keeps it from fitting this one's party.
    /// </summary>
    public (CharacterName Owner, CharacterName Current)? OtherCharacter(Recruitment candidate)
    {
        lock (this.gate)
        {
            return this.IsFollowedForParty(candidate) && this.OtherCharacterOf(candidate) is { } owner
                ? (owner, this.character!)
                : null;
        }
    }

    /// <summary>Caller holds the lock.</summary>
    private bool IsFollowedForParty(Recruitment candidate)
        => this.recruitment?.Id == candidate.Id && candidate.Live;

    /// <summary>Caller holds the lock.</summary>
    private CharacterName? OtherCharacterOf(Recruitment candidate)
        => this.loggedIn && this.character is { } self && PartyRecruitment.IsForAnotherCharacter(candidate, self, this.me?.Characters ?? [])
            ? candidate.Recruiter
            : null;

    public void Dispose()
    {
        if (this.live != null)
        {
            this.live.OnCheckDue -= this.OnLiveCheckDue;
            this.live.Dispose();
        }

        this.Picked?.Dispose();
        this.cts.Cancel();
        this.poller.OnUpdated -= this.OnPollUpdated;
        this.poller.Dispose();
        if (this.party == null)
        {
            this.api.Dispose();
        }

        this.happyEyeballs.Dispose();
        this.cts.Dispose();
    }

    /// <summary>Call after the URL, token or poll interval changed: it may be another pfsear.ch or another leader now.</summary>
    public void OnSettingsChanged()
    {
        lock (this.gate)
        {
            this.meError = null;
            this.error = null;
            this.actionError = null;
            this.tokenRejected = false;
            this.start = StartStatus.Idle;
            this.close = ActionStatus.Idle;
            this.held = ActionStatus.Idle;
            this.slots = ActionStatus.Idle;
            this.audience = ActionStatus.Idle;
            this.asking = ActionStatus.Idle;
            this.state = RecruitmentState.Unknown;
            this.recruitment = null;
            this.recruitments = [];
            this.reopenable = [];
            this.chosenForParty = null;
            this.knownPending = null;
        }

        this.poller.Reset();
        this.poller.Poke();
        this.Picked?.Unpick();
    }

    /// <summary>Call after connecting to pfsear.ch or disconnecting: nothing of whoever was connected before is kept.</summary>
    public void OnAccountChanged()
    {
        lock (this.gate)
        {
            this.me = null;
            this.parties = PartiesStatus.Idle;
            this.partyManagement = PartyManagementStatus.Idle;
        }

        this.OnSettingsChanged();
        if (this.config.GetConnection().IsComplete)
        {
            this.TestConnection();
            this.LoadParties();
        }
    }

    public void RefreshNow()
    {
        this.poller.Poke();
        this.party?.LoadRecruitments();
    }

    /// <summary>Shows one of the token owner's recruitments in the main window. The party's own stays the party's.</summary>
    public void PickRecruitment(Guid id)
    {
        bool isPartys;
        lock (this.gate)
        {
            isPartys = this.recruitment?.Id == id;
        }

        if (isPartys)
        {
            this.Picked?.Unpick();
        }
        else if (this.Picked?.poller.Selected != id)
        {
            this.Picked?.Switch(id);
        }
    }

    /// <summary>The main window is back to the party's recruitment.</summary>
    public void ShowPartys() => this.Picked?.Unpick();

    /// <summary>The leader says their party is for this live recruitment, out of several.</summary>
    public void UseForParty(Guid id)
    {
        bool switches;
        lock (this.gate)
        {
            this.chosenForParty = id;
            switches = this.recruitment?.Id != id;
        }

        if (switches)
        {
            this.Switch(id);
        }

        this.Picked?.Unpick();
    }

    /// <summary>Follows the recruitment the party's listing is for, when that's another than the one followed.</summary>
    /// <param name="listingId">The game's id of the party's listing, when known.</param>
    public void FollowParty(string? listingId)
    {
        Guid? wanted;
        lock (this.gate)
        {
            wanted = this.state == RecruitmentState.Open
                ? PartyRecruitment.Choose(this.recruitments, this.recruitment?.Id, this.chosenForParty, listingId)
                : null;
        }

        if (wanted is { } id && !this.GetOwnSnapshot().Acting)
        {
            this.Switch(id);
        }

        Guid? partys;
        lock (this.gate)
        {
            partys = this.recruitment?.Id;
        }

        if (partys != null && this.Picked?.poller.Selected == partys)
        {
            this.Picked.Unpick();
        }
    }

    /// <summary>What to say of the party's listing with each check, from now on. A change is told of at once while checking in the background.</summary>
    /// <param name="report">Null when there's nothing to tell.</param>
    public void ReportListing(ListingReport? report)
    {
        lock (this.gate)
        {
            this.listing = report;
            if (report == null || report == this.checkedListing)
            {
                return;
            }

            this.checkedListing = report;
        }

        this.poller.Reschedule();
    }

    private void Switch(Guid id)
    {
        lock (this.gate)
        {
            this.ForgetShown();
        }

        this.poller.Select(id);
    }

    private void Unpick()
    {
        lock (this.gate)
        {
            this.ForgetShown();
        }

        this.poller.Reset();
    }

    /// <summary>Shows no recruitment until the next check. Caller holds the lock.</summary>
    private void ForgetShown()
    {
        this.state = RecruitmentState.Unknown;
        this.recruitment = null;
        this.knownPending = null;
        this.error = null;
        this.actionError = null;
        this.sync = this.sync.Busy ? this.sync : CreateStatus.Idle;
        this.password = Settled(this.password);
        this.callIn = Settled(this.callIn);
        this.labels = Settled(this.labels);
        this.job = Settled(this.job);
        this.held = Settled(this.held);
        this.slots = Settled(this.slots);
        this.close = Settled(this.close);
    }

    private static ActionStatus Settled(ActionStatus status) => status.Busy ? status : ActionStatus.Idle;

    /// <summary>The recruitment isn't open any more: on to the next one the token owner has, or none.</summary>
    /// <returns>Whether there's a next one.</returns>
    private bool MoveOn(Guid gone)
    {
        bool others;
        lock (this.gate)
        {
            this.recruitments = this.recruitments.Where(r => r.Id != gone).ToList();
            others = this.recruitments.Count > 0;
            if (this.recruitment == null || this.recruitment.Id == gone)
            {
                this.state = others ? RecruitmentState.Unknown : RecruitmentState.NoneOpen;
                this.recruitment = null;
                this.knownPending = null;
                this.knownPendingRecruitmentId = Guid.Empty;
                this.error = null;
            }
        }

        this.poller.SeedNoneOpen();
        (this.party ?? this).LoadRecruitments();
        if (others)
        {
            this.poller.Poke();
        }

        return others;
    }

    /// <summary>Takes what pfsear.ch answered about the recruitment shown; not once another one is.</summary>
    private void TakeAnswer(RecruitmentWithETag fresh)
    {
        lock (this.gate)
        {
            if (this.recruitment?.Id != fresh.Recruitment.Id)
            {
                return;
            }

            this.SetRecruitment(fresh.Recruitment, notify: false);
            this.error = null;
            this.poller.Seed(fresh);
        }
    }

    /// <summary>Shows a recruitment the token owner just opened or joined.</summary>
    private void Follow(RecruitmentWithETag fresh)
    {
        // One for later leaves the party's own alone.
        if (this.Picked != null && !fresh.Recruitment.Live && this.GetPartyRecruitment().State == RecruitmentState.Open)
        {
            this.Picked.Take(fresh);
        }
        else
        {
            this.Take(fresh);
            this.Picked?.Unpick();
        }

        this.LoadRecruitments();
    }

    private void Take(RecruitmentWithETag fresh)
    {
        lock (this.gate)
        {
            this.ForgetShown();
            this.SetRecruitment(fresh.Recruitment, notify: false);
            this.poller.Follow(fresh);
        }
    }

    /// <summary><c>GET /api/plugin/recruitments</c>, after each check, for the ones there are to pick from.</summary>
    private void LoadRecruitments()
    {
        var connection = this.config.GetConnection();
        _ = Task.Run(async () =>
        {
            try
            {
                var led = await this.api.GetLedRecruitmentsAsync(connection, this.cts.Token).ConfigureAwait(false);
                lock (this.gate)
                {
                    if (connection == this.config.GetConnection())
                    {
                        this.recruitments = led.Recruitments;
                        this.reopenable = led.Reopenable;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e)
            {
                this.log.Warning(e, "Listing the open recruitments failed");
            }
        });
    }

    /// <summary>Call after <see cref="Configuration.BackgroundChecks"/> changed: on, check now and keep checking; off, drop the next check.</summary>
    public void OnBackgroundChecksChanged() => (this.party ?? this).ApplyBackgroundChecks();

    private void ApplyBackgroundChecks()
    {
        if (this.config.BackgroundChecks)
        {
            this.poller.Poke();
        }
        else
        {
            this.poller.Reschedule();
        }

        this.Picked?.ApplyBackgroundChecks();
    }

    /// <summary>A PfSearch window came into view: without background checks, check once unless that was just done.</summary>
    public void CheckIfStale()
    {
        this.Picked?.CheckIfStale();
        if (!this.LoggedIn || this.ChecksInBackground()
            || (this.poller.LastSuccessAt is { } at && DateTimeOffset.UtcNow - at < RecruitmentPoller.MinimumInterval))
        {
            return;
        }

        this.poller.Poke();
    }

    /// <summary>
    /// <c>POST /api/plugin/recruitment/close</c>: on the leader's confirmation, or by itself once the party filled up
    /// (<paramref name="automatic"/>, which also notifies).
    /// </summary>
    public void CloseRecruitment(bool automatic)
    {
        string title;
        Guid id;
        lock (this.gate)
        {
            if (this.close.Busy || this.state != RecruitmentState.Open || this.recruitment == null)
            {
                return;
            }

            title = this.recruitment.Title;
            id = this.recruitment.Id;
            this.close = new ActionStatus(true, null, false);
        }

        var connection = this.config.GetConnection();
        _ = Task.Run(async () =>
        {
            try
            {
                await this.api.CloseRecruitmentAsync(connection, id, this.cts.Token).ConfigureAwait(false);
                var others = this.MoveOn(id);
                var message = automatic
                    ? $"Your party is full, so \"{title}\" is closed on pfsear.ch. You can open it again for 3 hours."
                    : $"\"{title}\" is closed on pfsear.ch.";
                lock (this.gate)
                {
                    this.close = new ActionStatus(false, message, false);
                }

                this.log.Information($"Closed recruitment \"{title}\"{(automatic ? " (the party filled up)" : "")}.");
                if (automatic || others || this.party != null)
                {
                    this.notifications.Enqueue("Recruitment closed", message, NotificationType.Success);
                }
            }
            catch (PfSearchApiException e)
            {
                var message = e.Kind == PfSearchErrorKind.Conflict
                    ? "The recruitment changed on pfsear.ch at the same moment. Fetched it again; check, then try again."
                    : e.Message;
                lock (this.gate)
                {
                    this.close = new ActionStatus(false, message, true);
                }

                if (automatic)
                {
                    this.notifications.Enqueue("Couldn't close the recruitment", $"Your party is full, but closing \"{title}\" failed: {message}", NotificationType.Warning);
                }

                if (e.Kind is PfSearchErrorKind.Conflict or PfSearchErrorKind.Forbidden)
                {
                    this.poller.ForgetETag();
                    this.poller.Poke();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e) when (!this.cts.IsCancellationRequested)
            {
                this.log.Error(e, "Closing the recruitment failed unexpectedly");
                lock (this.gate)
                {
                    this.close = new ActionStatus(false, $"Unexpected error: {e.Message}", true);
                }
            }
        });
    }

    /// <summary><c>POST /api/plugin/recruitments/{id}/reopen</c>, on the leader's click. On 200 it's followed straight away, as one just opened is.</summary>
    public void ReopenRecruitment(ReopenableRecruitment closed)
    {
        if (this.party != null)
        {
            this.party.ReopenRecruitment(closed);
            return;
        }

        lock (this.gate)
        {
            if (this.reopen.Busy)
            {
                return;
            }

            this.reopen = new ActionStatus(true, null, false);
        }

        var connection = this.config.GetConnection();
        _ = Task.Run(async () =>
        {
            var outcome = ActionStatus.Idle;
            try
            {
                var result = await this.api.ReopenRecruitmentAsync(connection, closed.Id, this.cts.Token).ConfigureAwait(false);
                this.Follow(result);
                this.log.Information($"Opened recruitment {closed.Id} \"{closed.Title}\" again.");
            }
            catch (PfSearchApiException e)
            {
                outcome = new ActionStatus(false, e.Message, true);
                if (e.Kind == PfSearchErrorKind.Conflict)
                {
                    // Open again already, too late, or another is on: the next check tells which.
                    this.poller.Select(null);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e)
            {
                this.log.Error(e, "Opening a recruitment again failed unexpectedly");
                outcome = new ActionStatus(false, $"Unexpected error: {e.Message}", true);
            }

            lock (this.gate)
            {
                this.reopen = outcome;
            }
        });
    }

    /// <summary><c>POST /api/plugin/recruitment/live</c>, on the leader's click: their party is for this planned one, and up in the game.</summary>
    public void StartRecruitment(Guid id)
    {
        if (this.party != null)
        {
            this.party.StartRecruitment(id);
            return;
        }

        lock (this.gate)
        {
            if (this.start.Busy)
            {
                return;
            }

            this.start = new StartStatus(id, true, null);
        }

        var connection = this.config.GetConnection();
        _ = Task.Run(async () =>
        {
            var outcome = StartStatus.Idle;
            try
            {
                var result = await this.api.StartRecruitmentAsync(connection, id, this.cts.Token).ConfigureAwait(false);
                if (result.Fresh is { } fresh)
                {
                    lock (this.gate)
                    {
                        this.chosenForParty = id;
                    }

                    this.Follow(fresh);
                    this.log.Information($"Started recruitment {id} \"{fresh.Recruitment.Title}\".");
                }
                else
                {
                    outcome = new StartStatus(id, false, "This recruitment is closed.");
                    this.LoadRecruitments();
                }
            }
            catch (PfSearchApiException e)
            {
                outcome = new StartStatus(id, false, e.Message);
                this.LoadRecruitments();
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e)
            {
                this.log.Error(e, "Starting a recruitment failed unexpectedly");
                outcome = new StartStatus(id, false, $"Unexpected error: {e.Message}");
            }

            lock (this.gate)
            {
                this.start = outcome;
            }
        });
    }

    public void ResetCloseStatus()
    {
        lock (this.gate)
        {
            if (!this.close.Busy)
            {
                this.close = ActionStatus.Idle;
            }
        }
    }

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

    /// <summary><c>POST /api/plugin/recruitment/password</c> setting it (1000-9999) or clearing it (null), on the leader's click only.</summary>
    public void SetPassword(string? newPassword)
        => this.Change(
            "the password", () => this.password, s => this.password = s,
            (connection, id, ct) => this.api.SetPasswordAsync(connection, id, newPassword, ct),
            r => r.Password == null ? "Password cleared." : $"Password set to {r.Password}.");

    /// <summary><c>POST /api/plugin/recruitment/password</c> with <c>random</c>: pfsear.ch picks one.</summary>
    public void GeneratePassword()
        => this.Change(
            "the password", () => this.password, s => this.password = s,
            (connection, id, ct) => this.api.GeneratePasswordAsync(connection, id, ct),
            r => $"New password: {r.Password}.");

    /// <summary><c>POST /api/plugin/recruitment/audience</c>: who sees the recruitment on pfsear.ch, on the leader's click only.</summary>
    public void SetAudience(Audience audience)
        => this.Change(
            "the recruitment's visibility", () => this.audience, s => this.audience = s,
            (connection, id, ct) => this.api.SetAudienceAsync(connection, id, audience.ToRequest(), ct),
            _ => null);

    /// <summary><c>POST /api/plugin/recruitment/open-to-everyone</c>: the leader is done asking the party first, on their click only.</summary>
    public void OpenToEveryone()
        => this.Change(
            "who was asked first", () => this.asking, s => this.asking = s,
            (connection, id, ct) => this.api.OpenToEveryoneAsync(connection, id, ct),
            _ => null);

    /// <summary><c>POST /api/plugin/invitations/{id}/answer</c>: whether someone asked can make it, as they told the leader.</summary>
    public void AnswerFor(Invitation invitation, string answer)
        => this.Change(
            "an answer", () => this.asking, s => this.asking = s,
            (connection, _, ct) => this.api.AnswerForAsync(connection, invitation.Id, answer, ct),
            _ => null);

    /// <summary>Changes one thing about the recruitment, one change of it at a time.</summary>
    private void Change(
        string what,
        Func<ActionStatus> status,
        Action<ActionStatus> set,
        Func<PfSearchConnection, Guid, CancellationToken, Task<RecruitmentFetchResult>> call,
        Func<Recruitment, string?> done)
    {
        Guid id;
        lock (this.gate)
        {
            if (status().Busy || this.recruitment == null)
            {
                return;
            }

            id = this.recruitment.Id;
            set(new ActionStatus(true, null, false));
        }

        var connection = this.config.GetConnection();
        _ = Task.Run(async () =>
        {
            try
            {
                var result = await call(connection, id, this.cts.Token).ConfigureAwait(false);
                if (result.Fresh is { } answer)
                {
                    this.TakeAnswer(answer);
                }
                else
                {
                    this.MoveOn(id);
                }

                lock (this.gate)
                {
                    if (result.Fresh is { } fresh)
                    {
                        set(new ActionStatus(false, done(fresh.Recruitment), false));
                    }
                    else
                    {
                        set(new ActionStatus(false, NotOpen, true));
                    }
                }
            }
            catch (PfSearchApiException e)
            {
                // 409: the recruitment changed at the same moment (as for a sync): it's fetched again below.
                var message = e.Kind == PfSearchErrorKind.Conflict
                    ? "The recruitment changed on pfsear.ch at the same moment. Fetched it again; check, then try again."
                    : e.Message;
                lock (this.gate)
                {
                    set(new ActionStatus(false, message, true));
                }

                if (e.Kind is PfSearchErrorKind.Conflict or PfSearchErrorKind.Forbidden)
                {
                    this.poller.ForgetETag();
                    this.poller.Poke();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e) when (!this.cts.IsCancellationRequested)
            {
                this.log.Error(e, $"Changing {what} failed unexpectedly");
                lock (this.gate)
                {
                    set(new ActionStatus(false, $"Unexpected error: {e.Message}", true));
                }
            }
        });
    }

    /// <summary>
    /// <c>POST /api/plugin/recruitment/call-in</c>: pfsear.ch messages the accepted members who aren't in the party. Only
    /// ever after the leader confirmed the list in the window.
    /// </summary>
    public void CallIn()
    {
        Guid id;
        lock (this.gate)
        {
            if (this.callIn.Busy || this.recruitment == null)
            {
                return;
            }

            id = this.recruitment.Id;
            this.callIn = new ActionStatus(true, null, false);
        }

        var connection = this.config.GetConnection();
        _ = Task.Run(async () =>
        {
            try
            {
                var result = await this.api.CallInAsync(connection, id, this.cts.Token).ConfigureAwait(false);
                if (result.Recruitment is { } answer)
                {
                    this.TakeAnswer(answer);
                }
                else
                {
                    this.MoveOn(id);
                }

                lock (this.gate)
                {
                    if (result.Recruitment != null)
                    {
                        this.callIn = new ActionStatus(false, result.CalledIn == 0
                            ? "Nobody was called in: every accepted member is in the party, as far as pfsear.ch knows."
                            : $"Called in {result.CalledIn}.", false);
                    }
                    else
                    {
                        this.callIn = new ActionStatus(false, NotOpen, true);
                    }
                }

                this.log.Information($"[Call in] {result.CalledIn} called in.");
            }
            catch (PfSearchApiException e)
            {
                // 409: called in less than 2 minutes ago; the server's message says how long to wait.
                lock (this.gate)
                {
                    this.callIn = new ActionStatus(false, e.Message, true);
                }

                if (e.Kind == PfSearchErrorKind.Forbidden)
                {
                    this.poller.ForgetETag();
                    this.poller.Poke();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e) when (!this.cts.IsCancellationRequested)
            {
                this.log.Error(e, "Calling in failed unexpectedly");
                lock (this.gate)
                {
                    this.callIn = new ActionStatus(false, $"Unexpected error: {e.Message}", true);
                }
            }
        });
    }

    /// <summary><c>POST /api/plugin/recruitment/labels</c>: changes slots' positions, on the leader's pick in the slots table only.</summary>
    public void SetLabels(IReadOnlyList<SlotLabelChange> changes)
    {
        if (changes.Count == 0)
        {
            return;
        }

        this.CallForRecruitment(
            () => this.labels, status => this.labels = status, "Changing positions",
            (connection, id, token) => this.api.SetLabelsAsync(connection, id, changes, token),
            e => e.Kind == PfSearchErrorKind.Conflict
                ? "The recruitment changed on pfsear.ch at the same moment. Fetched it again; check, then try again."
                : e.Message);
    }

    public void ResetCallInStatus()
    {
        lock (this.gate)
        {
            if (!this.callIn.Busy)
            {
                this.callIn = ActionStatus.Idle;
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
    /// <param name="replaces">The recruitment to close first: a member leads or co-leads one started one at a time.</param>
    public void CreateRecruitment(CreateRecruitmentRequest request, Recruitment? replaces = null)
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
        var closed = false;
        _ = Task.Run(async () =>
        {
            try
            {
                if (replaces != null)
                {
                    await this.api.CloseRecruitmentAsync(connection, replaces.Id, this.cts.Token).ConfigureAwait(false);
                    closed = true;
                    this.MoveOn(replaces.Id);
                    this.log.Information($"Closed recruitment \"{replaces.Title}\" (to open another).");
                }

                var result = await this.api.CreateRecruitmentAsync(connection, request, this.cts.Token).ConfigureAwait(false);
                this.Follow(result);
                // A server that doesn't know the audience ignores it.
                var seenByAll = request.Audience is { Private: true } && result.Recruitment.Audience is not { Private: true };
                var notAsked = request.AskFirst && !result.Recruitment.AskingParty;
                lock (this.gate)
                {
                    this.create = new CreateStatus(false, true, notAsked ? "pfsear.ch opened it visible by everyone: it doesn't support asking the party first from the plugin yet." : seenByAll ? "pfsear.ch opened it visible by everyone: it doesn't support opening a private one yet. Change its visibility on the website." : null, [], result.Recruitment.Id);
                }

                this.log.Information($"{(result.Recruitment.Live ? "Opened" : "Planned")} recruitment {result.Recruitment.Id} \"{result.Recruitment.Title}\"{(result.Recruitment.Live ? " from the listing" : "")}.");
            }
            catch (PfSearchApiException e)
            {
                var message = e.Kind switch
                {
                    PfSearchErrorKind.Invalid when e.Violations.Count > 0 => "pfsear.ch didn't take it:",
                    _ => e.Message,
                };
                if (replaces != null)
                {
                    message = closed
                        ? $"\"{replaces.Title}\" is closed, but opening this one failed; try again. {message}"
                        : $"Couldn't close \"{replaces.Title}\", so nothing was opened: {message}";
                }

                lock (this.gate)
                {
                    this.create = new CreateStatus(false, false, message, e.Violations);
                }

                if (e.Kind == PfSearchErrorKind.Conflict)
                {
                    this.poller.Select(null);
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

    /// <summary>The open recruitments for listings the player browses, for <see cref="ListingBrowser"/>. Throws <see cref="PfSearchApiException"/>.</summary>
    public Task<BrowsedListings> FindBrowsedListingsAsync(PfSearchConnection connection, IReadOnlyList<ReceivedListing> listings, CancellationToken cancellationToken)
        => this.api.FindBrowsedListingsAsync(connection, listings, cancellationToken);

    /// <summary>Forgets the last lookup and join, as the preview window opens for another draft.</summary>
    public void ResetListingLookup()
    {
        lock (this.gate)
        {
            this.lookup = ListingLookup.Idle;
            this.join = JoinStatus.Idle;
        }
    }

    /// <summary>
    /// <c>GET /api/plugin/recruitments/by-listing</c> for the party's listing, when the leader drafts a recruitment from
    /// it: the ones already open for it, to join instead.
    /// </summary>
    public void LookUpListing(CharacterName owner, ulong? listingId)
    {
        lock (this.gate)
        {
            if (this.lookup.Busy && this.lookup.Owner == owner && this.lookup.ListingId == listingId)
            {
                return;
            }

            this.lookup = new ListingLookup(owner, listingId, true, null, null);
            this.join = JoinStatus.Idle;
        }

        var connection = this.config.GetConnection();
        _ = Task.Run(async () =>
        {
            ListingLookup outcome;
            try
            {
                var found = await this.api.FindListingRecruitmentsAsync(connection, owner, listingId, this.cts.Token).ConfigureAwait(false);
                outcome = new ListingLookup(owner, listingId, false, found, null);
            }
            catch (PfSearchApiException e)
            {
                outcome = new ListingLookup(owner, listingId, false, null, e.Message);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e)
            {
                this.log.Error(e, "Looking up the listing's recruitments failed unexpectedly");
                outcome = new ListingLookup(owner, listingId, false, null, $"Unexpected error: {e.Message}");
            }

            lock (this.gate)
            {
                if (this.lookup.Owner == owner && this.lookup.ListingId == listingId)
                {
                    this.lookup = outcome;
                }
            }
        });
    }

    /// <summary><c>GET /api/plugin/parties</c>, when a window offers the saved parties: again on each call, keeping the last list meanwhile.</summary>
    public void LoadParties()
    {
        if (this.party != null)
        {
            this.party.LoadParties();
            return;
        }

        lock (this.gate)
        {
            if (this.parties.Busy)
            {
                return;
            }

            this.parties = this.parties with { Busy = true, Error = null };
        }

        var connection = this.config.GetConnection();
        _ = Task.Run(async () =>
        {
            SavedParties? loaded = null;
            string? failure;
            try
            {
                loaded = await this.api.GetPartiesAsync(connection, this.cts.Token).ConfigureAwait(false);
                failure = null;
            }
            catch (PfSearchApiException e)
            {
                failure = e.Message;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e)
            {
                this.log.Error(e, "Loading the saved parties failed unexpectedly");
                failure = $"Unexpected error: {e.Message}";
            }

            lock (this.gate)
            {
                this.parties = loaded != null ? new PartiesStatus(false, loaded.Parties, null) : this.parties with { Busy = false, Error = failure };
            }
        });
    }

    /// <summary><c>POST /api/plugin/parties</c>, from the Saved parties window.</summary>
    public void CreateParty(string name)
        => this.ChangeParties("Making the party…", async (c, ct) => await this.api.CreatePartyAsync(c, name, ct).ConfigureAwait(false), p => $"Made {p?.Name}.");

    public void RenameParty(int partyId, string name)
        => this.ChangeParties("Renaming…", async (c, ct) => await this.api.RenamePartyAsync(c, partyId, name, ct).ConfigureAwait(false), _ => "Renamed.");

    public void DeleteParty(SavedParty party)
        => this.ChangeParties("Deleting the party…", async (c, ct) =>
        {
            await this.api.DeletePartyAsync(c, party.Id, ct).ConfigureAwait(false);
            return null;
        }, _ => $"{party.Name} is deleted.", removed: party.Id);

    public void LeaveParty(SavedParty party)
        => this.ChangeParties("Leaving the party…", async (c, ct) =>
        {
            await this.api.LeavePartyAsync(c, party.Id, ct).ConfigureAwait(false);
            return null;
        }, _ => $"You left {party.Name}.", removed: party.Id);

    public void SavePartyMember(int partyId, int? memberId, PartyMemberRequest member)
        => this.ChangeParties(memberId == null ? "Adding them…" : "Saving…", async (c, ct) => memberId is { } id
            ? await this.api.ChangePartyMemberAsync(c, partyId, id, member, ct).ConfigureAwait(false)
            : await this.api.AddPartyMemberAsync(c, partyId, member, ct).ConfigureAwait(false), _ => memberId == null ? "Added to the party." : "Saved.");

    public void RemovePartyMember(int partyId, SavedPartyMember member)
        => this.ChangeParties("Removing them…", async (c, ct) => await this.api.RemovePartyMemberAsync(c, partyId, member.Id, ct).ConfigureAwait(false), _ => $"Removed {member.Describe()}.");

    /// <summary><c>POST /api/plugin/parties/join</c> with a pasted link's token.</summary>
    public void JoinParty(string token)
        => this.ChangeParties("Joining…", async (c, ct) => await this.api.JoinPartyAsync(c, token, ct).ConfigureAwait(false), p => $"You're in {p?.Name}, as a {SavedPartyRoles.Label(p?.Role ?? "").ToLowerInvariant()}.");

    public void RemovePartyAccess(int partyId, SavedPartyAccess access)
        => this.ChangeParties("Taking it away…", async (c, ct) => await this.api.RemovePartyAccessAsync(c, partyId, access.User.Id, ct).ConfigureAwait(false), _ => $"{access.User.Describe()} no longer has the party.");

    public void ChangePartyRole(int partyId, SavedPartyAccess access, string role)
        => this.ChangeParties("Changing their role…", async (c, ct) => await this.api.ChangePartyRoleAsync(c, partyId, access.User.Id, role, ct).ConfigureAwait(false), _ => $"{access.User.Describe()} is a {SavedPartyRoles.Label(role).ToLowerInvariant()} now.");

    /// <summary><c>POST /api/plugin/parties/{id}/invites</c>: the link stays in <see cref="PartyManagementStatus.NewInvite"/> until <see cref="ForgetNewInvite"/>.</summary>
    public void CreatePartyInvite(int partyId, PartyInviteRequest invite)
        => this.ChangeParties("Making the link…", async (c, ct) =>
        {
            var made = await this.api.CreatePartyInviteAsync(c, partyId, invite, ct).ConfigureAwait(false);
            lock (this.gate)
            {
                this.partyManagement = this.partyManagement with { NewInvite = new NewInviteLink(partyId, made.Url, made.Invite.Role) };
            }

            return null;
        }, _ => "Link made.", invitesOf: partyId);

    public void RevokePartyInvite(int partyId, int inviteId)
        => this.ChangeParties("Revoking the link…", async (c, ct) =>
        {
            await this.api.RevokePartyInviteAsync(c, partyId, inviteId, ct).ConfigureAwait(false);
            return null;
        }, _ => "The link doesn't work any more.", invitesOf: partyId);

    public void ForgetNewInvite()
    {
        lock (this.gate)
        {
            this.partyManagement = this.partyManagement with { NewInvite = null };
        }
    }

    /// <summary>Lets the last change's outcome go, when the window moves on to something else.</summary>
    public void ForgetPartyOutcome()
    {
        lock (this.gate)
        {
            if (this.partyManagement.Busy == null)
            {
                this.partyManagement = this.partyManagement with { Done = null, Error = null };
            }
        }
    }

    /// <summary><c>GET /api/plugin/parties/{id}/invites</c>, when the party's sharing is shown to its owner or a co-owner.</summary>
    public void LoadPartyInvites(int partyId)
    {
        lock (this.gate)
        {
            if (this.partyManagement.InvitesBusy && this.partyManagement.InvitesFor == partyId)
            {
                return;
            }

            var keep = this.partyManagement.InvitesFor == partyId ? this.partyManagement.Invites : null;
            this.partyManagement = this.partyManagement with { InvitesFor = partyId, InvitesBusy = true, Invites = keep, InvitesError = null };
        }

        var connection = this.config.GetConnection();
        _ = Task.Run(async () =>
        {
            IReadOnlyList<SavedPartyInvite>? loaded = null;
            string? failure = null;
            try
            {
                loaded = (await this.api.GetPartyInvitesAsync(connection, partyId, this.cts.Token).ConfigureAwait(false)).Invites;
            }
            catch (PfSearchApiException e)
            {
                failure = e.Message;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e)
            {
                this.log.Error(e, "Loading a saved party's invite links failed unexpectedly");
                failure = $"Unexpected error: {e.Message}";
            }

            lock (this.gate)
            {
                if (this.partyManagement.InvitesFor == partyId)
                {
                    this.partyManagement = this.partyManagement with { InvitesBusy = false, Invites = loaded ?? this.partyManagement.Invites, InvitesError = failure };
                }
            }
        });
    }

    /// <summary>
    /// Runs one change to the saved parties at a time, then puts the party pfsear.ch answered with in the list (or takes
    /// the removed one out), so every window shows it straight away.
    /// </summary>
    private void ChangeParties(string busy, Func<PfSearchConnection, CancellationToken, Task<SavedParty?>> call, Func<SavedParty?, string> done, int? removed = null, int? invitesOf = null)
    {
        lock (this.gate)
        {
            if (this.partyManagement.Busy != null)
            {
                return;
            }

            this.partyManagement = this.partyManagement with { Busy = busy, Done = null, Error = null };
        }

        var connection = this.config.GetConnection();
        _ = Task.Run(async () =>
        {
            SavedParty? party = null;
            string? failure = null;
            try
            {
                party = await call(connection, this.cts.Token).ConfigureAwait(false);
            }
            catch (PfSearchApiException e)
            {
                failure = e.Message;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e)
            {
                this.log.Error(e, "Changing a saved party failed unexpectedly");
                failure = $"Unexpected error: {e.Message}";
            }

            lock (this.gate)
            {
                if (failure == null)
                {
                    var list = (this.parties.Parties ?? []).Where(p => p.Id != removed && p.Id != party?.Id).ToList();
                    if (party != null)
                    {
                        list.Add(party);
                    }

                    this.parties = this.parties with { Parties = list.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Id).ToList() };
                }

                this.partyManagement = this.partyManagement with { Busy = null, Done = failure == null ? done(party) : null, Error = failure };
            }

            if (invitesOf is { } id)
            {
                this.LoadPartyInvites(id);
            }
        });
    }

    /// <summary>
    /// <c>POST /api/plugin/recruitments/{id}/co-leaders/me</c>, only from the preview window's "Join as co-leader"
    /// button. On 200 the recruitment is followed straight away, as one just opened is.
    /// </summary>
    public void JoinAsCoLeader(Guid recruitmentId)
    {
        lock (this.gate)
        {
            if (this.join.Busy)
            {
                return;
            }

            this.join = new JoinStatus(recruitmentId, true, false, null);
        }

        var connection = this.config.GetConnection();
        _ = Task.Run(async () =>
        {
            JoinStatus outcome;
            try
            {
                var result = await this.api.JoinAsCoLeaderAsync(connection, recruitmentId, this.cts.Token).ConfigureAwait(false);
                this.Follow(result);

                this.log.Information($"Joined recruitment {recruitmentId} \"{result.Recruitment.Title}\" as a co-leader.");
                outcome = new JoinStatus(recruitmentId, false, true, null);
            }
            catch (PfSearchApiException e)
            {
                outcome = new JoinStatus(recruitmentId, false, false, e.Message);
                if (e.Kind == PfSearchErrorKind.Conflict)
                {
                    this.poller.Select(null);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e)
            {
                this.log.Error(e, "Joining a recruitment failed unexpectedly");
                outcome = new JoinStatus(recruitmentId, false, false, $"Unexpected error: {e.Message}");
            }

            lock (this.gate)
            {
                this.join = outcome;
            }
        });
    }

    /// <summary>
    /// <c>POST /api/plugin/recruitment/listing</c>: the open recruitment fills the listing its owner posted again. Sent by
    /// the listing's owner's plugin once it sees the game's id for it change; failures are only logged.
    /// </summary>
    public void RecordListing(Guid recruitmentId, CharacterName owner, ulong listingId)
    {
        var connection = this.config.GetConnection();
        _ = Task.Run(async () =>
        {
            try
            {
                var result = await this.api.RecordListingAsync(connection, recruitmentId, new ListingRequest(ListingIds.Format(listingId), owner), this.cts.Token).ConfigureAwait(false);
                if (result.Fresh is { } fresh)
                {
                    this.TakeAnswer(fresh);
                }

                this.log.Information($"Recorded listing {listingId} by {owner.Name}@{owner.World} on pfsear.ch.");
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e)
            {
                this.log.Warning(e, $"Recording listing {listingId} on pfsear.ch failed");
            }
        });
    }

    /// <summary>Asks again when the server didn't say it supports a feature: it may have been updated since.</summary>
    public void RecheckSupport(int version)
    {
        if (this.GetSnapshot().Me.Supports(version))
        {
            return;
        }

        this.TestConnection();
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
                    // Connected as someone else meanwhile: the next check says who.
                    if (this.config.GetConnection() == connection)
                    {
                        this.me = result;
                        this.tokenRejected = false;
                    }
                }
            }
            catch (PfSearchApiException e)
            {
                lock (this.gate)
                {
                    this.me = null;
                    this.meError = e.Message;
                    this.tokenRejected = e.Kind == PfSearchErrorKind.Unauthorized;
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
                    this.log.Error(e, "pfsear.ch request failed unexpectedly");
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
    /// <c>POST /api/plugin/recruitment/sync</c>, through <see cref="GameSync"/> only. On 200 the
    /// result is followed straight away (poller seeded) and the listing recorded as matching it.
    /// </summary>
    /// <param name="onDone">Called (on a thread-pool thread) with a one-line outcome.</param>
    public void Sync(SyncRequest request, Action<string, bool>? onDone = null)
    {
        Guid id;
        lock (this.gate)
        {
            if (this.sync.Busy || this.recruitment == null)
            {
                return;
            }

            id = this.recruitment.Id;
            this.sync = new CreateStatus(true, false, null, []);
        }

        var connection = this.config.GetConnection();
        _ = Task.Run(async () =>
        {
            string outcome;
            var ok = false;
            try
            {
                var result = await this.api.SyncRecruitmentAsync(connection, id, request, this.cts.Token).ConfigureAwait(false);
                if (result.Fresh is { } fresh)
                {
                    this.TakeAnswer(fresh);
                    lock (this.gate)
                    {
                        this.sync = new CreateStatus(false, true, null, []);
                    }

                    var open = fresh.Recruitment.Slots.Count(s => !s.IsTaken);
                    outcome = $"pfsear.ch now matches the game: {fresh.Recruitment.Slots.Count} slot(s), {open} open.";
                    ok = true;
                }
                else
                {
                    this.MoveOn(id);
                    lock (this.gate)
                    {
                        this.sync = new CreateStatus(false, false, NotOpen, []);
                    }

                    outcome = NotOpen;
                }
            }
            catch (PfSearchApiException e)
            {
                outcome = e.Kind switch
                {
                    PfSearchErrorKind.Conflict => "The recruitment changed on pfsear.ch at the same moment. Fetched it again; check, then update again.",
                    PfSearchErrorKind.Invalid when e.Violations.Count > 0 => "pfsear.ch didn't take it:",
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

                if (e.Kind is PfSearchErrorKind.Conflict or PfSearchErrorKind.Forbidden)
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

    /// <summary>
    /// <c>POST /api/plugin/registrations/{id}/job</c>: records an accepted member on the job they sit on, which their
    /// slot then takes alone. Only once the leader has confirmed it.
    /// </summary>
    public void RecordJob(JobCorrection correction)
        => this.RecordJob(correction.Name, correction.Job, (connection, _, token) => this.RecordRegistrationJob(connection, correction.RegistrationId, correction.Job, [], token));

    /// <summary>
    /// Records a slot's member on the job the leader says, and the others they'd swap to: on their registration, or
    /// through <c>POST /api/plugin/recruitment/slots/{position}/job</c> for an occupant.
    /// </summary>
    public void RecordJob(JobSwap swap, int? registrationId)
        => this.RecordJob(swap.Name, Occupant.DescribeJobs([swap.NewJob, .. swap.FlexJobs]), (connection, recruitmentId, token) => registrationId is { } id
            ? this.RecordRegistrationJob(connection, id, swap.NewJob, swap.FlexJobs, token)
            : this.api.RecordOccupantJobAsync(connection, recruitmentId, swap.Position, swap.NewJob, swap.FlexJobs, token));

    private async Task<RecruitmentFetchResult> RecordRegistrationJob(PfSearchConnection connection, int id, string job, IReadOnlyList<string> flexJobs, CancellationToken token)
        => new(RecruitmentFetchKind.Fresh, await this.api.RecordJobAsync(connection, id, job, flexJobs, token).ConfigureAwait(false));

    private void RecordJob(string name, string jobs, Func<PfSearchConnection, Guid, CancellationToken, Task<RecruitmentFetchResult>> send)
        => this.CallForRecruitment(
            () => this.job, status => this.job = status, "Recording a job",
            send,
            e => $"Recording {name} as {jobs} failed: " + e.Kind switch
            {
                PfSearchErrorKind.Conflict => $"{e.Message} Fetched the recruitment again; check, then try again.",
                // The registration is gone, or this pfsear.ch doesn't have the endpoint yet.
                PfSearchErrorKind.NotFound => "pfsear.ch didn't find it: the registration is gone, or this pfsear.ch server doesn't record jobs yet.",
                _ => e.Message,
            },
            () => this.log.Information($"Recorded {name} as {jobs}."));

    /// <summary>
    /// <c>POST /api/plugin/recruitment/held</c>: records the party member as who the slot is held for, by their name and
    /// home world, so the plugin and a sync seat them there. Only on the leader's answer that it's them.
    /// </summary>
    public void NameHeld(HeldIdentity identity)
        => this.CallForRecruitment(
            () => this.held, status => this.held = status, "Naming who a slot is held for",
            (connection, id, token) => this.api.NameHeldAsync(connection, id, identity.Position, identity.Hold, identity.Name, identity.World, token),
            e => $"Recording {identity.NameWithWorld} for {identity.Slot} failed: " + (e.Kind == PfSearchErrorKind.Conflict
                // 409: the slot isn't held for who it was any more, or changed at the same moment.
                ? $"{e.Message} Fetched the recruitment again; check, then try again."
                : e.Message),
            () => this.log.Information($"Recorded {identity.Slot}, held for {identity.HeldFor}, as {identity.NameWithWorld}."));

    /// <summary>
    /// <c>POST /api/plugin/recruitment/slots/{position}/occupy</c>: holds an open slot for someone who isn't on pfsear.ch,
    /// as the website does. Only on the leader's press.
    /// </summary>
    /// <param name="slot">"MT", or "the SCH/SGE slot", for the messages.</param>
    public void OccupySlot(int position, string slot, IReadOnlyList<string> jobs, string? name, string? world)
        => this.CallForRecruitment(
            () => this.slots, status => this.slots = status, "Holding a slot",
            (connection, id, token) => this.api.OccupySlotAsync(connection, id, position, jobs, name, world, token),
            e => $"Holding {slot} failed: " + (e.Kind == PfSearchErrorKind.Conflict
                ? $"{e.Message} Fetched the recruitment again; check, then try again."
                : e.Message),
            () => this.log.Information($"Held {slot} for {(string.IsNullOrWhiteSpace(name) ? "someone" : name)} on {string.Join("/", jobs)}."));

    /// <summary>
    /// <c>POST /api/plugin/recruitment/slots/{position}/held</c>: changes who a held slot is held for (their jobs, name
    /// and world), as the website's Edit does. Only on the leader's press.
    /// </summary>
    /// <param name="slot">"MT", or "the SCH/SGE slot", for the messages.</param>
    public void ChangeHeld(int position, string slot, IReadOnlyList<string> jobs, string? name, string? world)
        => this.CallForRecruitment(
            () => this.slots, status => this.slots = status, "Changing a held slot",
            (connection, id, token) => this.api.ChangeHeldAsync(connection, id, position, jobs, name, world, token),
            e => $"Changing who {slot} is held for failed: " + (e.Kind == PfSearchErrorKind.Conflict
                ? $"{e.Message} Fetched the recruitment again; check, then try again."
                : e.Message),
            () => this.log.Information($"{slot} is held for {(string.IsNullOrWhiteSpace(name) ? "someone" : name)} on {string.Join("/", jobs)} now."));

    /// <summary><c>POST /api/plugin/recruitment/slots/{position}/vacate</c>: stops holding a slot, opening it again. Only on the leader's press.</summary>
    public void VacateSlot(int position, string slot)
        => this.CallForRecruitment(
            () => this.slots, status => this.slots = status, "Freeing a slot",
            (connection, id, token) => this.api.VacateSlotAsync(connection, id, position, token),
            e => $"Opening {slot} again failed: " + (e.Kind == PfSearchErrorKind.Conflict
                ? $"{e.Message} Fetched the recruitment again; check, then try again."
                : e.Message),
            () => this.log.Information($"Opened {slot} again."));

    /// <summary>The leader said the party member isn't who the slot is held for: stop asking, for this recruitment.</summary>
    public void DismissIdentity(HeldIdentity identity)
    {
        lock (this.gate)
        {
            this.dismissedIdentities.Add(this.IdentityKey(identity));
        }
    }

    public bool IsDismissed(HeldIdentity identity)
    {
        lock (this.gate)
        {
            return this.dismissedIdentities.Contains(this.IdentityKey(identity));
        }
    }

    private string IdentityKey(HeldIdentity identity) => $"{this.recruitment?.Id}|{identity.Key}";

    /// <summary>
    /// Runs a pfsear.ch call answering with the open recruitment, one at a time for its action: takes the recruitment it
    /// answers with, or puts the failure in the action's status, and fetches the recruitment again after a 403, 404 or
    /// 409.
    /// </summary>
    /// <param name="what">"Recording a job", for the log.</param>
    /// <param name="failed">The status message for a failed call.</param>
    /// <param name="succeeded">Once the recruitment is taken.</param>
    private void CallForRecruitment(
        Func<ActionStatus> status,
        Action<ActionStatus> setStatus,
        string what,
        Func<PfSearchConnection, Guid, CancellationToken, Task<RecruitmentFetchResult>> call,
        Func<PfSearchApiException, string> failed,
        Action? succeeded = null)
    {
        Guid id;
        lock (this.gate)
        {
            if (status().Busy || this.recruitment == null)
            {
                return;
            }

            id = this.recruitment.Id;
            setStatus(new ActionStatus(true, null, false));
        }

        var connection = this.config.GetConnection();
        _ = Task.Run(async () =>
        {
            try
            {
                var result = await call(connection, id, this.cts.Token).ConfigureAwait(false);
                if (result.Fresh is { } answer)
                {
                    this.TakeAnswer(answer);
                }
                else
                {
                    this.NotifyPickedGone();
                    this.MoveOn(id);
                }

                lock (this.gate)
                {
                    setStatus(result.Fresh != null ? ActionStatus.Idle : new ActionStatus(false, NotOpen, true));
                }

                if (result.Fresh != null)
                {
                    succeeded?.Invoke();
                }
            }
            catch (PfSearchApiException e)
            {
                lock (this.gate)
                {
                    setStatus(new ActionStatus(false, failed(e), true));
                }

                if (e.Kind is PfSearchErrorKind.Conflict or PfSearchErrorKind.NotFound or PfSearchErrorKind.Forbidden)
                {
                    this.poller.ForgetETag();
                    this.poller.Poke();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e) when (!this.cts.IsCancellationRequested)
            {
                this.log.Error(e, $"{what} failed unexpectedly");
                lock (this.gate)
                {
                    setStatus(new ActionStatus(false, $"Unexpected error: {e.Message}", true));
                }
            }
        });
    }

    /// <param name="position">The open slot for a registration waiting without one; null otherwise (no body is sent).</param>
    public void Accept(Registration registration, int? position = null) => this.Decide(registration, accept: true, position);

    /// <param name="block">Also keep them from asking again for a while, or for the whole recruitment; null to only decline.</param>
    public void Decline(Registration registration, DeclineBlock? block = null) => this.Decide(registration, accept: false, block: block);

    private void Decide(Registration registration, bool accept, int? position = null, DeclineBlock? block = null)
    {
        lock (this.gate)
        {
            if (!this.deciding.TryAdd(registration.Id, accept))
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
                    : await this.api.DeclineRegistrationAsync(connection, registration.Id, block, this.cts.Token).ConfigureAwait(false);
                this.TakeAnswer(result);

                this.log.Information($"{(accept ? "Accepted" : "Declined")} registration {registration.Id} ({registration.Character.NameWithWorld})"
                                     + (block != null ? $", {block.Describe()}." : "."));
            }
            catch (PfSearchApiException e)
            {
                lock (this.gate)
                {
                    // 403 on a recruitment we were following: most likely removed as a co-leader (or no longer a member).
                    var message = e.Kind == PfSearchErrorKind.Forbidden && this.recruitment?.IsCoLeader == true
                        ? "pfsear.ch says you can't act on this recruitment any more: you were probably removed as a co-leader. Checking…"
                        : e.Message;
                    this.actionError = $"{(accept ? "Accept" : "Decline")} failed for {registration.Character.NameWithWorld}: {message}";
                }

                // 409: the registration or recruitment changed under us, or the recruitment closed (expiry included).
                // 404: the registration is gone. 403: we may not lead or co-lead it any more (the poll then answers
                // 204). Either way our copy is stale: fetch the current state.
                if (e.Kind is PfSearchErrorKind.Conflict or PfSearchErrorKind.NotFound or PfSearchErrorKind.Forbidden)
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
                    this.log.Error(e, "pfsear.ch request failed unexpectedly");
                }
            }
            finally
            {
                lock (this.gate)
                {
                    this.deciding.Remove(registration.Id);
                }
            }
        });
    }

    private PollTarget? GetPollTarget()
    {
        var connection = this.config.GetConnection();
        if (!connection.IsComplete || (this.party != null && this.poller.Selected == null))
        {
            return null;
        }

        ListingReport? report;
        lock (this.gate)
        {
            report = this.listing is { } own && own.RecruitmentId == this.recruitment?.Id ? own : null;
        }

        return new PollTarget(connection, TimeSpan.FromSeconds(this.config.GetPollIntervalSeconds()), this.ChecksInBackground(), this.IsLive(), report);
    }

    /// <summary>Whose changes to follow: the token owner's, while either session checks in the background.</summary>
    private PfSearchConnection? GetLiveTarget()
        => this.ChecksInBackground() || (this.Picked is { poller.Selected: not null } picked && picked.ChecksInBackground())
            ? this.config.GetConnection()
            : null;

    private bool IsLive() => (this.party ?? this).live?.IsLive == true && this.ChecksInBackground();

    private void OnLiveCheckDue()
    {
        this.poller.Reschedule();
        this.Picked?.poller.Reschedule();
    }

    /// <summary>
    /// Each check keeps the recruitment open, so none while its leader isn't there: logged out, or on another character
    /// than it's for (until it should have closed by itself, to learn that it did).
    /// </summary>
    private bool ChecksInBackground()
    {
        if (!this.config.BackgroundChecks || !this.LoggedIn)
        {
            return false;
        }

        lock (this.gate)
        {
            return this.recruitment is not { } followed || this.OtherCharacter(followed) == null || followed.IsClosedAt(DateTimeOffset.UtcNow);
        }
    }

    private void OnPollUpdated(PollUpdate update)
    {
        if (update.NoneOpen)
        {
            this.NotifyPickedGone();
        }

        if (update.RecruitmentChanged && this.party == null)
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
                this.tokenRejected = update.Error.Kind == PfSearchErrorKind.Unauthorized;
                return;
            }

            this.error = null;
            this.tokenRejected = false;
            if (update.NoneOpen)
            {
                this.state = RecruitmentState.NoneOpen;
                this.recruitment = null;
                this.recruitments = [];
                this.reopenable = [];
                this.knownPending = null;
                this.knownPendingRecruitmentId = Guid.Empty;
                this.party?.LoadRecruitments();
                return;
            }

            if (update.Fresh != null)
            {
                this.SetRecruitment(update.Fresh.Recruitment, notify: true);
            }
        }

        if (this.party == null)
        {
            this.LoadRecruitments();
        }
    }

    /// <summary>Says why the main window went back to the party's recruitment.</summary>
    private void NotifyPickedGone()
    {
        string? title;
        lock (this.gate)
        {
            title = this.party == null ? null : this.recruitment?.Title;
        }

        if (title != null)
        {
            this.notifications.Enqueue("Recruitment closed", $"\"{title}\" isn't open on pfsear.ch any more.", NotificationType.Info);
        }
    }

    /// <summary>Caller holds the lock.</summary>
    private void SetRecruitment(Recruitment fresh, bool notify)
    {
        if (this.recruitment?.Id != fresh.Id && !this.held.Busy)
        {
            this.held = ActionStatus.Idle; // a failure naming a slot was about another recruitment
        }

        if (this.recruitment?.Id != fresh.Id && !this.slots.Busy)
        {
            this.slots = ActionStatus.Idle;
        }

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
                        ? $"{registration.Character.NameWithWorld} wants {(fresh.GetSlot(wanted)?.Label is { } label ? $"the {label} slot" : "a slot")} as {registration.Job} in \"{fresh.Title}\"."
                        : $"{registration.Character.NameWithWorld} is waiting without a slot as {registration.Job} in \"{fresh.Title}\".",
                    NotificationType.Info);
            }
        }

        this.knownPending = pending.Select(r => r.Id).ToHashSet();
        this.knownPendingRecruitmentId = fresh.Id;
    }
}
