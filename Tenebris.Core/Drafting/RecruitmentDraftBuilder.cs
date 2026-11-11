using System.Collections.Generic;
using System.Linq;
using Tenebris.Core.Jobs;
using Tenebris.Core.Model;

namespace Tenebris.Core.Drafting;

/// <summary>
/// Drafts a recruitment out of the leader's live Party Finder listing: the leader's own seat first, with their
/// current job, then every open seat in order. Other members already in the party go in as occupants (each gets a
/// slot of its own on tenebris), and omitted seats (mask 0: nobody is recruited for them) are left out.
/// </summary>
public static class RecruitmentDraftBuilder
{
    public const int MaxSlots = 8;

    /// <param name="party">Everyone in the party, the local player (the leader) included, in party order.</param>
    public static RecruitmentDraft Build(ListingSnapshot listing, IReadOnlyList<SeatedMember> party, ResolvedDuty duty)
    {
        var blockers = new List<string>();
        var warnings = new List<string>();
        var slots = new List<DraftSlot>();
        var occupants = new List<Occupant>();

        if (listing.Seats.Count is < 1 or > MaxSlots)
        {
            blockers.Add($"The listing reports {listing.Seats.Count} seats; only normal parties of 1-8 can be turned into a recruitment.");
        }

        var self = party.FirstOrDefault(m => m.IsLocalPlayer);
        var leader = self == null
            ? new DraftLeader("", "", null, 0)
            : new DraftLeader(self.Name, self.World, self.JobCode, self.ContentId);
        if (self == null)
        {
            blockers.Add("Log in to a character first.");
        }

        string? leaderJob = null;
        if (JobCatalog.TryGetByCode(leader.JobCode, out var job) && job.IsTenebrisJob)
        {
            leaderJob = job.Code;
        }
        else if (self != null)
        {
            blockers.Add($"You're on {leader.JobCode ?? "a non-combat job"}, which a tenebris slot can't take. Switch to a level-capped combat job first.");
        }

        var seating = ListingSeating.Resolve(listing, party);
        warnings.AddRange(seating.Warnings);
        blockers.AddRange(ListingSeating.OwnListingProblems(seating, party));

        var leaderSeat = seating.Seats.FirstOrDefault(s => s.Member?.IsLocalPlayer == true);
        slots.Add(new DraftSlot(leaderSeat?.Index ?? 0, leaderJob != null ? [leaderJob] : [], [], true));

        foreach (var seat in seating.Seats.Where(s => s != leaderSeat))
        {
            switch (seat.Kind)
            {
                case SeatKind.Member:
                    if (ListingSeating.ToOccupant(seat.Member!, out var problem) is { } occupant)
                    {
                        occupants.Add(occupant);
                    }
                    else
                    {
                        blockers.Add(problem);
                    }

                    break;

                case SeatKind.Open:
                    var (jobs, dropped) = SplitJobs(seat.Mask);
                    if (jobs.Count == 0)
                    {
                        blockers.Add(NoJobMessage(seat.Index, dropped));
                    }

                    slots.Add(new DraftSlot(seat.Index, jobs, dropped, false));
                    break;
            }
        }

        if (slots.Count + occupants.Count > MaxSlots)
        {
            blockers.Add($"That makes {slots.Count + occupants.Count} slots; a recruitment holds {MaxSlots} at most.");
        }

        if (slots.Count == 1)
        {
            warnings.Add("The listing has no open seats, so the recruitment would hold only your own slot and those already in.");
        }

        return new RecruitmentDraft(slots, occupants, leader, leaderJob, duty, blockers, warnings, PrefillTitle(duty, listing.Comment), PrefillNotes(listing.Comment));
    }

    /// <summary>The seat's tenebris jobs (in tenebris order), and everything else it takes.</summary>
    public static (IReadOnlyList<string> Jobs, IReadOnlyList<string> Dropped) SplitJobs(ulong mask)
    {
        var codes = PartyFinderSlotMask.Decode(mask);
        var jobs = JobCatalog.TenebrisJobCodes.Where(code => codes.Contains(code)).ToList();
        var dropped = codes.Where(code => !jobs.Contains(code)).ToList();
        return (jobs, dropped);
    }

    public static string NoJobMessage(int seatIndex, IReadOnlyList<string> dropped)
        => $"Seat {seatIndex + 1} only takes {string.Join("/", dropped)}, and tenebris slots take level-capped combat jobs only. Change that seat in the game, then try again.";

    /// <summary>The duty's name, or else the comment's first non-blank line, cut to the title limit.</summary>
    public static string PrefillTitle(ResolvedDuty duty, string comment)
    {
        var title = duty.Name
                    ?? comment.Split('\n', '\r').Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0)
                    ?? "";
        return title.Length > RecruitmentDraft.TitleMaxLength ? title[..RecruitmentDraft.TitleMaxLength].TrimEnd() : title;
    }

    public static string PrefillNotes(string comment)
    {
        var notes = comment.Trim();
        return notes.Length > RecruitmentDraft.NotesMaxLength ? notes[..RecruitmentDraft.NotesMaxLength] : notes;
    }
}
