using System.Net;
using PfSearch.Core.Api;
using PfSearch.Core.Importing;
using PfSearch.Core.Model;
using Xunit;

namespace PfSearch.Core.Tests;

/// <summary>Picking friends and blacklisted players from the game to import, and the calls to pfsear.ch for it.</summary>
public class ListImportTests
{
    private static readonly PfSearchConnection Connection = new("https://example.com", "token");

    private static readonly GameCharacter Avis = new("Avis Nim", "Shiva");
    private static readonly GameCharacter Erahn = new("Erahn Vae", "Odin");
    private static readonly GameCharacter Zoe = new("Zoe Arc", "Odin");

    [Fact]
    public void MarksWhoIsOnTheListsAlreadyByNameAndWorld()
    {
        var checklist = Checklist(
            [Zoe, Erahn, Avis, new GameCharacter("Avis Nim", "Odin"), new GameCharacter("My Alt", "Odin"), new GameCharacter("Old Entry", "Odin")],
            new CharacterLists
            {
                Friends = [new ListedCharacter("avis nim", "Shiva", "1"), new ListedCharacter("Old Entry", null, "2")],
                Blacklist = [new ListedCharacter("Erahn Vae", "Odin", "3")],
            },
            own: [new GameCharacter("My Alt", "Odin")]);

        Assert.Equal(
            [
                ("Avis Nim", "Odin", ImportStanding.New),
                ("Avis Nim", "Shiva", ImportStanding.Friend),
                ("Erahn Vae", "Odin", ImportStanding.Blacklisted),
                ("My Alt", "Odin", ImportStanding.Own),
                ("Old Entry", "Odin", ImportStanding.Friend),
                ("Zoe Arc", "Odin", ImportStanding.New),
            ],
            checklist.Rows.Select(r => (r.Character.Name, r.Character.World, r.Standing)));
    }

    [Fact]
    public void SelectsAllThatCanBeImportedAndKeepsThemTickedAcrossUpdates()
    {
        var lists = new CharacterLists { Blacklist = [new ListedCharacter("Erahn Vae", "Odin", "3")] };
        var checklist = Checklist([Avis, Erahn, Zoe], lists);

        checklist.Tick(checklist.Rows, true);
        Assert.Equal([Avis, Zoe], checklist.Ticked);

        checklist.Update([Avis, Erahn, Zoe], lists with { Friends = [new ListedCharacter("Avis Nim", "Shiva", "1")] }, [], null);
        Assert.Equal([Zoe], checklist.Ticked);

        checklist.Tick(checklist.Rows, false);
        Assert.Empty(checklist.Ticked);
    }

    [Fact]
    public void OffersSomeoneAgainOnceTheyAreTakenOffTheirList()
    {
        var blacklisted = new ListedCharacter("Erahn Vae", "Odin", "3");
        var lists = new CharacterLists { Friends = [new ListedCharacter("Avis Nim", "Shiva", "1")], Blacklist = [blacklisted] };
        var checklist = Checklist([Avis, Erahn, Zoe], lists);
        Assert.Equal(["1", "3", null], checklist.Rows.Select(r => r.Listed?.LodestoneId));

        checklist.Update([Avis, Erahn, Zoe], lists.Without(blacklisted), [], null);

        Assert.Equal([ImportStanding.Friend, ImportStanding.New, ImportStanding.New], checklist.Rows.Select(r => r.Standing));
        Assert.True(checklist.Rows[1].CanTick);
    }

    [Fact]
    public void SearchesNamesAndWorldsAndHidesThoseListed()
    {
        var checklist = Checklist([Avis, Erahn, Zoe], new CharacterLists { Friends = [new ListedCharacter("Erahn Vae", "Odin", "3")] });

        Assert.Equal([Erahn, Zoe], checklist.Shown("odin", false).Select(r => r.Character));
        Assert.Equal([Erahn], checklist.Shown(" vae  ODIN ", false).Select(r => r.Character));
        Assert.Equal([Zoe], checklist.Shown("odin", true).Select(r => r.Character));
        Assert.Empty(checklist.Shown("nobody", false));
    }

    [Fact]
    public void FollowsARunningImport()
    {
        var checklist = Checklist([Avis, Erahn, Zoe], new CharacterLists(), import: Import(true, ("Avis Nim", "Shiva", "added"), ("Erahn Vae", "Odin", null)));

        Assert.Equal([ImportStanding.Friend, ImportStanding.Waiting, ImportStanding.New], checklist.Rows.Select(r => r.Standing));
    }

