using System.Net;
using PfSearch.Core.Api;
using PfSearch.Core.Model;
using PfSearch.Core.Reconciliation;
using static PfSearch.Core.Tests.TestData;

namespace PfSearch.Core.Tests;

/// <summary>
/// The owner's case: Clarissa held four slots on the website by name alone, two of them by part of it: Solan Ambry (DRK),
/// Myrtle Bexley (WHM), Corinna (SAM) and Avis (VPR). Solan Ambry@Shiva joined on GNB, Corinna Wexley@Louisoix on SAM,
/// and Avis Nim@Shiva on MCH, into the open DPS slot.
/// </summary>
public class HeldIdentityTests
{
    private static readonly Character Clarissa = Char(3, "Clarissa Fenwood", "Twintania");

    private static readonly PartyMember ClarissaInParty = new(Clarissa.Name, Clarissa.World, "SGE", IsLocalPlayer: true);
    private static readonly PartyMember MiloXan = new("Milo Xan", "Zodiark", "WAR");
    private static readonly PartyMember CorinnaWexley = new("Corinna Wexley", "Louisoix", "SAM");
    private static readonly PartyMember SolanAmbry = new("Solan Ambry", "Shiva", "GNB");
    private static readonly PartyMember AvisNim = new("Avis Nim", "Shiva", "MCH");

    private static readonly IReadOnlyList<PartyMember> Party = [ClarissaInParty, MiloXan, CorinnaWexley, SolanAmbry, AvisNim];

    private static Slot Held(int position, string? name, string job, string? world = null)
        => new() { Position = position, AcceptedJobs = [job], Occupant = new Occupant(name, world, job, Held: true) };

    private static Recruitment OwnersRecruitment(params Slot[] overrides)
    {
        List<Slot> slots =
        [
            TakenSlot(0, ["SGE"], Accepted(1, 0, Clarissa, "SGE") with { InParty = true }) with { Label = "H2" },
            new() { Position = 1, AcceptedJobs = ["WAR"], Occupant = new Occupant("Milo Xan", "Zodiark", "WAR") },
            OpenSlot(2, "MNK", "DRG", "NIN", "RPR", "VPR", "BRD", "MCH", "DNC"),
            Held(3, "Solan Ambry", "DRK"),
            Held(4, "Myrtle Bexley", "WHM"),
            Held(5, "Corinna", "SAM"),
            Held(6, "Avis", "VPR"),
        ];
        foreach (var slot in overrides)
        {
            slots[slots.FindIndex(s => s.Position == slot.Position)] = slot;
        }

        var leader = new RecruitmentLeader { User = new User { Id = 1, Character = Clarissa }, Character = Clarissa };
        return OpenRecruitment() with
        {
            Leader = leader,
            Slots = slots,
            Registrations = slots.Where(s => s.Accepted != null).Select(s => s.Accepted!).ToList(),
        };
    }

    private static PfSearchFreshness Compare(Recruitment recruitment)
        => PfSearchFreshness.Compare(recruitment, Reconciler.Compute(recruitment, Party));

    [Theory]
    [InlineData("Avis", "Avis Nim")]
    [InlineData("avis", "Avis Nim")]
    [InlineData("Nim", "Avis Nim")]
    [InlineData("A. Nim", "Avis Nim")]
    [InlineData("Avi", "Avis Nim")]
    [InlineData("Corinna W", "Corinna Wexley")]
    [InlineData("Solan Ambry", "Solan Ambry")]
    public void ANameFitsWhenItsWordsStartTheCharactersWords(string held, string name)
        => Assert.True(HeldNames.Fits(held, name));

    [Theory]
    [InlineData("Avis", "Milo Xan")]
    [InlineData("Nim Avis", "Avis Nim")]
    [InlineData("Avis Nim Shiva", "Avis Nim")]
    [InlineData("", "Avis Nim")]
    [InlineData("Corinna Wexl", "Corinna Moore")]
    public void ANameDoesntFitOtherwise(string held, string name)
        => Assert.False(HeldNames.Fits(held, name));

    [Fact]
    public void SomeoneHeldForByNameAloneIsSeatedOnAnyWorldAndJob()
    {
        var result = Reconciler.Compute(OwnersRecruitment(), Party);

        var slot = result.Slots.Single(s => s.Position == 3);
        Assert.Equal(SlotKind.Seated, slot.Kind);
        Assert.True(slot.IsOccupant);
        Assert.Equal("Solan Ambry@Shiva", slot.MemberNameWithWorld);
        Assert.Equal("GNB", slot.MemberJob);
    }

    [Fact]
    public void PartOfANameIsNeverTakenForSomeoneOnTheJob()
    {
        var result = Reconciler.Compute(OwnersRecruitment(), Party);

        Assert.Equal(SlotKind.Reserved, result.Slots.Single(s => s.Position == 5).Kind); // "Corinna", though Corinna Wexley plays SAM
        Assert.Equal(SlotKind.Reserved, result.Slots.Single(s => s.Position == 6).Kind);
        Assert.Contains(CorinnaWexley, result.UnplacedMembers); // the open DPS slot doesn't take SAM
        Assert.Equal("Avis Nim@Shiva", result.Slots.Single(s => s.Position == 2).MemberNameWithWorld);
    }

