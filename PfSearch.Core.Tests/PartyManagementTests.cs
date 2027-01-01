using System.Net;
using PfSearch.Core.Api;
using PfSearch.Core.Model;
using PfSearch.Core.Parties;
using Xunit;

namespace PfSearch.Core.Tests;

/// <summary>The Saved parties window's editing of members, invite links, and its calls to pfsear.ch.</summary>
public class PartyManagementTests
{
    private static readonly PfSearchConnection Connection = new("https://example.com", "token");

    private const string PartyJson = """
        { "id": 7, "name": "Static", "role": "owner",
          "owner": { "id": 1, "character": { "id": 3, "name": "Tessa Ulmo", "world": "Twintania", "lodestoneId": "1" } },
          "members": [
            { "id": 11, "character": 3, "name": "Tessa Ulmo", "world": "Twintania", "jobs": ["SGE", "BRD"], "position": null, "you": true },
            { "id": 12, "character": null, "name": "Avis Nim", "world": "Shiva", "jobs": ["GNB", "WAR"], "position": "OT", "you": false }
          ],
          "access": [ { "user": { "id": 2, "character": null }, "role": "co-owner", "you": false } ] }
        """;

    [Fact]
    public void KeepsTheJobsInTheOrderTheyAreTicked()
    {
        var draft = PartyMemberDraft.New();
        draft.Toggle("sge");
        draft.Toggle("BRD");
        draft.Toggle("BLM");
        draft.Toggle("CRP");

        Assert.Equal(["SGE", "BRD", "BLM"], draft.Jobs);

        Assert.Equal(1, draft.OrderOf("sge"));
        Assert.Equal(3, draft.OrderOf("BLM"));
        Assert.Null(draft.OrderOf("WHM"));

        draft.Toggle("SGE");
        draft.Toggle("SGE");
        Assert.Equal(["BRD", "BLM", "SGE"], draft.Jobs);
        Assert.Equal(3, draft.OrderOf("SGE"));
    }

    [Fact]
    public void OffersThePositionsTheirJobsPlayAndDropsOneTheyNoLongerDo()
    {
        var draft = PartyMemberDraft.New();
        draft.Toggle("WHM");
        draft.Toggle("DRG");

        Assert.Equal(["H1", "H2", "M1", "M2", "R1", "R2"], draft.PositionsTaken);

        draft.Position = "H1";
        draft.Toggle("WHM");

        Assert.Null(draft.Position);
    }

    [Fact]
    public void SaysWhatPfSearchWouldNotTake()
    {
        var draft = PartyMemberDraft.New();
        Assert.Equal("Pick the jobs they play.", draft.Problem);

        draft.Toggle("PLD");
        draft.Position = "H1";
        Assert.Equal("H1 isn't for any of these jobs.", draft.Problem);

        draft.Position = "MT";
        draft.Name = new string('a', 191);
        Assert.Equal("A name has 190 characters at most.", draft.Problem);

        draft.Character = 3;
        Assert.Null(draft.Problem);
    }

    [Fact]
    public void SendsACharacterOrANameButNotBoth()
    {
        var member = new SavedPartyMember { Id = 11, Character = 3, Name = "Tessa Ulmo", World = "Twintania", Jobs = ["SGE", "BRD"], You = true };
        var draft = PartyMemberDraft.Of(member);

        Assert.Equal(11, draft.MemberId);
        var mine = draft.ToRequest();
        Assert.Equal((3, (string?)null, (string?)null, (string?)null), (mine.Character, mine.Name, mine.World, mine.Position));
        Assert.Equal(["SGE", "BRD"], mine.Jobs);

        draft.Character = null;
        draft.Name = "  Ann ";
        draft.World = " ";
        var request = draft.ToRequest();
        Assert.Equal("Ann", request.Name);
        Assert.Null(request.World);
        Assert.Null(request.Character);
    }

