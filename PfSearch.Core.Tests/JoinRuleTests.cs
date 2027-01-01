using PfSearch.Core.Reconciliation;

namespace PfSearch.Core.Tests;

public class JoinRuleTests
{
    private const string Me = "Tessa Ulmo@Twintania";
    private const string Mina = "Mina Vari@Odin";
    private const string Rowan = "Rowan Quill@Ragnarok";

    private static readonly DateTimeOffset T0 = new(2026, 12, 27, 20, 0, 0, TimeSpan.Zero);

    private readonly JoinRule rule = new();

    private static DateTimeOffset At(double seconds) => T0.AddSeconds(seconds);

    private bool Observe(double seconds, params string[] party) => this.ObserveAs(true, seconds, party);

    private bool ObserveAs(bool isLeader, double seconds, params string[] party)
    {
        this.rule.Observe(TestData.RecruitmentId, party, isLeader, At(seconds));
        return this.rule.IsDue(At(seconds));
    }

    [Fact]
    public void AJoinIsDueOnceThePartySettled()
    {
        Assert.False(this.Observe(0, Me));
        Assert.False(this.Observe(1, Me, Mina));
        Assert.True(this.rule.Pending);
        Assert.False(this.Observe(5, Me, Mina));
        Assert.True(this.Observe(6, Me, Mina));

        this.rule.Finish();
        Assert.False(this.Observe(7, Me, Mina));
    }

    [Fact]
    public void AnotherJoinStartsTheWaitAgain()
    {
        this.Observe(0, Me);
        this.Observe(1, Me, Mina);
        Assert.False(this.Observe(5, Me, Mina, Rowan));
        Assert.False(this.Observe(9, Me, Mina, Rowan));
        Assert.True(this.Observe(10, Me, Mina, Rowan));
    }

    [Fact]
    public void WhoeverWasThereWhenItOpenedDidntJoin()
    {
        this.Observe(0, Me, Mina);
        Assert.False(this.Observe(60, Me, Mina));
        Assert.False(this.rule.Pending);
    }

    [Fact]
    public void SomeoneLeavingIsNoJoin()
    {
        this.Observe(0, Me, Mina);
        this.Observe(1, Me);
        Assert.False(this.Observe(20, Me));

        this.Observe(21, Me, Rowan);
        this.Observe(22, Me);
        Assert.False(this.rule.Pending);
    }

    [Fact]
    public void ItStaysDueButThePlayerIsToldAfterAWhile()
    {
        this.Observe(0, Me);
        this.Observe(1, Me, Mina);
        Assert.True(this.Observe(35, Me, Mina));
        Assert.True(this.rule.IsWaiting(At(35)));
        Assert.True(this.Observe(36, Me, Mina));
        Assert.False(this.rule.IsWaiting(At(36)));
    }

    [Fact]
    public void ZoningChangesNothing()
    {
        this.Observe(0, Me);
        this.Observe(1, Me, Mina);
        this.rule.Observe(TestData.RecruitmentId, null, true, At(3));
        Assert.True(this.rule.Pending);
        Assert.True(this.Observe(6, Me, Mina));
    }

    [Fact]
    public void AMemberWaitsLongerThanTheLeaderButNotUntilAFullPartyClosesIt()
    {
        this.ObserveAs(false, 0, Me, Mina);
        this.ObserveAs(false, 1, Me, Mina, Rowan);
        Assert.False(this.ObserveAs(false, 8, Me, Mina, Rowan));
        Assert.True(this.ObserveAs(false, 9, Me, Mina, Rowan));
        Assert.True(JoinRule.MemberSettle < FullPartyRule.Settle);
    }

    [Fact]
    public void JoiningSomeoneElsesPartyIsNoJoin()
    {
        this.Observe(0, Me);
        this.ObserveAs(false, 1, Rowan, Mina, Me);
        Assert.False(this.rule.Pending);
    }

    [Fact]
    public void AnotherOrNoRecruitmentStartsOver()
    {
        this.Observe(0, Me);
        this.Observe(1, Me, Mina);
        this.rule.Observe(TestData.OtherRecruitmentId, [Me, Mina], true, At(2));
        Assert.False(this.rule.Pending);

        this.rule.Observe(TestData.OtherRecruitmentId, [Me, Mina, Rowan], true, At(3));
        this.rule.Observe(null, [Me, Mina, Rowan], true, At(4));
        Assert.False(this.rule.Pending);
    }
}
