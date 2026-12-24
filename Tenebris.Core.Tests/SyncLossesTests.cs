using Tenebris.Core.Drafting;
using Tenebris.Core.Model;
using Tenebris.Core.Ui;

namespace Tenebris.Core.Tests;

public class SyncLossesTests
{
    private static readonly SyncSeat Leader = SyncSeat.Seated(new Occupant(TestData.Leader.Name, TestData.Leader.World, "PLD"));

    private static SyncSeat[] ListingSeats(params (int Seat, SyncSeat With)[] changes)
    {
        SyncSeat[] seats =
        [
            Leader, SyncSeat.OpenFor(TestData.Tanks), SyncSeat.OpenFor(TestData.PureHealers), SyncSeat.OpenFor(["SCH", "SGE"]),
            SyncSeat.OpenFor(TestData.Melee), SyncSeat.OpenFor(TestData.Melee), SyncSeat.OpenFor(TestData.Ranged), SyncSeat.OpenFor(TestData.Casters),
        ];
        foreach (var (seat, with) in changes)
        {
            seats[seat] = with;
        }

        return seats;
    }

    private static Registration Pending(int id, int position, string name, string job)
        => TestData.Accepted(id, position, TestData.Char(id, name), job) with { Status = RegistrationStatus.Pending };

    [Fact]
    public void NothingIsLostWhenTheSeatsAreTheSlots()
        => Assert.Empty(SyncLosses.Of(TestData.OpenRecruitment(), ListingSeats()));

    [Fact]
    public void SomeoneWhoJoinedTakesTheirSlotRatherThanRemovingIt()
        => Assert.Empty(SyncLosses.Of(TestData.OpenRecruitment(), ListingSeats((6, SyncSeat.Seated(new Occupant("Rowan Quill", "Ragnarok", "BRD"))))));

    [Fact]
    public void ASeatForFewerJobsReplacesTheSlotAndLeavesItsApplicantsWithoutOne()
    {
        var recruitment = TestData.OpenRecruitment();
        recruitment = recruitment with { Registrations = [.. recruitment.Registrations, Pending(20, 7, "Bram Ashford", "PCT")] };

        var lost = Assert.Single(SyncLosses.Of(recruitment, ListingSeats(
            (6, SyncSeat.Seated(new Occupant("Rowan Quill", "Ragnarok", "BRD"))),
            (7, SyncSeat.OpenFor(["BLM", "SMN", "RDM"])))));

        Assert.Equal(7, lost.Slot.Position);
        Assert.Equal(["BLM", "SMN", "RDM"], lost.Becomes!);
        Assert.Equal("Bram Ashford", Assert.Single(lost.Applicants).Character.Name);
        Assert.Contains("instead of", lost.Describe());
    }

    [Fact]
    public void ASlotWithNoSeatIsRemoved()
    {
        var lost = Assert.Single(SyncLosses.Of(TestData.OpenRecruitment(), ListingSeats().Where((_, i) => i != 3).ToList()));

        Assert.Null(lost.Becomes);
        Assert.EndsWith("would be removed", lost.Describe());
    }

    [Fact]
    public void AnApplicantWhoJoinedKeepsTheSlotTheyAskedFor()
    {
        var recruitment = TestData.OpenRecruitment();
        recruitment = recruitment with { Registrations = [.. recruitment.Registrations, Pending(20, 7, "Bram Ashford", "PCT")] };

        Assert.Empty(SyncLosses.Of(recruitment, ListingSeats((7, SyncSeat.Seated(new Occupant("Bram Ashford", "Omega", "PCT"))))));
    }

    [Fact]
    public void ASlotTheListingHasForAnotherRoleIsReplaced()
    {
        var lost = Assert.Single(SyncLosses.Of(TestData.OpenRecruitment(), ListingSeats((3, SyncSeat.OpenFor(TestData.Tanks)))));

        Assert.Equal(TestData.Tanks, lost.Becomes!);
        Assert.EndsWith("(SCH/SGE) would be replaced by a slot for PLD/WAR/DRK/GNB", lost.Describe());
    }

    [Fact]
    public void AgreeingCoversOnlyTheSameLosses()
    {
        var one = SyncLosses.Of(TestData.OpenRecruitment(), ListingSeats((7, SyncSeat.OpenFor(["BLM"]))));
        var other = SyncLosses.Of(TestData.OpenRecruitment(), ListingSeats((7, SyncSeat.OpenFor(["SMN"]))));

        Assert.True(SyncLosses.Same(one, SyncLosses.Of(TestData.OpenRecruitment(), ListingSeats((7, SyncSeat.OpenFor(["BLM"]))))));
        Assert.False(SyncLosses.Same(one, other));
    }

    [Theory]
    [InlineData((byte)2, (ushort)1006, false)]
    [InlineData((byte)2, (ushort)1238, true)]
    [InlineData((byte)1, (ushort)1006, true)]
    public void PostingForAnotherDutyThanTheRecruitmentsIsNoticed(byte type, ushort id, bool noticed)
        => Assert.Equal(noticed, ListingDuty.Mismatch(type, id, "Something", new Duty { Id = 5, ExternalId = 1006, Name = "Futures Rewritten (Ultimate)" }) != null);

    [Fact]
    public void ARecruitmentWithoutADutyTakesAnyListing() => Assert.Null(ListingDuty.Mismatch(2, 1006, "Something", null));

    [Theory]
    [InlineData("Kaito Rin@Odin (or VPR)", "Kaito Rin (or VPR)")]
    [InlineData("Kaito Rin@Odin", "Kaito Rin")]
    [InlineData("Avis (or MCH)", "Avis (or MCH)")]
    [InlineData("someone on VPR or MCH", "someone on VPR or MCH")]
    public void AShortNameLeavesOutOnlyTheWorld(string member, string expected) => Assert.Equal(expected, ShortName.Of(member));
}
