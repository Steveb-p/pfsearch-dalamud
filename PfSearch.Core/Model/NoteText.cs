using System.Linq;

namespace PfSearch.Core.Model;

/// <summary>The limits pfsear.ch has on notes and groups' names, checked as they're typed. It counts characters without the blanks around the text.</summary>
public static class NoteText
{
    public const int MaxLength = 1000;

    public const int MaxGroupName = 40;

    // How close to the limit the count starts to show.
    private const int NearLimit = 100;

    public static int LengthOf(string text) => text.Trim().EnumerateRunes().Count();

    /// <summary>What's typed as it's sent: with the line breaks the game's text fields know, and no blanks around it.</summary>
    public static string Clean(string? text) => (text ?? "").ReplaceLineEndings("\n").Trim();

    /// <summary>"950 of 1000 characters" once it's near the limit, or over it.</summary>
    public static string? Count(string note)
    {
        var length = LengthOf(note);
        return length > MaxLength - NearLimit ? $"{length} of {MaxLength} characters" : null;
    }

    public static bool IsTooLong(string note) => LengthOf(note) > MaxLength;

    /// <summary>What's wrong with a group's name, to say before it's sent; null while it's fine or still empty.</summary>
    /// <param name="group">The group being renamed, or null for a new one.</param>
    public static string? GroupNameProblem(string name, CharacterLists lists, FriendGroup? group = null)
    {
        if (LengthOf(name) > MaxGroupName)
        {
            return $"A group's name has {MaxGroupName} characters at most.";
        }

        return lists.Groups.Any(g => g.Id != group?.Id && g.Name.ToLowerInvariant() == name.Trim().ToLowerInvariant())
            ? "You have a group with that name already."
            : null;
    }
}
