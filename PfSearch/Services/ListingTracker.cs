using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin.Services;
using PfSearch.Core.Drafting;
using PfSearch.Core.Model;
using PfSearch.Core.Reconciliation;
using PfSearch.Game;

namespace PfSearch.Services;

/// <param name="IsOwner">The local player leads the party: the listing is theirs (up or not), and only they can change it.</param>
/// <param name="ListingActive">For the owner: their listing is up right now.</param>
/// <param name="Comparison">The listing compared with the recruitment; null when the owner has no listing up.</param>
/// <param name="Changes">What differs (the owner's wording, or what a member asks the party leader); every slot when no listing is up.</param>
/// <param name="Source">For a member: what the comparison read, and how old it is.</param>
/// <param name="CriteriaWindowOpen">Recruitment Criteria is open: for the owner, the comparison reads what's in that window, not posted yet.</param>
/// <param name="PrivacyChange">For the owner: the listing is private with another password than the recruitment's, or isn't private while only reserved members are left to join. Also in <paramref name="Changes"/>.</param>
/// <param name="Freshness">Whether pfsear.ch is up to date with the party in game (what a sync would change); separate from the listing.</param>
/// <param name="HasLeaversSeat">For the owner: the game still has someone who left in the listing's seats (<see cref="ListingDiff.HasLeaver"/>).</param>
internal sealed record ListingView(
    Recruitment Recruitment,
    PartySnapshot Party,
    ReconcileResult Result,
    bool IsOwner,
    bool ListingActive,
    ListingComparison? Comparison,
    IReadOnlyList<PendingChange> Changes,
    string? Source,
    bool CriteriaWindowOpen,
    PendingChange? PrivacyChange = null,
    PfSearchFreshness? Freshness = null,
    bool HasLeaversSeat = false)
{
    /// <summary>In the party without a slot, in it or on pfsear.ch: their job can only be changed apart from the slots.</summary>
    public IReadOnlyList<PartyMember> WithoutSlot => [.. this.Result.UnplacedMembers, .. this.Result.OutsideRoster];

    /// <summary>Someone's on no job a slot takes, which stops a sync until one is picked for them.</summary>
    public bool NeedsJob => this.WithoutSlot.Any(m => !JobPicks.IsUsable(m.HoldsSeatAs));

    public bool PfSearchUpToDate => this.Freshness is not { UpToDate: false };

    public bool NeedsApply => this.IsOwner && this.Changes.Any(c => c.RequiresApply);

    /// <summary>The seats match and, on a private listing, so does the password.</summary>
    public bool ListingMatches => this.Comparison is { Matches: true } && this.PrivacyChange == null;
}

