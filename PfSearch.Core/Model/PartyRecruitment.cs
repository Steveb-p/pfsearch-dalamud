using System;
using System.Collections.Generic;
using System.Linq;

namespace PfSearch.Core.Model;

/// <summary>Which of the token owner's open recruitments is for the party they're in now.</summary>
public static class PartyRecruitment
{
    /// <summary>
    /// The recruitment to follow for the party: the one the leader said it's for, else the one filling the party's
    /// listing, else the live one. Null to stay with the current one.
    /// </summary>
    /// <param name="current">The one followed now.</param>
    /// <param name="chosen">The one the leader said the party is for.</param>
    /// <param name="listingId">The game's id of the party's listing.</param>
    public static Guid? Choose(IReadOnlyList<LedRecruitment> led, Guid? current, Guid? chosen, string? listingId)
    {
        var followed = led.FirstOrDefault(r => r.Id == current);
        if (followed == null)
        {
            return null;
        }

        var wanted = led.FirstOrDefault(r => r.Id == chosen)
                     ?? (listingId == null ? null : led.FirstOrDefault(r => r.Live && r.ListingId == listingId))
                     ?? (followed.Live ? followed : led.FirstOrDefault(r => r.Live));
        return wanted == null || wanted.Id == current ? null : wanted.Id;
    }

    /// <summary>The live one that keeps a planned one from starting, or a new one (null) from opening live: a member leads or co-leads one at a time.</summary>
    public static LedRecruitment? InTheWayOf(Guid? planned, IReadOnlyList<LedRecruitment> led) => led.FirstOrDefault(r => r.Live && r.Id != planned);

    /// <summary>
    /// The recruitment was for another of the token owner's characters than the one they're on, who has no part in it.
    /// Never for someone else's listing, as when they co-lead it.
    /// </summary>
    /// <param name="self">The character they're on.</param>
    /// <param name="mine">The token owner's characters, as far as known.</param>
    public static bool IsForAnotherCharacter(Recruitment recruitment, CharacterName self, IReadOnlyList<Character> mine)
    {
        var recruiter = recruitment.Recruiter;
        if (recruiter.IsSameAs(self))
        {
            return false;
        }

        var ownsListing = mine.Any(c => recruiter.IsSameAs(new CharacterName(c.Name, c.World)))
                          || (!recruitment.IsCoLeader && recruiter.IsSameAs(new CharacterName(recruitment.Leader.Character.Name, recruitment.Leader.Character.World)));
        return ownsListing && !recruitment.Slots.Any(s => HasSlot(s, self));
    }

    private static bool HasSlot(Slot slot, CharacterName self)
        => (slot.Accepted is { IsAccepted: true } accepted && self.IsSameAs(new CharacterName(accepted.Character.Name, accepted.Character.World)))
           || (slot.Occupant is { Name: { } name, World: { } world } && self.IsSameAs(new CharacterName(name, world)));

    /// <summary>Those whose title or duty has every word of the search, in the order given.</summary>
    public static IReadOnlyList<LedRecruitment> Search(IReadOnlyList<LedRecruitment> led, string search)
    {
        var words = search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return led.Where(r => words.All(w => $"{r.Title} {r.Duty?.Name}".Contains(w, StringComparison.CurrentCultureIgnoreCase))).ToList();
    }
}
