using System.Net;
using System.Text.Json;
using PfSearch.Core.Api;
using PfSearch.Core.Model;

namespace PfSearch.Core.Tests;

/// <summary>Who sees a recruitment, and what's made of a server that doesn't know about it.</summary>
public class AudienceTests
{
    private static readonly PfSearchConnection Connection = new("https://pfsearch.example.com", "secret-token");
    private static readonly ShareableCharacter Ann = new("Ann Smith", "Odin", "1001");
    private static readonly ShareableCharacter Bob = new("Bob Stone", "Odin", "1002");
    private static readonly ShareableCharacter Cid = new("Cid Garlond", "Lich", "1003");

    private static PfSearchApiClient Client(StubHandler handler) => new(handler, "PfSearch-Tests/1.0");

    private static JsonElement Body(StubHandler handler) => JsonDocument.Parse(handler.Bodies[0].Body!).RootElement;

    private static Audience SharedWith(bool link, params ShareableCharacter[] characters) => new() { Private = true, OpenToLink = link, SharedWith = characters };

    [Fact]
    public void DescribesWhoSeesIt()
    {
        Assert.Equal("everyone", Audience.Everyone.Describe());
        Assert.Equal("nobody else yet", SharedWith(false).Describe());
        Assert.Equal("anyone with the link", SharedWith(true).Describe());
        Assert.Equal("1 character", SharedWith(false, Ann).Describe());
        Assert.Equal("2 characters or with the link", SharedWith(true, Ann, Bob).Describe());
    }

    [Fact]
    public async Task ARecruitmentFromAServerThatDoesntSayHasNoAudience()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, ApiClientTests.OtherRecruitmentJson, TestData.OtherETag(2));

        var recruitment = (await Client(handler).GetRecruitmentAsync(Connection, null, null, CancellationToken.None)).Fresh!.Recruitment;

        Assert.Null(recruitment.Audience); // not "everyone": it may well be private
    }

    [Fact]
    public async Task ChangingItSendsTheCharactersById()
    {
        var json = """{ "id": "9f1c2a4e-6b7d-4e1f-8a3c-2d5e7f9a1b3c", "audience": { "private": true, "openToLink": true, "sharedWith": [ { "name": "Ann Smith", "world": "Odin", "lodestoneId": "1001" } ] } }""";
        var handler = new StubHandler().Respond(HttpStatusCode.OK, json, TestData.ETag(18));

        var result = await Client(handler).SetAudienceAsync(Connection, TestData.RecruitmentId, SharedWith(true, Ann).ToRequest(), CancellationToken.None);

        Assert.Equal("https://pfsearch.example.com/api/plugin/recruitment/audience?recruitment=" + TestData.RecruitmentId, handler.Requests[0].RequestUri!.ToString());
        Assert.Equal("""{"private":true,"openToLink":true,"sharedWith":["1001"]}""", handler.Bodies[0].Body);
        var audience = result.Fresh!.Recruitment.Audience!;
        Assert.True(audience is { Private: true, OpenToLink: true });
        Assert.Equal(Ann, Assert.Single(audience.SharedWith));
    }

    [Fact]
    public async Task AServerWithoutItIsUnsupported()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.NotFound, """{ "error": "No route found" }""").Respond(HttpStatusCode.NotFound, """{ "error": "No route found" }""");
        var client = Client(handler);

        var changing = await Assert.ThrowsAsync<PfSearchApiException>(() => client.SetAudienceAsync(Connection, TestData.RecruitmentId, Audience.Everyone.ToRequest(), CancellationToken.None));
        var searching = await Assert.ThrowsAsync<PfSearchApiException>(() => client.GetShareableCharactersAsync(Connection, "", CancellationToken.None));

        Assert.Equal(PfSearchErrorKind.Unsupported, changing.Kind);
        Assert.Equal(PfSearchErrorKind.Unsupported, searching.Kind);
    }

    [Fact]
    public async Task FindsCharactersByName()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, """{ "characters": [ { "name": "Ann Smith", "world": "Odin", "lodestoneId": "1001" } ] }""");

        var found = await Client(handler).GetShareableCharactersAsync(Connection, "ann & co", CancellationToken.None);

        Assert.Equal("https://pfsearch.example.com/api/plugin/shareable-characters?query=ann%20%26%20co", handler.Requests[0].RequestUri!.AbsoluteUri);
        Assert.Equal([Ann], found.Characters);
    }

    [Theory]
    [InlineData("""{ "characters": [] }""", false, false)] // a server from before the versions
    [InlineData("""{ "characters": [], "apiVersion": 1, "oldestApiVersion": 0 }""", true, false)]
    [InlineData("""{ "characters": [], "apiVersion": 9, "oldestApiVersion": 1 }""", true, false)]
    [InlineData("""{ "characters": [], "apiVersion": 9, "oldestApiVersion": 9 }""", true, true)]
    public async Task TellsServersAndPluginsOfDifferentAgesApart(string json, bool supportsAudience, bool needsNewerPlugin)
    {
        var me = await Client(new StubHandler().Respond(HttpStatusCode.OK, json)).GetMeAsync(Connection, CancellationToken.None);

        Assert.Equal(supportsAudience, me.Supports(ApiVersions.Audience));
        Assert.Equal(needsNewerPlugin, me.NeedsNewerPlugin());
    }

    [Fact]
    public void NothingIsSupportedBeforeTheServerSaid()
    {
        Me? me = null;

        Assert.False(me.Supports(ApiVersions.Audience));
        Assert.False(me.NeedsNewerPlugin());
    }

    [Fact]
    public void ADraftKeepsWhoWasUntickedInTheListAndOutOfTheAudience()
    {
        var draft = new AudienceDraft(SharedWith(false, Ann, Bob));
        Assert.False(draft.Changed);

        draft.Toggle(Ann);
        draft.Toggle(Cid);

        Assert.True(draft.Changed);
        Assert.Equal([Ann, Bob, Cid], draft.Rows(searching: false, [Bob]));
        Assert.Equal([Cid], draft.Rows(searching: true, [Cid]));
        Assert.Equal([Bob, Cid], draft.ToAudience().SharedWith);

        draft.Toggle(Ann);
        draft.Toggle(Cid);
        Assert.False(draft.Changed);
    }

    [Fact]
    public void MakingItPublicDropsWhoItWasSharedWith()
    {
        var draft = new AudienceDraft(SharedWith(true, Ann)) { Private = false };

        Assert.True(draft.Changed);
        Assert.Equal(Audience.Everyone, draft.ToAudience());
        Assert.Equal("""{"private":false,"openToLink":false,"sharedWith":[]}""", JsonSerializer.Serialize(draft.ToAudience().ToRequest(), PfSearchJson.Options));
    }
}
