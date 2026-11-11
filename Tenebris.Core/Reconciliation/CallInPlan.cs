using System.Collections.Generic;
using System.Linq;
using Tenebris.Core.Model;

namespace Tenebris.Core.Reconciliation;

/// <summary>Who a call-in would message: the accepted members tenebris has as not in the party (<c>inParty</c>, from the last sync).</summary>
/// <param name="ToCall">Accepted registrations not in the party as of the last sync: tenebris messages these.</param>
/// <param name="InPartyNow">Of those, the ones in your party right now: a sync first would spare them the message.</param>
public sealed record CallInPlan(IReadOnlyList<Registration> ToCall, IReadOnlyList<Registration> InPartyNow)
{
    public bool HasAnyone => this.ToCall.Count > 0;

    /// <param name="party">The party in game, to point out who tenebris doesn't know is in yet.</param>
    public static CallInPlan For(Recruitment recruitment, IReadOnlyList<PartyMember> party)
    {
        var toCall = recruitment.Registrations.Where(r => r.IsAccepted && !r.InParty).ToList();
        var inPartyNow = toCall.Where(r => party.Any(m => m.IsCharacter(r.Character.Name, r.Character.World))).ToList();
        return new CallInPlan(toCall, inPartyNow);
    }
}