    [Fact]
    public void TheOwnersCaseAsksWhoCorinnaAndAvisAre()
    {
        var changes = Compare(OwnersRecruitment()).Changes;

        Assert.Equal(
            [
                "Avis Nim@Shiva (MCH) joined into the DPS slot; pfsear.ch still shows it open",
                "Solan Ambry@Shiva is in the party; pfsear.ch says not joined yet",
                "Corinna Wexley@Louisoix (SAM) is in the party, but pfsear.ch has no slot for them",
            ],
            changes.Select(c => c.Description));
        Assert.Empty(changes[1].Identities);

        var avis = Assert.Single(changes[0].LikelyIdentities);
        Assert.Equal((6, "a VPR slot", "Avis", "VPR", "Avis Nim@Shiva", true), (avis.Position, avis.Slot, avis.HeldFor, avis.Job, avis.NameWithWorld, avis.Likely));
        Assert.Equal([4, 5], changes[0].Identities.Where(i => !i.Likely).Select(i => i.Position)); // Myrtle and Corinna, to pick from

        var corinna = Assert.Single(changes[2].LikelyIdentities);
        Assert.Equal(5, corinna.Position);
        Assert.Equal("Corinna", corinna.HeldFor);
        Assert.Equal("Corinna Wexley@Louisoix", corinna.NameWithWorld);
    }

    [Fact]
    public void OnceNamedTheyreSeatedAndOnlyMyrtleIsReserved()
    {
        var recruitment = OwnersRecruitment(Held(5, "Corinna Wexley", "SAM", "Louisoix"), Held(6, "Avis Nim", "VPR", "Shiva"));

        var result = Reconciler.Compute(recruitment, Party);

        Assert.Empty(result.UnplacedMembers);
        Assert.Equal(SlotKind.Open, result.Slots.Single(s => s.Position == 2).Kind);
        Assert.Equal([4], result.Slots.Where(s => s.Kind == SlotKind.Reserved).Select(s => s.Position));
        Assert.All(Compare(recruitment).Changes, c => Assert.Equal(StaleKind.NotJoinedOnPfSearch, c.Kind));
    }

    [Fact]
    public void AWorldGivenMustMatchUnlessTheWholeNameDoes()
    {
        var otherWorld = Compare(OwnersRecruitment(Held(6, "Avis", "VPR", "Phoenix"))).Changes.Single(c => c.Kind == StaleKind.JoinedOpenSlot);
        var sameName = Compare(OwnersRecruitment(Held(6, "Avis Nim", "VPR", "Phoenix"))).Changes.Single(c => c.Kind == StaleKind.JoinedOpenSlot);

        Assert.False(otherWorld.Identities.Single(i => i.Position == 6).Likely);
        Assert.True(sameName.Identities.Single(i => i.Position == 6).Likely);
    }

    [Fact]
    public void SomeoneHeldForByJobAloneCanBePickedButIsntAskedAbout()
    {
        var change = Compare(OwnersRecruitment(Held(6, null, "VPR"))).Changes.Single(c => c.Kind == StaleKind.JoinedOpenSlot);

        var identity = change.Identities.Single(i => i.Position == 6);
        Assert.False(identity.Likely);
        Assert.Equal("someone on VPR", identity.HeldFor);
    }
}

/// <summary><c>POST /api/plugin/recruitment/held</c>.</summary>
public class NameHeldApiTests
{
    private static readonly PfSearchConnection Connection = new("https://pfsearch.example.com", "secret-token");

    private static PfSearchApiClient Client(StubHandler handler) => new(handler, "PfSearch-Tests/1.0");

    private static Task<RecruitmentFetchResult> NameAvis(StubHandler handler)
        => Client(handler).NameHeldAsync(Connection, TestData.RecruitmentId, 6, new Occupant("Avis", null, "VPR", Held: true), "Avis Nim", "Shiva", CancellationToken.None);

    [Fact]
    public async Task ItPostsWhoTheSlotIsHeldForAndReturnsTheRecruitment()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.OK, ApiClientTests.RecruitmentJson, TestData.ETag(21));

        var result = await NameAvis(handler);

        Assert.Equal(RecruitmentFetchKind.Fresh, result.Kind);
        Assert.Equal(TestData.ETag(21), result.Fresh!.ETag);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://pfsearch.example.com/api/plugin/recruitment/held?recruitment=" + TestData.RecruitmentId, request.RequestUri!.ToString());
        var (body, contentType) = handler.Bodies[0];
        Assert.StartsWith("application/json", contentType);
        Assert.Equal("""{"position":6,"name":"Avis Nim","world":"Shiva","heldFor":{"name":"Avis","world":null,"job":"VPR"}}""", body);
    }

    [Fact]
    public async Task A204MeansNoOpenRecruitment()
        => Assert.Equal(RecruitmentFetchKind.NoneOpen, (await NameAvis(new StubHandler().Respond(HttpStatusCode.NoContent))).Kind);

    [Fact]
    public async Task A409IsASlotNoLongerHeldForThem()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.Conflict, """{ "error": "Slot 7 is held for someone else now." }""");

        var e = await Assert.ThrowsAsync<PfSearchApiException>(() => NameAvis(handler));

        Assert.Equal(PfSearchErrorKind.Conflict, e.Kind);
    }
}
