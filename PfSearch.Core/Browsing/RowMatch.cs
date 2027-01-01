using System;
using System.Collections.Generic;
using System.Linq;

namespace PfSearch.Core.Browsing;

/// <summary>Which listing a row of the Party Finder's list shows, only when both its place in the list and its text say so.</summary>
public static class RowMatch
{
    /// <summary>The id at the row's place in the game's list, or null past its end.</summary>
    /// <param name="index">The row's own place in the list: rows are recycled as it scrolls.</param>
    /// <param name="displayed">How many listings the game says the list shows.</param>
    public static ulong? ListingAt(int index, ReadOnlySpan<ulong> listingIds, int displayed)
        => index >= 0 && index < displayed && index < listingIds.Length && listingIds[index] != 0 ? listingIds[index] : null;

    /// <summary>
    /// Whether one of the row's texts is the recruiter's name, in full or with either part as an initial, on its own or
    /// with their world or an icon after it.
    /// </summary>
    public static bool Names(IEnumerable<string> rowTexts, string recruiter)
    {
        var forms = Forms(recruiter);
        return rowTexts.Any(text => forms.Any(form => IsNamed(text.Trim(), form)));
    }

    private static bool IsNamed(string shown, string name)
        => shown.StartsWith(name, StringComparison.OrdinalIgnoreCase)
            && (shown.Length == name.Length || !IsPartOfAName(shown[name.Length]));

    private static IReadOnlyList<string> Forms(string recruiter)
        => recruiter.Split(' ', StringSplitOptions.RemoveEmptyEntries) switch
        {
            [] => [],
            [var first, var last] => [recruiter, $"{first} {last[0]}.", $"{first[0]}. {last}", $"{first[0]}. {last[0]}."],
            _ => [recruiter],
        };

    private static bool IsPartOfAName(char c) => char.IsLetter(c) || c is '\'' or '-';
}
