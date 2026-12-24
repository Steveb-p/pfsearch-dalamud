using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Interface.ImGuiNotification;
using Tenebris.Core.Drafting;
using Tenebris.Core.Model;
using Tenebris.Core.Reconciliation;
using Tenebris.Game;

namespace Tenebris.Services;

/// <summary>How starting a sync went.</summary>
/// <param name="Refusal">Why it can't be sent.</param>
/// <param name="Losses">Not sent: it'd take these slots away, which the player has to agree to.</param>
internal sealed record SyncStart(string? Refusal, IReadOnlyList<LostSlot>? Losses = null);

/// <summary>
/// "Update tenebris from the game": sends the party's listing and the party (read locally) to tenebris, which reshapes
/// the recruitment to match. Only ever on the player's click or <c>/tenebris sync</c>; never automatic. Framework thread.
/// </summary>
/// <remarks>
/// Four sources, chosen by <see cref="SyncSource.Choose"/>: the party leader's own listing, read from the game's
/// recruitment data; or, for a member (typically a co-leader) when someone else leads the party, the party's
/// Recruitment Criteria as this client last held them (<see cref="CriteriaWatcher"/>), else the party leader's listing
/// as this client last received it while the player browsed the Party Finder (<see cref="ListingCapture"/>). Once the
/// party fills the recruitment and the game closes the listing, the party alone, for either of them.
/// </remarks>
internal sealed class GameSync(
    TenebrisSession session,
    ListingTracker tracker,
    PartySnapshotProvider partyProvider,
    ListingReader listingReader,
    ListingCapture listingCapture,
    CriteriaWatcher criteriaWatcher,
    JobPicks picks,
    NotificationService notifications)
{
    /// <summary>Which source a sync would use right now, or why there's none.</summary>
    public SyncSource Source()
    {
        var (state, recruitment) = session.GetPartyRecruitment();
        if (state != RecruitmentState.Open || recruitment == null)
        {
            return new SyncSource(SyncSourceKind.None,
                state == RecruitmentState.NoneOpen ? "None of your open recruitments on pfsear.ch is for this party." : "pfsear.ch hasn't answered yet.");
        }

        if (recruitment.IsClosedAt(DateTimeOffset.UtcNow))
        {
            return new SyncSource(SyncSourceKind.None, "The recruitment is closed.");
        }

        var party = partyProvider.Capture();
        return this.GameSource(party, DateTimeOffset.UtcNow, Fills(recruitment, party));
    }

    /// <summary>Which game data a sync or a draft would read, whatever tenebris has open.</summary>
    /// <param name="partyFull">The party fills the open recruitment; a draft has none to fill.</param>
    public SyncSource GameSource(PartySnapshot party, DateTimeOffset now, bool partyFull = false)
    {
        if (!party.IsLoggedIn)
        {
            return new SyncSource(SyncSourceKind.None, "Log in to a character first.");
        }

        return SyncSource.Choose(
            party.IsLocalPlayerLeader,
            GameUi.IsRecruiting(),
            party.IsInParty ? party.PartyLeader() : null,
            this.CriteriaCheck(party, now),
            listingCapture.Latest,
            now,
            party.IsInParty && partyFull);
    }

    private bool Fills(Recruitment recruitment, PartySnapshot party)
        => PartySyncBuilder.Fills(party.Members.Count, recruitment.Slots.Count, ReservedSlots(Reconciler.Compute(recruitment, party.Members, picks.Over(null))));

    private static int ReservedSlots(ReconcileResult result) => result.Slots.Count(s => s.Kind == SlotKind.Reserved);

    /// <summary>For a member: whether the Recruitment Criteria this client holds can stand for the party; null if never seen.</summary>
    public CriteriaCheck? CriteriaCheck() => this.CriteriaCheck(partyProvider.Capture(), DateTimeOffset.UtcNow);

    private CriteriaCheck? CriteriaCheck(PartySnapshot party, DateTimeOffset now)
        => party.IsInParty && !party.IsLocalPlayerLeader && criteriaWatcher.Current() is { } criteria
            ? EvaluateCriteria(criteria, party.ToSeatedMembers(), now)
            : null;

    private static CriteriaCheck EvaluateCriteria(CriteriaSnapshot criteria, IReadOnlyList<SeatedMember> members, DateTimeOffset now)
        => Core.Drafting.CriteriaCheck.Evaluate(JoinedSince.Seat(criteria, members), members, now);

    /// <summary>The party leader's listing as last received, when there is one from the current party leader.</summary>
    public CapturedListing? CapturedForCurrentLeader()
    {
        var party = partyProvider.Capture();
        return party.IsInParty && !party.IsLocalPlayerLeader && party.PartyLeader() is { } leader && listingCapture.Latest is { } latest
               && latest.IsListingOf(leader)
            ? latest
            : null;
    }

    /// <summary>Has a party member tenebris doesn't have yet on this job from the next sync on.</summary>
    public void PickJob(string name, string world, string job)
    {
        picks.Pick(name, world, job);
        tracker.Update(force: true);
    }

    /// <summary>Starts a sync, or says why it can't (blockers included).</summary>
    /// <param name="fromCommand">Report the outcome as a notification too (the window shows it otherwise).</param>
    /// <param name="agreed">The slots the player agreed to lose; asked again when it'd take others by now.</param>
    public SyncStart Start(bool fromCommand, IReadOnlyList<LostSlot>? agreed = null)
    {
        var source = this.Source();
        if (source.Kind == SyncSourceKind.None)
        {
            return new SyncStart(source.Reason);
        }

        if (session.GetPartyRecruitment().Recruitment is not { } recruitment)
        {
            return new SyncStart("None of your open recruitments on pfsear.ch is for this party.");
        }

        var party = partyProvider.Capture();
        tracker.Update(force: true);
        var reservedSlots = tracker.Current?.Result.Slots.Where(s => s.Kind == SlotKind.Reserved).ToList() ?? [];
        var reserved = reservedSlots.Count;
        var reservedJobs = reservedSlots.Select(s => s.JoinMask).ToList();

        var members = picks.Settle(party.ToSeatedMembers(), recruitment);
        SyncDraft draft;
        ulong? listingId = null;
        if (source.Kind == SyncSourceKind.Criteria)
        {
            if (criteriaWatcher.Current() is not { } criteria)
            {
                return new SyncStart("The Recruitment Criteria aren't available any more.");
            }

            draft = CriteriaSyncBuilder.Build(JoinedSince.Seat(criteria, members), members, reserved, DateTimeOffset.UtcNow, reservedJobs);
        }
        else if (source.Kind == SyncSourceKind.OwnListing)
        {
            if (listingReader.Read(out var error) is not { } read)
            {
                return new SyncStart(error);
            }

            draft = SyncDraftBuilder.Build(read.Listing, members, reserved, reservedJobs: reservedJobs);
            listingId = listingReader.ReadListingId();
        }
        else if (source.Kind == SyncSourceKind.Party)
        {
            draft = PartySyncBuilder.Build(members, reserved);
        }
        else
        {
            if (listingCapture.Latest is not { } captured)
            {
                return new SyncStart("The party's listing isn't available any more.");
            }

            draft = MemberSyncBuilder.Build(captured, members, reserved, DateTimeOffset.UtcNow, reservedJobs);
            listingId = captured.ListingId;
        }

        if (!draft.CanSend)
        {
            return new SyncStart(string.Join(" ", draft.Blockers));
        }

        // The party alone fills the recruitment: every open slot is taken by someone.
        var losses = source.Kind == SyncSourceKind.Party ? [] : SyncLosses.Of(recruitment, draft.Seats);
        if (losses.Count > 0 && (agreed == null || !SyncLosses.Same(losses, agreed)))
        {
            return new SyncStart(null, losses);
        }

        session.Sync(draft.ToRequest() with { ListingId = ListingIds.Format(listingId) }, fromCommand
            ? (outcome, ok) => notifications.Enqueue("Update pfsear.ch from the game", outcome, ok ? NotificationType.Success : NotificationType.Warning)
            : null);
        return new SyncStart(null);
    }
}
