using System;
using System.Collections.Generic;
using System.Linq;

namespace Tenebris.Core.Model;

/// <summary>One of the token owner's two lists of characters on pfsear.ch, and the same list in the game.</summary>
public enum CharacterList
{
    Friends,
    Blacklist,
}

/// <summary>A character on the token owner's friend list or blacklist on pfsear.ch. An old entry may have no world.</summary>
public sealed record ListedCharacter(string Name, string? World, string LodestoneId)
{
    /// <summary>What the token owner wrote about them, up to 1000 characters with line breaks. Only ever shown to them.</summary>
    public string? Note { get; init; }

    /// <summary>The IDs of the token owner's groups they're in; none on the blacklist.</summary>
    public IReadOnlyList<int> Groups { get; init; } = [];

    public bool Is(GameCharacter character)
        => string.Equals(this.Name, character.Name, StringComparison.OrdinalIgnoreCase)
           && (this.World == null || string.Equals(this.World, character.World, StringComparison.OrdinalIgnoreCase));
}

/// <summary>One of the token owner's groups of friends. Only ever shown to them.</summary>
public sealed record FriendGroup(int Id, string Name, string? Note = null);

/// <summary>The body of <c>GET /api/plugin/character-lists</c>. A character is on one of the two at most.</summary>
public sealed record CharacterLists
{
    public IReadOnlyList<ListedCharacter> Friends { get; init; } = [];

    public IReadOnlyList<ListedCharacter> Blacklist { get; init; } = [];

    /// <summary>All the token owner's groups by name, empty ones too.</summary>
    public IReadOnlyList<FriendGroup> Groups { get; init; } = [];

    /// <summary>The character's entry on either list.</summary>
    public ListedCharacter? Find(GameCharacter character)
        => this.Friends.FirstOrDefault(l => l.Is(character)) ?? this.Blacklist.FirstOrDefault(l => l.Is(character));

    /// <summary>The names of the groups they're in.</summary>
    public IReadOnlyList<string> GroupNamesOf(ListedCharacter character)
        => this.Groups.Where(g => character.Groups.Contains(g.Id)).Select(g => g.Name).ToList();

    /// <summary>The friends in the group with every word of the search in their name or world.</summary>
    public IReadOnlyList<ListedCharacter> MembersOf(FriendGroup group, string search = "")
    {
        var words = search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return this.Friends
            .Where(f => f.Groups.Contains(group.Id) && words.All(w => $"{f.Name} {f.World}".Contains(w, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    public CharacterLists Without(ListedCharacter character) => this with
    {
        Friends = this.Friends.Where(l => l.LodestoneId != character.LodestoneId).ToList(),
        Blacklist = this.Blacklist.Where(l => l.LodestoneId != character.LodestoneId).ToList(),
    };
}

/// <summary>What became of a character in an import (<see cref="ListImportEntry.Outcome"/>); null while they wait.</summary>
public static class ImportOutcomes
{
    public const string Added = "added";
    public const string Friend = "friend";
    public const string Blacklisted = "blacklisted";
    public const string Own = "own";
    public const string NotFound = "not-found";
    public const string Failed = "failed";
}

public sealed record ListImportEntry(string Name, string World, string? Outcome);

/// <summary>The body of <c>GET /api/plugin/character-lists/{list}/import</c>: how far the token owner's latest import into that list is.</summary>
public sealed record ListImport
{
    public bool Running { get; init; }

    public DateTimeOffset StartedAt { get; init; }

    public DateTimeOffset? FinishedAt { get; init; }

    public int Done { get; init; }

    public int Total { get; init; }

    public IReadOnlyList<ListImportEntry> Entries { get; init; } = [];
}

/// <summary>A character on the logged-in character's friend list or blacklist in the game, by name and home world.</summary>
public sealed record GameCharacter(string Name, string World);

/// <summary>The body of <c>POST /api/plugin/character-lists/{list}/import</c>.</summary>
public sealed record ListImportRequest(IReadOnlyList<GameCharacter> Characters);
