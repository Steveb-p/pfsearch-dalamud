using System;
using System.Collections.Generic;
using Tenebris.Core.Jobs;

namespace Tenebris.Core.Reconciliation;

/// <summary>A member of the leader's current in-game party (or the leader alone when solo).</summary>
/// <param name="JobCode">Current job as a three-letter code, or null for crafters/gatherers/unknown.</param>
public sealed record PartyMember(string Name, string World, string? JobCode, bool IsLocalPlayer = false)
{
    public string NameWithWorld => $"{this.Name}@{this.World}";

    /// <summary>Same character: names are unique per home world, compared case-insensitively.</summary>
    public bool IsCharacter(string name, string world)
        => string.Equals(this.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase)
           && string.Equals(this.World.Trim(), world.Trim(), StringComparison.OrdinalIgnoreCase);
}

public enum SlotKind
{
    /// <summary>Recruiting: random players whose job is in the mask may join.</summary>
    Open,

    /// <summary>Someone in the party holds it; the game seats them, so it's not open to anyone else.</summary>
    Seated,

    /// <summary>Accepted member, or someone a leader held the slot for, not in the party yet: omitted from the listing so nobody else can take it.</summary>
    Reserved,
}

/// <summary>What one tenebris slot should look like in the Party Finder right now.</summary>
public sealed record DesiredSlot
{
    public required int Position { get; init; }

    public required SlotKind Kind { get; init; }

    /// <summary>The recruitment slot's accepted job codes, for display.</summary>
    public required IReadOnlyList<string> AcceptedJobs { get; init; }

    /// <summary>
    /// Open: the accepted jobs. Seated: the member's job (registered job for roster members, current job otherwise).
    /// Reserved: <see cref="PartyFinderSlotMask.Omitted"/>.
    /// </summary>
    public required ulong Mask { get; init; }

    public string? MemberName { get; init; }

    public string? MemberWorld { get; init; }

    /// <summary>The job the member holds the slot with.</summary>
    public string? MemberJob { get; init; }

    public int? RegistrationId { get; init; }

    /// <summary>For <see cref="SlotKind.Seated"/>: an accepted registration (true) or a party member not on the roster (false).</summary>
    public bool IsRosterMember { get; init; }

    /// <summary>For <see cref="SlotKind.Seated"/> and <see cref="SlotKind.Reserved"/>: tenebris has them as the slot's occupant (no registration).</summary>
    public bool IsOccupant { get; init; }

    /// <summary>For <see cref="SlotKind.Open"/>: the occupant tenebris still has in the slot, who has left the party.</summary>
    public string? StaleOccupant { get; init; }

    public string? MemberNameWithWorld => this.MemberName == null ? null : this.MemberWorld == null ? this.MemberName : $"{this.MemberName}@{this.MemberWorld}";

    /// <summary>"Name@World", or "someone on PCT" for an occupant held for by job alone.</summary>
    public string? Member => this.MemberNameWithWorld ?? (this.MemberJob != null ? $"someone on {this.MemberJob}" : null);

    public string Describe() => this.Kind switch
    {
        SlotKind.Open when this.StaleOccupant != null => $"open for {PartyFinderSlotMask.DescribeCodes(this.AcceptedJobs)} ({this.StaleOccupant} left; sync tenebris)",
        SlotKind.Open => $"open for {PartyFinderSlotMask.DescribeCodes(this.AcceptedJobs)}",
        SlotKind.Seated when this.IsRosterMember || this.IsOccupant => $"{this.MemberNameWithWorld} ({this.MemberJob}) is in the party",
        SlotKind.Seated => $"taken by {this.MemberNameWithWorld} ({this.MemberJob ?? "?"}), not on the roster",
        SlotKind.Reserved when this.MemberName == null => $"omitted, held for {this.Member}",
        SlotKind.Reserved => $"omitted, reserved for {this.MemberNameWithWorld} ({this.MemberJob})",
        _ => this.Kind.ToString(),
    };
}

/// <param name="OutsideRoster">
/// Party members who hold a seat but no tenebris slot: the local player (who runs the listing) when they have neither
/// an accepted registration nor an occupied slot, e.g. as a co-leader.
/// </param>
/// <param name="SyncHints">Where tenebris is behind the game in a way only a sync fixes (an occupant who left).</param>
public sealed record ReconcileResult(
    IReadOnlyList<DesiredSlot> Slots,
    IReadOnlyList<PartyMember> UnplacedMembers,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<PartyMember> OutsideRoster,
    IReadOnlyList<string> SyncHints);
