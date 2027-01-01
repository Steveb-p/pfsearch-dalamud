using System.Text.RegularExpressions;

namespace PfSearch.Core.Parties;

/// <summary>Reads the token out of a saved party's invite link, as someone pastes it.</summary>
public static partial class InviteLinks
{
    /// <summary>The token of a pasted link (<c>https://…/me/parties/join/&lt;token&gt;</c>) or of a bare token, or null.</summary>
    public static string? TokenOf(string? pasted)
    {
        var match = Token().Match(pasted?.Trim() ?? "");
        return match.Success ? match.Groups[1].Value.ToLowerInvariant() : null;
    }

    [GeneratedRegex(@"^(?:\S*/me/parties/join/)?([0-9a-fA-F]{48})/?(?:[?#]\S*)?$")]
    private static partial Regex Token();
}
