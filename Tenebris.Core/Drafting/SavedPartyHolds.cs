using System;
using System.Collections.Generic;
using System.Linq;
using Tenebris.Core.Jobs;
using Tenebris.Core.Model;

namespace Tenebris.Core.Drafting;

/// <summary>Who of a saved party a seat is held for, and the jobs of theirs it takes, the one they'd rather play first.</summary>
public sealed record SavedPartyHold(SavedPartyMember Member, IReadOnlyList<string> Jobs);

/// <summary>Where the members of a saved party who are coming go among the seats to hold, and who couldn't get one.</summary>
/// <param name="Holds">For each seat to hold, in order, the member it's held for, or null to hold it for whoever plays its jobs.</param>
/// <param name="Unplaced">Members coming who play no job a seat left is for.</param>
public sealed record SavedPartyPlacement(IReadOnlyList<SavedPartyHold?> Holds, IReadOnlyList<SavedPartyMember> Unplaced)
{
    public static SavedPartyPlacement None(int seats) => new(Enumerable.Repeat<SavedPartyHold?>(null, seats).ToList(), []);
}

/// <summary>
/// Holds the seats a listing leaves out for members of a saved party, as the website does when it opens a recruitment
/// from one: each on their own position when it's among them, else on the seat for the job highest on their list,
/// moving someone placed earlier when that lets both in.
/// </summary>
public static class SavedPartyHolds
{
    /// <param name="seats">The seats to hold, in order.</param>
    /// <param name="coming">The members coming who aren't in the party yet, in the party's order.</param>
    public static SavedPartyPlacement Place(IReadOnlyList<HeldDraftSlot> seats, IReadOnlyList<SavedPartyMember> coming)
    {
        var places = coming.Select(m => PlacesFor(m, seats)).ToList();
        var holder = new int?[seats.Count];
        var unplaced = new List<SavedPartyMember>();
        for (var i = 0; i < coming.Count; i++)
        {
            if (!Assign(i, places, holder, new HashSet<int>()))
            {
                unplaced.Add(coming[i]);
            }
        }

        var holds = holder.Select((member, seat) => member is { } m
            ? new SavedPartyHold(coming[m], coming[m].Jobs.Where(job => seats[seat].Jobs.Contains(job, StringComparer.OrdinalIgnoreCase)).ToList())
            : null).ToList();
        return new SavedPartyPlacement(holds, unplaced);
    }

    /// <summary>
    /// The members of the party who aren't in the game's party already (by name and world, in any case), in its order:
    /// the ones whose seats there are to hold.
    /// </summary>
    public static IReadOnlyList<SavedPartyMember> NotInParty(SavedParty party, IEnumerable<CharacterName> inParty)
    {
        var seated = inParty.Select(Key).ToHashSet();
        return party.Members.Where(m => m.Name == null || m.World == null || !seated.Contains(Key(new CharacterName(m.Name, m.World)))).ToList();
    }

    private static string Key(CharacterName name) => $"{name.Name.Trim().ToUpperInvariant()}@{name.World.Trim().ToUpperInvariant()}";

    /// <summary>The seats whose jobs they play: on their own position first, then by the job they'd rather play.</summary>
    private static List<int> PlacesFor(SavedPartyMember member, IReadOnlyList<HeldDraftSlot> seats)
    {
        var places = new List<int>();
        foreach (var job in member.Jobs)
        {
            for (var seat = 0; seat < seats.Count; seat++)
            {
                if (!places.Contains(seat) && seats[seat].Jobs.Contains(job, StringComparer.OrdinalIgnoreCase))
                {
                    places.Add(seat);
                }
            }
        }

        var own = places.FindIndex(seat => seats[seat].Standard == member.Position);
        if (own > 0)
        {
            var seat = places[own];
            places.RemoveAt(own);
            places.Insert(0, seat);
        }

        return places;
    }

    private static bool Assign(int member, List<List<int>> places, int?[] holder, HashSet<int> tried)
    {
        foreach (var seat in places[member])
        {
            if (!tried.Add(seat))
            {
                continue;
            }

            if (holder[seat] is not { } other || Assign(other, places, holder, tried))
            {
                holder[seat] = member;
                return true;
            }
        }

        return false;
    }
}
