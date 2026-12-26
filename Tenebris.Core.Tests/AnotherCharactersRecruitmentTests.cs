using Tenebris.Core.Model;

namespace Tenebris.Core.Tests;

/// <summary>Telling a recruitment left from another of the player's characters from one for the character they're on.</summary>
public class AnotherCharactersRecruitmentTests
{
    private static readonly Character Adriana = TestData.Char(1, "Adriana Fenwood", "Twintania");
    private static readonly Character Clarissa = TestData.Char(2, "Clarissa Fenwood", "Twintania");
    private static readonly Character Stranger = TestData.Char(3, "Kestrel Ca'nor", "Twintania");
    private static readonly Recruitment Adrianas = new() { Leader = new RecruitmentLeader { Character = Adriana } };

    [Fact]
    public void TheLeadersCharacterDecidesWithoutAListing()
    {
        Assert.True(IsForAnother(Adrianas, Clarissa));
        Assert.False(IsForAnother(Adrianas, Adriana));
    }

    [Fact]
    public void ItDoesBeforeTheCharactersAreLoaded()
        => Assert.True(PartyRecruitment.IsForAnotherCharacter(Adrianas, NameOf(Clarissa), []));

    [Fact]
    public void TheListingsOwnerGoesBeforeTheLeadersCharacter()
    {
        var movedOn = Adrianas with { ListingOwner = new CharacterName("clarissa fenwood", "twintania") };
        Assert.False(IsForAnother(movedOn, Clarissa));
        Assert.True(IsForAnother(movedOn, Adriana));
    }

    [Fact]
    public void SomeoneElsesListingIsNeverAnotherCharacters()
    {
        Assert.False(IsForAnother(Adrianas with { ListingOwner = NameOf(Stranger) }, Clarissa));
        Assert.False(IsForAnother(new Recruitment { YourRole = RecruitmentRole.CoLeader, Leader = new RecruitmentLeader { Character = Stranger } }, Clarissa));
    }

    [Fact]
    public void ACoLeadersOwnListingIsTheirCharacters()
        => Assert.True(IsForAnother(
            new Recruitment { YourRole = RecruitmentRole.CoLeader, Leader = new RecruitmentLeader { Character = Stranger }, ListingOwner = NameOf(Adriana) },
            Clarissa));

    [Fact]
    public void ACharacterWithASlotIsPartOfIt()
    {
        Assert.False(IsForAnother(Adrianas with { Slots = [new Slot { Position = 1, Accepted = TestData.Accepted(1, 1, Clarissa, "WHM") }] }, Clarissa));
        Assert.False(IsForAnother(Adrianas with { Slots = [new Slot { Position = 1, Occupant = new Occupant(Clarissa.Name, Clarissa.World, "WHM") }] }, Clarissa));
    }

    private static bool IsForAnother(Recruitment recruitment, Character self)
        => PartyRecruitment.IsForAnotherCharacter(recruitment, NameOf(self), [Adriana, Clarissa]);

    private static CharacterName NameOf(Character character) => new(character.Name, character.World);
}
