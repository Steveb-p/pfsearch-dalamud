using PfSearch.Core.Importing;
using PfSearch.Core.Model;
using Xunit;

namespace PfSearch.Core.Tests;

/// <summary>Adding friends, and taking them off, one at a time from the game's Friend List.</summary>
public class FriendListEditsTests
{
    private const string Refused = "Your friend list is being imported already.";

    private static readonly GameCharacter Avis = new("Avis Nim", "Shiva");
    private static readonly GameCharacter Zoe = new("Zoe Arc", "Odin");

    private readonly FriendListEdits edits = new();

    [Fact]
    public void SendsThoseAddedMeanwhileTogetherInTheNextImport()
    {
        Assert.True(this.edits.Add(Avis));
        Assert.False(this.edits.Add(Avis));
        Assert.Equal([Avis], this.edits.TakeNext());

        var bram = new GameCharacter("Bram Ashford", "Lich");
        this.edits.Add(Zoe);
        this.edits.Add(bram);
        Assert.False(this.edits.Add(Avis));
        Assert.Empty(this.edits.TakeNext());

        Assert.Equal([new FriendAdded(Avis, null)], this.edits.Settle(Import(false, (Avis, "added")), null, null));
        Assert.Equal([Zoe, bram], this.edits.TakeNext());
    }

    [Fact]
    public void SettlesEachAsTheImportGetsToThem()
    {
        this.Send(Avis, Zoe);
        var import = Import(true, (Avis, "added"), (Zoe, null));

        Assert.Equal([new FriendAdded(Avis, null)], this.edits.Settle(import, null, null));
        Assert.True(this.edits.IsPending);
        Assert.Equal(FriendMarkKind.Listed, this.edits.MarkOf(Avis, new CharacterLists(), import)?.Kind);
        Assert.Equal(FriendMarkKind.Waiting, this.edits.MarkOf(Zoe, new CharacterLists(), import)?.Kind);

        Assert.Equal([Zoe], this.edits.Settle(Import(false, (Avis, "added"), (Zoe, "friend")), null, null).Select(a => a.Character));
        Assert.False(this.edits.IsPending);
    }

    [Theory]
    [InlineData(Refused)]
    [InlineData(null)]
    public void WaitsForAnImportStartedElsewhere(string? startError)
    {
        this.Send(Avis);

        Assert.Empty(this.edits.Settle(Import(true, (Zoe, null)), startError, null));
        Assert.Equal(FriendMarkKind.Waiting, this.edits.MarkOf(Avis, null, null)?.Kind);
        Assert.Equal([Avis], this.edits.TakeNext());
    }

    [Fact]
    public void SaysWhyTheImportCouldNotStartRatherThanWhatAnEarlierOneFound()
    {
        this.Send(Avis);

        Assert.Equal([new FriendAdded(Avis, "No connection.")], this.edits.Settle(Import(false, (Avis, "added")), "No connection.", null));
        Assert.Equal(new FriendMark(FriendMarkKind.Problem, "No connection."), this.edits.MarkOf(Avis, null, null));
    }

    [Theory]
    [InlineData("blacklisted", "blacklist")]
    [InlineData("own", "your own")]
    [InlineData("not-found", "none, or several")]
    [InlineData("failed", "didn't answer")]
    [InlineData(null, "didn't answer")]
    public void KeepsAProblemMarkedUntilTheyAreAddedAgain(string? outcome, string problem)
    {
        this.Send(Avis);

        Assert.Contains(problem, Assert.Single(this.edits.Settle(Import(false, (Avis, outcome)), null, null)).Problem);
        Assert.Equal(FriendMarkKind.Problem, this.edits.MarkOf(Avis, null, null)?.Kind);

        Assert.True(this.edits.Add(Avis));
        Assert.Equal(FriendMarkKind.Waiting, this.edits.MarkOf(Avis, null, null)?.Kind);
    }

    [Fact]
    public void GoesByTheListWhenAnotherImportReplacedTheirs()
    {
        this.Send(Avis);
        var lists = new CharacterLists { Friends = [new ListedCharacter("Avis Nim", "Shiva", "1")] };

        Assert.Equal([new FriendAdded(Avis, null)], this.edits.Settle(Import(false, (Zoe, "added")), null, lists));
    }

    [Fact]
    public void MarksNobodyForAnImportThatIsDone()
    {
        Assert.Null(this.edits.MarkOf(Avis, new CharacterLists(), Import(false, (Avis, "added"))));
    }

    [Fact]
    public void TakesFriendsOffInTheOrderAskedFor()
    {
        var lists = new CharacterLists { Friends = [new ListedCharacter("Avis Nim", "Shiva", "1"), new ListedCharacter("Zoe Arc", "Odin", "2")] };
        this.edits.Remove(Avis);
        this.edits.Remove(Zoe);
        this.edits.Remove(Avis);

        Assert.Equal(Avis, this.edits.NextRemoval);
        Assert.Equal(FriendMarkKind.Removing, this.edits.MarkOf(Zoe, lists, null)?.Kind);

        this.edits.FinishRemoval(Avis);
        Assert.Equal(Zoe, this.edits.NextRemoval);
        Assert.Null(this.edits.MarkOf(Avis, lists.Without(lists.Friends[0]), null));

        this.edits.FinishRemoval(Zoe);
        Assert.False(this.edits.IsPending);
        Assert.Equal(FriendMarkKind.Listed, this.edits.MarkOf(Zoe, lists, null)?.Kind);
    }

    [Fact]
    public void ForgetsEveryoneForAnotherAccount()
    {
        this.Send(Avis);
        this.edits.Add(Zoe);
        this.edits.Remove(new GameCharacter("Bram Ashford", "Lich"));

        this.edits.Clear();

        Assert.False(this.edits.IsPending);
        Assert.Null(this.edits.MarkOf(Avis, null, null));
    }

    private void Send(params GameCharacter[] characters)
    {
        foreach (var character in characters)
        {
            this.edits.Add(character);
        }

        this.edits.TakeNext();
    }

    private static ListImport Import(bool running, params (GameCharacter Character, string? Outcome)[] entries)
        => new() { Running = running, Total = entries.Length, Entries = entries.Select(e => new ListImportEntry(e.Character.Name, e.Character.World, e.Outcome)).ToList() };
}
