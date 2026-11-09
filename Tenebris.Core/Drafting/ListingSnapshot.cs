using System.Collections.Generic;

namespace Tenebris.Core.Drafting;

/// <summary>One seat of the leader's live listing, copied out of <c>AgentLookingForGroup.StoredRecruitmentInfo</c>.</summary>
/// <param name="Index">0-based seat index (seat 1 is the leader's).</param>
/// <param name="Mask">The seat's accepted-jobs mask (0 = omitted); see <c>PartyFinderSlotMask</c>.</param>
/// <param name="MemberContentId">Content id of the party member seated there, 0 when free.</param>
public sealed record ListingSeat(int Index, ulong Mask, ulong MemberContentId);

/// <summary>What the plugin reads from the leader's listing to draft a recruitment. No game types.</summary>
/// <param name="Seats">The listing's seats, <c>[0, NumberOfSlotsInMainParty)</c>.</param>
/// <param name="Comment">The listing's comment as plain text.</param>
public sealed record ListingSnapshot(IReadOnlyList<ListingSeat> Seats, string Comment);

/// <summary>The leader as the game sees them right now.</summary>
/// <param name="World">Home world name.</param>
/// <param name="JobCode">Current job as a three-letter code, or null for crafters, gatherers and unknown jobs.</param>
public sealed record DraftLeader(string Name, string World, string? JobCode, ulong ContentId)
{
    public string NameWithWorld => $"{this.Name}@{this.World}";
}

/// <summary>The bits of a <c>ContentFinderCondition</c> row the duty conversion needs.</summary>
/// <param name="ContentLinkType">Which sheet <paramref name="ContentRowId"/> points into: 1 = InstanceContent.</param>
public readonly record struct DutyRow(string Name, byte ContentLinkType, uint ContentRowId);

/// <summary>The listing's duty, as far as the plugin could tell.</summary>
/// <param name="InstanceContentId">What tenebris calls the duty's <c>externalId</c>; null when it isn't an InstanceContent duty, or unknown.</param>
/// <param name="Name">The duty's name for display and the title, or null.</param>
/// <param name="Explanation">Why it's null, or what it was converted from, for the preview.</param>
public sealed record ResolvedDuty(int? InstanceContentId, string? Name, string Explanation)
{
    public static ResolvedDuty None(string explanation) => new(null, null, explanation);
}
