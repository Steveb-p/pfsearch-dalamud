using System;
using System.Collections.Generic;
using System.Linq;
using Tenebris.Core.Drafting;

namespace Tenebris.Core.Reconciliation;

/// <summary>For a member: the party's listing as the freshest usable source this client holds shows it.</summary>
/// <param name="Seats">The seats to compare, or null when no source is usable.</param>
/// <param name="Description">Which source and how old it is ("the party's Recruitment Criteria, open now").</param>
/// <param name="Problem">Why there's none, and what to open.</param>
/// <param name="SeatJobs">The job each member's seat records, where the source says who sits where (see <see cref="TenebrisFreshness.SeatJobsOf(IEnumerable{ListingSeat}, IReadOnlyList{SeatedMember})"/>).</param>
public sealed record MemberListingSource(IReadOnlyList<LiveSeat>? Seats, string? Description, string? Problem, IReadOnlyDictionary<string, string>? SeatJobs = null)
{
    /// <summary>
    /// In the usual order: the party's Recruitment Criteria when usable (fresh, the party's, everyone seated), else the
    /// party leader's listing as received (its details, or a page of the list) when fresh, else none.
    /// </summary>
    /// <param name="party">The party, with content ids and the party leader marked.</param>
    public static MemberListingSource Choose(CriteriaSnapshot? criteria, CapturedListing? captured, IReadOnlyList<SeatedMember> party, DateTimeOffset now)
    {
        var why = new List<string>();
        if (criteria != null)
        {
            criteria = JoinedSince.Seat(criteria, party);
            var check = CriteriaCheck.Evaluate(criteria, party, now);
            if (check.Usable)
            {
                var ids = party.Select(m => m.ContentId).Where(id => id != 0).ToHashSet();
                return new MemberListingSource(
                    ListingDiff.SeatsOf(criteria.Seats, ids),
                    "the party's Recruitment Criteria, " + (criteria.WindowOpen ? "open now" : $"seen {MemberSyncBuilder.FormatAge(now - criteria.SeenAt)} ago"),
                    null,
                    TenebrisFreshness.SeatJobsOf(criteria.Seats, party));
            }

            why.Add(check.Reason);
        }

        var leader = party.FirstOrDefault(m => m.IsPartyLeader);
        if (leader != null && captured != null && captured.IsListingOf(leader))
        {
            var age = MemberSyncBuilder.FormatAge(captured.Age(now));
            if (captured.IsFresh(now))
            {
                captured = JoinedSince.Seat(captured, party);
                return new MemberListingSource(
                    ListingDiff.SeatsOf(captured),
                    captured.FromDetails ? $"the party's listing details, seen {age} ago" : $"the party's listing as the Party Finder list showed it {age} ago",
                    null,
                    TenebrisFreshness.SeatJobsOf(captured, party));
            }

            why.Add($"The party's listing was last seen {age} ago.");
        }

        why.Add("To check the party's listing, open its Recruitment Criteria, or your party's listing's details, in the Party Finder.");
        return new MemberListingSource(null, null, string.Join(" ", why));
    }
}
