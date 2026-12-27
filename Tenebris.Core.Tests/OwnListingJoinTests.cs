using Tenebris.Core.Drafting;
using Tenebris.Core.Jobs;

namespace Tenebris.Core.Tests;

/// <summary>The party leader's own listing, which the game doesn't update when someone joins until they open the Party Finder.</summary>
public class OwnListingJoinTests
{
    private static readonly SeatedMember Leader = new("Tessa Ulmo", "Twintania", "PLD", 1, IsLocalPlayer: true, IsPartyLeader: true);
    private static readonly SeatedMember Healer = new("Mina Vari", "Odin", "WHM", 2);
    private static readonly SeatedMember Dragoon = new("Rowan Quill", "Ragnarok", "DRG", 3);

    private static ulong Mask(params string[] jobs) => jobs.Aggregate(0UL, (mask, job) => mask | PartyFinderSlotMask.ForJob(job));

    private static ListingSnapshot Listing(params ulong[] open)
        => new([new ListingSeat(0, Mask("PLD"), 1), .. open.Select((mask, i) => new ListingSeat(i + 1, mask, 0))], "");

    [Fact]
    public void WhoeverJoinedIsSentInTheSeatForTheirJob()
    {
        var party = new[] { Leader, Healer };

        var draft = SyncDraftBuilder.Build(JoinedSince.Seat(Listing(Mask("DRG", "NIN"), Mask("WHM", "AST")), party), party, 0);

        Assert.True(draft.CanSend);
        Assert.Equal("Mina Vari", draft.Seats[2].Occupant!.Name);
        Assert.Equal(["DRG", "NIN"], draft.Seats[1].Jobs.Order());
    }

    [Fact]
    public void ItsLeftAsItWasWhenTheyCouldHaveTakenDifferentSeats()
    {
        var listing = Listing(Mask("DRG", "NIN"), Mask("DRG", "BRD"));

        Assert.Same(listing, JoinedSince.Seat(listing, [Leader, Dragoon]));
    }

    [Fact]
    public void ItsLeftAsItWasWhenSomeoneSeatedLeft()
    {
        var listing = Listing(Mask("DRG", "NIN"), Mask("WHM"));
        listing = listing with { Seats = [.. listing.Seats, new ListingSeat(3, Mask("BRD"), 9)] };

        Assert.Same(listing, JoinedSince.Seat(listing, [Leader, Healer, Dragoon]));
    }

    [Fact]
    public void TheFirstSeatIsTheLeadersWhenNobodysIsRecorded()
    {
        var listing = Listing(Mask("DRG", "NIN"), Mask("WHM"));
        listing = listing with { Seats = [listing.Seats[0] with { MemberContentId = 0 }, .. listing.Seats.Skip(1)] };

        Assert.Equal([1UL, 0UL, 2UL], JoinedSince.Seat(listing, [Leader, Healer]).Seats.Select(s => s.MemberContentId));
    }

    [Fact]
    public void TheJobChosenForThemGoesBeforeTheOneTheyreOn()
    {
        var seats = JoinedSince.Seat(Listing(Mask("DRG", "NIN"), Mask("WHM")), [Leader, Healer with { JobCode = null, ChosenJob = "WHM" }]).Seats;

        Assert.Equal(2UL, seats[2].MemberContentId);
    }
}
