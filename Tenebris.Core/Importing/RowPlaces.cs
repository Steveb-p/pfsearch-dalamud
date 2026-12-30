using System;
using System.Collections.Generic;
using System.Linq;

namespace Tenebris.Core.Importing;

/// <summary>A row of a game list: which item it shows, and how far down it is.</summary>
public readonly record struct RowPlace(int Item, float Top);

/// <summary>Which rows of a game list are where their item belongs.</summary>
public static class RowPlaces
{
    /// <summary>
    /// The top of the list's first item, on screen or scrolled off it, as most rows have it. Null without rows.
    /// </summary>
    public static float? FirstTop(IReadOnlyCollection<RowPlace> rows, float height)
        => rows.Count == 0 ? null : rows.Select(row => FirstTop(row, height)).MaxBy(top => rows.Count(row => IsInPlace(row, height, top)));

    /// <summary>False for a spare row the game left where another one is.</summary>
    public static bool IsInPlace(RowPlace row, float height, float firstTop) => Math.Abs(FirstTop(row, height) - firstTop) < height / 2;

    private static float FirstTop(RowPlace row, float height) => row.Top - (row.Item * height);
}
