using System;
using System.Collections.Generic;
using System.Linq;

namespace PfSearch.Core.Ui;

/// <summary>A row of a game list: which item it shows, and how far down it is.</summary>
public readonly record struct RowPlace(int Item, float Top);

/// <summary>Which rows of a game list are where their item belongs.</summary>
public static class RowPlaces
{
    /// <summary>The rows without the spare ones the game leaves where another row is. Most rows agree on where the list starts; a spare one doesn't.</summary>
    public static IReadOnlySet<RowPlace> InPlace(IReadOnlyCollection<RowPlace> rows)
    {
        if (Spacing(rows) is not { } spacing)
        {
            return rows.ToHashSet();
        }

        float FirstTop(RowPlace row) => row.Top - (row.Item * spacing);
        bool Agree(RowPlace row, RowPlace other) => Math.Abs(FirstTop(row) - FirstTop(other)) < spacing / 2;

        var typical = rows.MaxBy(row => rows.Count(other => Agree(row, other)));
        return rows.Where(row => Agree(row, typical)).ToHashSet();
    }

    /// <summary>From one item to the next, as most rows have it. Null when no two rows tell.</summary>
    private static float? Spacing(IReadOnlyCollection<RowPlace> rows)
    {
        var sorted = rows.OrderBy(row => row.Item).ToList();
        var steps = sorted.Zip(sorted.Skip(1))
            .Where(pair => pair.Second.Item > pair.First.Item)
            .Select(pair => (pair.Second.Top - pair.First.Top) / (pair.Second.Item - pair.First.Item))
            .Order()
            .ToList();
        return steps.Count == 0 ? null : steps[steps.Count / 2];
    }
}
