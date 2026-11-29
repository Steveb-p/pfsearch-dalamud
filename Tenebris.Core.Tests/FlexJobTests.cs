using System.Net;
using Tenebris.Core.Api;
using Tenebris.Core.Jobs;
using Tenebris.Core.Model;
using Tenebris.Core.Reconciliation;
using static Tenebris.Core.Tests.TestData;

namespace Tenebris.Core.Tests;

/// <summary>A slot held for someone who'd swap jobs to fit the party: tenebris lists the others as <c>flexJobs</c>.</summary>
public class FlexJobTests
{
    private static readonly Occupant WarOrGnb = new(null, null, "WAR", Held: true, FlexJobs: ["GNB"]);

    /// <summary>Slot 5 (position 4) held for them, taking every job they play, as tenebris makes it.</summary>
    private static Recruitment HeldFor(Occupant occupant)
        => OpenRecruitment(new Slot { Position = 4, AcceptedJobs = [.. occupant.Jobs], Occupant = occupant });

    [Fact]
    public async Task TheJobsTheydSwapToAreRead()
    {
        var json = ApiClientTests.OtherRecruitmentJson.Replace("\"slots\": []", """
            "slots": [
              { "position": 0, "acceptedJobs": ["WAR", "GNB"], "accepted": null, "occupant": { "name": null, "world": null, "job": "WAR", "held": true, "inParty": false, "flexJobs": ["GNB"] } },
              { "position": 1, "acceptedJobs": ["SAM"], "accepted": null, "occupant": { "name": "Random Player", "world": "Cerberus", "job": "SAM", "held": false, "inParty": true, "flexJobs": [] } }
            ]
            """, StringComparison.Ordinal);
        var handler = new StubHandler().Respond(HttpStatusCode.OK, json, OtherETag(2));

        var recruitment = (await new TenebrisApiClient(handler, "Tenebris-Tests/1.0")
            .GetRecruitmentAsync(new TenebrisConnection("https://tenebris.example.com", "secret-token"), null, CancellationToken.None)).Fresh!.Recruitment;

        Assert.Equal(["WAR", "GNB"], recruitment.Slots[0].Occupant!.Jobs);
        Assert.Equal(["SAM"], recruitment.Slots[1].Occupant!.Jobs);
    }

    [Fact]
    public void SomeoneHeldForByJobAloneIsSeatedOnAJobTheydSwapTo()
    {
        var result = Reconciler.Compute(HeldFor(WarOrGnb), [LeaderInParty(), new PartyMember("Random Player", "Cerberus", "GNB")]);

        var slot = result.Slots.Single(s => s.Position == 4);
        Assert.Equal(SlotKind.Seated, slot.Kind);
        Assert.True(slot.IsOccupant);
        Assert.Equal("GNB", slot.MemberJob);
        Assert.Equal(PartyFinderSlotMask.ForJob("GNB"), slot.Mask);
        Assert.Empty(result.UnplacedMembers);
    }

    [Fact]
    public void NotOnAJobTheyDontPlay()
    {
        var result = Reconciler.Compute(HeldFor(WarOrGnb), [LeaderInParty(), new PartyMember("Random Player", "Cerberus", "DRK")]);

        Assert.Equal(SlotKind.Reserved, result.Slots.Single(s => s.Position == 4).Kind);
    }

    [Fact]
    public void TheJobsTheydSwapToAreShownWithTheirs()
    {
        var byJob = Reconciler.Compute(HeldFor(WarOrGnb), [LeaderInParty()]).Slots.Single(s => s.Position == 4);
        var byName = Reconciler.Compute(HeldFor(new Occupant("Side Caster", "Omega", "SCH", Held: true, FlexJobs: ["SGE"])), [LeaderInParty()]).Slots.Single(s => s.Position == 4);

        Assert.Equal("omitted, held for someone on WAR or GNB", byJob.Describe());
        Assert.Equal("omitted, reserved for Side Caster@Omega (SCH or SGE)", byName.Describe());
        Assert.Equal("someone on WAR or GNB", new Slot { Position = 4, Occupant = WarOrGnb }.Holder);
    }

    [Fact]
    public void ASeatHeldForSomeoneByJobAloneNamesTheJob()
    {
        var slots = Reconciler.Compute(HeldFor(WarOrGnb), [LeaderInParty()]).Slots;

        var plan = SeatLayoutPlanner.Plan(slots, 8, [true, false, false, false, false, false, false, false], 1);

        Assert.Contains(plan.Seats, s => s.Description == "omitted, held for someone on WAR or GNB (slot 5)");
    }

    [Fact]
    public void AndInTheQuestionWhoTheyAre()
    {
        var recruitment = OpenRecruitment(
            new Slot { Position = 4, AcceptedJobs = ["VPR", "MCH"], Occupant = new Occupant("Avis", null, "VPR", Held: true, FlexJobs: ["MCH"]) });
        var party = new List<PartyMember> { LeaderInParty(), new("Avis Nim", "Shiva", "DNC") };

        var change = TenebrisFreshness.Compare(recruitment, Reconciler.Compute(recruitment, party)).Changes.Single(c => c.Kind == StaleKind.JoinedOpenSlot);

        var avis = Assert.Single(change.LikelyIdentities);
        Assert.Equal("VPR or MCH", avis.Job);
        Assert.Equal("Avis", avis.HeldFor);
    }
}
