using PfSearch.Core.Jobs;

namespace PfSearch.Core.Tests;

public class JobIconSetTests
{
    private static string Describe(IEnumerable<string> codes)
        => string.Join(" ", JobIconSet.For(codes).Select(t => t.IsRole ? $"[{t.Label}]" : t.Label));

    [Fact]
    public void AFullRoleIsItsRoleIcon()
    {
        Assert.Equal("[Healer]", Describe(["SGE", "WHM", "AST", "SCH"]));
        Assert.Equal("[Tank]", Describe(TestData.Tanks));
        Assert.Equal("[DPS]", Describe([.. TestData.Melee, .. TestData.Ranged, .. TestData.Casters]));
    }

    [Fact]
    public void APartialRoleIsItsJobs()
    {
        Assert.Equal("WHM AST", Describe(["AST", "WHM"]));
        Assert.Equal("MNK DRG NIN SAM RPR VPR", Describe(TestData.Melee)); // all melee is still not all DPS
    }

    [Fact]
    public void EveryJobIsTheThreeRoleIcons()
        => Assert.Equal("[Tank] [Healer] [DPS]", Describe(JobCatalog.PfSearchJobCodes));

    [Fact]
    public void MixedSetsGetARoleIconPerCompleteRoleAndJobIconsForTheRest()
        => Assert.Equal("[Tank] WHM AST BLM", Describe(["BLM", "AST", .. TestData.Tanks, "WHM"]));

    [Fact]
    public void JobTokensCarryTheirClassJobForTheIcon()
    {
        var token = Assert.Single(JobIconSet.For(["SGE"]));
        Assert.False(token.IsRole);
        Assert.Equal(40u, token.Job!.ClassJobId);
    }

    [Fact]
    public void DuplicatesNonLevelCappedAndUnknownCodesStillShow()
        => Assert.Equal("WHM GLA BLU XYZ", Describe(["WHM", "whm", "BLU", "GLA", "XYZ"]));

    [Fact]
    public void NothingIsNothing() => Assert.Empty(JobIconSet.For([]));

    [Fact]
    public void RolesListTheirLevelCappedJobs()
    {
        Assert.Equal(TestData.Tanks, JobIconSet.JobsOf(PartyRole.Tank));
        Assert.Equal(TestData.Healers, JobIconSet.JobsOf(PartyRole.Healer));
        Assert.Equal(13, JobIconSet.JobsOf(PartyRole.Dps).Count);
    }
}
