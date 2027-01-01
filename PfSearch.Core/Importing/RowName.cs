using System;
using System.Collections.Generic;
using System.Linq;

namespace PfSearch.Core.Importing;

/// <summary>Whether a row of a game list is about a character, by its texts.</summary>
public static class RowName
{
    /// <summary>One of the texts is the name, on its own, with their world or an icon after it, or with a friend group's symbol before it.</summary>
    public static bool IsIn(IEnumerable<string> rowTexts, string name)
        => name.Length > 0 && rowTexts.Any(text =>
        {
            var shown = text.Trim();
            shown = shown[shown.TakeWhile(c => !char.IsLetter(c)).Count()..];
            return shown.StartsWith(name, StringComparison.OrdinalIgnoreCase)
                && (shown.Length == name.Length || !IsPartOfAName(shown[name.Length]));
        });

    private static bool IsPartOfAName(char c) => char.IsLetter(c) || c is '\'' or '-';
}
