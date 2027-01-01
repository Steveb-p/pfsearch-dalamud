using System;
using System.Collections.Generic;
using System.Linq;

namespace PfSearch.Core.Drafting;

/// <summary>A duty a recruitment can be planned for.</summary>
/// <param name="Id">Its ContentFinderCondition row, which pfsear.ch knows it by.</param>
/// <param name="Category">The Party Finder's duty type it's listed under.</param>
public sealed record PlannableDuty(int Id, string Name, string Category, int Level, bool HighEnd, PartyMakeup Makeup)
{
    public ResolvedDuty Resolved => new(this.Id, this.Name, "");

    /// <summary>In the order to pick from: high-end duties first, each newest first. Of those with the same name, the newest only.</summary>
    public static IReadOnlyList<PlannableDuty> Sort(IEnumerable<PlannableDuty> duties)
        => duties.Where(d => d.Makeup.Members is > 1 and <= RecruitmentDraftBuilder.MaxSlots)
            .OrderByDescending(d => d.HighEnd).ThenByDescending(d => d.Level).ThenByDescending(d => d.Id)
            .DistinctBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>Those with every word of <paramref name="search"/> in their name, or its letters as initials ("DMU"), which go first.</summary>
    public static IReadOnlyList<PlannableDuty> Search(IReadOnlyList<PlannableDuty> duties, string search)
    {
        var words = Words(search);
        if (words.Count == 0)
        {
            return duties;
        }

        return duties.Select(d => (Duty: d, Initials: words.Count == 1 && words[0].Length > 1 && HasInitials(d.Name, words[0])))
            .Where(d => d.Initials || words.All(w => WithoutApostrophes(d.Duty.Name).Contains(w, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(d => d.Initials)
            .Select(d => d.Duty)
            .ToList();
    }

    private static bool HasInitials(string name, string letters)
    {
        var words = Words(name);
        return Initials(words).Contains(letters, StringComparison.OrdinalIgnoreCase)
               || Initials(words.Where(w => !w.Equals("of", StringComparison.OrdinalIgnoreCase))).Contains(letters, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Each word's first letter, and the whole of one with a number: "AAC Heavyweight M4 (Savage)" is "AHM4S".</summary>
    private static string Initials(IEnumerable<string> words) => string.Concat(words.Select(w => w.Any(char.IsDigit) ? w : w[..1]));

    private static List<string> Words(string text)
        => new string(WithoutApostrophes(text).Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();

    private static string WithoutApostrophes(string text) => text.Replace("'", "").Replace("’", "");
}
