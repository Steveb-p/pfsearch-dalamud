using PfSearch.Core.Jobs;

namespace PfSearch.Core.Tests;

public class PositionsTests
{
    private static IReadOnlyList<string?> Guess(int? partySize, params string[][] slots)
        => Positions.Guess(slots.Select(s => (IReadOnlyList<string>)s).ToList(), partySize);

    [Fact]
    public void TheStandardSetupGetsOnlyTheHealerAndRangedPositions()
    {
        // Who's MT or OT, M1 or M2, is the party's call: never guessed.
        var standard = Positions.All.Select(p => Positions.JobsOf(p).ToArray()).ToArray();
        Assert.Equal([null, null, "H1", "H2", null, null, "R1", "R2"], Guess(8, standard));
    }

    [Fact]
    public void TwoTanksGetNone()
        => Assert.Equal([null, null], Guess(8, TestData.Tanks, TestData.Tanks));

    [Fact]
    public void TwoMeleeGetNone()
        => Assert.Equal([null, null], Guess(8, TestData.Melee, TestData.Melee));

    [Fact]
    public void OnlyHealerAndRangedPositionsAreGuessable()
        => Assert.Equal(["H1", "H2", "R1", "R2"], Positions.Guessable);

    [Fact]
    public void ASlotTakingEveryHealerGetsNone()
        => Assert.Equal([null], Guess(8, TestData.Healers));

    [Fact]
    public void SingleJobSlotsFindTheirPosition()
    {
        Assert.Equal(["H1", "H2", "R2", null], Guess(8, ["WHM"], ["SGE"], ["PCT"], ["VPR"]));
        Assert.Equal([null, null], Guess(8, ["PLD"], ["GNB"]));
    }

    [Fact]
    public void EachPositionIsUsedOnce()
        => Assert.Equal(["H1", null, "R1", null], Guess(8, ["WHM"], ["AST"], ["BRD"], ["MCH"]));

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
