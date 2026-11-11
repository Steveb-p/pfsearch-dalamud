using System.Collections.Generic;
using System.Linq;
using Tenebris.Core.Jobs;
using Tenebris.Core.Model;

namespace Tenebris.Core.Drafting;

/// <summary>A party member as the game sees them right now.</summary>
/// <param name="World">Home world name.</param>
/// <param name="JobCode">Current job as a three-letter code, or null for crafters, gatherers and unknown jobs.</param>
/// <param name="IsPartyLeader">The in-game party leader (who owns the listing).</param>
public sealed record SeatedMember(string Name, string World, string? JobCode, ulong ContentId, bool IsLocalPlayer = false, bool IsPartyLeader = false)
{
    public string NameWithWorld => $"{this.Name}@{this.World}";
}

public enum SeatKind
{
    /// <summary>A party member sits there.</summary>
    Member,

    /// <summary>Recruiting for the seat's jobs.</summary>
    Open,

    /// <summary>Mask 0: nobody is recruited for it.</summary>
    Omitted,
}

public sealed record ResolvedSeat(int Index, SeatKind Kind, SeatedMember? Member, ulong Mask);

/// <param name="Unseated">Party members no seat holds: the data predates them joining. Never guessed into a seat.</param>
/// <param name="Strangers">Seats holding a content id that isn't in the party (someone who left, or another party's data).</param>
public sealed record SeatingResult(
    IReadOnlyList<ResolvedSeat> Seats,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<SeatedMember> Unseated,
    IReadOnlyList<int> Strangers);

/// <summary>
/// Who sits where in the leader's listing: party members by the content ids the listing records, the rest open or
/// omitted by their masks.
/// </summary>
public static class ListingSeating
{
    /// <param name="party">Everyone in the party, the local player included, in party order.</param>
    public static SeatingResult Resolve(ListingSnapshot listing, IReadOnlyList<SeatedMember> party)
    {
        var warnings = new List<string>();
        var byId = party.Where(m => m.ContentId != 0).GroupBy(m => m.ContentId).ToDictionary(g => g.Key, g => g.First());
        var seats = new List<ResolvedSeat>();
        foreach (var seat in listing.Seats.OrderBy(s => s.Index))
        {
            if (seat.MemberContentId != 0 && byId.TryGetValue(seat.MemberContentId, out var member))
            {
                seats.Add(new ResolvedSeat(seat.Index, SeatKind.Member, member, seat.Mask));
                continue;
            }

            if (seat.MemberContentId != 0)
            {
                warnings.Add($"Seat {seat.Index + 1} lists someone who isn't in the party any more; treating it as open.");
            }

            seats.Add(new ResolvedSeat(seat.Index, seat.Mask == PartyFinderSlotMask.Omitted ? SeatKind.Omitted : SeatKind.Open, null, seat.Mask));
        }

        // Never guess who sits where. The one rule the game guarantees is that the party leader sits in seat 1, so when
        // the data records no seating at all, seat 1 is the party leader's; anyone else it doesn't seat stays unseated.
        var seated = seats.Where(s => s.Member != null).Select(s => s.Member!).ToHashSet();
        var unseated = party.Where(m => !seated.Contains(m)).ToList();
        var anySeating = listing.Seats.Any(s => s.MemberContentId != 0);
        var leader = party.FirstOrDefault(m => m.IsPartyLeader) ?? party.FirstOrDefault(m => m.IsLocalPlayer);
        if (!anySeating && leader != null && unseated.Contains(leader) && seats.Count > 0)
        {
            seats[0] = seats[0] with { Kind = SeatKind.Member, Member = leader };
            unseated.Remove(leader);
            warnings.Add("The listing doesn't record who sits where; taking seat 1 as the party leader's.");
        }

        var strangers = listing.Seats.Where(s => s.MemberContentId != 0 && !byId.ContainsKey(s.MemberContentId)).Select(s => s.Index).ToList();
        return new SeatingResult(seats, warnings, unseated, strangers);
    }

    /// <summary>
    /// Problems with reading this data as the local player's own listing: they must be the party leader, sit in seat 1,
    /// and everyone in the party must have a seat in it.
    /// </summary>
    public static IReadOnlyList<string> OwnListingProblems(SeatingResult seating, IReadOnlyList<SeatedMember> party)
    {
        var problems = new List<string>();
        var self = party.FirstOrDefault(m => m.IsLocalPlayer);
        if (self != null && party.Any(m => m.IsPartyLeader) && !self.IsPartyLeader)
        {
            problems.Add("You're not the party leader, so this client's listing data isn't the party's listing.");
        }

        var first = seating.Seats.FirstOrDefault();
        if (self != null && first?.Member is { } sitter && sitter != self)
        {
            problems.Add($"Seat 1 of this client's listing data is {sitter.NameWithWorld}'s, not yours: it isn't your current listing.");
        }

        if (seating.Unseated.Count > 0)
        {
            problems.Add($"{string.Join(", ", seating.Unseated.Select(m => m.NameWithWorld))} {(seating.Unseated.Count == 1 ? "isn't" : "aren't")} seated in the listing data yet: "
                         + "it predates them joining. Open your listing (Recruitment Criteria) once, then try again.");
        }

        return problems;
    }

    /// <summary>A seated member as a tenebris occupant, or null (with why) when their job can't be a tenebris slot's.</summary>
    public static Occupant? ToOccupant(SeatedMember member, out string problem)
    {
        if (JobCatalog.TryGetByCode(member.JobCode, out var job) && job.IsTenebrisJob)
        {
            problem = "";
            return new Occupant(member.Name, member.World, job.Code);
        }

        problem = $"{member.NameWithWorld} is on {member.JobCode ?? "a non-combat job"}, which a tenebris slot can't take. Ask them to switch to a level-capped combat job, then try again.";
        return null;
    }
}
