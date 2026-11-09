using System;
using System.Collections.Generic;
using System.Linq;
using Tenebris.Core.Jobs;

namespace Tenebris.Core.Drafting;

/// <summary>
/// Drafts a recruitment out of the leader's live Party Finder listing: the leader's own seat first, with their
/// current job, then every open seat in order. Seats held by other party members are left out (they're already in),
/// and so are omitted seats (mask 0: nobody is recruited for them).
/// </summary>
public static class RecruitmentDraftBuilder
{
    /// <param name="partyContentIds">Content ids of everyone in the party, the leader included.</param>
    public static RecruitmentDraft Build(ListingSnapshot listing, DraftLeader leader, IReadOnlyCollection<ulong> partyContentIds, ResolvedDuty duty)
    {
        var blockers = new List<string>();
        var warnings = new List<string>();
        var slots = new List<DraftSlot>();
        var seats = listing.Seats.OrderBy(s => s.Index).ToList();

        if (seats.Count is < 1 or > 8)
        {
            blockers.Add($"The listing reports {seats.Count} seats; only normal parties of 1-8 can be turned into a recruitment.");
        }

        // The game always seats the leader first; the seating says so too when it's populated.
        var leaderSeat = seats.FirstOrDefault(s => s.MemberContentId != 0 && s.MemberContentId == leader.ContentId);
        if (leaderSeat == null && seats.Count > 0)
        {
            leaderSeat = seats[0];
            warnings.Add("The listing doesn't show you in a seat; taking seat 1 as yours.");
        }

        string? leaderJob = null;
        if (JobCatalog.TryGetByCode(leader.JobCode, out var job) && job.IsTenebrisJob)
        {
            leaderJob = job.Code;
        }
        else
        {
            blockers.Add($"You're on {leader.JobCode ?? "a non-combat job"}, which a tenebris slot can't take. Switch to a level-capped combat job first.");
        }

        if (leaderSeat != null)
        {
            slots.Add(new DraftSlot(leaderSeat.Index, leaderJob != null ? [leaderJob] : [], [], true));
        }

        foreach (var seat in seats.Where(s => s != leaderSeat))
        {
            if (seat.MemberContentId != 0)
            {
                if (partyContentIds.Count == 0 || partyContentIds.Contains(seat.MemberContentId))
                {
                    continue; // another member, already in the party
                }

                warnings.Add($"Seat {seat.Index + 1} lists someone who isn't in the party any more; treating it as open.");
            }

            if (seat.Mask == PartyFinderSlotMask.Omitted)
            {
                continue;
            }

            var (jobs, dropped) = SplitJobs(seat.Mask);
            if (jobs.Count == 0)
            {
                blockers.Add($"Seat {seat.Index + 1} only takes {string.Join("/", dropped)}, and tenebris slots take level-capped combat jobs only. Change that seat in the game, then try again.");
            }

            slots.Add(new DraftSlot(seat.Index, jobs, dropped, false));
        }

        if (slots.Count == 1)
        {
            warnings.Add("The listing has no open seats, so the recruitment would hold only your own slot.");
        }

        return new RecruitmentDraft(slots, leader, leaderJob, duty, blockers, warnings, PrefillTitle(duty, listing.Comment), PrefillNotes(listing.Comment));
    }

    /// <summary>The seat's tenebris jobs (in tenebris order), and everything else it takes.</summary>
    public static (IReadOnlyList<string> Jobs, IReadOnlyList<string> Dropped) SplitJobs(ulong mask)
    {
        var codes = PartyFinderSlotMask.Decode(mask);
        var jobs = JobCatalog.TenebrisJobCodes.Where(code => codes.Contains(code)).ToList();
        var dropped = codes.Where(code => !jobs.Contains(code)).ToList();
        return (jobs, dropped);
    }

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
