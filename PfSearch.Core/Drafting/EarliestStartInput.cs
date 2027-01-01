using System;
using System.Globalization;
using System.Linq;

namespace PfSearch.Core.Drafting;

/// <summary>Parses the leader's local start, or "not before", input into a moment with its UTC offset.</summary>
public static class EarliestStartInput
{
    public const string Format = "yyyy-MM-dd HH:mm";

    /// <summary>A sensible default: the next full hour, at least 30 minutes from now.</summary>
    public static string Suggest(DateTimeOffset now, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone).AddMinutes(30);
        var nextHour = new DateTime(local.Year, local.Month, local.Day, local.Hour, 0, 0).AddHours(1);
        return nextHour.ToString(Format, CultureInfo.InvariantCulture);
    }

    /// <param name="text">Local wall-clock time as <see cref="Format"/>.</param>
    /// <param name="zone">The leader's time zone.</param>
    public static bool TryParse(string text, TimeZoneInfo zone, out DateTimeOffset value, out string error)
    {
        value = default;
        if (!DateTime.TryParseExact(text.Trim(), Format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
        {
            error = $"Write it as {Format}, e.g. 2026-11-09 20:00.";
            return false;
        }

        if (zone.IsInvalidTime(local))
        {
            error = "That time doesn't exist here (the clocks skip it).";
            return false;
        }

        // An ambiguous time (clocks going back) takes the earlier of the two moments - the larger offset - which is
        // the safe side for "not before".
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        value = new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), offset);
        error = "";
        return true;
    }
}
