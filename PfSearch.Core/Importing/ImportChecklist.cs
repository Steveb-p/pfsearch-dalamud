using System;
using System.Collections.Generic;
using System.Linq;
using PfSearch.Core.Model;

namespace PfSearch.Core.Importing;

/// <summary>Where a character from the game stands on pfsear.ch.</summary>
public enum ImportStanding
{
    /// <summary>On neither list: can be ticked.</summary>
    New,

    /// <summary>Part of the import that's running.</summary>
    Waiting,

    Friend,

    Blacklisted,

    /// <summary>One of the token owner's own characters.</summary>
    Own,

    /// <summary>The Lodestone had none, or several, by that name and world. Can be ticked again.</summary>
    NotFound,

    /// <summary>The Lodestone couldn't be asked. Can be ticked again.</summary>
    Failed,
}

/// <param name="Listed">Their entry on the friend list or blacklist on pfsear.ch, to take them off it.</param>
public sealed record ImportRow(GameCharacter Character, ImportStanding Standing, ListedCharacter? Listed = null)
{
    public bool CanTick => this.Standing is ImportStanding.New or ImportStanding.NotFound or ImportStanding.Failed;
}

/// <summary>The characters to pick from for one list in the import window, and which are ticked.</summary>
public sealed class ImportChecklist(CharacterList list)
{
    private readonly HashSet<string> ticked = [];

    public IReadOnlyList<ImportRow> Rows { get; private set; } = [];

    /// <summary>The characters an import would send: ticked, and still not on either list.</summary>
    public IReadOnlyList<GameCharacter> Ticked => this.Rows.Where(this.IsTicked).Select(r => r.Character).ToList();

    /// <summary>Works the rows out again, by name, keeping what's ticked.</summary>
    /// <param name="own">The token owner's own characters.</param>
    public void Update(IEnumerable<GameCharacter> characters, CharacterLists lists, IEnumerable<GameCharacter> own, ListImport? import)
    {
        var ownKeys = own.Select(Key).ToHashSet();
        var entries = new Dictionary<string, ListImportEntry>();
        foreach (var entry in import?.Entries ?? [])
        {
            entries[Key(entry.Name, entry.World)] = entry;
        }

        this.Rows = characters
            .DistinctBy(Key)
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.World, StringComparer.OrdinalIgnoreCase)
            .Select(f => RowOf(f, lists, ownKeys, import, entries.GetValueOrDefault(Key(f))))
            .ToList();
    }

    public bool IsTicked(ImportRow row) => row.CanTick && this.ticked.Contains(Key(row.Character));

    public void Tick(IEnumerable<ImportRow> rows, bool on)
    {
        foreach (var row in rows.Where(r => r.CanTick))
        {
            if (on)
            {
                this.ticked.Add(Key(row.Character));
            }
            else
            {
                this.ticked.Remove(Key(row.Character));
            }
        }
    }

    public void Clear() => this.ticked.Clear();

    /// <summary>The rows with every word of the search in their name or world.</summary>
    /// <param name="hideListed">Leaves out those there's nothing to do for.</param>
    public IReadOnlyList<ImportRow> Shown(string search, bool hideListed)
    {
        var words = search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return this.Rows
            .Where(r => !hideListed || r.CanTick || r.Standing == ImportStanding.Waiting)
            .Where(r => words.All(w => $"{r.Character.Name} {r.Character.World}".Contains(w, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    private ImportRow RowOf(GameCharacter character, CharacterLists lists, HashSet<string> own, ListImport? import, ListImportEntry? entry)
    {
        if (own.Contains(Key(character)))
        {
            return new ImportRow(character, ImportStanding.Own);
        }

        if (lists.Blacklist.FirstOrDefault(l => l.Is(character)) is { } blacklisted)
        {
            return new ImportRow(character, ImportStanding.Blacklisted, blacklisted);
        }

        if (lists.Friends.FirstOrDefault(l => l.Is(character)) is { } friend)
        {
            return new ImportRow(character, ImportStanding.Friend, friend);
        }

        return new ImportRow(character, entry?.Outcome switch
        {
            null => entry != null && import!.Running ? ImportStanding.Waiting : ImportStanding.New,
            ImportOutcomes.NotFound => ImportStanding.NotFound,
            ImportOutcomes.Failed => ImportStanding.Failed,

            // The lists were loaded before the import got to them; once it's done, the lists are the ones to go by.
            ImportOutcomes.Added when import!.Running => list == CharacterList.Friends ? ImportStanding.Friend : ImportStanding.Blacklisted,
            ImportOutcomes.Friend when import!.Running => ImportStanding.Friend,
            ImportOutcomes.Blacklisted when import!.Running => ImportStanding.Blacklisted,
            _ => ImportStanding.New,
        });
    }

    private static string Key(GameCharacter character) => Key(character.Name, character.World);

    private static string Key(string name, string world) => $"{name}@{world}".ToLowerInvariant();
}
