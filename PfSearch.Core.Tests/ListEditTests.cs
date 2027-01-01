using System.Net;
using PfSearch.Core.Api;
using PfSearch.Core.Model;
using Xunit;

namespace PfSearch.Core.Tests;

/// <summary>Changing the player's private notes and friend groups on pfsear.ch, and the known lists with them.</summary>
public class ListEditTests
{
    private const string Api = "https://example.com/api/plugin/character-lists";
    private const string AvisInStatic = """{ "name": "Avis Nim", "world": "Shiva", "lodestoneId": "1", "note": null, "groups": [3] }""";

    private static readonly PfSearchConnection Connection = new("https://example.com", "token");

    private static readonly FriendGroup Raids = new(5, "Raids");
    private static readonly FriendGroup Static = new(3, "Static", "Tuesdays.");
    private static readonly ListedCharacter Avis = new("Avis Nim", "Shiva", "1");
    private static readonly ListedCharacter Zoe = new("Zoe Arc", "Odin", "2") { Note = "Healer.", Groups = [3, 5] };
    private static readonly ListedCharacter Erahn = new("Erahn Vae", "Odin", "3");

    private static readonly CharacterLists Lists = new() { Friends = [Avis, Zoe], Blacklist = [Erahn], Groups = [Raids, Static] };

    [Theory]
    [InlineData("Left early.\nTwice.", """{"note":"Left early.\nTwice."}""", "\"Left early.\\nTwice.\"")]
    [InlineData("", """{"note":""}""", "null")]
    public async Task WritesOrClearsANoteOnEitherList(string note, string sent, string answered)
    {
        var (lists, handler) = await Apply(new WriteNote(Erahn, note), $$"""{ "name": "Erahn Vae", "world": "Odin", "lodestoneId": "3", "note": {{answered}}, "groups": [] }""");

        AssertCalled(handler, "/characters/3/note", sent);
        Assert.Equal(note.Length == 0 ? null : note, Assert.Single(lists.Blacklist).Note);
        Assert.Equal(["Avis Nim", "Zoe Arc"], lists.Friends.Select(f => f.Name));
    }

    [Fact]
    public async Task MakesAGroupInItsPlaceByName()
    {
        var (lists, handler) = await Apply(new MakeGroup("savage", ""), """{ "id": 9, "name": "savage", "note": null }""");

        AssertCalled(handler, "/groups", """{"name":"savage","note":""}""");
        Assert.Equal(["Raids", "savage", "Static"], lists.Groups.Select(g => g.Name));
    }

    [Fact]
    public async Task MakesAGroupWithAFriendInIt()
    {
        var handler = new StubHandler()
            .Respond(HttpStatusCode.Created, """{ "id": 9, "name": "Savage", "note": null }""")
            .Respond(HttpStatusCode.OK, """{ "name": "Avis Nim", "world": "Shiva", "lodestoneId": "1", "note": null, "groups": [9] }""");

        var result = await Client(handler).ApplyAsync(Connection, new MakeGroup("Savage", "", Avis), CancellationToken.None);

        Assert.Equal($"{Api}/groups/9/members/1", handler.Requests[1].RequestUri!.ToString());
        Assert.Equal(["Savage"], result.ApplyTo(Lists).GroupNamesOf(result.ApplyTo(Lists).Friends[0]));
    }

    [Fact]
    public async Task RenamesAGroupAndSendsItsNoteWithIt()
    {
        var (lists, handler) = await Apply(new ChangeGroup(Static, "Old static", "Tuesdays."), """{ "id": 3, "name": "Old static", "note": "Tuesdays." }""");

        AssertCalled(handler, "/groups/3", """{"name":"Old static","note":"Tuesdays."}""");
        Assert.Equal(["Old static", "Raids"], lists.Groups.Select(g => g.Name));
        Assert.Equal(["Old static", "Raids"], lists.GroupNamesOf(lists.Friends[1]));
    }

