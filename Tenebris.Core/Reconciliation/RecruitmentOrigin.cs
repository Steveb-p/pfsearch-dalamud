using System;
using System.Collections.Generic;
using System.Linq;

namespace Tenebris.Core.Reconciliation;

/// <summary>
/// How a recruitment the plugin opened from the live listing started: who was already in the party but left out of
/// its slots (their seats weren't recruited for), and whether the listing has been recorded as matching it yet.
/// </summary>
/// <remarks>
/// Without this, the reconciler would take those members for randoms who joined through the listing, give each an
/// open slot, and ask to close a seat that's still being recruited for. Persisted in the plugin configuration
/// (Newtonsoft), hence the plain mutable shape.
/// </remarks>
public sealed class RecruitmentOrigin
{
    public int RecruitmentId { get; set; }

    public List<OutsideMember> OutsideRoster { get; set; } = [];

    /// <summary>The listing it was drafted from hasn't been recorded as the applied state yet.</summary>
    public bool RecordListingPending { get; set; } = true;

    public bool Contains(PartyMember member)
        => this.OutsideRoster.Any(o => member.IsCharacter(o.Name, o.World));

    /// <summary>Same rule as <see cref="AppliedListingState.IsStale"/>: it belongs to one recruitment.</summary>
    public bool IsStale(bool noneOpen, int? openRecruitmentId)
        => noneOpen || (openRecruitmentId is { } id && id != this.RecruitmentId);
}

public sealed class OutsideMember
{
    public string Name { get; set; } = "";

    public string World { get; set; } = "";

    public static OutsideMember Of(PartyMember member) => new() { Name = member.Name, World = member.World };

    public static List<OutsideMember> OthersThan(IEnumerable<PartyMember> party, Func<PartyMember, bool> isLeader)
        => party.Where(m => !isLeader(m)).Select(Of).ToList();
}
