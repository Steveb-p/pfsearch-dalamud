using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin.Services;
using Tenebris.Core.Model;
using Tenebris.Core.Reconciliation;
using Tenebris.Game;

namespace Tenebris.Services;

/// <param name="ListingActive">Whether the leader's Party Finder listing is up right now.</param>
/// <param name="ComparedToApplied">Whether <see cref="Changes"/> is a diff against the last applied state (false: everything is listed as not applied yet).</param>
internal sealed record ListingView(
    Recruitment Recruitment,
    PartySnapshot Party,
    ReconcileResult Result,
    IReadOnlyList<PendingChange> Changes,
    bool ListingActive,
    bool ComparedToApplied)
{
    public bool NeedsApply => this.Changes.Any(c => c.RequiresApply);
}

/// <summary>
/// Recomputes, about once a second on the framework thread, what the listing should look like (reconciler) and what
/// differs from the last applied state (diff). Reading the party is local; nothing is sent to the game server.
/// </summary>
internal sealed class ListingTracker(
    Configuration config,
    Action saveConfig,
    TenebrisSession session,
    PartySnapshotProvider partyProvider,
    NotificationService notifications,
    IPluginLog log)
{
    private static readonly TimeSpan UpdateInterval = TimeSpan.FromSeconds(1);

    private DateTime nextUpdate = DateTime.MinValue;
    private HashSet<string> notifiedChangeKeys = [];
    private int notifiedRecruitmentId;

    public ListingView? Current { get; private set; }

    public void Update(bool force = false)
    {
        var now = DateTime.UtcNow;
        if (!force && now < this.nextUpdate)
        {
            return;
        }

        this.nextUpdate = now + UpdateInterval;

        var (state, recruitment) = session.GetRecruitment();
        if (session.TakeCreatedOrigin() is { } created)
        {
            config.Origin = created;
            config.LastApplied = null;
            saveConfig();
        }

        if (config.Origin is { } staleOrigin
            && staleOrigin.IsStale(state == RecruitmentState.NoneOpen, state == RecruitmentState.Open ? recruitment?.Id : null))
        {
            config.Origin = null;
            saveConfig();
        }

        // The applied state describes one recruitment's listing. When tenebris says another one is open now, or none
        // is (closed, expired), it no longer describes anything: drop it rather than diff a new one against it.
        if (config.LastApplied is { } stale
            && stale.IsStale(state == RecruitmentState.NoneOpen, state == RecruitmentState.Open ? recruitment?.Id : null))
        {
            log.Information(state == RecruitmentState.NoneOpen
                ? $"Recruitment #{stale.RecruitmentId} is no longer open; forgetting its applied listing state."
                : $"Recruitment #{recruitment!.Id} replaced #{stale.RecruitmentId}; forgetting the old applied listing state.");
            config.LastApplied = null;
            saveConfig();
        }

        var party = partyProvider.Capture();
        if (state != RecruitmentState.Open || recruitment == null || !party.IsLoggedIn)
        {
            // Nothing open: nothing to keep the listing in line with, so no "change needed" notifications either.
            this.Current = null;
            this.notifiedChangeKeys = [];
            return;
        }

        var listingActive = GameUi.IsRecruiting();
        var result = Reconciler.Compute(recruitment, party.Members, config.Origin);
        if (config.Origin is { RecordListingPending: true } origin && origin.RecruitmentId == recruitment.Id && listingActive)
        {
            // Drafted from this very listing: it already looks like the recruitment, so start from "applied".
            log.Information($"Recruitment #{recruitment.Id} was opened from the live listing; recording the listing as matching it.");
            config.LastApplied = AppliedListingState.FromDesired(recruitment.Id, recruitment.Revision, result.Slots, DateTimeOffset.UtcNow);
            origin.RecordListingPending = false;
            saveConfig();
        }

        var applied = listingActive ? config.LastApplied : null;
        var changes = ListingDiff.Compute(result.Slots, applied, recruitment.Id);
        var compared = applied != null && applied.RecruitmentId == recruitment.Id;

        if (compared && ListingDiff.CanAcknowledgeWithoutApply(changes))
        {
            // Someone joined into an open slot, or a reservation moved while the slot stays omitted: the listing is
            // already right, so take this as the new model of it instead of nagging.
            log.Information("Listing still matches; recording: " + string.Join("; ", changes.Select(c => c.Description)));
            config.LastApplied = AppliedListingState.FromDesired(recruitment.Id, recruitment.Revision, result.Slots, config.LastApplied!.AppliedAt);
            saveConfig();
            changes = [];
        }

        this.Current = new ListingView(recruitment, party, result, changes, listingActive, compared);
        this.NotifyAboutNewChanges(recruitment, changes, listingActive && compared);
    }

    /// <summary>Records the current desired state as what the listing now looks like (after Apply, or by hand).</summary>
    public void MarkApplied(Recruitment recruitment, IReadOnlyList<DesiredSlot> slots)
    {
        config.LastApplied = AppliedListingState.FromDesired(recruitment.Id, recruitment.Revision, slots, DateTimeOffset.UtcNow);
        saveConfig();
        this.notifiedChangeKeys.Clear();
        this.Update(force: true);
    }

    public void ForgetApplied()
    {
        config.LastApplied = null;
        saveConfig();
        this.notifiedChangeKeys.Clear();
        this.Update(force: true);
    }

    private void NotifyAboutNewChanges(Recruitment recruitment, IReadOnlyList<PendingChange> changes, bool listingTracked)
    {
        if (this.notifiedRecruitmentId != recruitment.Id)
        {
            this.notifiedRecruitmentId = recruitment.Id;
            this.notifiedChangeKeys = [];
        }

        // Only nag about a live listing the plugin has applied before; without one there's nothing to keep in line.
        if (!listingTracked)
        {
            return;
        }

        var required = changes.Where(c => c.RequiresApply).ToList();
        var fresh = required.Where(c => !this.notifiedChangeKeys.Contains(c.Key)).ToList();
        this.notifiedChangeKeys = required.Select(c => c.Key).ToHashSet();
        if (fresh.Count == 0)
        {
            return;
        }

        notifications.Enqueue(
            "Party Finder change needed",
            string.Join("\n", fresh.Select(c => c.Description)) + "\nOpen /tenebris and press Apply to Party Finder.",
            NotificationType.Warning);
    }
}
