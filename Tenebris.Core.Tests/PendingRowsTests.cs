using Tenebris.Core.Model;
using Tenebris.Core.Ui;

namespace Tenebris.Core.Tests;

/// <summary>Keeping an answered registration's row, so the next one's buttons don't slide under the pointer.</summary>
public class PendingRowsTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-12-25T20:00:00+00:00");

    private readonly PendingRows rows = new();

    [Fact]
    public void AnAnsweredRowStaysInPlaceForAMoment()
    {
        this.Update(0, false, Asked(1), Asked(2));

        Assert.Equal([(1, "Accepted"), (2, null)], this.Update(1, false, Asked(1, RegistrationStatus.Accepted), Asked(2)));
        Assert.Equal([(1, "Accepted"), (2, null)], this.Update(3, false, Asked(1, RegistrationStatus.Accepted), Asked(2)));
        Assert.Equal([(2, null)], this.Update(4, false, Asked(1, RegistrationStatus.Accepted), Asked(2)));
    }

    [Fact]
    public void ItStaysForAsLongAsThePointerIsOverTheList()
    {
        this.Update(0, true, Asked(1), Asked(2));
        for (var second = 1; second < 20; second++)
        {
            Assert.Equal([(1, "Declined"), (2, null)], this.Update(second, true, Asked(1, RegistrationStatus.Declined), Asked(2)));
        }

        Assert.Equal([(2, null)], this.Update(20, false, Asked(1, RegistrationStatus.Declined), Asked(2)));
    }

    [Fact]
    public void NewOnesGoLast()
    {
        this.Update(0, true, Asked(2), Asked(3));

        Assert.Equal([(2, "Withdrew"), (3, null), (1, null)], this.Update(1, true, Asked(1), Asked(2, RegistrationStatus.Withdrawn), Asked(3)));
    }

    [Fact]
    public void OneThatIsPendingAgainGetsItsButtonsBack()
    {
        this.Update(0, true, Asked(1));
        this.Update(1, true, Asked(1, RegistrationStatus.Accepted));

        Assert.Equal([(1, null)], this.Update(2, true, Asked(1)));
    }

    [Fact]
    public void AListThatWasOutOfSightStartsOver()
    {
        this.Update(0, true, Asked(1), Asked(2));

        Assert.Equal([(2, null)], this.Update(60, true, Asked(1, RegistrationStatus.Accepted), Asked(2)));
    }

    [Fact]
    public void AnotherRecruitmentStartsOver()
    {
        this.Update(0, true, Asked(1));

        var other = new Recruitment { Id = TestData.OtherRecruitmentId, Registrations = [Asked(5)] };
        Assert.Equal([5], this.rows.Update(other, true, Start.AddSeconds(1)).Select(r => r.Registration.Id));
    }

    private (int Id, string? Outcome)[] Update(int second, bool pointedAt, params Registration[] registrations)
        => this.rows.Update(new Recruitment { Id = TestData.RecruitmentId, Registrations = registrations }, pointedAt, Start.AddSeconds(second))
            .Select(r => (r.Registration.Id, r.Outcome)).ToArray();

    private static Registration Asked(int id, string status = RegistrationStatus.Pending)
        => new() { Id = id, Position = id, Status = status, Job = "SGE", CreatedAt = Start.AddMinutes(id - 60) };
}
