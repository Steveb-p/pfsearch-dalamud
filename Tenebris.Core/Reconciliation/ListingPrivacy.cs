using System.Globalization;
using System.Linq;

namespace Tenebris.Core.Reconciliation;

/// <summary>Whether the owner's listing is private, and with which password, as read from the game.</summary>
/// <param name="Password">The game's raw password value while private (a tenebris password is 1000-9999; anything else was set in game).</param>
public sealed record ListingPrivacy(bool IsPrivate, int? Password)
{
    public static ListingPrivacy NotPrivate { get; } = new(false, null);
}

/// <summary>The recruitment's password (a number from 1000 to 9999) against the listing's privacy.</summary>
public static class ListingPassword
{
    public const int Min = 1000;
    public const int Max = 9999;

    /// <summary>Why a password isn't one, in tenebris's own words.</summary>
    public const string RangeMessage = "The password must be a number from 1000 to 9999.";

    /// <summary>"4271" is 4271. Null unless it's a number from 1000 to 9999 written plainly (no leading zero, no sign, ASCII digits).</summary>
    public static int? ToNumber(string? password)
        => password is { Length: 4 } && password[0] != '0' && password.All(char.IsAsciiDigit)
            ? int.Parse(password, CultureInfo.InvariantCulture)
            : null;

    /// <summary>A number tenebris could have set (1000-9999).</summary>
    public static bool IsTenebrisPassword(int number) => number is >= Min and <= Max;

    /// <summary>
    /// What's wrong with the listing's privacy when it should be private with <paramref name="password"/>, or null when
    /// it is (or there's no valid password on tenebris to compare with).
    /// </summary>
    public static PendingChange? Compare(string? password, ListingPrivacy live)
    {
        if (ToNumber(password) is not { } wanted)
        {
            return null;
        }

        if (!live.IsPrivate)
        {
            return Change("not-private", password!, $"The listing isn't private: make it private with the recruitment's password {password}");
        }

        if (live.Password is not { } current || !IsTenebrisPassword(current))
        {
            return Change("set-in-game", password!, $"The listing's password was set in game, not by pfsear.ch: set the recruitment's {password}");
        }

        return current == wanted
            ? null
            : Change("password", password!, $"The listing's password is {current.ToString(CultureInfo.InvariantCulture)}, not the recruitment's {password}");
    }

    /// <summary>
    /// A listing still private with the recruitment's password once a slot is open for anyone again (the reserved
    /// members it was made private for joined, or someone left): nobody without the password can take it.
    /// </summary>
    public static PendingChange? ComparePublic(string? password, ListingPrivacy live)
        => ToNumber(password) is { } wanted && live is { IsPrivate: true, Password: { } current } && current == wanted
            ? Change("public", password!, $"The listing is still private with the recruitment's password {password}, but a slot is open for anyone: make it public, or update pfsear.ch from the game to hold it for whoever has the password")
            : null;

    private static PendingChange Change(string what, string password, string description)
        => new(-1, ChangeKind.PrivacyDiffers, true, description, $"{ChangeKind.PrivacyDiffers}|{what}|{password}");
}
