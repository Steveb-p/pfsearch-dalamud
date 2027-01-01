using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin.Services;
using PfSearch.Core.Drafting;
using PfSearch.Core.Reconciliation;
using PfSearch.Game;

namespace PfSearch.Services;

/// <summary>
/// Updates pfsear.ch from the game (<see cref="GameSync"/>) once someone joined or left the party (<see cref="PartyChangeRule"/>),
/// while <see cref="Configuration.SyncWhenPartyChanges"/> is on. Reads the party locally and only talks to pfsear.ch; framework thread.
/// </summary>
/// <remarks>
/// Stricter than the button, as nobody looks at what it sends: only when who's in the party is all that changed. When the
/// listing also differs from the recruitment, open slots would go, or a newcomer may be who a slot is held for, it's left to
/// the player, and they're told as they'd be with the setting off.
/// </remarks>
internal sealed class PartyChangeSync
{
    private static readonly TimeSpan UpdateInterval = TimeSpan.FromSeconds(1);

    private readonly Configuration config;
    private readonly PfSearchSession session;
    private readonly ListingTracker tracker;
    private readonly GameSync gameSync;
    private readonly PartyFinderApplier applier;
    private readonly ICondition condition;
    private readonly NotificationService notifications;
    private readonly IPluginLog log;
    private readonly PartyChangeRule rule = new();
    private DateTimeOffset? refreshedFor;
    private bool sending;
    private bool turnedOn;
    private string? loggedWait;
    private DateTime nextUpdate = DateTime.MinValue;

    public PartyChangeSync(
        Configuration config,
        PfSearchSession session,
        ListingTracker tracker,
        GameSync gameSync,
        PartyFinderApplier applier,
        ICondition condition,
        NotificationService notifications,
        IPluginLog log)
    {
        this.config = config;
        this.session = session;
        this.tracker = tracker;
        this.gameSync = gameSync;
        this.applier = applier;
        this.condition = condition;
        this.notifications = notifications;
        this.log = log;
        tracker.HandlesPartyChanges = this.Observe;
    }

    /// <summary>Someone joining or leaving is being taken care of: waited out, or on its way to pfsear.ch.</summary>
    public bool IsHandling => this.rule.IsWaiting(DateTimeOffset.UtcNow) || this.sending;

    /// <summary>The player turned it on: what changed before goes too.</summary>
    public void OnTurnedOn() => this.turnedOn = true;

    /// <summary>For who joined or left and isn't on pfsear.ch yet: what an update by itself waits for. Null when it's off, or there's nothing to say.</summary>
    public string? WaitsFor(ListingView view)
    {
        var changes = PartyChanges(view);
        if (!this.config.SyncWhenPartyChanges || changes.Count == 0 || changes.Any(this.MayBeHeldFor) || this.sending)
        {
            return null;
        }

        if (!this.IsAllowed(view))
        {
            return !view.IsOwner ? "Updates by itself only from the party leader's plugin, until the party is full."
                : changes.Any(c => c.IsLeave) && this.rule.MayRepost(DateTimeOffset.UtcNow) ? "Updates by itself once your listing is up."
                : null;
        }

        if (!this.rule.Pending)
        {
            return null;
        }

        return !view.ListingActive || IsReady(view) ? "Updating by itself in a moment…"
            : view.CriteriaWindowOpen ? "Updates by itself once Recruitment Criteria is closed."
            : view.HasLeaversSeat || view.Comparison is not { Compared: true } ? "Updates by itself once you open the Party Finder: only then does the game say which seats are open."
            : "Updates by itself once your listing matches the recruitment.";
    }

    public void Update()
    {
        var utcNow = DateTime.UtcNow;
        if (utcNow < this.nextUpdate)
        {
            return;
        }

        this.nextUpdate = utcNow + UpdateInterval;

        var snapshot = this.session.GetSnapshot();
        if (this.sending)
        {
            this.sending = snapshot.Sync.Busy;
            return;
        }

        if (!this.rule.Pending)
        {
            return;
        }

        // What pfsear.ch said before they joined may be old, with auto-refresh off.
        var changedAt = this.rule.ChangedAt;
        if (!snapshot.Live && this.refreshedFor != changedAt)
        {
            this.refreshedFor = changedAt;
            this.session.RefreshNow();
        }

        var isChecked = snapshot.Live || snapshot.LastPollAt >= changedAt;
        if (!isChecked || snapshot.Acting || this.applier.IsBusy || !this.rule.IsDue(DateTimeOffset.UtcNow) || this.tracker.Current is not { } view)
        {
            return;
        }

        this.LogWait(this.WaitsFor(view));
        this.TrySync(view);
    }

