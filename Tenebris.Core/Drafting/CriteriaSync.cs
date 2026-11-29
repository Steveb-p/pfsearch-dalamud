using System;
using System.Collections.Generic;
using System.Linq;
using Tenebris.Core.Model;

namespace Tenebris.Core.Drafting;

/// <summary>
/// The party's Recruitment Criteria as this client last held them (<c>AgentLookingForGroup.StoredRecruitmentInfo</c>):
/// a party member who isn't the party leader gets them when they open the Recruitment Criteria window for their party.
/// </summary>
/// <param name="Seats">The seats as stored (<c>NumberOfSlotsInMainParty</c> of them): mask and the content id of whoever sits there.</param>
/// <param name="SeenAt">When the window last showed them: now while it's open, else its last setup, refresh or close.</param>
/// <param name="Duty">The criteria's duty, as tenebris keys it.</param>
/// <param name="Comment">The criteria's comment, as plain text.</param>
public sealed record CriteriaSnapshot(IReadOnlyList<ListingSeat> Seats, DateTimeOffset SeenAt, bool WindowOpen, ResolvedDuty? Duty = null, string Comment = "")
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(5);

    public TimeSpan Age(DateTimeOffset now) => this.WindowOpen ? TimeSpan.Zero : now - this.SeenAt;

    public bool IsFresh(DateTimeOffset now) => this.WindowOpen || this.Age(now) <= MaxAge;
}

/// <summary>Whether the criteria can stand for the party right now, and if not, why.</summary>
/// <param name="Unseated">Party members no seat holds (the data predates them joining).</param>
/// <param name="StrangerSeats">0-based seats holding a content id that isn't in the party.</param>
public sealed record CriteriaCheck(bool Usable, string Reason, bool BelongsToParty, bool Fresh, IReadOnlyList<SeatedMember> Unseated, IReadOnlyList<int> StrangerSeats)
{
    /// <summary>
    /// Usable only when all hold: seat 1 is the party leader's (the criteria are this party's), every party member sits
    /// in exactly one seat and no seat holds anyone else (consistent), and the window showed them within 5 minutes.
    /// Matching is by content id only.
    /// </summary>
    /// <param name="party">Everyone in the party, with content ids and the party leader marked.</param>
    public static CriteriaCheck Evaluate(CriteriaSnapshot criteria, IReadOnlyList<SeatedMember> party, DateTimeOffset now)
    {
        var ids = party.Where(m => m.ContentId != 0).Select(m => m.ContentId).ToHashSet();
        var leader = party.FirstOrDefault(m => m.IsPartyLeader);
        var seats = criteria.Seats.OrderBy(s => s.Index).ToList();
        var belongs = leader != null && leader.ContentId != 0 && seats.Count > 0 && seats[0].MemberContentId == leader.ContentId;
        var counts = seats.Where(s => s.MemberContentId != 0).GroupBy(s => s.MemberContentId).ToDictionary(g => g.Key, g => g.Count());
        var unseated = party.Where(m => m.ContentId == 0 || !counts.TryGetValue(m.ContentId, out var n) || n != 1).ToList();
        var strangers = seats.Where(s => s.MemberContentId != 0 && !ids.Contains(s.MemberContentId)).Select(s => s.Index).ToList();
        var fresh = criteria.IsFresh(now);

        string reason;
        if (leader == null || leader.ContentId == 0)
        {
            reason = "The party leader isn't known.";
        }
        else if (!belongs)
        {
            reason = $"The Recruitment Criteria this client has aren't {leader.NameWithWorld}'s party's (seat 1 isn't the party leader). Open Recruitment Criteria for your party.";
        }
        else if (unseated.Count > 0 || strangers.Count > 0)
        {
            var parts = new List<string>();
            if (unseated.Count > 0)
            {
                parts.Add($"{string.Join(", ", unseated.Select(m => m.NameWithWorld))} {(unseated.Count == 1 ? "isn't" : "aren't")} seated in them yet");
            }

            if (strangers.Count > 0)
            {
                parts.Add($"seat(s) {string.Join(", ", strangers.Select(i => i + 1))} hold someone who isn't in the party");
            }

            reason = $"The Recruitment Criteria this client has are out of date: {string.Join("; ", parts)}. Reopen Recruitment Criteria, or use the Party Finder listing instead.";
        }
        else if (!fresh)
        {
            reason = $"Recruitment Criteria were last open {MemberSyncBuilder.FormatAge(criteria.Age(now))} ago. Open them again.";
        }
        else
        {
            reason = criteria.WindowOpen ? "Uses the Recruitment Criteria window, open now." : $"Uses the Recruitment Criteria as shown {MemberSyncBuilder.FormatAge(criteria.Age(now))} ago.";
        }

        var usable = belongs && unseated.Count == 0 && strangers.Count == 0 && fresh;
        return new CriteriaCheck(usable, reason, belongs, fresh, unseated, strangers);
    }
}

