using System.Collections.Generic;
using System.Linq;
using Tenebris.Core.Jobs;
using Tenebris.Core.Model;

namespace Tenebris.Core.Drafting;

/// <summary>The listing's seats as a sync body, or why it can't be sent.</summary>
/// <param name="SeatJobs">For each seat, the job its member holds it with and where that came from (null for open seats).</param>
public sealed record SyncDraft(IReadOnlyList<SyncSeat> Seats, IReadOnlyList<string> Blockers, IReadOnlyList<string> Warnings, IReadOnlyList<SeatJob?>? SeatJobs = null)
{
    /// <summary>The seats with guessed positions (<see cref="Positions.Guess"/>, over the seats in game order; 8-seat parties only).</summary>
    public SyncDraft WithGuessedLabels(int? partySize)
    {
        var labels = Positions.Guess(this.Seats.Select(s => s.Jobs).ToList(), partySize);
        return this with { Seats = this.Seats.Select((s, i) => s with { Label = labels[i] }).ToList() };
    }

    public bool CanSend => this.Blockers.Count == 0;

    public SyncRequest ToRequest() => this.CanSend
        ? new SyncRequest { Seats = this.Seats }
        : throw new System.InvalidOperationException(string.Join(" ", this.Blockers));
}

/// <summary>
/// Builds <c>POST /api/plugin/recruitment/sync</c>'s body from the live listing and the party: the seats in game
/// order, each either the party member sitting there (an occupant, with their current job) or open for its jobs
/// (mapped like a draft's slots), omitted seats left out. In a private listing an open seat is for whoever the leader
/// gave the password, so it's sent as held for its jobs instead, once the reserved members' seats are set aside.
/// </summary>
public static class SyncDraftBuilder
{
    /// <param name="party">Everyone in the party, the local player included, in party order.</param>
    /// <param name="reservedSlots">
    /// Slots tenebris will keep on top of the seats: accepted members who aren't in the party (the reconciler's
    /// reserved slots). Only for the 8-slot check; tenebris decides.
    /// </param>
    /// <param name="partySize">The listing's seat count (<c>NumberOfSlotsInMainParty</c>), for guessing positions; defaults to the seats given.</param>
    /// <param name="reservedJobs">For each reserved slot, the jobs its member joins as: open seats left for them aren't sent (<see cref="ReservedSeats"/>).</param>
    /// <param name="privateListing">The listing is private (with any password): its open seats are sent as held.</param>
    public static SyncDraft Build(
        ListingSnapshot listing,
        IReadOnlyList<SeatedMember> party,
        int reservedSlots,
        int? partySize = null,
        IReadOnlyList<ulong>? reservedJobs = null,
        bool privateListing = false)
    {
        var blockers = new List<string>();
        var seating = ListingSeating.Resolve(listing, party);
        var aside = ReservedSeats.SetAside(
            seating.Seats.Where(s => s.Kind == SeatKind.Open).Select(s => (s.Index, s.Mask)).ToList(),
            seating.Seats.Count(s => s.Kind == SeatKind.Member),
            reservedJobs ?? [],
            privateListing);
        blockers.AddRange(ListingSeating.OwnListingProblems(seating, party));
        var seats = new List<SyncSeat>();
        var seatJobs = new List<SeatJob?>();
        foreach (var seat in seating.Seats)
        {
            switch (seat.Kind)
            {
                case SeatKind.Member:
                    var seatJob = SeatJob.FromMask(seat.Member!, seat.Mask);
                    if (seatJob.ToOccupant(seat.Member!, out var problem) is { } occupant)
                    {
                        seats.Add(SyncSeat.Seated(occupant));
                        seatJobs.Add(seatJob);
                    }
                    else
                    {
                        blockers.Add(problem);
                    }

                    break;

                case SeatKind.Open when aside.Contains(seat.Index):
                    break;

                case SeatKind.Open:
                    var (jobs, dropped) = RecruitmentDraftBuilder.SplitJobs(seat.Mask);
                    if (jobs.Count == 0)
                    {
                        blockers.Add(RecruitmentDraftBuilder.NoJobMessage(seat.Index, dropped));
                    }
                    else
                    {
                        seats.Add(privateListing ? SyncSeat.HeldFor(jobs) : SyncSeat.OpenFor(jobs));
                        seatJobs.Add(null);
                    }

                    break;
            }
        }

        if (seats.Count == 0 && blockers.Count == 0)
        {
            blockers.Add("The listing has no seats to send.");
        }

        var total = seating.Seats.Count(s => s.Kind != SeatKind.Omitted) - aside.Count + reservedSlots;
        if (total > RecruitmentDraftBuilder.MaxSlots)
        {
            blockers.Add($"The listing's {total - reservedSlots} seat(s) plus {reservedSlots} slot(s) reserved for accepted members who aren't in the party make {total}; "
                         + $"a recruitment holds {RecruitmentDraftBuilder.MaxSlots} at most. Omit seats in the listing, or release a reservation.");
        }

        return new SyncDraft(seats, blockers, seating.Warnings, seatJobs).WithGuessedLabels(partySize ?? listing.Seats.Count);
    }
}