/// <summary>
/// Recomputes, about once a second on the framework thread, what the listing should look like (reconciler) and how
/// the party's listing compares with it: the owner's live listing, read from the game, or for a member the freshest
/// data their client holds (Recruitment Criteria, the listing's details, or the list). All local; nothing is sent to
/// the game server.
/// </summary>
internal sealed class ListingTracker(
    PfSearchSession session,
    PartySnapshotProvider partyProvider,
    ListingReader listingReader,
    CriteriaWatcher criteriaWatcher,
    ListingCapture listingCapture,
    IGameGui gameGui,
    JobPicks picks,
    NotificationService notifications)
{
    private static readonly TimeSpan UpdateInterval = TimeSpan.FromSeconds(1);

    private DateTime nextUpdate = DateTime.MinValue;
    private HashSet<string> notifiedChangeKeys = [];
    private HashSet<string> notifiedStaleKeys = [];
    private Guid notifiedRecruitmentId;
    private bool memberNotified;
    private (Guid Recruitment, ulong Listing)? recordedListing;

    public ListingView? Current { get; private set; }

    /// <summary>Told of every update (null: nothing open), and says whether who joined and left is being taken care of, so not to be notified of yet.</summary>
    public Func<ListingView?, bool>? HandlesPartyChanges { get; set; }

    public void Update(bool force = false)
    {
        var utcNow = DateTime.UtcNow;
        if (!force && utcNow < this.nextUpdate)
        {
            return;
        }

        this.nextUpdate = utcNow + UpdateInterval;

        var party = partyProvider.Capture();
        session.SetCharacter(party.IsLoggedIn, party.LocalCharacter);
        session.FollowParty(ListingIds.Format(this.PartyListingId()));
        var (state, recruitment) = session.GetPartyRecruitment();
        if (state != RecruitmentState.Open || recruitment == null || !party.IsLoggedIn)
        {
            // Nothing open: nothing to keep the listing in line with, so no "change needed" notifications either.
            this.Current = null;
            this.HandlesPartyChanges?.Invoke(null);
            this.notifiedChangeKeys = [];
            this.notifiedStaleKeys = [];
            this.memberNotified = false;
            return;
        }

        if (this.notifiedRecruitmentId != recruitment.Id)
        {
            this.notifiedRecruitmentId = recruitment.Id;
            this.notifiedChangeKeys = [];
            this.notifiedStaleKeys = [];
            this.memberNotified = false;
        }

        picks.Prune(recruitment, party.Members);
        var criteriaOpen = GameUi.IsAddonOpen(gameGui, PartyFinderUi.ConditionAddon);
        this.Current = party.IsLocalPlayerLeader
            ? this.OwnerView(recruitment, party, criteriaOpen)
            : this.MemberView(recruitment, party, criteriaOpen, DateTimeOffset.UtcNow);

        var handled = this.HandlesPartyChanges?.Invoke(this.Current) == true;
        if (party.IsLocalPlayerLeader)
        {
            this.RecordPostedListing(recruitment, party);
            this.NotifyOwner(this.Current, handled);
        }
        else
        {
            this.NotifyMember(this.Current);
        }

        this.NotifyStale(this.Current, handled);
    }

    /// <summary>The game's id of the party's listing: the player's own, or the party leader's as last received.</summary>
    private ulong? PartyListingId()
    {
        var party = partyProvider.Capture();
        if (!party.IsLoggedIn)
        {
            return null;
        }

        if (!party.IsInParty || party.IsLocalPlayerLeader)
        {
            return GameUi.IsRecruiting() ? listingReader.ReadListingId() : null;
        }

        return party.PartyLeader() is { } leader && listingCapture.Latest is { } latest && latest.IsListingOf(leader) ? latest.ListingId : null;
    }

    /// <summary>Tells pfsear.ch about the owner's listing once its id isn't the one the recruitment has: posted again, or never recorded.</summary>
    private void RecordPostedListing(Recruitment recruitment, PartySnapshot party)
    {
        if (!GameUi.IsRecruiting()
            || listingReader.ReadListingId() is not { } listingId
            || ListingIds.Format(listingId) == recruitment.ListingId
            || this.recordedListing == (recruitment.Id, listingId)
            || party.Members.FirstOrDefault(m => m.IsLocalPlayer) is not { } self)
        {
            return;
        }

        this.recordedListing = (recruitment.Id, listingId);
        session.RecordListing(recruitment.Id, new CharacterName(self.Name, self.World), listingId);
    }

    private ListingView OwnerView(Recruitment recruitment, PartySnapshot party, bool criteriaOpen)
    {
        var recruiting = GameUi.IsRecruiting();
        var error = "";
        var listing = recruiting ? listingReader.ReadSeats(out error) : null;
        var seatJobs = listing != null ? PfSearchFreshness.SeatJobsOf(listing.Seats, party.ToSeatedMembers()) : null;
        var result = Reconciler.Compute(recruitment, party.Members, picks.Over(seatJobs));

        // Posted private with the password while only reserved members are left to join.
        var privatePassword = result.LetInReserved ? recruitment.Password : null;
        if (!recruiting)
        {
            var posting = ListingDiff.WithoutListing(result.Slots).ToList();
            if (privatePassword != null)
            {
                posting.Add(new PendingChange(-1, ChangeKind.NotPosted, true, $"Private, with the recruitment's password {privatePassword}", "NotPosted|private"));
            }

            return new ListingView(recruitment, party, result, true, false, null, posting, null, criteriaOpen,
                Freshness: PfSearchFreshness.Compare(recruitment, result));
        }

        var comparison = listing != null
            ? ListingDiff.Compare(result.Slots, ListingDiff.SeatsOf(JoinedSince.Seat(listing, picks.Settle(party.ToSeatedMembers(), recruitment)).Seats, PartyIds(party)), party.Members.Count)
            : ListingComparison.NotCompared(error);
        var live = listingReader.ReadPrivacy();
        var freshness = PfSearchFreshness.Compare(recruitment, result, seatJobs);
        // Private or not is the leader's to choose otherwise, but a private one takes the password pfsear.ch gives out.
        var privacy = live != null && (result.LetInReserved || live.IsPrivate) ? ListingPassword.Compare(recruitment.Password, live) : null;
        var changes = privacy == null ? comparison.ForOwner() : [.. comparison.ForOwner(), privacy];
        return new ListingView(recruitment, party, result, true, true, comparison, changes, null, criteriaOpen, privacy, freshness,
            listing != null && ListingDiff.HasLeaver(listing.Seats, PartyIds(party)));
    }

    /// <summary>The party's listing as the freshest usable source shows it: Recruitment Criteria, then the listing (details or list).</summary>
    private ListingView MemberView(Recruitment recruitment, PartySnapshot party, bool criteriaOpen, DateTimeOffset now)
    {
        var source = MemberListingSource.Choose(criteriaWatcher.Current(), listingCapture.Latest, party.ToSeatedMembers(), now);
        var result = Reconciler.Compute(recruitment, party.Members, picks.Over(source.SeatJobs));
        var comparison = source.Seats != null
            ? ListingDiff.Compare(result.Slots, source.Seats, party.Members.Count)
            : ListingComparison.NotCompared(source.Problem ?? "");
        return new ListingView(recruitment, party, result, false, false, comparison, comparison.ForMember(), source.Description, criteriaOpen,
            Freshness: PfSearchFreshness.Compare(recruitment, result, source.SeatJobs));
    }

    private static HashSet<ulong> PartyIds(PartySnapshot party) => party.ContentIds.Where(id => id != 0).ToHashSet();

    /// <summary>That the listing and the recruitment differ, for each new difference, while the owner's listing is up and not being edited.</summary>
    private void NotifyOwner(ListingView view, bool partyHandled)
    {
        if (!view.ListingActive || (view.Comparison is not { Compared: true } && view.PrivacyChange == null) || view.CriteriaWindowOpen)
        {
            // Not up, unreadable, or mid-edit in Recruitment Criteria (the masks there aren't posted yet): keep quiet.
            return;
        }

        // The seats of those who left, which the recruitment takes over.
        var leavers = partyHandled && view.Comparison is { } comparison
            ? comparison.Mismatches.Where(ListingComparison.IsLeavers).Select(m => m.Slot!.Position).ToHashSet()
            : [];
        var required = view.Changes.Where(c => c.RequiresApply && !leavers.Contains(c.Position)).ToList();
        var fresh = required.Where(c => !this.notifiedChangeKeys.Contains(c.Key)).ToList();
        this.notifiedChangeKeys = required.Select(c => c.Key).ToHashSet();
        if (fresh.Count == 0)
        {
            return;
        }

        notifications.Enqueue(
            "Your listing differs from the recruitment",
            string.Join("\n", fresh.Select(c => c.Description)) + "\nOpen /pfsearch to change either the listing or the recruitment.",
            NotificationType.Warning);
    }

    /// <summary>"pfsear.ch is out of date" for each new way pfsear.ch is behind the party (leader or co-leader: whoever runs the plugin).</summary>
    private void NotifyStale(ListingView view, bool partyHandled)
    {
        var changes = (view.Freshness?.Changes ?? []).Where(c => !partyHandled || !(c.IsJoin || c.IsLeave) || c.LikelyIdentities.Any()).ToList();
        var fresh = changes.Where(c => !this.notifiedStaleKeys.Contains(c.Key)).ToList();
        this.notifiedStaleKeys = changes.Select(c => c.Key).ToHashSet();
        if (fresh.Count == 0)
        {
            return;
        }

        var asking = fresh.Where(c => c.LikelyIdentities.Any()).ToList();
        var syncable = fresh.Where(c => c.Correction == null && !asking.Contains(c)).ToList();
        var parts = fresh.Where(c => c.Correction != null)
            .Select(c => $"{c.Short}: press \"Record as {c.Correction!.Job}\" in /pfsearch.")
            .Concat(asking.Select(c => $"{c.Short}: is this {c.LikelyIdentities.First().HeldFor}? Answer in /pfsearch, then update pfsear.ch from the game."))
            .ToList();
        if (syncable.Count > 0)
        {
            parts.Insert(0, string.Join(", ", syncable.Select(c => c.Short)) + "; update pfsear.ch from the game (/pfsearch sync).");
        }

        notifications.Enqueue("pfsear.ch is out of date", string.Join(" ", parts), NotificationType.Info);
    }

    /// <summary>For a member: once when the party's listing starts differing, worded to pass on to the party leader.</summary>
    private void NotifyMember(ListingView view)
    {
        if (view.Comparison is not { Compared: true } comparison)
        {
            return;
        }

        if (comparison.Matches)
        {
            this.memberNotified = false;
            return;
        }

        if (this.memberNotified)
        {
            return;
        }

        this.memberNotified = true;
        notifications.Enqueue(
            "Party listing differs from the recruitment",
            string.Join("\n", view.Changes.Select(c => c.Description)) + "\nOnly the party leader can change the listing.",
            NotificationType.Info);
    }
}
