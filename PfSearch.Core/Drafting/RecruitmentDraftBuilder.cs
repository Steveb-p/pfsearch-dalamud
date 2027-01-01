using System;
using System.Collections.Generic;
using System.Linq;
using PfSearch.Core.Jobs;
using PfSearch.Core.Model;

namespace PfSearch.Core.Drafting;

/// <summary>
/// Drafts a recruitment out of the leader's live Party Finder listing: the leader's own seat first, with their
/// current job, then every open seat in order. Other members already in the party go in as occupants (each gets a
/// slot of its own on pfsear.ch), and omitted seats (mask 0: nobody is recruited for them) are left out.
/// </summary>
public static class RecruitmentDraftBuilder
{
    public const int MaxSlots = 8;

    /// <param name="party">Everyone in the party, the local player (the leader) included, in party order.</param>
    /// <param name="partySize">The listing's seat count, for guessing positions; defaults to the seats given.</param>
    /// <param name="listingId">The game's id of the listing, when known.</param>
    public static RecruitmentDraft Build(ListingSnapshot listing, IReadOnlyList<SeatedMember> party, ResolvedDuty duty, int? partySize = null, ulong? listingId = null)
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

        var seating = ListingSeating.Resolve(listing, party);
        warnings.AddRange(seating.Warnings);
        blockers.AddRange(ListingSeating.OwnListingProblems(seating, party));

        // Your slot takes the job your seat records (what you posted the listing as), not what you're on now.
        var leaderSeat = seating.Seats.FirstOrDefault(s => s.Member?.IsLocalPlayer == true);
        var leaderSeatJob = self == null ? null : leaderSeat != null ? SeatJob.FromMask(self, leaderSeat.Mask) : SeatJob.Current(self);
        var leaderJob = LeaderJob(leaderSeatJob, null, blockers);
        slots.Add(new DraftSlot(leaderSeat?.Index ?? 0, leaderJob != null ? [leaderJob] : [], [], true));

