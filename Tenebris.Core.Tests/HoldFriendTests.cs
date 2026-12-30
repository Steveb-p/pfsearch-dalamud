using Tenebris.Core.Drafting;
using Tenebris.Core.Model;
using Tenebris.Core.Reconciliation;
using Xunit;

namespace Tenebris.Core.Tests;

/// <summary>Picking one of the player's friends to hold a slot for.</summary>
public class HoldFriendTests
{
    private static readonly HoldFriend Luna = new("Luna Starfall", "Phoenix", ["SGE", "WHM"]);
    private static readonly HoldFriend Bram = new("Bram Ashford", "Lich", []);

    [Fact]
    public void OffersFriendsOfBothListsOnceByName()
    {
        var friends = HoldFriends.Of(
            Listed(new("luna starfall", "Phoenix", "1"), new("Zoe Arc", "Odin", "2")),
            [new GameCharacter("Luna Starfall", "Phoenix"), new GameCharacter("Avis Nim", "Shiva"), new GameCharacter("Avis Nim", "Odin")],
            []);

        Assert.Equal(
            [("luna starfall", "Phoenix"), ("Zoe Arc", "Odin"), ("Avis Nim", "Odin"), ("Avis Nim", "Shiva")],
            friends.Select(f => (f.Name, f.World)));
    }

    [Fact]
    public void TakesTheWorldOfAnOldEntryFromTheGame()
    {
        ListedCharacter[] listed = [new("Old Entry", null, "1"), new("Older Entry", null, "2")];

        var friends = HoldFriends.Of(Listed(listed), [new GameCharacter("Old Entry", "Odin")], []);

        Assert.Equal([("Old Entry", "Odin"), ("Older Entry", null)], friends.Select(f => (f.Name, f.World)));
    }

    [Fact]
    public void KnowsTheirJobsFromTheSavedParties()
    {
        SavedParty[] parties =
        [
            new() { Name = "Static", Members = [Member("Luna Starfall", "Phoenix", "SGE", "WHM") with { Position = "H2" }, Member(null, null, "PLD")] },
            new() { Name = "Alts", Members = [Member("luna starfall", null, "WHM", "SCH"), Member("My Alt", "Odin", "DRK") with { You = true }] },
        ];

        var friends = HoldFriends.Of(Listed(), [new GameCharacter("Luna Starfall", "Phoenix"), new GameCharacter("Bram Ashford", "Lich")], parties);

        Assert.Equal(["Luna Starfall", "Bram Ashford"], friends.Select(f => f.Name));
        Assert.Equal(["SGE", "WHM", "SCH"], friends[0].Jobs);
        Assert.Equal(["Static", "Alts"], friends[0].Parties);
        Assert.Equal(["H2"], friends[0].Positions);
        Assert.Empty(friends[1].Jobs);
    }

    [Fact]
    public void PutsTheSavedPartiesFirstThenPfsearchThenTheGame()
    {
        var friends = HoldFriends.Of(
            Listed(new("Avis Nim", "Shiva", "1"), new("Zoe Arc", "Odin", "2")),
            [new GameCharacter("Ann Smith", "Odin"), new GameCharacter("Avis Nim", "Shiva"), new GameCharacter("Zoe Arc", "Odin")],
            [new SavedParty { Members = [Member("Zoe Arc", null, "WAR"), Member("Not A Friend", "Lich", "WAR")] }]);

        Assert.Equal(
            [
                ("Not A Friend", HoldFriendSource.Party),
                ("Zoe Arc", HoldFriendSource.Party),
                ("Avis Nim", HoldFriendSource.Listed),
                ("Ann Smith", HoldFriendSource.Game),
            ],
            friends.Select(f => (f.Name, f.Source)));
        Assert.Equal("Odin", friends[1].World);
    }