    [Fact]
    public void KeepsFriendsOffTheBlacklistsImport()
    {
        var lists = new CharacterLists { Friends = [new ListedCharacter("Avis Nim", "Shiva", "1")], Blacklist = [new ListedCharacter("Erahn Vae", "Odin", "3")] };
        var checklist = Checklist([Avis, Erahn, Zoe], lists, import: Import(true, ("Zoe Arc", "Odin", "added")), list: CharacterList.Blacklist);

        Assert.Equal([ImportStanding.Friend, ImportStanding.Blacklisted, ImportStanding.Blacklisted], checklist.Rows.Select(r => r.Standing));
        Assert.All(checklist.Rows, r => Assert.False(r.CanTick));
    }

    [Theory]
    [InlineData("Avis Nim", true)]
    [InlineData("avis nim \ue05d Shiva", true)]
    [InlineData("♣Avis Nim", true)]
    [InlineData("▲Avis Nimander", false)]
    [InlineData("Avis Nimander", false)]
    [InlineData("A. Nim", false)]
    public void FindsANameInARowOfTheGamesList(string text, bool found)
        => Assert.Equal(found, RowName.IsIn(["Lv. 100", text], "Avis Nim"));

    [Fact]
    public void OffersAgainWhoCouldNotBeMatchedOrWasTakenOffTheListSince()
    {
        var checklist = Checklist(
            [Avis, Erahn, Zoe],
            new CharacterLists(),
            import: Import(false, ("Avis Nim", "Shiva", "added"), ("Erahn Vae", "Odin", "not-found"), ("Zoe Arc", "Odin", "failed")));

        Assert.Equal([ImportStanding.New, ImportStanding.NotFound, ImportStanding.Failed], checklist.Rows.Select(r => r.Standing));
        Assert.All(checklist.Rows, r => Assert.True(r.CanTick));
    }

    [Fact]
    public void SumsUpWhatAnImportDid()
    {
        var import = Import(
            false,
            ("Avis Nim", "Shiva", "added"),
            ("Zoe Arc", "Odin", "added"),
            ("Erahn Vae", "Odin", "blacklisted"),
            ("Gone Player", "Odin", "not-found"));

        Assert.Equal("2 added, 1 left on your blacklist, 1 not found on the Lodestone.", ImportSummary.Of(import, CharacterList.Friends));
        Assert.Equal("2 added, 1 already on your blacklist, 1 not found on the Lodestone.", ImportSummary.Of(import, CharacterList.Blacklist));
        Assert.Equal(["Gone Player"], ImportSummary.Unmatched(import).Select(e => e.Name));
    }