    [Fact]
    public async Task DeletesAGroupAndKeepsItsMembers()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.NoContent);

        var lists = (await Client(handler).ApplyAsync(Connection, new DeleteGroup(Static), CancellationToken.None)).ApplyTo(Lists);

        AssertCalled(handler, "/groups/3/delete", null);
        Assert.Equal(["Raids"], lists.Groups.Select(g => g.Name));
        Assert.Equal(["Avis Nim", "Zoe Arc"], lists.Friends.Select(f => f.Name));
        Assert.Equal([5], lists.Friends[1].Groups);
    }

    [Theory]
    [InlineData(true, "/groups/3/members/1")]
    [InlineData(false, "/groups/3/members/1/remove")]
    public async Task PutsAFriendInAGroupOrTakesThemOut(bool member, string path)
    {
        var (lists, handler) = await Apply(new SetMembership(Static, Avis, member), member ? AvisInStatic : AvisInStatic.Replace("[3]", "[]"));

        AssertCalled(handler, path, null);
        Assert.Equal(member ? ["Avis Nim", "Zoe Arc"] : ["Zoe Arc"], lists.MembersOf(Static).Select(f => f.Name));
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "You have a group with that name already.", PfSearchErrorKind.Conflict)]
    [InlineData(HttpStatusCode.NotFound, "No such group.", PfSearchErrorKind.NotFound)]
    public async Task SaysWhyItWasRefused(HttpStatusCode status, string error, PfSearchErrorKind kind)
    {
        var handler = new StubHandler().Respond(status, $$"""{"error":"{{error}}"}""");

        var refused = await Assert.ThrowsAsync<PfSearchApiException>(() => Client(handler).ApplyAsync(Connection, new ChangeGroup(Static, "Raids", ""), CancellationToken.None));

        Assert.Equal((kind, error), (refused.Kind, refused.Message));
    }

    [Fact]
    public void ShowsMembershipsAsTheLastClickLeavesThem()
    {
        ListEdit[] pending = [new SetMembership(Static, Avis, true), new SetMembership(Static, Zoe, false), new SetMembership(Static, Avis, false), new SetMembership(Raids, Avis, true)];

        Assert.False(ListEdit.WillBeIn(Avis, Static, pending));
        Assert.True(ListEdit.WillBeIn(Avis, Static, pending[..2]));
        Assert.True(ListEdit.WillBeIn(Avis, Raids, pending));
        Assert.False(ListEdit.WillBeIn(Zoe, Static, pending));
        Assert.True(ListEdit.WillBeIn(Zoe, Raids, pending));
    }

    [Theory]
    [InlineData(1000, false, "1000 of 1000 characters")]
    [InlineData(1001, true, "1001 of 1000 characters")]
    [InlineData(900, false, null)]
    public void CountsANoteAsTheWebsiteDoes(int length, bool tooLong, string? count)
    {
        // An emoji is two chars here and one character there; the blanks around the note are cut off.
        var note = $"  {string.Concat(Enumerable.Repeat("🐱", length))}\n";

        Assert.Equal(tooLong, NoteText.IsTooLong(note));
        Assert.Equal(count, NoteText.Count(note));
    }

    [Fact]
    public void ChecksAGroupsNameBeforeItIsSent()
    {
        Assert.Contains("already", NoteText.GroupNameProblem(" STATIC ", Lists));
        Assert.Null(NoteText.GroupNameProblem("STATIC", Lists, Static));
        Assert.Contains("already", NoteText.GroupNameProblem("raids", Lists, Static));
        Assert.Contains("40", NoteText.GroupNameProblem(new string('a', 41), Lists));
        Assert.Null(NoteText.GroupNameProblem(new string('a', 40), Lists));
    }

    [Fact]
    public void KeepsLineBreaksOnlyInsideANote()
        => Assert.Equal("One\nTwo", NoteText.Clean("\r\nOne\r\nTwo \n"));

    [Fact]
    public void KnowsWhenThereCanBeNoMoreGroups()
    {
        var groups = Enumerable.Range(1, 20).Select(i => new FriendGroup(i, $"Group {i}")).ToList();

        Assert.True((Lists with { Groups = groups }).GroupsFull);
        Assert.False((Lists with { Groups = groups[1..] }).GroupsFull);
    }

    private static PfSearchApiClient Client(StubHandler handler) => new(handler, "PfSearch-Tests/1.0");

    private static async Task<(CharacterLists Lists, StubHandler Handler)> Apply(ListEdit edit, string answer)
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, answer);
        var result = await Client(handler).ApplyAsync(Connection, edit, CancellationToken.None);
        return (result.ApplyTo(Lists), handler);
    }

    private static void AssertCalled(StubHandler handler, string path, string? body)
    {
        var request = Assert.Single(handler.Requests);
        Assert.Equal((HttpMethod.Post, Api + path), (request.Method, request.RequestUri!.ToString()));
        Assert.Equal(body ?? "", handler.Bodies[0].Body ?? "");
    }
}
