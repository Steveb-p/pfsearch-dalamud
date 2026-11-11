using Tenebris.Core.Jobs;

namespace Tenebris.Core.Tests;

public class PositionsTests
{
    private static IReadOnlyList<string?> Guess(int? partySize, params string[][] slots)
        => Positions.Guess(slots.Select(s => (IReadOnlyList<string>)s).ToList(), partySize);

    [Fact]
    public void TheStandardSetupGetsItsPositions()
    {
        var standard = Positions.All.Select(p => Positions.JobsOf(p).ToArray()).ToArray();
        Assert.Equal(["MT", "OT", "H1", "H2", "M1", "M2", "R1", "R2"], Guess(8, standard));
    }

    [Fact]
    public void TwoTankSlotsAreMainThenOffTank()
        => Assert.Equal(["MT", "OT"], Guess(8, TestData.Tanks, TestData.Tanks));

    [Fact]
    public void ASlotTakingEveryHealerGetsNone()
        => Assert.Equal([null], Guess(8, TestData.Healers));

    [Fact]
    public void SingleJobSlotsFindTheirPosition()
    {
        Assert.Equal(["H1", "H2", "R2", "M1"], Guess(8, ["WHM"], ["SGE"], ["PCT"], ["VPR"]));
        Assert.Equal(["MT", "OT"], Guess(8, ["PLD"], ["GNB"]));
    }

    [Fact]
    public void EachPositionIsUsedOnce()
        => Assert.Equal(["MT", "OT", null, "H1", null], Guess(8, ["PLD"], ["WAR"], ["DRK"], ["WHM"], ["AST"]));

    [Fact]
    public void MixedRolesGetNone()
        => Assert.Equal([null, "R1"], Guess(8, ["BRD", "BLM"], ["DNC"]));

    [Theory]
    [InlineData(4)]
    [InlineData(7)]
    [InlineData(null)]
    public void OnlyAnEightSeatPartyGetsPositions(int? partySize)
        => Assert.All(Guess(partySize, ["PLD"], ["WHM"]), label => Assert.Null(label));

    [Fact]
    public void PositionsKnowTheirJobs()
    {
        Assert.Equal(["WHM", "AST"], Positions.JobsOf("H1"));
        Assert.True(Positions.IsPosition("R2"));
        Assert.False(Positions.IsPosition("R3"));
        Assert.False(Positions.IsPosition(null));
    }
}
