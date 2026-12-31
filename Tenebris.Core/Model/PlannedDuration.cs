using System.Collections.Generic;

namespace Tenebris.Core.Model;

/// <summary>How long a recruitment's party plans to play, in minutes. It only informs: it has nothing to do with when one closes.</summary>
public static class PlannedDuration
{
    /// <summary>The ones leaders pick from, as on the website.</summary>
    public static readonly IReadOnlyList<int> Usual = [60, 90, 120, 150, 180, 240, 300, 360];

    /// <summary>"45 min", "3 h", "1 h 30 min".</summary>
    public static string Label(int minutes) => (minutes / 60, minutes % 60) switch
    {
        (0, var rest) => $"{rest} min",
        (var hours, 0) => $"{hours} h",
        var (hours, rest) => $"{hours} h {rest} min",
    };

    /// <summary>"for about 3 h", or null when it isn't set.</summary>
    public static string? About(int? minutes) => minutes is { } m ? $"for about {Label(m)}" : null;

    /// <summary>The start with ", for about 3 h" after it, when that's set.</summary>
    public static string After(string start, int? minutes) => About(minutes) is { } about ? $"{start}, {about}" : start;
}
