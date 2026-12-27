using Tenebris.Core.Browsing;

namespace Tenebris.Core.Tests;

public class OwnListingIdTests
{
    private const ulong Self = 7;
    private const ulong First = 85688;
    private const ulong Second = 85901;

    private readonly OwnListingId id = new();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IsTheOneSeenWhileTheListingIsUp(bool fromDetails)
    {
        this.id.Update(Self, true);
        Assert.Null(this.id.Current);

        this.id.Seen(First, fromDetails);

        Assert.Equal(First, this.id.Current);
        this.id.Update(Self, false);
        Assert.Null(this.id.Current);
    }

    [Fact]
    public void CountsWhenSeenJustBeforeTheGameSaysRecruiting()
    {
        this.id.Update(Self, false);
        this.id.Seen(First, fromDetails: false);
        Assert.Null(this.id.Current);

        this.id.Update(Self, true);

        Assert.Equal(First, this.id.Current);
    }

    [Fact]
    public void DoesntTakeAnEndedListingForTheOnePostedNext()
    {
        this.Post(First);
        this.id.Update(Self, false);
        this.id.Seen(First, fromDetails: true);
        this.id.Seen(First, fromDetails: false);

        this.id.Update(Self, true);
        Assert.Null(this.id.Current);
        this.id.Seen(First, fromDetails: true);
        Assert.Null(this.id.Current);

        this.id.Seen(Second, fromDetails: true);
        Assert.Equal(Second, this.id.Current);
    }

    [Fact]
    public void TakesTheSameListingAgainOnceTheListShowsItIsStillUp()
    {
        this.Post(First);
        this.id.Update(Self, false);
        this.id.Update(Self, true);

        this.id.Seen(First, fromDetails: false);

        Assert.Equal(First, this.id.Current);
    }

    [Fact]
    public void ForgetsAnotherCharactersListing()
    {
        this.Post(First);

        this.id.Update(Self + 1, true);

        Assert.Null(this.id.Current);
    }

    [Fact]
    public void IgnoresNoId()
    {
        this.Post(First);

        this.id.Seen(0, fromDetails: true);

        Assert.Equal(First, this.id.Current);
    }

    private void Post(ulong listing)
    {
        this.id.Update(Self, true);
        this.id.Seen(listing, fromDetails: false);
    }
}
