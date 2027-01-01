using System;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using PfSearch.Core.Drafting;
using PfSearch.Core.Reconciliation;
using PfSearch.Game;

namespace PfSearch.Services;

/// <summary>
/// Has each check of the party's recruitment say whether its listing is up (<see cref="ListingStateRule"/>), while the
/// listing is the local player's. Reads the game locally about once a second; framework thread.
/// </summary>
internal sealed class ListingReporter(PfSearchSession session, ListingTracker tracker, PartyChangeSync partyChanges, ICondition condition)
{
    private static readonly TimeSpan UpdateInterval = TimeSpan.FromSeconds(1);

    private readonly ListingStateRule rule = new();
    private DateTime nextUpdate = DateTime.MinValue;

    public void Update()
    {
        var utcNow = DateTime.UtcNow;
        if (utcNow < this.nextUpdate)
        {
            return;
        }

        this.nextUpdate = utcNow + UpdateInterval;

        // The party and the online status can't be relied on between areas: what was said before stands.
        if (session.LoggedIn && (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51]))
        {
            return;
        }

        // The tracker's, which the party's changes are followed by too, so that a sync for one comes first.
        var own = tracker.Current is { IsOwner: true } view
                  && view.Party.LocalCharacter is { } self
                  && view.Recruitment.Recruiter.IsSameAs(self)
                  && !view.Recruitment.IsClosedAt(DateTimeOffset.UtcNow)
            ? view
            : null;
        this.rule.Observe(
            own?.Recruitment.Id,
            GameUi.IsRecruiting(),
            own != null && PartySyncBuilder.Fills(own.Party.Members.Count, own.Recruitment.Slots.Count, reservedSlots: 0),
            partyChanges.IsHandling,
            DateTimeOffset.UtcNow);
        session.ReportListing(this.rule.Current);
    }
}
