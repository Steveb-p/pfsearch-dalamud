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

    /// <summary>Accepted member not in the party yet: omitted from the listing so nobody else can take it.</summary>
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

    public string? MemberNameWithWorld => this.MemberName == null ? null : $"{this.MemberName}@{this.MemberWorld}";

    public string Describe() => this.Kind switch
    {
        SlotKind.Open => $"open for {PartyFinderSlotMask.DescribeCodes(this.AcceptedJobs)}",
        SlotKind.Seated when this.IsRosterMember => $"{this.MemberNameWithWorld} ({this.MemberJob}) is in the party",
        SlotKind.Seated => $"taken by {this.MemberNameWithWorld} ({this.MemberJob ?? "?"}), not on the roster",
        SlotKind.Reserved => $"omitted, reserved for {this.MemberNameWithWorld} ({this.MemberJob})",
        _ => this.Kind.ToString(),
    };
}

/// <param name="OutsideRoster">
/// Party members who hold a seat but no tenebris slot: those already in the party when the plugin opened the
/// recruitment from the listing, and the local player (who runs the listing) when they have no accepted registration,
/// e.g. as a co-leader.
/// </param>
public sealed record ReconcileResult(
    IReadOnlyList<DesiredSlot> Slots,
    IReadOnlyList<PartyMember> UnplacedMembers,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<PartyMember> OutsideRoster);
