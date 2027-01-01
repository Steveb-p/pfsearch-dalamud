using System.Collections.Generic;
using System.Linq;
using PfSearch.Core.Model;
using PfSearch.Core.Reconciliation;

namespace PfSearch.Core.Drafting;

/// <summary>
/// Builds the sync body from the party alone, for when it fills the recruitment and the game has closed the listing
/// (a full party can't put one up again, not even a private one): every member is an occupant on the job
/// settled for them (<see cref="JobPicks.Settle"/>), or the one they're on now, the party leader first and the rest in party order, as the game seats them.
/// </summary>
public static class PartySyncBuilder
{
    /// <summary>
    /// Whether the party takes every slot of the recruitment that isn't reserved for an accepted member outside it, or
    /// all 8 seats: then the listing has no open seat left, and a sync without it loses none.
    /// </summary>
    public static bool Fills(int partySize, int recruitmentSlots, int reservedSlots)
        => partySize > 1 && (partySize >= SeatLayoutPlanner.MaxSeats || partySize >= recruitmentSlots - reservedSlots);

    /// <param name="party">Everyone in the party, the local player included, in party order.</param>
    /// <param name="reservedSlots">Slots pfsear.ch keeps for accepted members who aren't in the party; only for the 8-slot check.</param>
    public static SyncDraft Build(IReadOnlyList<SeatedMember> party, int reservedSlots)
    {
        var blockers = new List<string>();
        var seats = new List<SyncSeat>();
        var seatJobs = new List<SeatJob?>();
        foreach (var member in party.OrderByDescending(m => m.IsPartyLeader))
        {
            var seatJob = SeatJob.Current(member);
            if (seatJob.ToOccupant(member, out var problem) is { } occupant)
            {
                seats.Add(SyncSeat.Seated(occupant));
                seatJobs.Add(seatJob);
            }
            else
            {
                blockers.Add(problem);
            }
        }

        if (party.Count == 0)
        {
            blockers.Add("You're not in a party.");
        }

        var total = party.Count + reservedSlots;
        if (total > RecruitmentDraftBuilder.MaxSlots)
        {
            blockers.Add($"The party's {party.Count} member(s) plus {reservedSlots} slot(s) reserved for accepted members who aren't in the party make {total}; "
                         + $"a recruitment holds {RecruitmentDraftBuilder.MaxSlots} at most. Release a reservation.");
        }

        return new SyncDraft(seats, blockers, [], seatJobs).WithGuessedLabels(party.Count);
    }
}
