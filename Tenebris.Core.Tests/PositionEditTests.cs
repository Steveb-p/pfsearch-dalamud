using System.Net;
using System.Text.Json;
using Tenebris.Core.Api;
using Tenebris.Core.Model;
using Tenebris.Core.Reconciliation;
using static Tenebris.Core.Tests.TestData;

namespace Tenebris.Core.Tests;

public class PositionEditTests
{
    /// <summary>Slot 1 MT, slot 2 without a position, slot 3 H1.</summary>
    private static Recruitment Labelled()
    {
        var recruitment = OpenRecruitment();
        return recruitment with
        {
            Slots = recruitment.Slots.Select(s => s.Position switch
            {
                0 => s with { Label = "MT" },
                2 => s with { Label = "H1" },
                _ => s,
            }).ToList(),
        };
    }

    [Fact]
    public void AFreePositionIsJustSet()
        => Assert.Equal([new SlotLabelChange(1, "OT")], PositionEdit.Changes(Labelled(), 1, "OT"));

    [Fact]
    public void APositionAnotherSlotHasMovesAndLeavesThatSlotWithout()
        => Assert.Equal([new SlotLabelChange(1, "MT"), new SlotLabelChange(0, null)], PositionEdit.Changes(Labelled(), 1, "MT"));

    [Fact]
    public void NoneClearsIt()
        => Assert.Equal([new SlotLabelChange(0, null)], PositionEdit.Changes(Labelled(), 0, null));

    [Fact]
    public void TheSamePositionChangesNothing()
    {
        Assert.Empty(PositionEdit.Changes(Labelled(), 0, "MT"));
        Assert.Empty(PositionEdit.Changes(Labelled(), 1, null));
    }

    [Fact]
    public void OnlyTheEightPositionsAndRealSlotsAreTaken()
    {
        Assert.Throws<ArgumentException>(() => PositionEdit.Changes(Labelled(), 1, "R3"));
        Assert.Throws<ArgumentException>(() => PositionEdit.Changes(Labelled(), 42, "OT"));
    }

    [Fact]
    public void TheHolderIsAnotherSlotWithThatPosition()
    {
        Assert.Equal(0, PositionEdit.HolderOf(Labelled(), "MT", 1)!.Position);
        Assert.Null(PositionEdit.HolderOf(Labelled(), "MT", 0));
        Assert.Null(PositionEdit.HolderOf(Labelled(), "OT", 1));
    }
}

/// <summary><c>POST /api/plugin/recruitment/labels</c>.</summary>
public class SetLabelsApiTests
{
    private static readonly TenebrisConnection Connection = new("https://tenebris.example.com", "secret-token");

    private static TenebrisApiClient Client(StubHandler handler) => new(handler, "Tenebris-Tests/1.0");

    private static readonly IReadOnlyList<SlotLabelChange> Example = [new(0, "OT"), new(5, null)];

    [Fact]
    public async Task ItPostsTheLabelsAndReturnsTheRecruitment()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(20));

        var result = await Client(handler).SetLabelsAsync(Connection, TestData.RecruitmentId, Example, CancellationToken.None);

        Assert.Equal(RecruitmentFetchKind.Fresh, result.Kind);
        Assert.Equal(TestData.ETag(20), result.Fresh!.ETag);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://tenebris.example.com/api/plugin/recruitment/labels?recruitment=" + TestData.RecruitmentId, request.RequestUri!.ToString());
        var (body, contentType) = handler.Bodies[0];
        Assert.StartsWith("application/json", contentType);
        Assert.Equal("""{"labels":[{"position":0,"label":"OT"},{"position":5,"label":null}]}""", body);
    }

    [Fact]
    public async Task A204MeansNoOpenRecruitment()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.NoContent);

        Assert.Equal(RecruitmentFetchKind.NoneOpen, (await Client(handler).SetLabelsAsync(Connection, TestData.RecruitmentId, Example, CancellationToken.None)).Kind);
    }

    [Fact]
    public async Task A409IsAConcurrentChange()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.Conflict, """{ "error": "The recruitment changed at the same moment." }""");

        var e = await Assert.ThrowsAsync<TenebrisApiException>(() => Client(handler).SetLabelsAsync(Connection, TestData.RecruitmentId, Example, CancellationToken.None));

        Assert.Equal(TenebrisErrorKind.Conflict, e.Kind);
    }

    [Fact]
    public async Task A422ListsItsViolations()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.UnprocessableEntity,
            """{ "error": "Invalid request.", "violations": [ { "path": "labels[1][label]", "message": "The label OT is given twice." } ] }""");

        var e = await Assert.ThrowsAsync<TenebrisApiException>(() => Client(handler).SetLabelsAsync(Connection, TestData.RecruitmentId, Example, CancellationToken.None));

        Assert.Equal(TenebrisErrorKind.Invalid, e.Kind);
        Assert.Equal("labels[1][label]", Assert.Single(e.Violations).Path);
    }

    [Fact]
    public async Task A404MeansThisTenebrisDoesntSupportItYet()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.NotFound);

        var e = await Assert.ThrowsAsync<TenebrisApiException>(() => Client(handler).SetLabelsAsync(Connection, TestData.RecruitmentId, Example, CancellationToken.None));

        Assert.Equal(TenebrisErrorKind.Unsupported, e.Kind);
        Assert.Contains("doesn't support changing positions", e.Message);
    }
}
