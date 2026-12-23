using Tenebris.Core.Browsing;

namespace Tenebris.Core.Tests;

public class RowMatchTests
{
    [Theory]
    [InlineData(0, 2, 11UL)]
    [InlineData(1, 2, 12UL)]
    [InlineData(2, 2, null)]
    [InlineData(2, 9, null)]
    [InlineData(3, 9, null)]
    [InlineData(-1, 2, null)]
    public void TakesTheIdAtTheRowsPlace(int index, int displayed, ulong? expected)
        => Assert.Equal(expected, RowMatch.ListingAt(index, [11UL, 12UL, 0UL], displayed));

    [Theory]
    [InlineData("Kestrel Ca'nor", true)]
    [InlineData(" kestrel ca'nor ", true)]
    [InlineData("Kestrel Ca'nor\uE05DOmega", true)]
    [InlineData("Kestrel Ca'nor (Omega)", true)]
    [InlineData("Kestrel Ca'nork", false)]
    [InlineData("Kestrel Ca'nor-Lee", false)]
    [InlineData("K. C.", true)]
    [InlineData("Kestrel C.", true)]
    [InlineData("K. Ca'nor", true)]
    [InlineData("K. C.\uE05DOmega", true)]
    [InlineData("K. A.", false)]
    [InlineData("A. C.", false)]
    [InlineData("K. Ca'nork", false)]
    [InlineData("K.", false)]
    [InlineData("Kestrel", false)]
    [InlineData("Join Kestrel Ca'nor", false)]
    [InlineData("", false)]
    public void NeedsTheRecruitersNameInTheRow(string text, bool expected)
        => Assert.Equal(expected, RowMatch.Names(["Futures Rewritten (Ultimate)", text], "Kestrel Ca'nor"));

    [Fact]
    public void NeverMatchesWithoutARecruiter() => Assert.False(RowMatch.Names(["", "Anything"], ""));
}
