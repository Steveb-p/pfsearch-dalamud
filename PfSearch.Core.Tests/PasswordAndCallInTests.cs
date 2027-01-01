using System.Net;
using System.Text.Json;
using PfSearch.Core.Api;
using PfSearch.Core.Model;
using PfSearch.Core.Reconciliation;
using static PfSearch.Core.Tests.TestData;

namespace PfSearch.Core.Tests;

/// <summary>docs/plugin-api.md: <c>password</c>, <c>calledInAt</c>, <c>inParty</c>, and the password and call-in endpoints.</summary>
public class PasswordAndCallInApiTests
{
    private static readonly PfSearchConnection Connection = new("https://pfsearch.example.com", "secret-token");

    private static PfSearchApiClient Client(StubHandler handler) => new(handler, "PfSearch-Tests/1.0");

    private static JsonElement Body(StubHandler handler, int index = 0)
    {
        var (body, contentType) = handler.Bodies[index];
        Assert.StartsWith("application/json", contentType); // without it pfsear.ch answers 415
        return JsonDocument.Parse(body!).RootElement;
    }

    [Fact]
    public async Task TheRecruitmentCarriesItsPasswordAndEachRegistrationWhetherItsMemberIsInTheParty()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(17));

        var recruitment = (await Client(handler).GetRecruitmentAsync(Connection, null, null, CancellationToken.None)).Fresh!.Recruitment;

        Assert.Equal("4271", recruitment.Password);
        Assert.Null(recruitment.CalledInAt);
        Assert.True(recruitment.Registrations.Single(r => r.Id == 40).InParty);
        Assert.False(recruitment.Registrations.Single(r => r.Id == 41).InParty);
        Assert.False(recruitment.Registrations.Single(r => r.Id == 42).InParty); // pending: false
    }

    [Fact]
    public async Task WithoutTheNewFieldsThereIsNoPasswordAndNobodyIsInTheParty()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, ApiClientTests.OtherRecruitmentJson, TestData.OtherETag(2));

        var recruitment = (await Client(handler).GetRecruitmentAsync(Connection, null, null, CancellationToken.None)).Fresh!.Recruitment;

        Assert.Null(recruitment.Password);
        Assert.Null(recruitment.CalledInAt);
    }

    [Fact]
    public async Task SettingAPasswordPostsItAndReturnsTheRecruitment()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(18));

        var result = await Client(handler).SetPasswordAsync(Connection, TestData.RecruitmentId, "4271", CancellationToken.None);

        Assert.Equal(RecruitmentFetchKind.Fresh, result.Kind);
        Assert.Equal(TestData.ETag(18), result.Fresh!.ETag);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://pfsearch.example.com/api/plugin/recruitment/password?recruitment=" + TestData.RecruitmentId, request.RequestUri!.ToString());
        var body = Body(handler);
        Assert.Equal("4271", body.GetProperty("password").GetString());
        Assert.Single(body.EnumerateObject());
    }

    [Fact]
    public async Task ClearingSendsAnExplicitNull()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, ApiClientTests.OtherRecruitmentJson, TestData.OtherETag(3));

        await Client(handler).SetPasswordAsync(Connection, TestData.RecruitmentId, null, CancellationToken.None);

        var body = Body(handler);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("password").ValueKind);
        Assert.Single(body.EnumerateObject());
    }

    [Fact]
    public async Task GeneratingSendsRandomTrue()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(18));

        var result = await Client(handler).GeneratePasswordAsync(Connection, TestData.RecruitmentId, CancellationToken.None);

        Assert.Equal("4271", result.Fresh!.Recruitment.Password);
        var body = Body(handler);
        Assert.True(body.GetProperty("random").GetBoolean());
        Assert.Single(body.EnumerateObject());
    }

    [Fact]
    public async Task APasswordWithNoRecruitmentOpenIsNoneOpen()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.NoContent);

        var result = await Client(handler).SetPasswordAsync(Connection, TestData.RecruitmentId, "4271", CancellationToken.None);

        Assert.Equal(RecruitmentFetchKind.NoneOpen, result.Kind);
    }

    [Fact]
    public async Task APasswordOutside1000To9999IsA422WithItsViolation()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.UnprocessableEntity,
            """{ "error": "Invalid request.", "violations": [ { "path": "password", "message": "This should be a number from 1000 to 9999." } ] }""");

        var e = await Assert.ThrowsAsync<PfSearchApiException>(() => Client(handler).SetPasswordAsync(Connection, TestData.RecruitmentId, "0042", CancellationToken.None));

        Assert.Equal(PfSearchErrorKind.Invalid, e.Kind);
        Assert.Equal("password", Assert.Single(e.Violations).Path);
    }

    [Fact]
    public async Task APasswordChangeAtTheSameMomentAsAnotherIsA409()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.Conflict, """{ "error": "The recruitment changed at the same moment. Fetch it again and retry." }""");

        var e = await Assert.ThrowsAsync<PfSearchApiException>(() => Client(handler).GeneratePasswordAsync(Connection, TestData.RecruitmentId, CancellationToken.None));

        Assert.Equal(PfSearchErrorKind.Conflict, e.Kind);
    }

    [Fact]
    public async Task CallingInPostsNoBodyAndReturnsHowManyAndTheRecruitment()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, $$"""{ "calledIn": 2, "recruitment": {{ApiClientTests.RecruitmentJson}} }""", TestData.ETag(19));

        var result = await Client(handler).CallInAsync(Connection, TestData.RecruitmentId, CancellationToken.None);

        Assert.Equal(2, result.CalledIn);
        Assert.False(result.NoneOpen);
        Assert.Equal(TestData.RecruitmentId, result.Recruitment!.Recruitment.Id);
        Assert.Equal(TestData.ETag(19), result.Recruitment.ETag);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://pfsearch.example.com/api/plugin/recruitment/call-in?recruitment=" + TestData.RecruitmentId, request.RequestUri!.ToString());
        var (body, contentType) = handler.Bodies[0];
        Assert.Equal("", body); // no body ...
        Assert.Null(contentType); // ... and no Content-Type
    }

    [Fact]
    public async Task CallingInNobodyIsA200WithZero()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, $$"""{ "calledIn": 0, "recruitment": {{ApiClientTests.RecruitmentJson}} }""");

        var result = await Client(handler).CallInAsync(Connection, TestData.RecruitmentId, CancellationToken.None);

        Assert.Equal(0, result.CalledIn);
        Assert.Equal(TestData.ETag(17), result.Recruitment!.ETag); // rebuilt from id and revision without the header
    }

    [Fact]
    public async Task CallingInWithNoRecruitmentOpenIsNoneOpen()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.NoContent);

        var result = await Client(handler).CallInAsync(Connection, TestData.RecruitmentId, CancellationToken.None);

        Assert.True(result.NoneOpen);
        Assert.Equal(0, result.CalledIn);
    }

    [Fact]
    public async Task CallingInAgainTooSoonIsA409WithTheServersMessage()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.Conflict, """{ "error": "Members were called in a moment ago. Try again in 1 min 40 s." }""");

        var e = await Assert.ThrowsAsync<PfSearchApiException>(() => Client(handler).CallInAsync(Connection, TestData.RecruitmentId, CancellationToken.None));

        Assert.Equal(PfSearchErrorKind.Conflict, e.Kind);
        Assert.Equal("Members were called in a moment ago. Try again in 1 min 40 s.", e.Message);
    }
}

