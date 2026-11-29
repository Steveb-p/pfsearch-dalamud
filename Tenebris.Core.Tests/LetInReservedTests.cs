using Tenebris.Core.Drafting;
using Tenebris.Core.Jobs;
using Tenebris.Core.Model;
using Tenebris.Core.Reconciliation;
using static Tenebris.Core.Tests.TestData;

namespace Tenebris.Core.Tests;

/// <summary>Every slot taken, some by members not in the party yet: their seats open in a private listing.</summary>
public class LetInReservedTests
{
    private static readonly Character OffTank = Char(20, "Off Tank");

    /// <summary>The leader's slot, and a tank slot accepted for a DRK who isn't in the party.</summary>
    private static Recruitment TwoSlots(string? password = "4271") => OpenRecruitment() with
    {
        Slots = [OpenRecruitment().Slots[0], TakenSlot(1, Tanks, Accepted(2, 1, OffTank, "DRK"))],
        Password = password,
    };

    private static ulong Mask(params string[] codes) => PartyFinderSlotMask.ForJobs(codes);

    [Fact]
    public void OnceNoSlotIsOpenTheReservedSeatOpensForTheirJob()
    {
        var result = Reconciler.Compute(TwoSlots(), [LeaderInParty()]);

        Assert.True(result.LetInReserved);
        var slot = result.Slots.Single(s => s.Position == 1);
        Assert.Equal(SlotKind.Reserved, slot.Kind);
        Assert.True(slot.IsLetIn);
        Assert.Equal(Mask("DRK"), slot.Mask);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void WhileASlotIsOpenTheReservedSeatStaysOmitted()
    {
        var result = Reconciler.Compute(OpenRecruitment(TakenSlot(1, Tanks, Accepted(2, 1, OffTank, "DRK"))), [LeaderInParty()]);

        Assert.False(result.LetInReserved);
        Assert.Equal(PartyFinderSlotMask.Omitted, result.Slots.Single(s => s.Position == 1).Mask);
    }

    [Fact]
    public void WithoutAPasswordItSaysToSetOne()
    {
        var result = Reconciler.Compute(TwoSlots(password: null), [LeaderInParty()]);

        Assert.True(result.LetInReserved);
        Assert.Contains(result.Warnings, w => w.Contains("has none"));
    }

    [Fact]
    public void ASeatOpenForTheirWholeRoleDoes()
    {
        var desired = Reconciler.Compute(TwoSlots(), [LeaderInParty()]).Slots;
        LiveSeat[] seats = [new(Mask("PLD"), true), new(Mask(Tanks), false), .. Enumerable.Repeat(new LiveSeat(PartyFinderSlotMask.Omitted, false), 6)];

        var comparison = ListingDiff.Compare(desired, seats, 1);

        Assert.True(comparison.Matches);
    }

    [Fact]
    public void AnOmittedSeatIsOpenedForThem()
    {
        var desired = Reconciler.Compute(TwoSlots(), [LeaderInParty()]).Slots;
        LiveSeat[] seats = [new(Mask("PLD"), true), .. Enumerable.Repeat(new LiveSeat(PartyFinderSlotMask.Omitted, false), 7)];

        var comparison = ListingDiff.Compare(desired, seats, 1);

        Assert.Equal("Slot 2: open for DRK, for Off Tank@Omega to join, but the listing omits that seat", Assert.Single(comparison.ForOwner()).Description);
    }

    [Fact]
    public void ASyncLeavesOutTheSeatOpenForAReservedMember()
    {
        // Seven in the party, a tank seat open for the DRK tenebris keeps reserved: 7 + 1 + 1 would be 9.
        IReadOnlyList<(int, ulong)> open = [(7, Mask(Tanks))];

        Assert.Equal([7], ReservedSeats.SetAside(open, 7, [Mask("DRK")]));
    }

    [Fact]
    public void OnlyWhenTheyWouldNotFit()
    {
        // Six in the party, a tank seat open and one reserved DRK: 8, so the seat may well be a slot of its own.
        IReadOnlyList<(int, ulong)> open = [(6, Mask(Tanks))];

        Assert.Empty(ReservedSeats.SetAside(open, 6, [Mask("DRK")]));
    }

    [Fact]
    public void NotASeatForOtherJobs()
    {
        IReadOnlyList<(int, ulong)> open = [(7, Mask(Healers))];

        Assert.Empty(ReservedSeats.SetAside(open, 7, [Mask("DRK")]));
    }

    [Fact]
    public void APrivateListingWithTheRecruitmentsPasswordGoesPublicOnceASlotIsOpen()
    {
        Assert.NotNull(ListingPassword.ComparePublic("4271", new ListingPrivacy(true, 4271)));
        Assert.Null(ListingPassword.ComparePublic("4271", new ListingPrivacy(true, 1234)));
        Assert.Null(ListingPassword.ComparePublic("4271", ListingPrivacy.NotPrivate));
    }
}