    [Fact]
    public void OffersASlotInOneClickToMembersWhoPlayItsJobsBestFitFirst()
    {
        SavedParty[] parties =
        [
            new()
            {
                Members =
                [
                    Member("Rather Healer", "Odin", "WHM", "WAR"),
                    Member("Rather Tank", "Odin", "WAR"),
                    Member("On Spot", "Odin", "WHM", "SGE", "DRK") with { Position = "OT" },
                    Member("No Tank", "Odin", "SGE"),
                    Member("Has Slot", "Odin", "WAR"),
                    Member("Has Applied", "Odin", "WAR"),
                    Member("In Party", "Odin", "WAR"),
                ],
            },
        ];
        var slot = new Slot { Position = 1, Label = "OT", AcceptedJobs = ["WAR", "DRK"] };
        var recruitment = new Recruitment
        {
            Slots = [new Slot { Position = 0, Occupant = new Occupant("Has Slot", "Odin", "WAR", Held: true) }, slot],
            Registrations = [new Registration { Status = RegistrationStatus.Pending, Character = new Character { Name = "Has Applied", World = "Odin" } }],
        };

        var picks = HoldFriends.QuickPicks(
            HoldFriends.Of(Listed(new ListedCharacter("Only Listed", "Odin", "1")), [], parties), recruitment, slot, slot.AcceptedJobs, [new PartyMember("In Party", "Odin", "WAR")]);

        Assert.Equal(["On Spot", "Rather Tank", "Rather Healer"], picks.Select(f => f.Name));
    }

    [Theory]
    [InlineData("", 2)]
    [InlineData("  STAR  pho ", 1)]
    [InlineData("lich", 1)]
    [InlineData("Luna Starfall@Phoenix", 1)]
    [InlineData("luna lich", 0)]
    public void SearchesNamesAndWorlds(string search, int found)
        => Assert.Equal(found, HoldFriends.Matching([Bram, Luna], search).Count);

    [Fact]
    public void KnowsTheirGroupsAndNoteAndFindsThemByGroup()
    {
        var lists = new CharacterLists
        {
            Friends = [new("Luna Starfall", "Phoenix", "1") { Note = "Heals.", Groups = [7, 3] }, new("Bram Ashford", "Lich", "2")],
            Groups = [new(3, "Learning raids"), new(7, "Static")],
        };

        var friends = HoldFriends.Of(lists, [], [new SavedParty { Members = [Member("luna starfall", null, "SGE")] }]);

        var luna = Assert.Single(HoldFriends.Matching(friends, "raids"));
        Assert.Equal(["Learning raids", "Static"], luna.Groups);
        Assert.Equal("Heals.", luna.Note);
        Assert.Empty(friends.Single(f => f.Name == "Bram Ashford").Groups);
    }

    [Fact]
    public void FindsTheOtherSlotAFriendHas()
    {
        var recruitment = new Recruitment
        {
            Slots =
            [
                new Slot { Position = 0, Accepted = new Registration { Character = new Character { Name = "Luna Starfall", World = "Phoenix" } } },
                new Slot { Position = 1, Occupant = new Occupant("Bram Ashford", "Lich", "BLM", Held: true) },
                new Slot { Position = 2, Occupant = new Occupant(null, null, "SGE", Held: true) },
                new Slot { Position = 3 },
            ],
        };

        Assert.Equal(0, HoldFriends.OtherSlotOf(Luna, recruitment, 3)?.Position);
        Assert.Equal(1, HoldFriends.OtherSlotOf(Bram, recruitment, 3)?.Position);
        Assert.Null(HoldFriends.OtherSlotOf(Bram, recruitment, 1));
        Assert.Null(HoldFriends.OtherSlotOf(new HoldFriend("Luna Starfall", "Odin", []), recruitment, 3));
    }

    [Fact]
    public void PickingFillsInTheNameWorldAndTheJobsTheSlotTakes()
    {
        var draft = new HoldDraft(["SCH", "SGE"]);

        draft.Pick(Luna);

        Assert.Equal(("Luna Starfall", "Phoenix"), (draft.Name, draft.World));
        Assert.Equal(["SGE"], draft.Jobs);
        Assert.Same(Luna, draft.Picked);
    }

    [Fact]
    public void PickingSomeoneWithoutKnownJobsTicksTheSlotsAgain()
    {
        var draft = new HoldDraft(["SCH", "SGE"]);
        draft.Pick(Luna);

        draft.Pick(Bram);

        Assert.Equal(["SCH", "SGE"], draft.Jobs);
    }

