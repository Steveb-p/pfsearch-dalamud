using PfSearch.Core.Browsing;
using PfSearch.Core.Model;

namespace PfSearch.Core.Tests;

public class ListingLookupsTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 21, 20, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Settled = Start + ListingLookups.Settle;

    private readonly ListingLookups lookups = new();

    [Fact]
    public void AsksOnceListingsStopComingIn()
    {
        this.lookups.Receive(Listing(1), Start);
        this.lookups.Receive(Listing(2), Start.AddMilliseconds(400));

        Assert.Null(this.lookups.Next(Settled));
        Assert.Equal([1UL, 2UL], Ids(this.lookups.Next(Start.AddMilliseconds(900))));
        Assert.Null(this.lookups.Next(Start.AddMinutes(1)));
    }

    [Fact]
    public void DoesntWaitForeverWhileMoreComeIn()
    {
        for (var i = 0; i <= 20; i++)
        {
            this.lookups.Receive(Listing((ulong)i + 1), Start.AddMilliseconds(i * 100));
        }

        Assert.NotNull(this.lookups.Next(Start + ListingLookups.LongestWait));
    }

    [Fact]
    public void SplitsALongerListIntoRequestsOneAtATime()
    {
        for (var i = 1UL; i <= 120; i++)
        {
            this.lookups.Receive(Listing(i), Start);
        }

        var sizes = new List<int>();
        while (this.lookups.Next(Settled) is { } batch)
        {
            Assert.Null(this.lookups.Next(Settled));
            sizes.Add(batch.Listings.Count);
            this.lookups.Answered(batch, new BrowsedListings(), Settled);
        }

        Assert.Equal([50, 50, 20], sizes);
    }

    [Fact]
    public void MarksOnlyListingsWithRecruitments()
    {
        this.Answer(Found(1), Listing(1), Listing(2));

        var marked = this.lookups.Find(1, Settled);
        Assert.NotNull(marked);
        Assert.Equal(Listing(1), marked.Listing);
        Assert.Equal("FRU prog", Assert.Single(marked.Recruitments).Title);
        Assert.Null(this.lookups.Find(2, Settled));
        Assert.Null(this.lookups.Find(3, Settled));
    }

    [Fact]
    public void AsksAgainOnlyOnceTheAnswerIsOldAndTheListingReceivedAgain()
    {
        this.Answer(Found(1), Listing(1));

        this.lookups.Receive(Listing(1), Settled.AddMinutes(1));
        Assert.Null(this.lookups.Next(Settled.AddMinutes(1.5)));

        var later = Settled + ListingLookups.FreshFor;
        Assert.Null(this.lookups.Next(later));
        this.lookups.Receive(Listing(1), later);
        var batch = this.lookups.Next(later + ListingLookups.Settle);
        Assert.Equal([1UL], Ids(batch));
        Assert.NotNull(this.lookups.Find(1, later));

        this.lookups.Answered(batch!, new BrowsedListings(), later);
        Assert.Null(this.lookups.Find(1, later));
    }

    [Fact]
    public void ForgetsListingsNotReceivedForAWhile()
    {
        this.Answer(Found(1), Listing(1));

        Assert.NotNull(this.lookups.Find(1, Start + ListingLookups.KeptFor));
        Assert.Null(this.lookups.Find(1, Start + ListingLookups.KeptFor + TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void AsksAgainAboutARecruitersListingWhoseRecruitmentJustOpened()
    {
        this.Answer(new BrowsedListings(), Listing(1), new ReceivedListing(2, "Someone Else", "Omega"));

        this.lookups.AskAgain(new CharacterName("some one", "omega"), Settled.AddSeconds(5));

        var batch = this.lookups.Next(Settled.AddSeconds(5));
        Assert.Equal([1UL], Ids(batch));
        this.lookups.Answered(batch!, Found(1), Settled.AddSeconds(6));
        Assert.NotNull(this.lookups.Find(1, Settled.AddSeconds(6)));
        Assert.Null(this.lookups.Next(Settled.AddSeconds(7)));
    }

    [Fact]
    public void AsksOnceMoreWhenTheRecruitmentOpensDuringTheRequest()
    {
        this.lookups.Receive(Listing(1), Start);
        var batch = this.lookups.Next(Settled)!;

        this.lookups.AskAgain(new CharacterName("Some One", "Omega"), Settled);
        Assert.Null(this.lookups.Next(Settled));
        this.lookups.Answered(batch, new BrowsedListings(), Settled);

        Assert.Equal([1UL], Ids(this.lookups.Next(Settled)));
    }

    [Fact]
    public void KeepsAListingOnScreenAndAsksAgainOnceItsAnswerIsOld()
    {
        this.Answer(Found(1), Listing(1));
        for (var minute = 1; minute <= 9; minute++)
        {
            Assert.NotNull(this.lookups.Show(1, Settled.AddMinutes(minute)));
            Assert.Null(this.lookups.Next(Settled.AddMinutes(minute)));
        }

        var old = Settled + ListingLookups.KeptFor;
        Assert.NotNull(this.lookups.Show(1, old));
        var batch = this.lookups.Next(old);
        Assert.Equal([1UL], Ids(batch));
        Assert.NotNull(this.lookups.Show(1, old.AddSeconds(1)));

        this.lookups.Answered(batch!, new BrowsedListings(), old.AddSeconds(1));
        Assert.Null(this.lookups.Show(1, old.AddSeconds(2)));
    }

    [Fact]
    public void TakesAnIdWithAnotherRecruiterForAnotherListing()
    {
        this.Answer(Found(1), Listing(1));

        this.lookups.Receive(new ReceivedListing(1, "Someone Else", "Omega"), Settled);

        Assert.Null(this.lookups.Find(1, Settled));
        Assert.Equal([1UL], Ids(this.lookups.Next(Settled + ListingLookups.Settle)));
    }

    [Fact]
    public void RetriesAfterAWhileWhenARequestFails()
    {
        this.lookups.Receive(Listing(1), Start);
        this.lookups.Failed(this.lookups.Next(Settled)!, permanent: false, Settled);

        Assert.Null(this.lookups.Next(Settled.AddSeconds(59)));
        Assert.Equal([1UL], Ids(this.lookups.Next(Settled + ListingLookups.RetryAfter)));
    }

    [Fact]
    public void DropsListingsWhoseRequestPfSearchRefused()
    {
        this.lookups.Receive(Listing(1), Start);
        this.lookups.Failed(this.lookups.Next(Settled)!, permanent: true, Settled);

        this.lookups.Receive(Listing(2), Settled.AddMinutes(9.5));
        Assert.Null(this.lookups.Next(Settled.AddMinutes(9.8)));
        Assert.Equal([2UL], Ids(this.lookups.Next(Settled + ListingLookups.RetryAfterPermanent)));
    }

    [Fact]
    public void AsksAgainAboutARefusedListingStillOnScreen()
    {
        this.lookups.Receive(Listing(1), Start);
        this.lookups.Failed(this.lookups.Next(Settled)!, permanent: true, Settled);

        Assert.Null(this.lookups.Show(1, Settled.AddMinutes(9.8)));
        Assert.Null(this.lookups.Next(Settled.AddMinutes(9.8)));
        this.lookups.Show(1, Settled + ListingLookups.RetryAfterPermanent);
        Assert.Equal([1UL], Ids(this.lookups.Next(Settled + ListingLookups.RetryAfterPermanent)));
    }

    [Fact]
    public void IgnoresAnAnswerFromBeforeItWasCleared()
    {
        this.lookups.Receive(Listing(1), Start);
        var batch = this.lookups.Next(Settled)!;
        this.lookups.Clear();
        this.lookups.Receive(Listing(1), Settled);

        this.lookups.Answered(batch, Found(1), Settled);

        Assert.Null(this.lookups.Find(1, Settled));
        Assert.Equal([1UL], Ids(this.lookups.Next(Settled + ListingLookups.Settle)));
    }

    [Theory]
    [InlineData(0, "Some One", "Omega")]
    [InlineData(1, " ", "Omega")]
    [InlineData(1, "Some One", "")]
    [InlineData(1, "Some@One", "Omega")]
    public void SkipsListingsPfSearchCouldntRead(ulong id, string recruiter, string world)
    {
        this.lookups.Receive(new ReceivedListing(id, recruiter, world), Start);

        Assert.Null(this.lookups.Next(Settled));
    }

    private static ReceivedListing Listing(ulong id) => new(id, "Some One", "Omega");

    private static BrowsedListings Found(ulong id) => new()
    {
        Listings = [new BrowsedListing { ListingId = ListingIds.Format(id), Recruitments = [new BrowsedRecruitment { Title = "FRU prog" }] }],
    };

    private static IEnumerable<ulong>? Ids(LookupBatch? batch) => batch?.Listings.Select(l => l.Id);

    private void Answer(BrowsedListings answer, params ReceivedListing[] listings)
    {
        foreach (var listing in listings)
        {
            this.lookups.Receive(listing, Start);
        }

        this.lookups.Answered(this.lookups.Next(Settled)!, answer, Settled);
    }
}
