using System.Collections.Generic;
using System.Linq;
using Tenebris.Core.Model;

namespace Tenebris.Core.Importing;

/// <summary>What an import did, in words, once it's done.</summary>
public static class ImportSummary
{
    /// <summary>"12 added, 3 already on your friend list, 1 not found on the Lodestone."</summary>
    public static string Of(ListImport import, CharacterList list)
    {
        var counts = import.Entries.CountBy(e => e.Outcome ?? ImportOutcomes.Failed).ToDictionary();
        var parts = new[]
        {
            (ImportOutcomes.Added, "added"),
            (ImportOutcomes.Friend, list == CharacterList.Friends ? "already on your friend list" : "left on your friend list"),
            (ImportOutcomes.Blacklisted, list == CharacterList.Blacklist ? "already on your blacklist" : "left on your blacklist"),
            (ImportOutcomes.Own, "your own"),
            (ImportOutcomes.NotFound, "not found on the Lodestone"),
            (ImportOutcomes.Failed, "not looked up, the Lodestone didn't answer"),
        }.Where(p => counts.ContainsKey(p.Item1)).Select(p => $"{counts[p.Item1]} {p.Item2}").ToList();
        return parts.Count == 0 ? "Nobody to import." : string.Join(", ", parts) + ".";
    }

    /// <summary>Those the Lodestone has none or several of, or didn't answer about.</summary>
    public static IReadOnlyList<ListImportEntry> Unmatched(ListImport import)
        => import.Entries.Where(e => e.Outcome is ImportOutcomes.NotFound or ImportOutcomes.Failed).ToList();
}
