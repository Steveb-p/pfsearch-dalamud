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
/// Updates pfsear.ch from the game (<see cref="GameSync"/>) once someone joined the party (<see cref="JoinRule"/>), while
/// <see cref="Configuration.SyncWhenSomeoneJoins"/> is on. Reads the party locally and only talks to pfsear.ch; framework thread.
/// </summary>
/// <remarks>
/// Stricter than the button, as nobody looks at what it sends: only when the join is all that changed. When the listing
/// also differs from the recruitment, open slots would go, or the newcomer may be who a slot is held for, it's left to
/// the player, and they're told as they'd be with the setting off.
/// </remarks>
internal sealed class JoinSync
{
    private static readonly TimeSpan UpdateInterval = TimeSpan.FromSeconds(1);

    private readonly Configuration config;
    private readonly PfSearchSession session;
    private readonly ListingTracker tracker;
    private readonly GameSync gameSync;
    private readonly PartyFinderApplier applier;
    private readonly ICondition condition;
    private readonly NotificationService notifications;
    private readonly JoinRule rule = new();
    private DateTimeOffset? refreshedFor;
    private bool sending;
    private DateTime nextUpdate = DateTime.MinValue;

    public JoinSync(
        Configuration config,
        PfSearchSession session,
        ListingTracker tracker,
        GameSync gameSync,
        PartyFinderApplier applier,
        ICondition condition,
        NotificationService notifications)
    {
        this.config = config;
        this.session = session;
        this.tracker = tracker;
        this.gameSync = gameSync;
        this.applier = applier;
        this.condition = condition;
        this.notifications = notifications;
        tracker.HandlesJoins = this.Observe;
    }

    /// <summary>A join is being taken care of: waited out, or on its way to pfsear.ch.</summary>
    public bool IsHandlingJoin => this.rule.IsWaiting(DateTimeOffset.UtcNow) || this.sending;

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

        this.TrySync(view);
    }

    /// <summary>Follows the party on every update of the tracker's, before it tells of anything.</summary>
    /// <returns>Whether a join is being taken care of, so there's nothing to tell the player yet.</returns>
    private bool Observe(ListingView? view)
    {
        if (!this.config.SyncWhenSomeoneJoins)
        {
            view = null;
        }

        var zoning = this.condition[ConditionFlag.BetweenAreas] || this.condition[ConditionFlag.BetweenAreas51];
        this.rule.Observe(
            view?.Recruitment.Id,
            zoning ? null : view?.Party.Members.Select(m => m.NameWithWorld).ToList(),
            view?.Party.IsLocalPlayerLeader == true,
            DateTimeOffset.UtcNow);
        return this.IsHandlingJoin;
    }

    private void TrySync(ListingView view)
    {
        var joins = view.Freshness?.Changes.Where(c => c.IsJoin).ToList() ?? [];
        if (joins.Count == 0 || joins.Any(this.MayBeHeldFor) || !this.IsAllowed(view))
        {
            this.rule.Finish();
            return;
        }

        // The seats in Recruitment Criteria aren't posted yet, or it can't be told which seat they took until the player
        // opens the Party Finder, or the listing differs from the recruitment in more than who joined. Tried again.
        if (view.CriteriaWindowOpen || (view.ListingActive && view.Comparison is not { Matches: true }))
        {
            return;
        }

        var who = string.Join(", ", joins.Select(c => c.Short));
        var start = this.gameSync.Start((outcome, ok) => this.Report(who, outcome, ok));
        if (start.Refusal != null)
        {
            return;
        }

        this.rule.Finish();
        this.sending = start.Losses == null;
    }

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
