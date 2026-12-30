using System.Collections.Generic;
using System.Linq;
using Tenebris.Core.Ui;
using Xunit;

namespace Tenebris.Core.Tests;

public class RowPlacesTests
{
    [Theory]
    [InlineData(0, 289f, 24f)]
    [InlineData(40, 289f, 24f)]
    [InlineData(40, 277.4f, 24f)]
    [InlineData(0, 222f, 21.6f)]
    public void LeavesOutASpareRowOnTopOfTheFirstOne(int firstItem, float top, float spacing)
    {
        var rows = Rows(firstItem, 16, top, spacing);
        var spare = new RowPlace(firstItem + 16, top);

        Assert.Equal(rows.ToHashSet(), RowPlaces.InPlace([spare, .. rows]));
    }

    [Fact]
    public void LeavesOutSpareRowsFromBeforeScrolling()
    {
        var rows = Rows(23, 15, 289, 24);

        Assert.Equal(rows.ToHashSet(), RowPlaces.InPlace([.. rows, new RowPlace(39, 649), new RowPlace(22, 649)]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    public void KeepsTheRowsOfAShortList(int count)
    {
        var rows = Rows(0, count, 149, 21.6f);

        Assert.Equal(rows.ToHashSet(), RowPlaces.InPlace(rows));
    }

    private static List<RowPlace> Rows(int firstItem, int count, float top, float spacing)
        => Enumerable.Range(0, count).Select(i => new RowPlace(firstItem + i, top + (i * spacing))).ToList();
}
