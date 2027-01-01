using System;
using System.Collections.Generic;
using System.Linq;
using PfSearch.Core.Jobs;
using PfSearch.Core.Model;

namespace PfSearch.Core.Drafting;

/// <summary>
/// Builds the sync body for a party member who isn't the party leader, from the party's listing as this client last
/// received it while browsing the Party Finder, plus the party list. Same body as the leader's sync.
/// </summary>
/// <remarks>
/// The listing only says which job sits in each filled seat, so filled seats are matched to party members by job:
/// the party leader to seat 1 (the game always seats them there), everyone else in seat order, in party order among
/// members on the same job. If the listing and the party don't line up (a different number of people, or a job
/// nobody in the party is on), the listing is out of date and nothing is guessed, except for whoever joined since when
/// there's one seat they can have taken (<see cref="JoinedSince"/>).
/// </remarks>
public static class MemberSyncBuilder
{
    /// <param name="party">Everyone in the party in party order, with the party leader marked.</param>
    /// <param name="reservedSlots">Slots pfsear.ch will keep on top of the seats (accepted members not in the party).</param>
    /// <param name="reservedJobs">For each reserved slot, the jobs its member joins as: open seats left for them aren't sent (<see cref="ReservedSeats"/>).</param>
    public static SyncDraft Build(CapturedListing listing, IReadOnlyList<SeatedMember> party, int reservedSlots, DateTimeOffset now, IReadOnlyList<ulong>? reservedJobs = null)
    {
        return BuildSeats(JoinedSince.Seat(listing, party), party, reservedSlots, now, reservedJobs ?? []).WithGuessedLabels(listing.PartySize);
    }

    private static SyncDraft BuildSeats(CapturedListing listing, IReadOnlyList<SeatedMember> party, int reservedSlots, DateTimeOffset now, IReadOnlyList<ulong> reservedJobs)
    {
        var blockers = new List<string>();
        var warnings = new List<string>();

        if (!listing.IsFresh(now))
        {
            blockers.Add($"Your party's listing was last seen {FormatAge(listing.Age(now))} ago. Open the Party Finder and find it again first.");
        }

        if (listing.Parties > 1)
        {
            blockers.Add("That's an alliance listing; only normal parties can be synced.");
        }

        var shown = listing.ShownSeats();
        var filled = shown.Where(s => s.IsFilled).ToList();
        if (filled.Count != listing.SlotsFilled)
        {
            warnings.Add($"The listing says {listing.SlotsFilled} seat(s) are filled but shows {filled.Count}.");
        }

        if (filled.Count != party.Count)
        {
            blockers.Add($"The listing shows {filled.Count} people in the party, but your party has {party.Count}. "
                         + "It's out of date: open Recruitment Criteria for your party, or find its listing again in the Party Finder.");
            return new SyncDraft([], blockers, warnings);
        }

        // A listing's details also say who sits where: when every filled seat names someone in the party, use that
        // exactly instead of matching by job.
        var byId = party.Where(m => m.ContentId != 0).GroupBy(m => m.ContentId).ToDictionary(g => g.Key, g => g.First());
        var exact = filled.All(s => s.MemberContentId != 0 && byId.ContainsKey(s.MemberContentId))
                    && filled.Select(s => s.MemberContentId).Distinct().Count() == filled.Count;

        var aside = ReservedSeats.SetAside(
            shown.Select((s, i) => (Seat: s, Index: i)).Where(x => !x.Seat.IsFilled && x.Seat.Mask != PartyFinderSlotMask.Omitted).Select(x => (x.Index, x.Seat.Mask)).ToList(),
            filled.Count,
            reservedJobs);
        var unassigned = party.ToList();
        var seats = new List<SyncSeat>();
        var seatJobs = new List<SeatJob?>();
        for (var i = 0; i < shown.Count; i++)
        {
            var seat = shown[i];
            if (seat.IsFilled)
            {
                var job = JobCatalog.CodeForClassJobId(seat.JobPresentClassJobId);
                var member = exact ? byId[seat.MemberContentId] : PickMember(unassigned, job, firstSeat: i == 0);
                if (member == null)
                {
                    // Without content ids, members are matched by the job they're on now, and one who switched since
                    // joining matches nothing. Don't guess who it is.
                    blockers.Add($"{(i == 0 ? "The party leader's seat" : "A seat")} is registered as {job ?? $"job {seat.JobPresentClassJobId}"}, but {(i == 0 ? "they aren't" : "nobody else in your party is")} on that job now. "
                                 + "Someone may have switched job since joining, or the listing is out of date. Open Recruitment Criteria, or your party's listing's details, which place members by who they are rather than by job.");
                    continue;
                }

                unassigned.Remove(member);
                var seatJob = SeatJob.FromClassJob(member, seat.JobPresentClassJobId);
                if (seatJob.ToOccupant(member, out var problem) is { } occupant)
                {
                    seats.Add(SyncSeat.Seated(occupant));
                    seatJobs.Add(seatJob);
                }
                else
                {
                    blockers.Add(problem);
                }

                continue;
            }

            if (seat.Mask == PartyFinderSlotMask.Omitted || aside.Contains(i))
            {
                continue;
            }

            var (jobs, dropped) = RecruitmentDraftBuilder.SplitJobs(seat.Mask);
            if (jobs.Count == 0)
            {
                blockers.Add(RecruitmentDraftBuilder.NoJobMessage(dropped));
                continue;
            }

            seats.Add(SyncSeat.OpenFor(jobs));
            seatJobs.Add(null);
        }

        var total = shown.Count(s => s.IsFilled || s.Mask != PartyFinderSlotMask.Omitted) - aside.Count + reservedSlots;
        if (total > RecruitmentDraftBuilder.MaxSlots)
        {
            blockers.Add($"The listing's {total - reservedSlots} seat(s) plus {reservedSlots} slot(s) reserved for accepted members who aren't in the party make {total}; "
                         + $"a recruitment holds {RecruitmentDraftBuilder.MaxSlots} at most.");
        }

        return new SyncDraft(blockers.Count == 0 ? seats : [], blockers, warnings, blockers.Count == 0 ? seatJobs : []);
    }

    /// <summary>
    /// Seat 1 is the party leader's, so it only matches them (when the party leader is known). Every other seat takes
    /// the first unassigned member on its job, in party order.
    /// </summary>
    private static SeatedMember? PickMember(List<SeatedMember> unassigned, string? job, bool firstSeat)
    {
        bool OnJob(SeatedMember m) => string.Equals(m.JobCode, job, StringComparison.OrdinalIgnoreCase);

        var leader = unassigned.FirstOrDefault(m => m.IsPartyLeader);
        if (firstSeat && leader != null)
        {
            return OnJob(leader) ? leader : null;
        }

        return unassigned.FirstOrDefault(m => !m.IsPartyLeader && OnJob(m));
    }

    public static string FormatAge(TimeSpan age)
        => age < TimeSpan.FromMinutes(1) ? $"{Math.Max(0, (int)age.TotalSeconds)} s"
            : age < TimeSpan.FromHours(1) ? $"{(int)age.TotalMinutes} min"
            : $"{(int)age.TotalHours} h";
}