        var occupantJobs = new List<SeatJob>();
        foreach (var seat in seating.Seats.Where(s => s != leaderSeat))
        {
            switch (seat.Kind)
            {
                case SeatKind.Member:
                    var seatJob = SeatJob.FromMask(seat.Member!, seat.Mask);
                    if (seatJob.ToOccupant(seat.Member!, out var problem) is { } occupant)
                    {
                        occupants.Add(occupant);
                        occupantJobs.Add(seatJob);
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
                        blockers.Add(NoJobMessage(dropped));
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

        return new RecruitmentDraft(slots, occupants, leader, leaderJob, duty, blockers, warnings,
            PrefillTitle(duty, listing.Comment), PrefillNotes(listing.Comment), partySize ?? listing.Seats.Count, "your own listing",
            leaderSeatJob, occupantJobs, listingId: listingId);
    }

    /// <summary>Drafts one for later out of the duty alone: the local player leads it, and its other seats are the duty's.</summary>
    /// <param name="self">The local player, or null when logged out.</param>
    /// <param name="duty">Null for none in particular, which has a full party's seats.</param>
    public static RecruitmentDraft Plan(SeatedMember? self, PlannableDuty? duty)
    {
        var blockers = new List<string>();
        if (self == null)
        {
            blockers.Add("Log in to a character first.");
        }

        var seatJob = self == null ? null : SeatJob.Current(self);
        var job = LeaderJob(seatJob, null, blockers);
        var makeup = duty?.Makeup ?? PartyMakeup.Full;
        var seats = makeup.Seats().ToList();
        var own = job == null ? -1 : seats.FindIndex(s => s.Jobs.Contains(job));
        seats.RemoveAt(own < 0 ? seats.Count - 1 : own);

        var resolved = duty?.Resolved ?? ResolvedDuty.None("");
        return new RecruitmentDraft(
            [new DraftSlot(0, job != null ? [job] : [], [], true)],
            [],
            self == null ? new DraftLeader("", "", null, 0) : new DraftLeader(self.Name, self.World, self.JobCode, self.ContentId),
            job,
            resolved,
            blockers,
            [],
            PrefillTitle(resolved, ""),
            "",
            makeup.IsStandard ? makeup.Members : null,
            leaderSeatJob: seatJob,
            plannedSeats: seats);
    }

    /// <summary>The leader slot's job from the seat job, or null with a blocker saying why it can't be one.</summary>
    /// <param name="who">The leader when it isn't the local player, for the blocker's wording.</param>
    private static string? LeaderJob(SeatJob? seatJob, string? who, List<string> blockers)
    {
        if (seatJob == null)
        {
            return null;
        }

        if (JobCatalog.TryGetByCode(seatJob.Job, out var job) && job.IsPfSearchJob)
        {
            return job.Code;
        }

        blockers.Add(seatJob.FromListing
            ? $"{(who == null ? "Your" : who + "'s")} seat is registered as {seatJob.Job}, which a pfsear.ch slot can't take."
            : who == null
                ? $"You're on {seatJob.Job ?? "a non-combat job"}, which a pfsear.ch slot can't take. Pick the job you'll play, or switch to it."
                : $"{who} is on {seatJob.Job ?? "a non-combat job"}, which a pfsear.ch slot can't take. Pick the job they'll play.");
        return null;
    }

    /// <summary>
    /// Drafts a recruitment for a party member who isn't the party leader, from the seats one of the member sources
    /// gave (the party's Recruitment Criteria, or the party leader's listing). The party leader's seat becomes the
    /// leader slot (pfsear.ch has whoever claimed that character lead it, and the local player co-lead it), or with
    /// <paramref name="leadYourself"/> the local player's own; either with the job that seat records (their current
    /// job only when it records none). Every other seated member is an occupant with their seat's job; open seats
    /// become slots, in order.
    /// </summary>
    /// <param name="seats">The seats as the sync builders made them (game order, omitted seats left out).</param>
    /// <param name="source">Where they came from, for the preview.</param>
    /// <param name="leadYourself">The local player leads it, the party leader being an occupant.</param>
    /// <param name="listingId">The game's id of the listing the seats were read from, when known.</param>
    public static RecruitmentDraft FromSeats(SyncDraft seats, IReadOnlyList<SeatedMember> party, ResolvedDuty duty, string comment, int? partySize, string source, bool leadYourself = false, ulong? listingId = null)
    {
        var blockers = seats.Blockers.ToList();
        var warnings = seats.Warnings.ToList();
        var slots = new List<DraftSlot>();
        var occupants = new List<Occupant>();

        var self = party.FirstOrDefault(m => m.IsLocalPlayer);
        if (self == null)
        {
            blockers.Add("Log in to a character first.");
        }

        var partyLeader = party.FirstOrDefault(m => m.IsPartyLeader && !m.IsLocalPlayer);
        var leading = !leadYourself && partyLeader != null ? partyLeader : self;
        var other = leading == self ? null : leading!.NameWithWorld;
        var leader = leading == null ? new DraftLeader("", "", null, 0) : new DraftLeader(leading.Name, leading.World, leading.JobCode, leading.ContentId);
        var leaderSeat = leading == null
            ? -1
            : seats.Seats.ToList().FindIndex(s => s.Occupant is { } o
                                                && string.Equals(o.Name, leading.Name, StringComparison.OrdinalIgnoreCase)
                                                && string.Equals(o.World, leading.World, StringComparison.OrdinalIgnoreCase));
        if (leaderSeat < 0 && seats.Seats.Count > 0)
        {
            blockers.Add(other == null ? "Your own seat isn't in that data." : $"{other}'s seat isn't in that data.");
        }

        SeatJob? JobOfSeat(int index) => seats.SeatJobs is { } jobs && index >= 0 && index < jobs.Count ? jobs[index] : null;

        // The leader's slot takes the job their seat records (what they joined or posted as), not what they're on now.
        var leaderSeatJob = leading == null ? null : JobOfSeat(leaderSeat) ?? SeatJob.Current(leading);
        var leaderJob = LeaderJob(leaderSeatJob, other, blockers);
        slots.Add(new DraftSlot(Math.Max(leaderSeat, 0), leaderJob != null ? [leaderJob] : [], [], true));
        var occupantJobs = new List<SeatJob>();
        for (var i = 0; i < seats.Seats.Count; i++)
        {
            var seat = seats.Seats[i];
            if (i == leaderSeat)
            {
                continue;
            }

            if (seat.Occupant is { } occupant)
            {
                occupants.Add(occupant);
                occupantJobs.Add(JobOfSeat(i) ?? new SeatJob(occupant.Job, true, null));
            }
            else if (seat.Open is { } jobs)
            {
                slots.Add(new DraftSlot(i, jobs, [], false));
            }
        }

        if (slots.Count + occupants.Count > MaxSlots)
        {
            blockers.Add($"That makes {slots.Count + occupants.Count} slots; a recruitment holds {MaxSlots} at most.");
        }

        return new RecruitmentDraft(slots, occupants, leader, leaderJob, duty, blockers, warnings,
            PrefillTitle(duty, comment), PrefillNotes(comment), partySize, source, leaderSeatJob, occupantJobs,
            partyLeader == null ? null : new DraftLeader(partyLeader.Name, partyLeader.World, partyLeader.JobCode, partyLeader.ContentId),
            other != null, listingId);
    }

    /// <summary>The seat's pfsear.ch jobs (in pfsear.ch order), and everything else it takes.</summary>
    public static (IReadOnlyList<string> Jobs, IReadOnlyList<string> Dropped) SplitJobs(ulong mask)
    {
        var codes = PartyFinderSlotMask.Decode(mask);
        var jobs = JobCatalog.PfSearchJobCodes.Where(code => codes.Contains(code)).ToList();
        var dropped = codes.Where(code => !jobs.Contains(code)).ToList();
        return (jobs, dropped);
    }

    public static string NoJobMessage(IReadOnlyList<string> dropped)
        => $"A seat only takes {string.Join("/", dropped)}, and pfsear.ch slots take level-capped combat jobs only. Change that seat in the game, then try again.";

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
