using PfSearch.Core.Jobs;

namespace PfSearch.Core.Tests;

public class SlotNamesTests
{
    [Theory]
    [InlineData("healer", "WHM", "SCH", "AST", "SGE")]
    [InlineData("melee", "VPR", "MNK", "DRG", "NIN", "SAM", "RPR")]
    [InlineData("physical ranged", "BRD", "MCH", "DNC")]
    [InlineData("caster", "BLM", "SMN", "RDM", "PCT")]
    [InlineData("DPS", "MNK", "DRG", "NIN", "BRD", "MCH")]
    [InlineData("SCH/SGE", "SCH", "SGE")]
    public void ASlotIsNamedByWhatItTakes(string expected, params string[] jobs) => Assert.Equal(expected, SlotNames.Of(jobs));
}
