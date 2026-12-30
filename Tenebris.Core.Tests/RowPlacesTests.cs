using System.Linq;
using Tenebris.Core.Importing;
using Xunit;

namespace Tenebris.Core.Tests;

public class RowPlacesTests
{
    private const float Height = 24;

    [Theory]
    [InlineData(0, 289f)]
    [InlineData(40, 289f)]
    [InlineData(40, 277.4f)]
    public void ASpareRowLeftOnTheFirstOneIsOutOfPlace(int firstItem, float top)
    {
        var rows = Enumerable.Range(0, 16).Select(i => new RowPlace(firstItem + i, top + (i * Height))).ToList();
        var spare = new RowPlace(firstItem + 16, top);

        var firstTop = RowPlaces.FirstTop([spare, .. rows], Height);

        Assert.NotNull(firstTop);
        Assert.All(rows, row => Assert.True(RowPlaces.IsInPlace(row, Height, firstTop.Value)));
        Assert.False(RowPlaces.IsInPlace(spare, Height, firstTop.Value));
    }

    [Fact]
    public void NoRowsHaveNoFirstTop() => Assert.Null(RowPlaces.FirstTop([], Height));
}
