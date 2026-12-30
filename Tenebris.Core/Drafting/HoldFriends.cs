using System;
using System.Collections.Generic;
using System.Linq;
using Tenebris.Core.Model;
using Tenebris.Core.Reconciliation;

namespace Tenebris.Core.Drafting;

/// <summary>Where a friend is known from, the ones to offer first first.</summary>
public enum HoldFriendSource
{
    /// <summary>In one of the saved parties.</summary>
    Party,

    /// <summary>On the friend list on pfsear.ch.</summary>
    Listed,

    /// <summary>Only on the friend list in the game.</summary>
    Game,
}

/// <summary>A friend a slot can be held for.</summary>
/// <param name="World">Null when neither a saved party nor pfsear.ch's friend list says.</param>
/// <param name="Jobs">The jobs they play in the saved parties, in the order they'd rather play them; none when they're in none.</param>
public sealed record HoldFriend(string Name, string? World, IReadOnlyList<string> Jobs)
{
    public HoldFriendSource Source { get; init; }

    /// <summary>The names of the saved parties they're in.</summary>
    public IReadOnlyList<string> Parties { get; init; } = [];

    /// <summary>Where they'd rather stand in those, MT … R2.</summary>
    public IReadOnlyList<string> Positions { get; init; } = [];

    /// <summary>The names of the token owner's groups on pfsear.ch they're in.</summary>
    public IReadOnlyList<string> Groups { get; init; } = [];

    /// <summary>What the token owner wrote about them on pfsear.ch.</summary>
    public string? Note { get; init; }

    /// <summary>Whether that's their name and world, in any case. A world missing on either side fits any.</summary>
    public bool Is(string? name, string? world)
        => string.Equals(this.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase)
           && (this.World == null || string.IsNullOrWhiteSpace(world) || string.Equals(this.World, world.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Those of the jobs they play, in the order given.</summary>
    public IReadOnlyList<string> JobsAmong(IEnumerable<string> jobs) => jobs.Where(j => this.Jobs.Contains(j, StringComparer.OrdinalIgnoreCase)).ToList();
}

/// <summary>Where a friend is in a recruitment already.</summary>
/// <param name="Slot">The slot in a sentence: "H2", "the melee slot".</param>
/// <param name="Label">Its position, or null.</param>
/// <param name="Movable">Holding another slot for them moves them there, instead of being refused.</param>
public sealed record FriendSpot(string Slot, string? Label, bool Movable = false);

/// <summary>The friends to pick from when holding a slot: the saved parties' members, then those on pfsear.ch, then those only in the game.</summary>
public static class HoldFriends
{
    /// <summary>Everyone once, by where they're known from and then by name, with what the saved parties say about them.</summary>
    /// <param name="lists">Those on pfsear.ch; only the friend list is offered.</param>
    /// <param name="inGame">The friend list in the game.</param>
    public static IReadOnlyList<HoldFriend> Of(CharacterLists lists, IEnumerable<GameCharacter> inGame, IEnumerable<SavedParty> parties)
    {
        var members = parties.SelectMany(p => p.Members.Where(m => m is { Name: not null, You: false }).Select(m => (Party: p.Name, Member: m))).ToList();
        var known = members.Select(m => (Name: m.Member.Name!, World: m.Member.World, Source: HoldFriendSource.Party))
            .Concat(lists.Friends.Select(l => (l.Name, World: l.World, Source: HoldFriendSource.Listed)))
            .Concat(inGame.Select(g => (g.Name, World: (string?)g.World, Source: HoldFriendSource.Game)))
            .ToList();
        var byName = known.ToLookup(k => k.Name, StringComparer.OrdinalIgnoreCase);
        return known
            .Where(k => k.World != null || byName[k.Name].All(o => o.World == null))
            .DistinctBy(k => $"{k.Name}@{k.World}".ToLowerInvariant())
            .Select(k =>
            {
                var friend = new HoldFriend(k.Name, k.World, []);
                var theirs = members.Where(m => friend.Is(m.Member.Name, m.Member.World)).ToList();
                var listed = lists.Friends.FirstOrDefault(l => friend.Is(l.Name, l.World));
                return friend with
                {
                    Groups = listed == null ? [] : lists.GroupNamesOf(listed),
                    Note = listed?.Note,
                    Source = byName[k.Name].Where(o => friend.Is(o.Name, o.World)).Min(o => o.Source),
                    Jobs = theirs.SelectMany(m => m.Member.Jobs).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                    Parties = theirs.Select(m => m.Party).Distinct().ToList(),
                    Positions = theirs.Select(m => m.Member.Position).OfType<string>().Distinct().ToList(),
                };
            })
            .OrderBy(f => f.Source)
            .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.World, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Those with every word of the search in their name, their world or the names of their groups.</summary>
    public static IReadOnlyList<HoldFriend> Matching(IReadOnlyList<HoldFriend> friends, string search)
    {
        var words = search.Split([' ', '@'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return friends.Where(f => words.All(w => $"{f.Name} {f.World} {string.Join(' ', f.Groups)}".Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    /// <summary>The slot the friend has already, other than the one at <paramref name="position"/>.</summary>
    public static Slot? OtherSlotOf(HoldFriend friend, Recruitment recruitment, int position)
        => recruitment.Slots.FirstOrDefault(s => s.Position != position
            && (friend.Is(s.Accepted?.Character.Name, s.Accepted?.Character.World) || friend.Is(s.Occupant?.Name, s.Occupant?.World)));

    /// <summary>Where the friend is already, other than in the slot at <paramref name="position"/>.</summary>
    public static FriendSpot? SpotOf(HoldFriend friend, Recruitment recruitment, int position)
        => OtherSlotOf(friend, recruitment, position) is { } slot ? new FriendSpot(slot.Name, slot.Label) : null;

    /// <summary>
    /// The saved parties' members to offer a slot to in one click: they play one of its jobs, and have no slot, no
    /// registration waiting and no seat in the game's party. Those who'd rather stand on its position come first, then
    /// by how high its jobs are on their list.
    /// </summary>
    /// <param name="jobs">The jobs the slot is open or held for.</param>
    /// <param name="inParty">Who's in the game's party.</param>
    public static IReadOnlyList<HoldFriend> QuickPicks(IEnumerable<HoldFriend> friends, Recruitment recruitment, Slot slot, IReadOnlyList<string> jobs, IReadOnlyList<PartyMember> inParty)
        => friends
            .Where(f => f.Source == HoldFriendSource.Party
                && f.JobsAmong(jobs).Count > 0
                && OtherSlotOf(f, recruitment, slot.Position) == null
                && !recruitment.Registrations.Any(r => r.IsPending && f.Is(r.Character.Name, r.Character.World))
                && !inParty.Any(m => f.Is(m.Name, m.World)))
            .OrderByDescending(f => slot.Label != null && f.Positions.Contains(slot.Label))
            .ThenBy(f => f.Jobs.TakeWhile(j => !jobs.Contains(j, StringComparer.OrdinalIgnoreCase)).Count())
            .ToList();
}
