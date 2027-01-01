using System;
using System.Globalization;
using PfSearch.Core.Model;

namespace PfSearch.Core.Drafting;

/// <summary>
/// The listing's duty as pfsear.ch keys duties: by <c>ContentFinderCondition</c> row id, the Party Finder's own duty id.
/// </summary>
/// <remarks>
/// The listing stores a duty as <c>SelectedDutyId</c> plus a duty-type byte beside it, the same pair Dalamud reads off
/// listings as <c>RawDuty</c> + <c>DutyType</c> (Other 0, Roulette 1, Normal 2). PfPresets documents the byte as "2 for
/// a ContentFinderCondition row - dungeons, raids, trials, the high-end duties - and 0 both for 'any duty in the
/// category' and for a category that numbers its own content" (deep dungeons, FATE zones, treasure maps...); 1 is a
/// roulette. Only type 2 is a duty pfsear.ch can know, and its id is sent as it is. Field operations (Eureka, Bozja,
/// Delubrum Reginae, the Occult Crescent) are ContentFinderCondition rows too, so they count.
/// </remarks>
public static class ListingDuty
{
    public const byte DutyTypeOther = 0;
    public const byte DutyTypeRoulette = 1;
    public const byte DutyTypeContentFinderCondition = 2;

    /// <param name="dutyType">The byte beside <c>SelectedDutyId</c>.</param>
    /// <param name="dutyId"><c>SelectedDutyId</c>.</param>
    /// <param name="lookupName">The ContentFinderCondition row's name from the game's sheets, or null when there's no such row.</param>
    public static ResolvedDuty Resolve(byte dutyType, ushort dutyId, Func<uint, string?> lookupName)
    {
        if (dutyId == 0)
        {
            return ResolvedDuty.None("The listing has no specific duty.");
        }

        if (dutyType != DutyTypeContentFinderCondition)
        {
            var what = dutyType == DutyTypeRoulette ? "a roulette" : "a Party Finder category rather than a duty (deep dungeon, FATE, treasure map, ...)";
            return ResolvedDuty.None($"The listing's duty is {what}, so the recruitment is opened without a duty.");
        }

        var name = Capitalize(lookupName(dutyId));
        return new ResolvedDuty(
            dutyId,
            name,
            name == null
                ? "The game doesn't name the listing's duty. pfsear.ch leaves it out if it doesn't know it either."
                : "");
    }

    /// <summary>
    /// Why a listing about to be posted isn't for the recruitment's duty: the game keeps the duty last recruited for.
    /// Null when it is, or when the recruitment has none it could be compared with.
    /// </summary>
    public static string? Mismatch(byte dutyType, ushort dutyId, string? name, Duty? wanted)
    {
        if (wanted?.ExternalId is not { } id || (dutyType == DutyTypeContentFinderCondition && dutyId == id))
        {
            return null;
        }

        return $"The Party Finder has {name ?? "another duty"} selected, but the recruitment is for {wanted.Name}.";
    }

    /// <summary>English sheet names often start lower-case ("the Unending Coil of Bahamut (Ultimate)").</summary>
    public static string? Capitalize(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        return char.ToUpper(trimmed[0], CultureInfo.InvariantCulture) + trimmed[1..];
    }
}
