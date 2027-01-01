using PfSearch.Core.Drafting;
using PfSearch.Core.Model;

namespace PfSearch.Core.Tests;

public class PartySyncBuilderTests
{
    private static readonly SeatedMember Leader = new("Tessa Ulmo", "Twintania", "PLD", 0xA1, IsLocalPlayer: true, IsPartyLeader: true);

    /// <summary>A full party the listing closed on, the party leader listed fourth.</summary>
    private static readonly SeatedMember[] FullParty =
    [
        new("Off Tank", "Omega", "WAR", 0xA2),
        new("Pure Healer", "Lich", "WHM", 0xA3),
        new("Barrier Healer", "Cerberus", "SGE", 0xA4),
        Leader,
        new("Melee One", "Omega", "SAM", 0xA5),
        new("Melee Two", "Lich", "DRG", 0xA6),
        new("Ranged", "Cerberus", "BRD", 0xA7),
        new("Caster", "Twintania", "BLM", 0xA8),
    ];

    [Fact]
    public void EveryoneIsAnOccupantOnTheirCurrentJobWithThePartyLeaderFirst()
    {
        var draft = PartySyncBuilder.Build(FullParty, reservedSlots: 0);

        Assert.True(draft.CanSend);
        Assert.Equal(8, draft.Seats.Count);
        Assert.All(draft.Seats, s => Assert.Null(s.Open));
        Assert.Equal(new Occupant("Tessa Ulmo", "Twintania", "PLD"), draft.Seats[0].Occupant);
        Assert.Equal(
            ["Off Tank", "Pure Healer", "Barrier Healer", "Melee One", "Melee Two", "Ranged", "Caster"],
            draft.Seats.Skip(1).Select(s => s.Occupant!.Name));
        Assert.Equal(new Occupant("Barrier Healer", "Cerberus", "SGE"), draft.Seats[3].Occupant);
        Assert.All(draft.SeatJobs!, j => Assert.False(j!.FromListing));
    }

    [Fact]
    public void OnlyHealerAndRangedPositionsAreGuessed()
    {
        var draft = PartySyncBuilder.Build(FullParty, reservedSlots: 0);

        Assert.Equal([null, null, "H1", "H2", null, null, "R1", "R2"], draft.Seats.Select(s => s.Label));
    }

    [Fact]
    public void SomeoneOnANonCombatJobBlocksIt()
    {
        var party = FullParty.Select(m => m.Name == "Caster" ? m with { JobCode = null } : m).ToList();

        var draft = PartySyncBuilder.Build(party, reservedSlots: 0);

        Assert.False(draft.CanSend);
        Assert.Contains("Caster@Twintania is on a non-combat job", Assert.Single(draft.Blockers));
    }

    [Fact]
    public void MoreThanEightSlotsWithTheReservedOnesBlocksIt()
    {
        var draft = PartySyncBuilder.Build(FullParty, reservedSlots: 1);

        Assert.False(draft.CanSend);
        Assert.Contains("make 9", Assert.Single(draft.Blockers));
    }

    [Theory]
    [InlineData(8, 8, 0, true)]
    [InlineData(8, 6, 0, true)]
    [InlineData(4, 4, 0, true)]
    [InlineData(2, 8, 6, true)]
    [InlineData(5, 8, 0, false)]
    [InlineData(4, 8, 2, false)]
    [InlineData(1, 1, 0, false)]
    public void ThePartyFillsTheRecruitmentWhenItTakesEverySlotThatIsntReserved(int partySize, int slots, int reserved, bool fills)
        => Assert.Equal(fills, PartySyncBuilder.Fills(partySize, slots, reserved));
}
