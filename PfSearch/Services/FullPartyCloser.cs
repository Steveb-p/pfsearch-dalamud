using System;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using PfSearch.Core.Reconciliation;
using PfSearch.Game;

namespace PfSearch.Services;

/// <summary>
/// Closes the open recruitment on pfsear.ch once the party filled up to 8 while it was open (<see cref="FullPartyRule"/>),
/// while <see cref="Configuration.CloseWhenPartyFull"/> is on. Reads the party locally about once a second; framework thread.
/// </summary>
/// <remarks>
/// Only a party with someone the recruitment counts in it (an accepted member, the leader included, or an occupant) is
/// the one it recruits for: a co-leader's own unrelated party filling up doesn't close it. Nor does today's party close
/// a recruitment planned for later.
/// </remarks>
internal sealed class FullPartyCloser(Configuration config, PfSearchSession session, ListingTracker tracker, PartySnapshotProvider partyProvider, ICondition condition)
{
    private static readonly TimeSpan UpdateInterval = TimeSpan.FromSeconds(1);

    private readonly FullPartyRule rule = new();
    private DateTime nextUpdate = DateTime.MinValue;

    public void Update()
    {
        var utcNow = DateTime.UtcNow;
        if (!config.CloseWhenPartyFull || utcNow < this.nextUpdate)
        {
            return;
        }

        this.nextUpdate = utcNow + UpdateInterval;

        var (state, recruitment) = session.GetPartyRecruitment();
        var now = DateTimeOffset.UtcNow;
        var open = state == RecruitmentState.Open && recruitment != null && !recruitment.IsClosedAt(now) ? recruitment.Id : (Guid?)null;
        var party = partyProvider.Capture();
        var zoning = condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51];
        int? size = party.IsLoggedIn && !zoning ? party.Members.Count : null;
        if (size >= FullPartyRule.FullParty && !this.RecruitsFor(open))
        {
            size = null;
        }

        if (this.rule.Observe(open, size, now))
        {
            session.CloseRecruitment(automatic: true);
        }
    }

    private bool RecruitsFor(Guid? recruitmentId)
        => tracker.Current is { } view && view.Recruitment.Id == recruitmentId
           && view.Result.Slots.Any(s => s.Kind == SlotKind.Seated && (s.IsRosterMember || s.IsOccupant));
}
