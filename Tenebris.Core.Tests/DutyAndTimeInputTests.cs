using Tenebris.Core.Drafting;

namespace Tenebris.Core.Tests;

public class DutyResolverTests
{
    // Rows as the game's sheets hold them (checked against game data 2026.10.16.0000.0000).
    private static readonly Dictionary<uint, DutyRow> Sheet = new()
    {
        [1006] = new DutyRow("Futures Rewritten (Ultimate)", 1, 30143),
        [280] = new DutyRow("the Unending Coil of Bahamut (Ultimate)", 1, 30057),
        [2] = new DutyRow("the Tam-Tara Deepcroft", 1, 2),
        [761] = new DutyRow("Delubrum Reginae (Savage)", 3, 31),
        [203] = new DutyRow("the Diadem Hunting Grounds", 2, 5),
        [999] = new DutyRow("", 1, 0),
    };

    private static DutyRow? Lookup(uint id) => Sheet.TryGetValue(id, out var row) ? row : null;

    [Fact]
    public void AContentFinderConditionDutyBecomesItsInstanceContentRow()
    {
        var duty = DutyResolver.Resolve(DutyResolver.DutyTypeContentFinderCondition, 1006, Lookup);

        Assert.Equal(30143, duty.InstanceContentId);
        Assert.Equal("Futures Rewritten (Ultimate)", duty.Name);
        Assert.Contains("1006", duty.Explanation);
    }

    [Fact]
    public void SheetNamesAreCapitalisedForTheTitle()
    {
        var duty = DutyResolver.Resolve(2, 280, Lookup);
        Assert.Equal("The Unending Coil of Bahamut (Ultimate)", duty.Name);
        Assert.Equal(30057, duty.InstanceContentId);
    }

    [Theory]
    [InlineData((byte)3)] // PublicContent: Bozja / Delubrum
    [InlineData((byte)2)] // PartyContent: the Diadem
    public void ContentThatIsntInstanceContentIsSentWithoutADutyButKeepsItsName(byte linkType)
    {
        var id = linkType == 3 ? (ushort)761 : (ushort)203;
        var duty = DutyResolver.Resolve(2, id, Lookup);

        Assert.Null(duty.InstanceContentId);
        Assert.NotNull(duty.Name);
        Assert.Contains("isn't an InstanceContent duty", duty.Explanation);
    }

    [Fact]
    public void NoSpecificDutyIsNoDuty()
    {
        var duty = DutyResolver.Resolve(2, 0, Lookup);
        Assert.Null(duty.InstanceContentId);
        Assert.Null(duty.Name);
    }

    [Theory]
    [InlineData((byte)1)] // a roulette: the id is a roulette, not a CFC row
    [InlineData((byte)0)] // content numbered by its category (deep dungeons, FATE zones, ...)
    public void OtherDutyTypesAreNotLookedUp(byte dutyType)
    {
        var looked = false;
        var duty = DutyResolver.Resolve(dutyType, 2, id => { looked = true; return Lookup(id); });

        Assert.False(looked);
        Assert.Null(duty.InstanceContentId);
        Assert.Null(duty.Name);
    }

    [Fact]
    public void AnUnknownRowOrAnEmptyLinkIsNoDuty()
    {
        Assert.Null(DutyResolver.Resolve(2, 4321, Lookup).InstanceContentId);
        Assert.Null(DutyResolver.Resolve(2, 999, Lookup).InstanceContentId);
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
