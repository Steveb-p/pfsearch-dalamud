using System;
using System.Linq;
using PfSearch.Core.Drafting;
using PfSearch.Game;

namespace PfSearch.Services;

/// <summary>
/// Drafts a recruitment out of the party's Party Finder listing as this client has it: the party leader's own listing,
/// or for a member the party's Recruitment Criteria, then the party leader's listing (details, or the list) — the same
/// sources, in the same order, as a sync. One for later can be drafted for any duty instead. Reads the game locally; sends nothing. Framework thread.
/// </summary>
internal sealed class DraftFactory(
    GameSync gameSync,
    PartySnapshotProvider partyProvider,
    ListingReader listingReader,
    ListingCapture listingCapture,
    CriteriaWatcher criteriaWatcher)
{
    /// <summary>Whether a draft could be attempted right now, and from what (or why not).</summary>
    public SyncSource Source() => gameSync.GameSource(partyProvider.Capture(), DateTimeOffset.UtcNow);

    /// <summary>Whether one can be planned: that only takes a character to lead it.</summary>
    public bool CanPlan => partyProvider.Capture().IsLoggedIn;

    /// <summary>Drafts one for later, for any duty, whatever the party or its listing is for now.</summary>
    /// <param name="duty">Null for none in particular.</param>
    /// <param name="picks">The job picked for the leader by hand.</param>
    public RecruitmentDraft Plan(PlannableDuty? duty, JobPicks picks)
        => RecruitmentDraftBuilder.Plan(picks.Settle(partyProvider.Capture().ToSeatedMembers()).FirstOrDefault(m => m.IsLocalPlayer), duty);

    /// <param name="picks">The jobs picked for members by hand.</param>
    /// <returns>The draft (which may still carry blockers), or null with why none could be made.</returns>
    /// <param name="leadYourself">For a member: the local player leads it, rather than the party leader.</param>
    public RecruitmentDraft? Build(out string error, bool leadYourself = false, JobPicks? picks = null)
    {
        var now = DateTimeOffset.UtcNow;
        var party = partyProvider.Capture();
        var members = (picks ?? new JobPicks()).Settle(party.ToSeatedMembers());
        var source = gameSync.GameSource(party, now);
        error = "";
        switch (source.Kind)
        {
            case SyncSourceKind.OwnListing:
                if (listingReader.Read(out error) is not { } read)
                {
                    return null;
                }

                return RecruitmentDraftBuilder.Build(read.Listing, members, read.Duty, listingId: listingReader.ReadListingId()).WithParty(members);

            case SyncSourceKind.Criteria when criteriaWatcher.Current() is { } criteria:
                return RecruitmentDraftBuilder.FromSeats(
                    CriteriaSyncBuilder.Build(JoinedSince.Seat(criteria, members), members, 0, now),
                    members,
                    criteria.Duty ?? ResolvedDuty.None("The criteria have no duty."),
                    criteria.Comment,
                    criteria.Seats.Count,
                    "the party's Recruitment Criteria",
                    leadYourself).WithParty(members);

            case SyncSourceKind.CapturedListing when listingCapture.Latest is { } captured:
                return RecruitmentDraftBuilder.FromSeats(
                    MemberSyncBuilder.Build(captured, members, 0, now),
                    members,
                    captured.Duty,
                    captured.Comment,
                    captured.PartySize,
                    captured.FromDetails ? "the party's listing details" : "the party's listing in the Party Finder",
                    leadYourself,
                    captured.ListingId).WithParty(members);

            default:
                error = source.Kind == SyncSourceKind.None ? source.Reason : "That data isn't available any more.";
                return null;
        }
    }
}
