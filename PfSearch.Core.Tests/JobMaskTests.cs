using System.Numerics;
using PfSearch.Core.Jobs;

namespace PfSearch.Core.Tests;

public class JobMaskTests
{
    // Expected bits copied from Dalamud's PartyFinder JobFlags enum (Dalamud 15.0.3.9), ClassJob rows from its
    // JobFlagsExtensions.ClassJob mapping. If the game ever reshuffles, this table is the thing to update.
    [Theory]
    [InlineData("PLD", 19u, 8)]
    [InlineData("WAR", 21u, 10)]
    [InlineData("DRK", 32u, 21)]
    [InlineData("GNB", 37u, 26)]
    [InlineData("WHM", 24u, 13)]
    [InlineData("SCH", 28u, 17)]
    [InlineData("AST", 33u, 22)]
    [InlineData("SGE", 40u, 29)]
    [InlineData("MNK", 20u, 9)]
    [InlineData("DRG", 22u, 11)]
    [InlineData("NIN", 30u, 19)]
    [InlineData("SAM", 34u, 23)]
    [InlineData("RPR", 39u, 28)]
    [InlineData("VPR", 41u, 30)]
    [InlineData("BRD", 23u, 12)]
    [InlineData("MCH", 31u, 20)]
    [InlineData("DNC", 38u, 27)]
    [InlineData("BLM", 25u, 14)]
    [InlineData("SMN", 27u, 16)]
    [InlineData("RDM", 35u, 24)]
    [InlineData("PCT", 42u, 31)]
    public void PfSearchJobsMapToDalamudJobFlagsBits(string code, uint classJobId, int bit)
    {
        Assert.True(JobCatalog.TryGetByCode(code, out var job));
        Assert.Equal(classJobId, job.ClassJobId);
        Assert.Equal(bit, job.SlotBit);
        Assert.True(job.IsPfSearchJob);
        Assert.Equal(1UL << bit, PartyFinderSlotMask.ForJob(code));
    }

    [Fact]
    public void BitsFollowClassJobRowOrderSkippingCraftersAndGatherers()
    {
        foreach (var job in JobCatalog.All)
        {
            var expected = job.ClassJobId <= 7 ? (int)job.ClassJobId : (int)job.ClassJobId - 11;
            Assert.Equal(expected, job.SlotBit);
        }
    }

    [Fact]
    public void EveryPfSearchJobIsKnownAndHasItsOwnBit()
    {
        Assert.Equal(21, JobCatalog.PfSearchJobCodes.Count);
        var mask = PartyFinderSlotMask.ForJobs(JobCatalog.PfSearchJobCodes);
        Assert.Equal(21, BitOperations.PopCount(mask));
        Assert.True(PartyFinderSlotMask.IsUiProducible(mask));
        Assert.Equal(JobCatalog.All.Where(j => j.IsPfSearchJob).Select(j => j.Code).Order(), JobCatalog.PfSearchJobCodes.Order());
    }

    [Fact]
    public void AllClassesAndJobsUpToPictomancerIsTheGamesSelectAllMask()
    {
        var mask = PartyFinderSlotMask.ForJobs(JobCatalog.All.Where(j => j.Code != "BST").Select(j => j.Code));
        Assert.Equal(0xFFFF_FFFEUL, mask);
        Assert.Equal(PartyFinderSlotMask.UiSelectableBits, mask);
    }

    [Fact]
    public void DecodeIsTheInverseOfForJobs()
    {
        var mask = PartyFinderSlotMask.ForJobs(["WHM", "AST"]);
        Assert.Equal(["WHM", "AST"], PartyFinderSlotMask.Decode(mask));
        Assert.Equal("WHM/AST", PartyFinderSlotMask.Describe(mask));
        Assert.Equal("omitted", PartyFinderSlotMask.Describe(PartyFinderSlotMask.Omitted));
        Assert.Equal(["bit 0"], PartyFinderSlotMask.Decode(1));
    }

    [Fact]
    public void CodesAreCaseInsensitiveAndTrimmed()
    {
        Assert.Equal(PartyFinderSlotMask.ForJob("SGE"), PartyFinderSlotMask.ForJob(" sge "));
    }

    [Fact]
    public void UnknownCodesThrowOrAreReported()
    {
        Assert.Throws<ArgumentException>(() => PartyFinderSlotMask.ForJob("XYZ"));

        var mask = PartyFinderSlotMask.ForJobs(["WAR", "XYZ", "CRP"], out var unknown);
        Assert.Equal(PartyFinderSlotMask.ForJob("WAR"), mask);
        Assert.Equal(["XYZ", "CRP"], unknown);
    }

    [Theory]
    [InlineData(0UL, true)]
    [InlineData(1UL << 8, true)]
    [InlineData(0xFFFF_FFFEUL, true)]
    [InlineData(1UL, false)] // bit 0 is no job
    [InlineData(1UL << 32, false)] // Beastmaster: not known to be selectable in the UI
    [InlineData(ulong.MaxValue, false)]
    public void OnlyMasksTheRecruitmentWindowCanProduceAreAllowed(ulong mask, bool expected)
        => Assert.Equal(expected, PartyFinderSlotMask.IsUiProducible(mask));

    [Theory]
    [InlineData(8u)] // Carpenter
    [InlineData(18u)] // Fisher
    [InlineData(0u)]
    [InlineData(999u)]
    public void NonCombatClassJobsHaveNoCode(uint classJobId)
        => Assert.Null(JobCatalog.CodeForClassJobId(classJobId));

    [Fact]
    public void ClassJobIdsResolveToCodes()
    {
        Assert.Equal("SGE", JobCatalog.CodeForClassJobId(40));
        Assert.Equal("GLA", JobCatalog.CodeForClassJobId(1));
    }

    [Fact]
    public void AcceptsChecksMembership()
    {
        var healers = PartyFinderSlotMask.ForJobs(TestData.PureHealers);
        Assert.True(PartyFinderSlotMask.Accepts(healers, "AST"));
        Assert.False(PartyFinderSlotMask.Accepts(healers, "SCH"));
        Assert.False(PartyFinderSlotMask.Accepts(healers, "nope"));
    }
}