public class CallInPlanTests
{
    private static readonly Character Healer = Char(9, "Some One");
    private static readonly Character Caster = Char(10, "Other Person", "Lich");

    private static Registration With(Registration registration, bool inParty) => registration with { InParty = inParty };

    private static Recruitment Recruitment(params Registration[] registrations)
        => OpenRecruitment() with { Registrations = registrations };

    [Fact]
    public void AcceptedMembersNotInThePartyAreCalled()
    {
        var leader = With(Accepted(1, 0, Leader, "PLD"), inParty: true);
        var healer = With(Accepted(2, 2, Healer, "WHM"), inParty: false);
        var caster = With(Accepted(3, 7, Caster, "BLM"), inParty: false);
        var pending = Accepted(4, 4, Char(11, "Pending Person"), "SAM") with { Status = RegistrationStatus.Pending, DecidedAt = null };

        var plan = CallInPlan.For(Recruitment(leader, healer, caster, pending), [LeaderInParty()]);

        Assert.True(plan.HasAnyone);
        Assert.Equal([2, 3], plan.ToCall.Select(r => r.Id));
        Assert.Empty(plan.InPartyNow);
    }

    [Fact]
    public void NobodyToCallWhenEveryAcceptedMemberIsInTheParty()
    {
        var plan = CallInPlan.For(Recruitment(With(Accepted(1, 0, Leader, "PLD"), true), With(Accepted(2, 2, Healer, "WHM"), true)), [LeaderInParty()]);

        Assert.False(plan.HasAnyone);
    }