/// <summary>
/// Builds the sync body from the party's Recruitment Criteria: occupied seats map to party members by content id,
/// exactly (they get that member's name, home world and current job); open seats (no one in them, a mask) become
/// open with mapped jobs; mask-0 seats are omitted. Refuses unless <see cref="CriteriaCheck"/> says it's usable.
/// </summary>
public static class CriteriaSyncBuilder
{
    /// <param name="reservedJobs">For each reserved slot, the jobs its member joins as: open seats left for them aren't sent (<see cref="ReservedSeats"/>).</param>
    public static SyncDraft Build(CriteriaSnapshot criteria, IReadOnlyList<SeatedMember> party, int reservedSlots, DateTimeOffset now, IReadOnlyList<ulong>? reservedJobs = null)
    {
        var check = CriteriaCheck.Evaluate(criteria, party, now);
        if (!check.Usable)
        {
            return new SyncDraft([], [check.Reason], []);
        }

        var blockers = new List<string>();
        var byId = party.Where(m => m.ContentId != 0).ToDictionary(m => m.ContentId);
        var seats = new List<SyncSeat>();
        var seatJobs = new List<SeatJob?>();
        var aside = ReservedSeats.SetAside(
            criteria.Seats.Where(s => s.MemberContentId == 0 && s.Mask != Jobs.PartyFinderSlotMask.Omitted).Select(s => (s.Index, s.Mask)).ToList(),
            criteria.Seats.Count(s => s.MemberContentId != 0),
            reservedJobs ?? []);
        foreach (var seat in criteria.Seats.OrderBy(s => s.Index))
        {
            if (seat.MemberContentId != 0)
            {
                // The occupied seat's mask is the job the member joined as: it wins over what they're on now.
                var member = byId[seat.MemberContentId];
                var seatJob = SeatJob.FromMask(member, seat.Mask);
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

            if (seat.Mask == Jobs.PartyFinderSlotMask.Omitted || aside.Contains(seat.Index))
            {
                continue;
            }

            var (jobs, dropped) = RecruitmentDraftBuilder.SplitJobs(seat.Mask);
            if (jobs.Count == 0)
            {
                blockers.Add(RecruitmentDraftBuilder.NoJobMessage(seat.Index, dropped));
                continue;
            }

            seats.Add(SyncSeat.OpenFor(jobs));
            seatJobs.Add(null);
        }

        var total = criteria.Seats.Count(s => s.MemberContentId != 0 || s.Mask != Jobs.PartyFinderSlotMask.Omitted) - aside.Count + reservedSlots;
        if (total > RecruitmentDraftBuilder.MaxSlots)
        {
            blockers.Add($"The criteria's {total - reservedSlots} seat(s) plus {reservedSlots} slot(s) reserved for accepted members who aren't in the party make {total}; "
                         + $"a recruitment holds {RecruitmentDraftBuilder.MaxSlots} at most.");
        }

        return new SyncDraft(blockers.Count == 0 ? seats : [], blockers, [], blockers.Count == 0 ? seatJobs : []).WithGuessedLabels(criteria.Seats.Count);
    }
}
