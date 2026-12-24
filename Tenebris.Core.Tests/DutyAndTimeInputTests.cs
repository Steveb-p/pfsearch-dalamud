using Tenebris.Core.Drafting;

namespace Tenebris.Core.Tests;

public class ListingDutyTests
{
    // Names as the game's ContentFinderCondition sheet holds them (checked against game data 2026.10.16.0000.0000).
    private static readonly Dictionary<uint, string> Names = new()
    {
        [1006] = "Futures Rewritten (Ultimate)",
        [280] = "the Unending Coil of Bahamut (Ultimate)",
        [761] = "Delubrum Reginae (Savage)",
    };

    private static string? Lookup(uint id) => Names.GetValueOrDefault(id);

    [Fact]
    public void AContentFinderConditionDutyIsSentAsItIs()
    {
        var duty = ListingDuty.Resolve(ListingDuty.DutyTypeContentFinderCondition, 1006, Lookup);

        Assert.Equal(1006, duty.ContentFinderConditionId);
        Assert.Equal("Futures Rewritten (Ultimate)", duty.Name);
        Assert.Empty(duty.Explanation);
    }

    [Fact]
    public void FieldOperationsAreDutiesToo()
    {
        var duty = ListingDuty.Resolve(2, 761, Lookup);
        Assert.Equal(761, duty.ContentFinderConditionId);
        Assert.Equal("Delubrum Reginae (Savage)", duty.Name);
    }

    [Fact]
    public void SheetNamesAreCapitalisedForTheTitle()
        => Assert.Equal("The Unending Coil of Bahamut (Ultimate)", ListingDuty.Resolve(2, 280, Lookup).Name);

    [Fact]
    public void AnIdTheSheetsDontNameIsStillSent()
    {
        var duty = ListingDuty.Resolve(2, 4321, Lookup);

        Assert.Equal(4321, duty.ContentFinderConditionId);
        Assert.Null(duty.Name);
        Assert.Contains("doesn't name", duty.Explanation);
    }

    [Fact]
    public void NoSpecificDutyIsNoDuty()
    {
        var duty = ListingDuty.Resolve(2, 0, Lookup);
        Assert.Null(duty.ContentFinderConditionId);
        Assert.Null(duty.Name);
    }

    [Theory]
    [InlineData((byte)1)] // a roulette: the id is a roulette, not a duty
    [InlineData((byte)0)] // a category numbering its own content (deep dungeons, FATE zones, ...)
    public void OtherDutyTypesAreNotDuties(byte dutyType)
    {
        var looked = false;
        var duty = ListingDuty.Resolve(dutyType, 1006, id => { looked = true; return Lookup(id); });

        Assert.False(looked);
        Assert.Null(duty.ContentFinderConditionId);
        Assert.Null(duty.Name);
        Assert.Contains("opened without a duty", duty.Explanation);
        Assert.DoesNotContain("type", duty.Explanation);
    }
}

public class EarliestStartInputTests
{
    private static readonly TimeZoneInfo PlusOne = TimeZoneInfo.CreateCustomTimeZone("Test+1", TimeSpan.FromHours(1), "Test+1", "Test+1");

    [Fact]
    public void LocalTimeGetsTheZonesOffset()
    {
        Assert.True(EarliestStartInput.TryParse(" 2026-11-09 20:00 ", PlusOne, out var value, out _));
        Assert.Equal(new DateTimeOffset(2026, 11, 9, 20, 0, 0, TimeSpan.FromHours(1)), value);
        Assert.Equal(DateTimeOffset.Parse("2026-11-09T19:00:00+00:00"), value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("tomorrow")]
    [InlineData("09.11.2026 20:00")]
    [InlineData("2026-11-09")]
    public void OtherFormatsAreRejected(string text)
    {
        Assert.False(EarliestStartInput.TryParse(text, PlusOne, out _, out var error));
        Assert.Contains(EarliestStartInput.Format, error);
    }

    [Fact]
    public void TheSuggestionIsAFullHourAtLeastHalfAnHourAway()
    {
        var now = new DateTimeOffset(2026, 11, 9, 17, 40, 0, TimeSpan.Zero); // 18:40 in Test+1
        Assert.Equal("2026-11-09 20:00", EarliestStartInput.Suggest(now, PlusOne));
        Assert.True(EarliestStartInput.TryParse(EarliestStartInput.Suggest(now, PlusOne), PlusOne, out var parsed, out _));
        Assert.True(parsed > now);
    }
}