    [Fact]
    public void SomeoneInThePartyThatPfSearchHasntSeenYetIsPointedOut()
    {
        // The leader opened it on the web (inParty false until a sync), and the healer joined since the last sync.
        var plan = CallInPlan.For(
            Recruitment(With(Accepted(1, 0, Leader, "PLD"), false), With(Accepted(2, 2, Healer, "WHM"), false), With(Accepted(3, 7, Caster, "BLM"), false)),
            [LeaderInParty(), new PartyMember("some one", "OMEGA", "WHM")]);

        Assert.Equal(3, plan.ToCall.Count);
        Assert.Equal([1, 2], plan.InPartyNow.Select(r => r.Id));
    }
}

public class ListingPasswordTests
{
    [Theory]
    [InlineData("4271", 4271)]
    [InlineData("1000", 1000)]
    [InlineData("9999", 9999)]
    public void APasswordIsANumberFrom1000To9999(string password, int expected) => Assert.Equal(expected, ListingPassword.ToNumber(password));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0000")]
    [InlineData("0042")]
    [InlineData("0999")]
    [InlineData("427")]
    [InlineData("42711")]
    [InlineData("42a1")]
    [InlineData("-427")]
    [InlineData("+427")]
    [InlineData("４２７１")] // full-width digits aren't ASCII
    public void AnythingElseIsRefused(string? password) => Assert.Null(ListingPassword.ToNumber(password));

    [Fact]
    public void TheRefusalUsesPfSearchsWording() => Assert.Contains("a number from 1000 to 9999", ListingPassword.RangeMessage);

    [Fact]
    public void APrivateListingWithTheRecruitmentsPasswordMatches()
        => Assert.Null(ListingPassword.Compare("4271", new ListingPrivacy(true, 4271)));

    [Fact]
    public void APublicListingIsFlagged()
    {
        var change = ListingPassword.Compare("4271", ListingPrivacy.NotPrivate)!;

        Assert.Equal(ChangeKind.PrivacyDiffers, change.Kind);
        Assert.True(change.RequiresApply);
        Assert.Equal("The listing isn't private: make it private with the recruitment's password 4271", change.Description);
    }

    [Fact]
    public void AnotherPfSearchRangePasswordIsFlagged()
        => Assert.Equal("The listing's password is 1234, not the recruitment's 4271", ListingPassword.Compare("4271", new ListingPrivacy(true, 1234))!.Description);

    [Theory]
    [InlineData(0)] // private with nothing entered
    [InlineData(42)] // typed as 0042 in game
    [InlineData(999)]
    [InlineData(12345)]
    public void ARawValueOutsideTheRangeWasSetInGame(int raw)
        => Assert.Equal("The listing's password was set in game, not by pfsear.ch: set the recruitment's 4271",
            ListingPassword.Compare("4271", new ListingPrivacy(true, raw))!.Description);

    [Theory]
    [InlineData(null)]
    [InlineData("0042")] // not a password pfsear.ch can have any more
    public void WithoutAUsablePasswordOnPfSearchThereIsNothingToCompare(string? password)
        => Assert.Null(ListingPassword.Compare(password, ListingPrivacy.NotPrivate));

    [Fact]
    public void KeysAreStableAndDifferByWhatsWrong()
    {
        var notPrivate = ListingPassword.Compare("4271", ListingPrivacy.NotPrivate)!.Key;
        Assert.Equal(notPrivate, ListingPassword.Compare("4271", ListingPrivacy.NotPrivate)!.Key);
        Assert.NotEqual(notPrivate, ListingPassword.Compare("4271", new ListingPrivacy(true, 1234))!.Key);
        Assert.NotEqual(notPrivate, ListingPassword.Compare("4271", new ListingPrivacy(true, 0))!.Key);
    }
}
