using System;
using System.Collections.Generic;
using PfSearch.Core.Jobs;

namespace PfSearch.Core.Reconciliation;

/// <summary>A member of the leader's current in-game party (or the leader alone when solo).</summary>
/// <param name="JobCode">Current job as a three-letter code, or null for crafters/gatherers/unknown.</param>
/// <param name="SeatJob">The job their seat records in the party's listing (what they joined as), or null when that's unknown.</param>
public sealed record PartyMember(string Name, string World, string? JobCode, bool IsLocalPlayer = false, string? SeatJob = null)
{
    /// <summary>The job they hold their seat with: people switch jobs after joining, so their current one only stands in when the listing doesn't say.</summary>
    public string? HoldsSeatAs => this.SeatJob ?? this.JobCode;

    public string NameWithWorld => $"{this.Name}@{this.World}";

    /// <summary>Same character: names are unique per home world, compared case-insensitively.</summary>
    public bool IsCharacter(string name, string world)
        => this.HasName(name) && string.Equals(this.World.Trim(), world.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Same name, on any world: for someone held for by name alone.</summary>
    public bool HasName(string name) => string.Equals(this.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase);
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

/// <summary>What one pfsear.ch slot should look like in the Party Finder right now.</summary>
public sealed record DesiredSlot
{
    public required int Position { get; init; }

    /// <summary>The slot's party position (<c>H2</c>), or null.</summary>
    public string? Label { get; init; }

    public required SlotKind Kind { get; init; }

    /// <summary>The recruitment slot's accepted job codes, for display.</summary>
    public required IReadOnlyList<string> AcceptedJobs { get; init; }

    /// <summary>
    /// Open: the accepted jobs. Seated: the job the member holds the slot with (<see cref="MemberJob"/>).
    /// Reserved: <see cref="PartyFinderSlotMask.Omitted"/>.
    /// </summary>
    public required ulong Mask { get; init; }

    public string? MemberName { get; init; }

    public string? MemberWorld { get; init; }

    /// <summary>The job the member holds the slot with: registered, else joined as; not one they switched to since.</summary>
    public string? MemberJob { get; init; }

    /// <summary>For <see cref="SlotKind.Seated"/>: the job they're on now, when it's a combat job; not always <see cref="MemberJob"/> (<see cref="JobSwap"/>).</summary>
    public string? CurrentJob { get; init; }

    /// <summary>The other jobs its member would swap to, as recorded (<see cref="Model.Occupant.FlexJobs"/>, <see cref="Registration.FlexJobs"/>).</summary>
    public IReadOnlyList<string> MemberFlexJobs { get; init; } = [];

    /// <summary><see cref="MemberJob"/>, or "SCH or SGE" for a held occupant who'd swap.</summary>
    public string? MemberJobs => this.MemberJob == null ? null : Model.Occupant.DescribeJobs([this.MemberJob, .. this.MemberFlexJobs]);

    public int? RegistrationId { get; init; }

    /// <summary>For <see cref="SlotKind.Seated"/>: an accepted registration (true) or a party member not on the roster (false).</summary>
    public bool IsRosterMember { get; init; }

    /// <summary>For <see cref="SlotKind.Seated"/> and <see cref="SlotKind.Reserved"/>: pfsear.ch has them as the slot's occupant (no registration).</summary>
    public bool IsOccupant { get; init; }

    /// <summary>For <see cref="SlotKind.Open"/>: the occupant pfsear.ch still has in the slot, who has left the party.</summary>
    public string? StaleOccupant { get; init; }

    public string? MemberNameWithWorld => this.MemberName == null ? null : this.MemberWorld == null ? this.MemberName : $"{this.MemberName}@{this.MemberWorld}";

    /// <summary>"Name@World", or "someone on PCT" (or "on SCH or SGE") for an occupant held for by job alone.</summary>
    public string? Member => this.MemberNameWithWorld ?? (this.MemberJob != null ? $"someone on {this.MemberJobs}" : null);

    /// <summary>
    /// A reserved slot open in the listing for its member's job(s), while only reserved members are left to join:
    /// the listing is private then, so only those given the password take it (<see cref="ReconcileResult.LetInReserved"/>).
    /// </summary>
    public bool IsLetIn => this.Kind == SlotKind.Reserved && this.Mask != PartyFinderSlotMask.Omitted;

    /// <summary>
    /// The jobs a reserved member joins as: their registered job (and the others a slot was held for them on), or
    /// the slot's jobs when that's unknown.
    /// </summary>
    public ulong JoinMask
    {
        get
        {
            var mask = this.MemberJob != null ? PartyFinderSlotMask.ForJobs([this.MemberJob, .. this.MemberFlexJobs]) : PartyFinderSlotMask.Omitted;
            return mask != PartyFinderSlotMask.Omitted ? mask : PartyFinderSlotMask.ForJobs(this.AcceptedJobs);
        }
    }

    /// <summary>"reserved for Solan Ambry@Shiva", or "held for someone on PLD" for an occupant held for by job alone.</summary>
    public string ReservedFor => this.MemberName == null ? $"held for {this.Member}" : $"reserved for {this.MemberNameWithWorld}";

    /// <summary>A sentence about the slot, led by its position when it has one: "H2: open for SCH/SGE", "Open for SCH/SGE".</summary>
    public string Lead(string sentence) => this.Label != null ? $"{this.Label}: {sentence}" : Sentence(sentence);

    /// <summary>The text with its first letter in upper case.</summary>
    public static string Sentence(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    public string Describe() => this.Kind switch
    {
        SlotKind.Open when this.StaleOccupant != null => $"open for {PartyFinderSlotMask.DescribeCodes(this.AcceptedJobs)} ({this.StaleOccupant} left; sync pfsear.ch)",
        SlotKind.Open => $"open for {PartyFinderSlotMask.DescribeCodes(this.AcceptedJobs)}",
        SlotKind.Seated when this.IsRosterMember || this.IsOccupant => $"{this.MemberNameWithWorld} ({this.MemberJob}) is in the party",
        SlotKind.Seated => $"taken by {this.MemberNameWithWorld} ({this.MemberJob ?? "?"}), not on the roster",
        SlotKind.Reserved when this.IsLetIn => $"open for {PartyFinderSlotMask.Describe(this.Mask)}, private, {this.ReservedFor} to join",
        SlotKind.Reserved when this.MemberName == null => $"omitted, held for {this.Member}",
        SlotKind.Reserved => $"omitted, reserved for {this.MemberNameWithWorld} ({this.MemberJobs})",
        _ => this.Kind.ToString(),
    };
}

/// <param name="OutsideRoster">
/// Party members who hold a seat but no pfsear.ch slot: the local player (who runs the listing) when they have neither
/// an accepted registration nor an occupied slot, e.g. as a co-leader.
/// </param>
/// <param name="SyncHints">Where pfsear.ch is behind the game in a way only a sync fixes (an occupant who left).</param>
/// <param name="LetInReserved">
/// Every slot is taken but some by members not in the party yet: their seats are open for their jobs instead of
/// omitted, and the listing private with the recruitment's password, so they (and only they) can join.
/// </param>
public sealed record ReconcileResult(
    IReadOnlyList<DesiredSlot> Slots,
    IReadOnlyList<PartyMember> UnplacedMembers,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<PartyMember> OutsideRoster,
    IReadOnlyList<string> SyncHints,
    bool LetInReserved = false);
