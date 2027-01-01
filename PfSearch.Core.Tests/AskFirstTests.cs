using System.Net;
using System.Text.Json;
using PfSearch.Core.Api;
using PfSearch.Core.Model;

namespace PfSearch.Core.Tests;

/// <summary>Asking the party whether they can make it, before a planned recruitment is open to everyone.</summary>
public class AskFirstTests
{
    private static readonly PfSearchConnection Connection = new("https://pfsearch.example.com", "secret-token");

    private const string AskingJson = """
        {
          "id": "9f1c2a4e-6b7d-4e1f-8a3c-2d5e7f9a1b3c",
          "askingParty": true,
          "invitations": [
            { "id": 12, "position": 1, "name": "Ann Smith", "world": "Odin", "answer": "tentative", "choices": ["coming", "declined"] },
            { "id": 13, "position": 2, "name": null, "world": null, "answer": "declined", "choices": ["coming", "tentative"] }
          ]
        }
        """;

    private static PfSearchApiClient Client(StubHandler handler) => new(handler, "PfSearch-Tests/1.0");

    private static Slot Taken(int position) => new() { Position = position, Occupant = new Occupant("Ann Smith", "Odin", "SAM", Held: true) };

    private static Invitation Asked(int id, int position, string answer) => new() { Id = id, Position = position, Answer = answer };

    [Fact]
    public async Task OpeningToEveryoneAnswersWithTheRecruitment()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, AskingJson.Replace("\"askingParty\": true", "\"askingParty\": false"), TestData.ETag(18));

        var result = await Client(handler).OpenToEveryoneAsync(Connection, TestData.RecruitmentId, CancellationToken.None);

        Assert.Equal("https://pfsearch.example.com/api/plugin/recruitment/open-to-everyone?recruitment=" + TestData.RecruitmentId, handler.Requests[0].RequestUri!.ToString());
        Assert.False(result.Fresh!.Recruitment.AskingParty);
        Assert.Equal(2, result.Fresh.Recruitment.Invitations.Count);
    }

    [Fact]
    public async Task AnsweringForSomeoneSendsTheirAnswer()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, AskingJson, TestData.ETag(18));

        var result = await Client(handler).AnswerForAsync(Connection, 12, InvitationAnswer.Tentative, CancellationToken.None);

        Assert.Equal("https://pfsearch.example.com/api/plugin/invitations/12/answer", handler.Requests[0].RequestUri!.ToString());
        Assert.Equal("""{"answer":"tentative"}""", handler.Bodies[0].Body);
        var recruitment = result.Fresh!.Recruitment;
        Assert.True(recruitment.AskingParty);
        Assert.Equal(("Ann Smith", false), (recruitment.Invitations[0].Who, recruitment.Invitations[0].IsLetGo));
        Assert.Equal(("someone", true), (recruitment.Invitations[1].Who, recruitment.Invitations[1].IsLetGo));
        Assert.Equal([InvitationAnswer.Confirmed, InvitationAnswer.Tentative], recruitment.Invitations[1].Choices);
    }

    [Fact]
    public void ATakenSlotShowsTheAnswerOfWhoeverHasIt()
    {
        IReadOnlyList<Invitation> invitations = [Asked(1, 2, InvitationAnswer.Declined), Asked(2, 2, InvitationAnswer.Waiting), Asked(3, 3, InvitationAnswer.Confirmed)];

        Assert.Equal(2, Invitation.For(Taken(2), invitations)?.Id);
        Assert.Null(Invitation.For(Taken(4), invitations));
    }

    [Fact]
    public void ASlotGivenToSomeoneElseDoesntShowWhoCantMakeIt()
        => Assert.Null(Invitation.For(Taken(2), [Asked(1, 2, InvitationAnswer.Declined)]));

    [Theory]
    [InlineData(InvitationAnswer.Declined)]
    [InlineData(InvitationAnswer.Freed)]
    public void AnOpenSlotShowsWhoItWasHeldFor(string answer)
        => Assert.Equal(1, Invitation.For(new Slot { Position = 2 }, [Asked(1, 2, answer)])?.Id);

    [Fact]
    public void ARequestThatDoesntAskLeavesItOut()
        => Assert.False(JsonSerializer.SerializeToElement(new CreateRecruitmentRequest(), PfSearchJson.Options).TryGetProperty("askFirst", out _));
}
