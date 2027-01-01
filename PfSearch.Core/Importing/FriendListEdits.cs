using System;
using System.Collections.Generic;
using System.Linq;
using PfSearch.Core.Model;

namespace PfSearch.Core.Importing;

/// <param name="Problem">Why they weren't added, or null when they're on the friend list now.</param>
public sealed record FriendAdded(GameCharacter Character, string? Problem);

public enum FriendMarkKind
{
    Listed,
    Waiting,
    Removing,
    Problem,
}

/// <summary>What the badge beside a friend in the game's Friend List says.</summary>
public sealed record FriendMark(FriendMarkKind Kind, string? Problem = null);

/// <summary>
/// Friends added to the list on pfsear.ch, or taken off it, one at a time from the game's Friend List. pfsear.ch runs one
/// import into the list at a time, so those added during one wait here and go together in the next; removals wait for it too.
/// </summary>
public sealed class FriendListEdits
{
    private readonly List<GameCharacter> waiting = [];
    private readonly List<GameCharacter> sent = [];
    private readonly List<GameCharacter> leaving = [];
    private readonly Dictionary<GameCharacter, string> problems = [];

    public bool IsPending => this.waiting.Count + this.sent.Count + this.leaving.Count > 0;

    public GameCharacter? NextRemoval => this.leaving.FirstOrDefault();

    /// <returns>False when they're being added already.</returns>
    public bool Add(GameCharacter character)
    {
        if (this.waiting.Contains(character) || this.sent.Contains(character))
        {
            return false;
        }

        this.problems.Remove(character);
        this.waiting.Add(character);
        return true;
    }

    public void Remove(GameCharacter character)
    {
        if (!this.leaving.Contains(character))
        {
            this.leaving.Add(character);
        }
    }

    /// <summary>Once they're off the list, or couldn't be taken off it.</summary>
    public void FinishRemoval(GameCharacter character) => this.leaving.Remove(character);

    /// <summary>Those to import next. None while the ones before are still on their way.</summary>
    public IReadOnlyList<GameCharacter> TakeNext()
    {
        if (this.sent.Count > 0)
        {
            return [];
        }

        this.sent.AddRange(this.waiting);
        this.waiting.Clear();
        return this.sent.ToList();
    }

    /// <summary>Works out what became of those sent, once pfsear.ch has answered.</summary>
    /// <param name="import">The latest import into the friend list.</param>
    /// <param name="startError">Why the import with them couldn't be started.</param>
    /// <returns>Those it's settled for since the last call.</returns>
    public IReadOnlyList<FriendAdded> Settle(ListImport? import, string? startError, CharacterLists? lists)
    {
        var settled = new List<FriendAdded>();
        foreach (var character in this.sent.ToList())
        {
            var entry = EntryOf(import, character);
            if (import is { Running: true } && (startError != null || entry == null))
            {
                // Another import got in first: they go in the next one.
                this.sent.Remove(character);
                this.waiting.Add(character);
                continue;
            }

            if (startError == null && import is { Running: true } && entry is { Outcome: null })
            {
                continue;
            }

            var problem = startError ?? ProblemOf(entry?.Outcome ?? (IsFriend(lists, character) ? ImportOutcomes.Friend : ImportOutcomes.Failed));
            if (problem != null)
            {
                this.problems[character] = problem;
            }

            this.sent.Remove(character);
            settled.Add(new FriendAdded(character, problem));
        }

        return settled;
    }

    public FriendMark? MarkOf(GameCharacter character, CharacterLists? lists, ListImport? import)
    {
        if (this.leaving.Contains(character))
        {
            return new FriendMark(FriendMarkKind.Removing);
        }

        var entry = import is { Running: true } ? EntryOf(import, character) : null;

        // The lists load again only once the whole import is done.
        if (IsFriend(lists, character) || entry?.Outcome is ImportOutcomes.Added or ImportOutcomes.Friend)
        {
            return new FriendMark(FriendMarkKind.Listed);
        }

        if (this.waiting.Contains(character) || this.sent.Contains(character) || entry is { Outcome: null })
        {
            return new FriendMark(FriendMarkKind.Waiting);
        }

        return this.problems.TryGetValue(character, out var problem) ? new FriendMark(FriendMarkKind.Problem, problem) : null;
    }

    /// <summary>For another account: nothing asked for on the one before is sent to it.</summary>
    public void Clear()
    {
        this.waiting.Clear();
        this.sent.Clear();
        this.leaving.Clear();
        this.problems.Clear();
    }

    private static string? ProblemOf(string outcome) => outcome switch
    {
        ImportOutcomes.Added or ImportOutcomes.Friend => null,
        ImportOutcomes.Blacklisted => "They're on your blacklist on pfsear.ch, and stay there.",
        ImportOutcomes.Own => "They're one of your own characters.",
        ImportOutcomes.NotFound => "The Lodestone has none, or several, by that name and world.",
        _ => "The Lodestone didn't answer. Try again later.",
    };

    private static bool IsFriend(CharacterLists? lists, GameCharacter character) => lists?.Friends.Any(f => f.Is(character)) == true;

    private static ListImportEntry? EntryOf(ListImport? import, GameCharacter character)
        => import?.Entries.FirstOrDefault(e =>
            string.Equals(e.Name, character.Name, StringComparison.OrdinalIgnoreCase) && string.Equals(e.World, character.World, StringComparison.OrdinalIgnoreCase));
}
