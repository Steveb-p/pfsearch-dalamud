using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PfSearch.Core.Jobs;
using PfSearch.Core.Model;

namespace PfSearch.Core.Drafting;

/// <summary>
/// Brings the party's listing, as the client last received it, up to date with whoever joined since: the game doesn't
/// send it again when someone does, not even to its owner until they open the Party Finder. Each newcomer takes an open
/// seat for the job chosen for them (<see cref="SeatedMember.ChosenJob"/>), or the one they're on.
/// </summary>
/// <remarks>
/// Only when there's one way it can have gone: everyone seated is still in the party, and wherever the newcomers sit,
/// the same seats stay open. Otherwise the data is left as it was, and refused as out of date. Someone who left can't be
/// caught up with, because an occupied seat no longer says which jobs it was open for.
/// </remarks>
public static class JoinedSince
{
    /// <param name="party">Everyone in the party in party order, with the party leader marked.</param>
    public static CapturedListing Seat(CapturedListing listing, IReadOnlyList<SeatedMember> party)
    {
        var shown = listing.ShownSeats();
        var filled = shown.Where(s => s.IsFilled).ToList();
        if (listing.Parties > 1 || filled.Count >= party.Count || Newcomers(filled, party) is not { } newcomers)
        {
            return listing;
        }

        var open = shown.Select((s, i) => (Index: i, s.Mask, s.IsFilled)).Where(s => !s.IsFilled).Select(s => (s.Index, s.Mask)).ToList();
        if (Place(open, newcomers) is not { } placed)
        {
            return listing;
        }

        var seats = listing.Seats.ToList();
        foreach (var (index, member, job) in placed)
        {
            seats[index] = new CapturedSeat(PartyFinderSlotMask.ForJob(job.Code), job.ClassJobId, member.ContentId);
        }

        return listing with { Seats = seats, SlotsFilled = listing.SlotsFilled + placed.Count };
    }

    /// <inheritdoc cref="Seat(CapturedListing, IReadOnlyList{SeatedMember})"/>
    public static CriteriaSnapshot Seat(CriteriaSnapshot criteria, IReadOnlyList<SeatedMember> party)
        => Seat(criteria.Seats, party) is { } seats ? criteria with { Seats = seats } : criteria;

    /// <inheritdoc cref="Seat(CapturedListing, IReadOnlyList{SeatedMember})"/>
    public static ListingSnapshot Seat(ListingSnapshot listing, IReadOnlyList<SeatedMember> party)
        => Seat(listing.Seats, party) is { } seats ? listing with { Seats = seats } : listing;

    private static List<ListingSeat>? Seat(IReadOnlyList<ListingSeat> seats, IReadOnlyList<SeatedMember> party)
    {
        // With nobody's seat recorded, the first is the party leader's.
        if (seats.Count > 0 && seats.All(s => s.MemberContentId == 0) && party.FirstOrDefault(m => m.IsPartyLeader) is { ContentId: not 0 } leader)
        {
            seats = [seats[0] with { MemberContentId = leader.ContentId }, .. seats.Skip(1)];
        }

        var seated = seats.Where(s => s.MemberContentId != 0).Select(s => s.MemberContentId).ToList();
        if (seated.Count == 0 || seated.Count >= party.Count || ById(seated, party) is not { } newcomers)
        {
            return null;
        }

        var open = seats.Where(s => s.MemberContentId == 0).Select(s => (s.Index, s.Mask)).ToList();
        if (Place(open, newcomers) is not { } placed)
        {
            return null;
        }

        var bySeat = placed.ToDictionary(p => p.Index);
        return seats
            .Select(s => bySeat.TryGetValue(s.Index, out var p) ? new ListingSeat(s.Index, PartyFinderSlotMask.ForJob(p.Job.Code), p.Member.ContentId) : s)
            .ToList();
    }

    /// <summary>Whether the listing, with whoever joined since seated, holds as many people as the party.</summary>
    public static bool LinesUp(CapturedListing listing, IReadOnlyList<SeatedMember> party)
        => Seat(listing, party).ShownSeats().Count(s => s.IsFilled) == party.Count;

    /// <summary>Who's in the party without a seat: by who sits where when the listing says, else by the seats' jobs. Null when someone seated isn't in the party.</summary>
    private static List<SeatedMember>? Newcomers(List<CapturedSeat> filled, IReadOnlyList<SeatedMember> party)
    {
        if (filled.All(s => s.MemberContentId != 0))
        {
            return ById(filled.Select(s => s.MemberContentId).ToList(), party);
        }

        var left = party.ToList();
        foreach (var seat in filled)
        {
            var job = JobCatalog.CodeForClassJobId(seat.JobPresentClassJobId);
            var index = left.FindIndex(m => string.Equals(m.JobCode, job, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                return null;
            }

            left.RemoveAt(index);
        }

        // The leader has had a seat from the start.
        return left.Any(m => m.IsPartyLeader) ? null : left;
    }

    private static List<SeatedMember>? ById(List<ulong> seated, IReadOnlyList<SeatedMember> party)
    {
        if (party.Any(m => m.ContentId == 0) || seated.Distinct().Count() != seated.Count || seated.Any(id => party.All(m => m.ContentId != id)))
        {
            return null;
        }

        return party.Where(m => !seated.Contains(m.ContentId)).ToList();
    }

    /// <summary>A seat for each newcomer, or null when they don't all fit or could leave different seats open.</summary>
    private static List<(int Index, SeatedMember Member, JobInfo Job)>? Place(List<(int Index, ulong Mask)> open, List<SeatedMember> newcomers)
    {
        List<(int, SeatedMember, JobInfo)>? found = null;
        string? foundOpen = null;
        var ambiguous = false;

        void Next(int newcomer, List<(int Index, ulong Mask)> left, List<(int, SeatedMember, JobInfo)> placed)
        {
            if (ambiguous)
            {
                return;
            }

            if (newcomer == newcomers.Count)
            {
                var stillOpen = string.Join(",", left.Select(s => PartyFinderSlotMask.WithoutBaseClasses(s.Mask)).Order().Select(m => m.ToString("X", CultureInfo.InvariantCulture)));
                ambiguous = foundOpen != null && foundOpen != stillOpen;
                foundOpen ??= stillOpen;
                found ??= [.. placed];
                return;
            }

            var member = newcomers[newcomer];
            if (!JobCatalog.TryGetByCode(member.ChosenJob ?? member.JobCode, out var job))
            {
                return;
            }

            // Seats open for the same jobs are the same choice.
            foreach (var seat in left.Where(s => s.Mask != PartyFinderSlotMask.Omitted && PartyFinderSlotMask.Accepts(s.Mask, job.Code)).DistinctBy(s => PartyFinderSlotMask.WithoutBaseClasses(s.Mask)).ToList())
            {
                Next(newcomer + 1, left.Where(s => s.Index != seat.Index).ToList(), [.. placed, (seat.Index, member, job)]);
            }
        }

        Next(0, open, []);
        return ambiguous ? null : found;
    }
}