    [Fact]
    public void LeavesTheSlotsJobsWhenItTakesNoneOfTheirs()
    {
        var draft = new HoldDraft(["BLM", "PCT"]);

        draft.Pick(Luna);

        Assert.Equal(["BLM", "PCT"], draft.Jobs);
        Assert.Empty(draft.JobsFor(Luna));
    }

    [Fact]
    public void LeavesJobsTickedByHandAlone()
    {
        var draft = new HoldDraft(["SCH", "SGE"]);
        draft.Tick("SGE", false);

        draft.Pick(Luna);

        Assert.Equal(["SCH"], draft.Jobs);
    }

    [Fact]
    public void TicksTheirJobsWhenTheSavedPartiesLoadAfterThePick()
    {
        var draft = new HoldDraft(["SCH", "SGE"]);
        draft.Pick(Luna with { Jobs = [] });
        Assert.Equal(["SCH", "SGE"], draft.Jobs);

        draft.Update([Bram, Luna]);

        Assert.Equal(["SGE"], draft.Jobs);
    }

    [Fact]
    public void ForgetsThePickOnceAnotherNameIsTyped()
    {
        var draft = new HoldDraft(["SCH", "SGE"]);
        draft.Pick(Luna with { Jobs = [] });

        draft.Type("Someone Else");
        draft.Update([Luna]);

        Assert.Null(draft.Picked);
        Assert.Equal(["SCH", "SGE"], draft.Jobs);
    }

    [Theory]
    [InlineData("Someone Else", "Someone Else", "")]
    [InlineData(" Someone Else @ Odin ", "Someone Else", "Odin")]
    [InlineData("Someone Else@", "Someone Else", "")]
    public void TakesATypedNameWithOrWithoutItsWorld(string text, string name, string world)
    {
        var draft = new HoldDraft(["SCH", "SGE"]);
        draft.Pick(Luna);

        draft.Type(text);

        Assert.Equal((name, world), (draft.Name, draft.World));
        Assert.True(draft.IsTyped);
        Assert.Equal(["SCH", "SGE"], draft.Jobs);
    }

    [Fact]
    public void ClearingHoldsItForWhoeverPlaysTheJobs()
    {
        var draft = new HoldDraft(["SCH", "SGE"], new Occupant("Luna Starfall", null, "SGE", Held: true));
        Assert.True(draft.IsTyped);

        draft.Clear();

        Assert.Equal(("", ""), (draft.Name, draft.World));
        Assert.False(draft.IsTyped);
        Assert.True(draft.Changes);
        Assert.Equal(["SGE"], draft.Jobs);
    }

    [Fact]
    public void ChangingAHeldSlotStartsFromWhoItIsHeldFor()
    {
        var draft = new HoldDraft(["SCH", "SGE", "WHM"], new Occupant("Luna Starfall", "Phoenix", "SCH", Held: true));
        Assert.True(draft.IsFor(Luna));
        Assert.Equal(["SCH"], draft.Jobs);
        Assert.False(draft.Changes);

        draft.Pick(Luna);
        Assert.False(draft.Changes);

        draft.Pick(Bram);
        Assert.True(draft.Changes);
        Assert.Equal(["SCH", "SGE", "WHM"], draft.Jobs);
    }

    [Theory]
    [InlineData("Avis", null, "Avis Nim@Shiva", false)]
    [InlineData("Avis Nim", "Shiva", "Avis Nim", false)]
    [InlineData(null, null, "Avis Nim@Shiva", false)]
    [InlineData("Avis Nim", "Shiva", "Avis Nim@Odin", true)]
    [InlineData("Avis Nim", "Shiva", "Bram Ashford", true)]
    public void TypingSomeoneElsesNameTicksAllTheSlotsJobs(string? heldName, string? heldWorld, string typed, bool all)
    {
        var draft = new HoldDraft(["WHM", "AST"], new Occupant(heldName, heldWorld, "WHM", Held: true));

        draft.Type(typed);

        Assert.Equal(all ? ["WHM", "AST"] : ["WHM"], draft.Jobs);
    }

    private static CharacterLists Listed(params ListedCharacter[] friends) => new() { Friends = friends };

    private static SavedPartyMember Member(string? name, string? world, params string[] jobs) => new() { Name = name, World = world, Jobs = jobs };
}
