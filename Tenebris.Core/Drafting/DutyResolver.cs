using System;
using System.Globalization;

namespace Tenebris.Core.Drafting;

/// <summary>
/// Converts the listing's duty into the <c>InstanceContent</c> row id tenebris keys duties by.
/// </summary>
/// <remarks>
/// <para>The listing stores a duty as <c>SelectedDutyId</c> plus a duty-type byte beside it. That pair is the same as
/// the <c>RawDuty</c> + <c>DutyType</c> Dalamud reads off listings (DutyType: 0 Other, 1 Roulette, 2 Normal), and
/// PfPresets documents the byte as "2 for a ContentFinderCondition row - dungeons, raids, trials, the high-end duties
/// - and 0 both for 'any duty in the category' and for a category that numbers its own content" (deep dungeons,
/// FATE zones, treasure maps...). PartyFinderPresets likewise looks <c>SelectedDutyId</c> up in
/// <c>ContentFinderCondition</c> for the duty-based categories.</para>
/// <para>A <c>ContentFinderCondition</c> row points at its content with <c>ContentLinkType</c> + <c>Content</c>:
/// type 1 is <c>InstanceContent</c>; 2 PartyContent (the Diadem), 3 PublicContent (Eureka, Bozja, Delubrum Reginae,
/// the Occult Crescent, ...), 4 GoldSaucerContent, 5 other. Checked against the game's own sheets (2026.10.16):
/// Futures Rewritten (Ultimate) is CFC 1006 → InstanceContent 30143, the Tam-Tara Deepcroft CFC 2 → InstanceContent 2.
/// The forward link is the one to use: several PvP CFC rows share one InstanceContent row, whose back-reference
/// points at only one of them.</para>
/// </remarks>
public static class DutyResolver
{
    public const byte DutyTypeOther = 0;
    public const byte DutyTypeRoulette = 1;
    public const byte DutyTypeContentFinderCondition = 2;
    public const byte ContentLinkInstanceContent = 1;

    /// <param name="dutyType">The byte beside <c>SelectedDutyId</c>.</param>
    /// <param name="dutyId"><c>SelectedDutyId</c>.</param>
    /// <param name="lookupContentFinderCondition">Reads a ContentFinderCondition row, or null when there's none.</param>
    public static ResolvedDuty Resolve(byte dutyType, ushort dutyId, Func<uint, DutyRow?> lookupContentFinderCondition)
    {
        if (dutyId == 0)
        {
            return ResolvedDuty.None("The listing has no specific duty.");
        }

        if (dutyType != DutyTypeContentFinderCondition)
        {
            var what = dutyType == DutyTypeRoulette ? "a roulette" : "content tenebris can't name (deep dungeon, FATE, treasure map, ...)";
            return ResolvedDuty.None($"The listing's duty is {what} (type {dutyType}, id {dutyId}); sent without a duty.");
        }

        if (lookupContentFinderCondition(dutyId) is not { } row)
        {
            return ResolvedDuty.None($"Duty {dutyId} isn't in the game's ContentFinderCondition sheet; sent without a duty.");
        }

        var name = Capitalize(row.Name);
        if (row.ContentLinkType != ContentLinkInstanceContent || row.ContentRowId == 0)
        {
            return new ResolvedDuty(null, name, $"{name ?? "The duty"} isn't an InstanceContent duty (link type {row.ContentLinkType}); sent without a duty.");
        }

        return new ResolvedDuty(
            (int)row.ContentRowId,
            name,
            $"ContentFinderCondition {dutyId.ToString(CultureInfo.InvariantCulture)} → InstanceContent {row.ContentRowId.ToString(CultureInfo.InvariantCulture)}.");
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