    [Theory]
    [InlineData("https://pfsearch.example/me/parties/join/0123456789abcdef0123456789abcdef0123456789abcdef", "0123456789abcdef0123456789abcdef0123456789abcdef")]
    [InlineData("  0123456789ABCDEF0123456789abcdef0123456789abcdef  ", "0123456789abcdef0123456789abcdef0123456789abcdef")]
    [InlineData("https://pfsearch.example/me/parties/join/0123456789abcdef0123456789abcdef0123456789abcdef/", "0123456789abcdef0123456789abcdef0123456789abcdef")]
    [InlineData("https://pfsearch.example/me/parties/join/0123456789abcdef", null)]
    [InlineData("https://pfsearch.example/recruitments/0123456789abcdef0123456789abcdef0123456789abcdef", null)]
    [InlineData("", null)]
    public void ReadsTheTokenOutOfAPastedLink(string pasted, string? token)
        => Assert.Equal(token, InviteLinks.TokenOf(pasted));

    [Fact]
    public void ReadsWhoHasAParty()
    {
        var party = System.Text.Json.JsonSerializer.Deserialize<SavedParty>(PartyJson, PfSearchJson.Options)!;

        Assert.True(party.CanEdit);
        Assert.True(party.IsOwner);
        Assert.False(party.IsFull);
        Assert.Equal(3, party.Members[0].Character);
        Assert.Equal("co-owner", party.Access.Single().Role);
        Assert.True(SavedPartyRoles.CanGrant(party.Role, party.Access[0].Role));
        Assert.False(SavedPartyRoles.CanGrant(SavedPartyRoles.CoOwner, SavedPartyRoles.CoOwner));
        Assert.False(SavedPartyRoles.CanGrant(SavedPartyRoles.Member, SavedPartyRoles.Member));
    }

    [Fact]
    public async Task SavesAMemberAndReadsThePartyBack()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.Created, PartyJson);
        var client = new PfSearchApiClient(handler, "PfSearch-Tests/1.0");

        var party = await client.AddPartyMemberAsync(Connection, 7, new PartyMemberRequest(null, "Avis Nim", "Shiva", ["GNB", "WAR"], "OT"), CancellationToken.None);

        Assert.Equal("Static", party.Name);
        Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
        Assert.Equal("https://example.com/api/plugin/parties/7/members", handler.Requests[0].RequestUri!.ToString());
        Assert.Equal("""{"character":null,"name":"Avis Nim","world":"Shiva","jobs":["GNB","WAR"],"position":"OT"}""", handler.Bodies[0].Body);
    }

    [Fact]
    public async Task MakesALinkThatLetsAnyoneInUntilItExpires()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.Created, """
            { "url": "https://example.com/me/parties/join/abc",
              "invite": { "id": 4, "role": "member", "expiresAt": "2026-12-26T10:00:00+00:00", "uses": 0, "maxUses": null, "createdBy": { "id": 1, "character": null } } }
            """);
        var client = new PfSearchApiClient(handler, "PfSearch-Tests/1.0");

        var made = await client.CreatePartyInviteAsync(Connection, 7, new PartyInviteRequest("member", "7 days", null), CancellationToken.None);

        Assert.Equal("https://example.com/me/parties/join/abc", made.Url);
        Assert.Null(made.Invite.MaxUses);
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 10, 0, 0, TimeSpan.Zero), made.Invite.ExpiresAt);
        Assert.Equal("""{"role":"member","expires":"7 days","uses":null}""", handler.Bodies[0].Body);
    }

    [Fact]
    public async Task DeletesWithoutABodyAndSaysWhyNot()
    {
        var handler = new StubHandler()
            .Respond(HttpStatusCode.NoContent)
            .Respond(HttpStatusCode.Forbidden, """{"error":"Only its owner deletes it."}""");
        var client = new PfSearchApiClient(handler, "PfSearch-Tests/1.0");

        await client.DeletePartyAsync(Connection, 7, CancellationToken.None);
        var refused = await Assert.ThrowsAsync<PfSearchApiException>(() => client.DeletePartyAsync(Connection, 8, CancellationToken.None));

        Assert.Equal("https://example.com/api/plugin/parties/7/delete", handler.Requests[0].RequestUri!.ToString());
        Assert.Equal("Only its owner deletes it.", refused.Message);
    }
}