    private void LogWait(string? waits)
    {
        if (waits != this.loggedWait && waits != null)
        {
            this.log.Information("[Party change] {Waits}", waits);
        }

        this.loggedWait = waits;
    }

    /// <summary>Follows the party on every update of the tracker's, before it tells of anything.</summary>
    /// <returns>Whether who joined and left is being taken care of, so there's nothing to tell the player yet.</returns>
    private bool Observe(ListingView? view)
    {
        if (!this.config.SyncWhenPartyChanges)
        {
            view = null;
        }

        var now = DateTimeOffset.UtcNow;
        var zoning = this.condition[ConditionFlag.BetweenAreas] || this.condition[ConditionFlag.BetweenAreas51];
        this.rule.Observe(
            view?.Recruitment.Id,
            zoning ? null : view?.Party.Members.Select(m => m.NameWithWorld).ToList(),
            view?.Party.IsLocalPlayerLeader == true,
            now);
        if (this.turnedOn && view != null && !zoning)
        {
            this.turnedOn = false;
            this.rule.CatchUp(now);
        }

        return this.IsHandling || (this.rule.Pending && view is { ListingActive: true } && IsReady(view));
    }

    private void TrySync(ListingView view)
    {
        var changes = PartyChanges(view);
        if (changes.Count == 0 || changes.Any(this.MayBeHeldFor))
        {
            this.rule.Finish();
            return;
        }

        if (!this.IsAllowed(view))
        {
            // A full party's listing is closed by the game: once someone leaves, its owner posts it again.
            if (!view.IsOwner || !changes.Any(c => c.IsLeave) || !this.rule.MayRepost(DateTimeOffset.UtcNow))
            {
                this.rule.Finish();
            }

            return;
        }

        if (view.ListingActive ? !IsReady(view) : view.CriteriaWindowOpen)
        {
            return;
        }

        var who = string.Join(", ", changes.Select(c => c.Short));
        var start = this.gameSync.Start((outcome, ok) => this.Report(who, outcome, ok));
        if (start.Refusal != null)
        {
            return;
        }

        this.log.Information("[Party change] {Who}: {Outcome}", who, start.Losses == null ? "updating pfsear.ch" : "left to the player, as open slots would go");
        this.rule.Finish();
        this.sending = start.Losses == null;
    }

    private static List<StaleChange> PartyChanges(ListingView view) => view.Freshness?.Changes.Where(c => c.IsJoin || c.IsLeave).ToList() ?? [];

    /// <summary>
    /// Whether the listing can be gone by. Not while the seats in Recruitment Criteria aren't posted yet, nor while it
    /// can't be told which seat someone took or left open until the player opens the Party Finder, nor when it differs from the
    /// recruitment in more than who's in the party.
    /// </summary>
    private static bool IsReady(ListingView view)
        => view is { CriteriaWindowOpen: false, HasLeaversSeat: false, Comparison.MatchesButForLeavers: true };

    /// <summary>
    /// The party leader with their listing up; or, once the party fills the recruitment, anyone who can update it, if
    /// someone else in the party is on it: otherwise it's a party for something else.
    /// </summary>
    private bool IsAllowed(ListingView view)
        => view.ListingActive
           || (this.IsFull(view) && view.Result.Slots.Any(s => IsKnown(s) && !IsLocalPlayer(view, s)));

    private bool IsFull(ListingView view)
    {
        var source = this.gameSync.Source().Kind;
        return source == SyncSourceKind.Party || (source == SyncSourceKind.Criteria && view.Party.Members.Count >= FullPartyRule.FullParty);
    }

    private static bool IsKnown(DesiredSlot slot) => slot.Kind == SlotKind.Seated && (slot.IsRosterMember || slot.IsOccupant);

    private static bool IsLocalPlayer(ListingView view, DesiredSlot slot)
        => view.Party.LocalCharacter is { } self && slot.MemberName == self.Name && slot.MemberWorld == self.World;

    private bool MayBeHeldFor(StaleChange change) => change.LikelyIdentities.Any(i => !this.session.IsDismissed(i));

    /// <summary>A failure shows in the window, and the tracker tells what's still out of date.</summary>
    private void Report(string who, string outcome, bool ok)
    {
        if (ok)
        {
            this.notifications.Enqueue("Updated pfsear.ch", $"{who}. {outcome}", NotificationType.Success);
        }
    }
}
