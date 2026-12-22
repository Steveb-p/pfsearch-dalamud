using System;
using System.Collections.Generic;
using System.Linq;

namespace Tenebris.Core.Browsing;

/// <summary>Which listing a row of the Party Finder's list shows, only when both its place in the list and its text say so.</summary>
public static class RowMatch
{
    /// <summary>The id at the row's place in the game's list, or null past its end.</summary>
    /// <param name="index">The row's own place in the list: rows are recycled as it scrolls.</param>
    /// <param name="displayed">How many listings the game says the list shows.</param>
    public static ulong? ListingAt(int index, ReadOnlySpan<ulong> listingIds, int displayed)
        => index >= 0 && index < displayed && index < listingIds.Length && listingIds[index] != 0 ? listingIds[index] : null;

    /// <summary>Whether one of the row's texts is the recruiter's name, on its own or with their world or an icon after it.</summary>
    public static bool Names(IEnumerable<string> rowTexts, string recruiter)
        => recruiter.Length > 0 && rowTexts.Any(text =>
        {
            var shown = text.Trim();
            return shown.StartsWith(recruiter, StringComparison.OrdinalIgnoreCase)
                && (shown.Length == recruiter.Length || !IsPartOfAName(shown[recruiter.Length]));
        });

    private static bool IsPartOfAName(char c) => char.IsLetter(c) || c is '\'' or '-';
}