    [Fact]
    public async Task SendsOnlyTheNamesAndWorldsAndReadsTheImportBack()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.Accepted, """
            { "running": true, "startedAt": "2026-12-21T12:00:00+00:00", "finishedAt": null, "done": 0, "total": 1,
              "entries": [ { "name": "Avis Nim", "world": "Shiva", "outcome": null } ] }
            """);
        var client = new PfSearchApiClient(handler, "PfSearch-Tests/1.0");

        var import = await client.ImportCharactersAsync(Connection, CharacterList.Friends, [Avis], CancellationToken.None);

        Assert.True(import.Running);
        Assert.Equal((0, 1), (import.Done, import.Total));
        Assert.Null(Assert.Single(import.Entries).Outcome);
        Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
        Assert.Equal("https://example.com/api/plugin/character-lists/friends/import", handler.Requests[0].RequestUri!.ToString());
        Assert.Equal("""{"characters":[{"name":"Avis Nim","world":"Shiva"}]}""", handler.Bodies[0].Body);
    }

    [Fact]
    public async Task ImportsTheBlacklistIntoTheBlacklist()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.Accepted, """{ "running": true, "startedAt": "2026-12-21T12:00:00+00:00", "done": 0, "total": 1, "entries": [] }""");
        var client = new PfSearchApiClient(handler, "PfSearch-Tests/1.0");

        await client.ImportCharactersAsync(Connection, CharacterList.Blacklist, [Erahn], CancellationToken.None);

        Assert.Equal("https://example.com/api/plugin/character-lists/blacklist/import", handler.Requests[0].RequestUri!.ToString());
    }

    [Fact]
    public async Task TakesACharacterOffByTheirLodestoneId()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.NoContent);
        var client = new PfSearchApiClient(handler, "PfSearch-Tests/1.0");

        await client.RemoveListedCharacterAsync(Connection, new ListedCharacter("Avis Nim", "Shiva", "1001"), CancellationToken.None);

        Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
        Assert.Equal("https://example.com/api/plugin/character-lists/characters/1001/remove", handler.Requests[0].RequestUri!.ToString());
    }

    [Fact]
    public async Task ReadsTheListsAndThatThereWasNoImport()
    {
        var handler = new StubHandler()
            .Respond(HttpStatusCode.OK, """{ "friends": [ { "name": "Avis Nim", "world": null, "lodestoneId": "1" } ], "blacklist": [] }""")
            .Respond(HttpStatusCode.NoContent);
        var client = new PfSearchApiClient(handler, "PfSearch-Tests/1.0");

        var lists = await client.GetCharacterListsAsync(Connection, CancellationToken.None);

        Assert.Equal(new ListedCharacter("Avis Nim", null, "1"), Assert.Single(lists.Friends));
        Assert.Null(await client.GetListImportAsync(Connection, CharacterList.Friends, CancellationToken.None));
    }

    [Fact]
    public async Task ReadsNotesAndGroups()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, """
            { "friends": [ { "name": "Avis Nim", "world": "Shiva", "lodestoneId": "1", "note": "Main tank.\nNot on Fridays.", "groups": [3, 5] },
                           { "name": "Zoe Arc", "world": "Odin", "lodestoneId": "2", "note": null, "groups": [3] } ],
              "blacklist": [ { "name": "Erahn Vae", "world": "Odin", "lodestoneId": "3", "note": "Left early.", "groups": [] } ],
              "groups": [ { "id": 5, "name": "Raids", "note": null }, { "id": 3, "name": "Static", "note": "Tuesdays." }, { "id": 9, "name": "Unused", "note": null } ] }
            """);
        var client = new PfSearchApiClient(handler, "PfSearch-Tests/1.0");

        var lists = await client.GetCharacterListsAsync(Connection, CancellationToken.None);

        Assert.Equal("Main tank.\nNot on Fridays.", lists.Find(Avis)!.Note);
        Assert.Equal(["Raids", "Static"], lists.GroupNamesOf(lists.Friends[0]));
        Assert.Equal("Left early.", lists.Find(Erahn)!.Note);
        Assert.Equal(new FriendGroup(3, "Static", "Tuesdays."), lists.Groups[1]);
        Assert.Equal(["Avis Nim", "Zoe Arc"], lists.MembersOf(lists.Groups[1]).Select(f => f.Name));
        Assert.Equal(["Zoe Arc"], lists.MembersOf(lists.Groups[1], "odin").Select(f => f.Name));
        Assert.Empty(lists.MembersOf(lists.Groups[2]));
    }

    [Fact]
    public void KeepsTheGroupsWhenSomeoneIsTakenOff()
    {
        var avis = new ListedCharacter("Avis Nim", "Shiva", "1") { Groups = [3] };
        var lists = new CharacterLists { Friends = [avis], Groups = [new FriendGroup(3, "Static")] }.Without(avis);

        Assert.Empty(lists.Friends);
        Assert.Equal("Static", Assert.Single(lists.Groups).Name);
    }

    [Fact]
    public async Task SaysWhenTheServerDoesNotHaveItYetOrIsImportingAlready()
    {
        var handler = new StubHandler()
            .Respond(HttpStatusCode.NotFound, """{"error":"Not Found"}""")
            .Respond(HttpStatusCode.Conflict, """{"error":"Your friend list is being imported already. Wait for that to finish."}""");
        var client = new PfSearchApiClient(handler, "PfSearch-Tests/1.0");

        var unsupported = await Assert.ThrowsAsync<PfSearchApiException>(() => client.GetCharacterListsAsync(Connection, CancellationToken.None));
        var running = await Assert.ThrowsAsync<PfSearchApiException>(() => client.ImportCharactersAsync(Connection, CharacterList.Friends, [Avis], CancellationToken.None));

        Assert.Equal(PfSearchErrorKind.Unsupported, unsupported.Kind);
        Assert.Equal(PfSearchErrorKind.Conflict, running.Kind);
        Assert.Contains("being imported already", running.Message);
    }

    private static ImportChecklist Checklist(IReadOnlyList<GameCharacter> friends, CharacterLists lists, IReadOnlyList<GameCharacter>? own = null, ListImport? import = null, CharacterList list = CharacterList.Friends)
    {
        var checklist = new ImportChecklist(list);
        checklist.Update(friends, lists, own ?? [], import);
        return checklist;
    }

    private static ListImport Import(bool running, params (string Name, string World, string? Outcome)[] entries)
        => new() { Running = running, Total = entries.Length, Entries = entries.Select(e => new ListImportEntry(e.Name, e.World, e.Outcome)).ToList() };
}
