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

public sealed record SeatingResult(IReadOnlyList<ResolvedSeat> Seats, IReadOnlyList<string> Warnings);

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

        // Everyone in the party sits somewhere. Whoever the listing doesn't place yet (the seating not filled in, or
        // lagging behind a join) takes the first seat no member holds, which is where the game seats them: the party
        // leader first, then the others in order.
        var seated = seats.Where(s => s.Member != null).Select(s => s.Member!).ToHashSet();
        var missing = party.Where(m => !seated.Contains(m)).OrderByDescending(m => m.IsLocalPlayer).ToList();
        if (missing.Count > 0)
        {
            warnings.Add(missing.Count == party.Count
                ? $"The listing doesn't say who sits where; assuming the party sits in the first {party.Count} seat(s)."
                : $"The listing doesn't seat {string.Join(", ", missing.Select(m => m.NameWithWorld))} yet; assuming the next seat(s).");
            foreach (var member in missing)
            {
                var free = seats.FindIndex(s => s.Member == null);
                if (free < 0)
                {
                    warnings.Add($"{member.NameWithWorld} has no seat left in the listing.");
                    continue;
                }

                seats[free] = seats[free] with { Kind = SeatKind.Member, Member = member };
            }
        }

        return new SeatingResult(seats, warnings);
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
