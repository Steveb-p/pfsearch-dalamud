using Tenebris.Core.Model;

namespace Tenebris.Core.Tests;

public class SlotNamingTests
{
    private static readonly Character Healer = new() { Id = 9, Name = "Some One", World = "Omega" };

    [Fact]
    public void ASlotIsNamedByItsPositionAndJobs()
    {
        Assert.Equal("H2: SCH/SGE", new Slot { Position = 3, Label = "H2", AcceptedJobs = ["SCH", "SGE"] }.Describe());
        Assert.Equal("PLD/WAR", new Slot { Position = 0, AcceptedJobs = ["PLD", "WAR"] }.Describe());
        Assert.Equal("no job", new Slot { Position = 1 }.Describe());
    }

    [Fact]
    public void WhoHasASlot()
    {
        Assert.Null(new Slot { Position = 0 }.Holder);
        Assert.Equal("Some One@Omega", new Slot { Position = 1, Accepted = new Registration { Character = Healer } }.Holder);
        Assert.Equal("someone on PCT", new Slot { Position = 2, Occupant = new Occupant(null, null, "PCT") }.Holder);
    }

    [Fact]
    public void FindsASlotByPosition()
    {
        var recruitment = new Recruitment { Slots = [new Slot { Position = 0 }, new Slot { Position = 4, Label = "R2" }] };

        Assert.Equal("R2", recruitment.GetSlot(4)?.Label);
        Assert.Null(recruitment.GetSlot(2));
        Assert.Null(recruitment.GetSlot(null));
    }
}
