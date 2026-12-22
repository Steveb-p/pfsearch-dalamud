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
    public bool Is(GameCharacter character)
        => string.Equals(this.Name, character.Name, StringComparison.OrdinalIgnoreCase)
           && (this.World == null || string.Equals(this.World, character.World, StringComparison.OrdinalIgnoreCase));
}

/// <summary>The body of <c>GET /api/plugin/character-lists</c>. A character is on one of the two at most.</summary>
public sealed record CharacterLists
{
    public IReadOnlyList<ListedCharacter> Friends { get; init; } = [];

    public IReadOnlyList<ListedCharacter> Blacklist { get; init; } = [];

    public CharacterLists Without(ListedCharacter character) => new()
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
